using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests.Processes;

/// <summary>Ladybird V17: memfd_create, MAP_SHARED über Prozesse (dieselben Frames), Refzählung bei munmap, close und Prozessende, Siegel.</summary>
[TestClass]
public sealed class LinuxMemFileTests
{
    private const ulong Page = 4096;
    private const long Read = 0, Write = 1, Close = 3, Fstat = 5, Lseek = 8, Mmap = 9, Munmap = 11, Fcntl = 72, Ftruncate = 77, Madvise = 28, Mprotect = 10,
        MemfdCreate = 319;
    private const int ProtRw = 3, ProtR = 1, MapShared = 1, MapPrivate = 2;
    private const int FAddSeals = 1033, FGetSeals = 1034, MfdCloexec = 1, MfdAllowSealing = 2, MfdHugetlb = 4;
    private const long EPERM = 1, EACCES = 13, EBUSY = 16, EINVAL = 22, EFBIG = 27, EOVERFLOW = 75;
    private const int ProtNone = 0;

    /// <summary>Frames aller Prozesse wie der PageAllocator des Kernels: eine Quelle, Zählung der lebenden Frames.</summary>
    private sealed class Frames
    {
        public readonly Dictionary<ulong, byte[]> Live = new();
        public ulong Next = 0x100000;
    }

    private sealed class Pages(Frames store) : IUserPages
    {
        public readonly Dictionary<ulong, ulong> Mapped = new();
        public ulong AllocateFrame() { store.Live[store.Next] = new byte[Page]; store.Next += Page; return store.Next - Page; }
        public void FreeFrame(ulong frame) { Assert.IsTrue(store.Live.Remove(frame), "Frame doppelt freigegeben"); }
        public Span<byte> Frame(ulong frame) => store.Live[frame];
        public bool Map(ulong page, ulong frame, MapAccess access) { Mapped[page] = frame; return true; }
        public bool Unmap(ulong page) { Mapped.Remove(page); return true; }
        public void DestroyTable() => Mapped.Clear();
    }

    /// <summary>Wie <see cref="Pages"/>, dazu die Kernel-Reserve für Seitentabellen (#735 Review P2-1).</summary>
    private sealed class ReservePages(Frames store) : IUserPages, IUserPagesReserve
    {
        private readonly Pages _inner = new(store);
        public bool TablesMayGrow { get; set; } = true;
        public int Maps { get; private set; }
        public ulong AllocateFrame() => _inner.AllocateFrame();
        public void FreeFrame(ulong frame) => _inner.FreeFrame(frame);
        public Span<byte> Frame(ulong frame) => _inner.Frame(frame);
        public bool Map(ulong page, ulong frame, MapAccess access) { Maps++; return _inner.Map(page, frame, access); }
        public bool Unmap(ulong page) => _inner.Unmap(page);
        public void DestroyTable() => _inner.DestroyTable();
    }

    private sealed class Lines : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }

    private readonly Frames _store = new();
    private readonly LinuxOpenFiles _open = new();
    private readonly LinuxIds _ids = new(1);

    private (LinuxUserProcess P, Pages Pages, ulong Mem) NewProcess(int pid, ulong maxBytes = 64 << 20)
    {
        var term = new TerminalDescriptor(new Lines());
        var pages = new Pages(_store);
        var p = new LinuxUserProcess(pages, term, pid, maxBytes, null, new LinuxFileSystem(new MemoryFileStore(), term), _open, _ids);
        ulong mem = p.MapAnonymous(4 * Page, ProtRw);
        Assert.AreNotEqual(0UL, mem);
        return (p, pages, mem);
    }

    private static long Call(LinuxUserProcess p, long n, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0)
    {
        var a = new SyscallArgs { Number = n, A0 = a0, A1 = a1, A2 = a2, A3 = a3, A4 = a4, A5 = a5 };
        return LinuxSyscalls.Dispatch(ref a, p);
    }

    private static int Memfd(LinuxUserProcess p, ulong mem, uint flags = 0)
    {
        Assert.IsTrue(p.TryWrite(mem, Encoding.ASCII.GetBytes("buf\0")));
        long fd = Call(p, MemfdCreate, mem, flags);
        Assert.IsTrue(fd >= 3, $"memfd_create {fd}");
        return (int)fd;
    }

    private static ulong MapSharedFd(LinuxUserProcess p, int fd, ulong len, int prot = ProtRw, ulong offset = 0)
    {
        long r = Call(p, Mmap, 0, len, (ulong)prot, MapShared, (ulong)fd, offset);
        Assert.IsTrue(r > 0, $"mmap {r}");
        return (ulong)r;
    }

    /// <summary>Gibt die Datei an den zweiten Prozess weiter wie SCM_RIGHTS (gleiche offene Datei, eigene Nummer).</summary>
    private static int Pass(LinuxUserProcess from, int fd, LinuxUserProcess to)
    {
        lock (from.FileGate)
        {
            ILinuxDescriptor d = from.GetDescriptor(fd)!;
            int n = to.AddDescriptor(d, 0);
            Assert.IsTrue(n >= 0);
            return n;
        }
    }

    private static byte[] Get(LinuxUserProcess p, ulong at, int n)
    {
        var b = new byte[n];
        Assert.IsTrue(p.TryRead(at, b));
        return b;
    }

    [TestMethod]
    public void MemfdFramesZaehlenGegenDieGrenzeDesErzeugers()
    {
        // V43b (laser risk3 P2-3): Frames einer memfd zählen mit den privaten Seiten gegen dieselbe Grenze; vorher legte write sie ohne
        // Grenze an. Grenze 16 Seiten, eine private Seite (Name der memfd), also 15 für die Datei.
        const long ENOSPC = 28;
        const ulong NotPresentWrite = 0x6;
        var (p, _, mem) = NewProcess(1, 16 * Page);
        int fd = Memfd(p, mem);
        long written = 0;
        long r;
        while ((r = Call(p, Write, (ulong)fd, mem, Page)) > 0)
        {
            written += r;
        }

        Assert.AreEqual(-ENOSPC, r);
        Assert.AreEqual(15 * (long)Page, written);
        Assert.IsFalse(p.HandlePageFault(mem + Page, NotPresentWrite, out bool bus, out bool noMemory), "private Seite über der Grenze");
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);

        // Kürzen gibt die Frames zurück; danach geht die private Seite wieder.
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 0));
        Assert.IsTrue(p.HandlePageFault(mem + Page, NotPresentWrite, out _, out noMemory));
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void GeteilteSeiteOhneTabellenreserveIstSpeichermangel()
    {
        // #735 Review P2-1: Eine geteilte Seite mit vorhandenem Frame belegt keinen neuen Frame, ihr Abbilden kann aber Seitentabellen
        // anlegen, die Cosmos ohne Kernel-Reserve nimmt. Ist die Reserve erreicht, endet der Zugriff als Speichermangel (SIGKILL) und
        // bildet nichts ab; vorher bildete jede neue Adresse ab, bis Tabellen den Speicher samt Reserve füllten.
        const ulong NotPresentWrite = 0x6;
        var term = new TerminalDescriptor(new Lines());
        var pages = new ReservePages(_store);
        var p = new LinuxUserProcess(pages, term, 1, 64 << 20, null, new LinuxFileSystem(new MemoryFileStore(), term), _open, _ids);
        ulong mem = p.MapAnonymous(4 * Page, ProtRw);
        int fd = Memfd(p, mem);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, Page));
        ulong first = MapSharedFd(p, fd, Page);
        Assert.IsTrue(p.HandlePageFault(first, NotPresentWrite), "Frame der memfd entsteht");
        ulong second = MapSharedFd(p, fd, Page);
        pages.TablesMayGrow = false;
        int maps = pages.Maps;
        Assert.IsFalse(p.HandlePageFault(second, NotPresentWrite, out bool bus, out bool noMemory), "vorhandener Frame, aber keine Reserve");
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);
        Assert.AreEqual(maps, pages.Maps, "nichts abgebildet");
        Assert.IsFalse(p.TryWrite(second, [1]), "auch der Kernelzugriff bildet nicht ab");
        pages.TablesMayGrow = true;
        Assert.IsTrue(p.HandlePageFault(second, NotPresentWrite), "mit Reserve wieder");
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void VorhandenerFrameOhneTabellenreserveWirdNichtAbgebildet()
    {
        // #735 Re-Review P2-1: Auch ein privater Frame ohne Abbildung (nach fork im Kind für PROT_NONE-Seiten, nach PROT_NONE) belegt
        // beim Abbilden keinen neuen Frame, legt aber vielleicht Tabellen an. mprotect meldet ohne Reserve ENOMEM und bildet nichts ab,
        // der Seitenfehler ist Speichermangel (SIGKILL); mit Reserve geht beides wieder, Inhalt und Frame bleiben.
        const long ENOMEM = 12;
        const ulong NotPresentRead = 0x4;
        var term = new TerminalDescriptor(new Lines());
        var pages = new ReservePages(_store);
        var p = new LinuxUserProcess(pages, term, 1, 64 << 20, null, new LinuxFileSystem(new MemoryFileStore(), term), _open, _ids);
        ulong mem = p.MapAnonymous(2 * Page, ProtRw);
        Assert.IsTrue(p.TryWrite(mem, [42]));
        Assert.AreEqual(0, Call(p, Mprotect, mem, Page, ProtNone));
        pages.TablesMayGrow = false;
        int maps = pages.Maps;
        Assert.AreEqual(-ENOMEM, Call(p, Mprotect, mem, Page, ProtRw), "mprotect ohne Reserve");
        Assert.IsFalse(p.HandlePageFault(mem, NotPresentRead, out bool bus, out bool noMemory), "Seitenfehler ohne Reserve");
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);
        Assert.AreEqual(maps, pages.Maps, "nichts abgebildet");
        pages.TablesMayGrow = true;
        Assert.IsTrue(p.HandlePageFault(mem, NotPresentRead), "mit Reserve bildet der Seitenfehler nach");
        Assert.AreEqual(42, Get(p, mem, 1)[0], "Inhalt bleibt");
        Assert.AreEqual(0, Call(p, Mprotect, mem, Page, ProtRw));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void TeilenGeteilterBereicheHaeltDieGrenze()
    {
        // #735 Re-Review P3-1: Ein Loch mitten in einer geteilten Abbildung (munmap oder MAP_FIXED) teilt ihren Eintrag; die Karte
        // verschmilzt ein gleichartig gefülltes Loch wieder, die Liste wuchs ohne Grenze. Jetzt scheitert das Teilen vor jeder Änderung.
        const long ENOMEM = 12;
        const ulong MapFixedAnon = 0x10 | 0x20 | MapPrivate;
        var (p, _, mem) = NewProcess(1);
        p.SharedRegionLimit = 4;
        int fd = Memfd(p, mem);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 16 * Page));
        ulong at = MapSharedFd(p, fd, 16 * Page);
        Assert.IsTrue(p.TryWrite(at + 12 * Page, [7]));
        for (ulong hole = 1; hole <= 3; hole++)
        {
            Assert.AreEqual((long)(at + 2 * hole * Page), Call(p, Mmap, at + 2 * hole * Page, Page, ProtRw, MapFixedAnon, ulong.MaxValue, 0));
        }

        Assert.AreEqual(4, p.SharedRegionCount);
        Assert.AreEqual(-ENOMEM, Call(p, Mmap, at + 10 * Page, Page, ProtRw, MapFixedAnon, ulong.MaxValue, 0), "MAP_FIXED teilte noch einmal");
        // Fehlernummer wie bei der Kartengrenze (V48) -EINVAL; Linux meldet hier ENOMEM (man munmap), siehe LINUX_ABI.md.
        Assert.AreEqual(-EINVAL, Call(p, Munmap, at + 10 * Page, Page), "munmap teilte noch einmal");
        Assert.AreEqual(4, p.SharedRegionCount);
        Assert.AreEqual(7, Get(p, at + 12 * Page, 1)[0], "nichts geändert");
        Assert.AreEqual(0, Call(p, Munmap, at + 15 * Page, Page), "am Rand kürzt ohne Teilen");
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void GeteilteBereicheHabenDieAbbildungsgrenze()
    {
        // #735 Review P3-3: Gleichartige Nachbarn verschmelzen in der Karte (V48-Grenze greift nicht), die Liste der geteilten Bereiche
        // wuchs aber je mmap ohne Grenze. Jetzt wie vm.max_map_count: höchstens MaxRegions geteilte Bereiche, darüber ENOMEM.
        const long ENOMEM = 12;
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem);
        long r = 0;
        int mapped = 0;
        while (mapped <= AddressSpaceMap.MaxRegions && (r = Call(p, Mmap, 0, Page, ProtRw, MapShared, (ulong)fd, 0)) > 0)
        {
            mapped++;
        }

        Assert.AreEqual(-ENOMEM, r);
        Assert.AreEqual(AddressSpaceMap.MaxRegions, p.SharedRegionCount);
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void GeteilteSeiteOhneFrameIstSpeichermangelKeinBusfehler()
    {
        // V43-Review P2: Kommt für eine geteilte Seite kein Frame (Grenze des Erzeugers, Kernel-Reserve), endet der Prozess wie bei einer
        // privaten Seite mit SIGKILL (Speichermangel), nicht mit SIGBUS an einen Handler; hinter dem Dateiende bleibt es SIGBUS.
        const ulong NotPresentWrite = 0x6;
        var (a, _, memA) = NewProcess(1, 8 * Page);
        var (b, _, _) = NewProcess(2);
        int fd = Memfd(a, memA);
        Assert.AreEqual(0, Call(a, Ftruncate, (ulong)fd, 8 * Page));
        int fdB = Pass(a, fd, b);
        ulong at = MapSharedFd(b, fdB, 9 * Page);
        int got = 0;
        while (b.HandlePageFault(at + (ulong)got * Page, NotPresentWrite, out _, out _))
        {
            got++;
        }

        Assert.AreEqual(7, got, "Grenze von a: 8 Seiten, eine privat");
        Assert.IsFalse(b.HandlePageFault(at + 7 * Page, NotPresentWrite, out bool bus, out bool noMemory));
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);
        Assert.IsFalse(b.HandlePageFault(at + 8 * Page, NotPresentWrite, out bus, out noMemory), "hinter dem Dateiende");
        Assert.IsTrue(bus);
        Assert.IsFalse(noMemory);
        Assert.AreEqual(0, Call(a, Close, (ulong)fd));
        a.Destroy();
        b.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void MemfdLiestSchreibtUndKuerztWieTmpfs()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem, MfdCloexec);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 10000));
        Assert.IsTrue(p.TryWrite(mem + 0x100, Encoding.ASCII.GetBytes("hallo")));
        Assert.AreEqual(5000, Call(p, Lseek, (ulong)fd, 5000, 0));
        Assert.AreEqual(5, Call(p, Write, (ulong)fd, mem + 0x100, 5));
        Assert.AreEqual(4998, Call(p, Lseek, (ulong)fd, 4998, 0));
        Assert.AreEqual(9, Call(p, Read, (ulong)fd, mem + 0x200, 9));
        CollectionAssert.AreEqual(new byte[] { 0, 0, (byte)'h', (byte)'a', (byte)'l', (byte)'l', (byte)'o', 0, 0 }, Get(p, mem + 0x200, 9));
        Assert.AreEqual(0, Call(p, Fstat, (ulong)fd, mem + 0x400));
        Assert.AreEqual(10000L, BitConverter.ToInt64(Get(p, mem + 0x400 + 48, 8)));
        Assert.AreEqual(0x81ffu, BitConverter.ToUInt32(Get(p, mem + 0x400 + 24, 4)));

        // Kürzen in die Mitte des Worts und wieder wachsen: der abgeschnittene Teil liest sich als Nullen.
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 5002));
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 6000));
        Assert.AreEqual(5000, Call(p, Lseek, (ulong)fd, 5000, 0));
        Assert.AreEqual(5, Call(p, Read, (ulong)fd, mem + 0x200, 5));
        CollectionAssert.AreEqual(new byte[] { (byte)'h', (byte)'a', 0, 0, 0 }, Get(p, mem + 0x200, 5));
        Assert.AreEqual(1, Call(p, Fcntl, (ulong)fd, 1), "MFD_CLOEXEC setzt FD_CLOEXEC");
        Assert.AreEqual(-EINVAL, Call(p, MemfdCreate, mem, MfdHugetlb));
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count, "alle Frames frei");
    }

    [TestMethod]
    public void ZweiProzesseSehenDieselbenFramesBisZurLetztenFreigabe()
    {
        var (a, pagesA, memA) = NewProcess(1);
        var (b, pagesB, memB) = NewProcess(2);
        int fd = Memfd(a, memA);
        Assert.AreEqual(0, Call(a, Ftruncate, (ulong)fd, 3 * Page));
        ulong atA = MapSharedFd(a, fd, 3 * Page);
        int fdB = Pass(a, fd, b);
        ulong atB = MapSharedFd(b, fdB, 3 * Page);

        // Programm A schreibt über einen Seitenfehler, B liest über den Kernel und umgekehrt.
        Assert.IsTrue(a.HandlePageFault(atA + Page, 2));
        Assert.IsTrue(a.TryWrite(atA + Page + 8, Encoding.ASCII.GetBytes("von A")));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("von A"), Get(b, atB + Page + 8, 5));
        Assert.IsTrue(b.TryWrite(atB + 2 * Page, Encoding.ASCII.GetBytes("von B")));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("von B"), Get(a, atA + 2 * Page, 5));
        Assert.IsTrue(b.HandlePageFault(atB + 2 * Page, 0));
        Assert.AreEqual(pagesA.Mapped[atA + 2 * Page], pagesB.Mapped[atB + 2 * Page], "derselbe Frame in beiden Tabellen");

        // write über den Deskriptor landet im selben Frame.
        Assert.IsTrue(a.TryWrite(memA + 0x100, Encoding.ASCII.GetBytes("WR")));
        Assert.AreEqual((long)(Page + 8), Call(a, Lseek, (ulong)fd, Page + 8, 0));
        Assert.AreEqual(2, Call(a, Write, (ulong)fd, memA + 0x100, 2));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("WRn A"), Get(b, atB + Page + 8, 5));

        int baseline = 8; // je Prozess 4 anonyme Seiten, davon belegt: höchstens 4
        // A schließt und gibt die Abbildung auf; B hält Inhalt und Frames.
        Assert.AreEqual(0, Call(a, Close, (ulong)fd));
        Assert.AreEqual(0, Call(a, Munmap, atA, 3 * Page));
        Assert.AreEqual(0, a.SharedRegionCount);
        a.Destroy();
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("von B"), Get(b, atB + 2 * Page, 5));
        Assert.AreEqual(0, Call(b, Close, (ulong)fdB));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("WRn A"), Get(b, atB + Page + 8, 5), "Abbildung hält die Datei nach close");

        // Prozessende von B gibt die letzte Abbildung und damit alle Frames frei.
        b.Destroy();
        Assert.IsTrue(_store.Live.Count < baseline);
        Assert.AreEqual(0, _store.Live.Count);
    }

    [TestMethod]
    public void MunmapInDerMitteLaesstReststueckeMitRichtigemVersatz()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 4 * Page));
        for (int i = 0; i < 4; i++)
        {
            Assert.IsTrue(p.TryWrite(mem + 0x100, new[] { (byte)('0' + i) }));
            Call(p, Lseek, (ulong)fd, (ulong)i * Page, 0);
            Assert.AreEqual(1, Call(p, Write, (ulong)fd, mem + 0x100, 1));
        }

        ulong at = MapSharedFd(p, fd, 3 * Page, ProtR, Page); // Dateiseiten 1..3
        Assert.AreEqual((byte)'1', Get(p, at, 1)[0]);
        Assert.AreEqual(0, Call(p, Munmap, at + Page, Page));
        Assert.AreEqual(2, p.SharedRegionCount);
        Assert.AreEqual((byte)'1', Get(p, at, 1)[0]);
        Assert.AreEqual((byte)'3', Get(p, at + 2 * Page, 1)[0]);
        Assert.IsFalse(p.TryRead(at + Page, new byte[1]));

        // MADV_DONTNEED auf geteilter Seite: Inhalt bleibt in der Datei.
        Assert.AreEqual(0, Call(p, Madvise, at + 2 * Page, Page, 4));
        Assert.AreEqual((byte)'3', Get(p, at + 2 * Page, 1)[0]);
        Assert.AreEqual(0, Call(p, Close, (ulong)fd));
        Assert.AreEqual(0, Call(p, Munmap, at, 3 * Page));
        Assert.AreEqual(0, p.SharedRegionCount);
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }

    [TestMethod]
    public void ZugriffHinterDemDateiendeScheitert()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 100));
        ulong at = MapSharedFd(p, fd, 2 * Page);
        Assert.IsTrue(p.HandlePageFault(at, 2));
        Assert.IsFalse(p.HandlePageFault(at + Page, 0, out bool bus), "Linux: SIGBUS");
        Assert.IsTrue(bus, "V30-P3: SIGBUS statt SIGSEGV");
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 2 * Page));
        Assert.IsTrue(p.HandlePageFault(at + Page, 0));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }

    [TestMethod]
    public void SiegelWieLinux()
    {
        var (p, _, mem) = NewProcess(1);
        int plain = Memfd(p, mem);
        Assert.AreEqual(1, Call(p, Fcntl, (ulong)plain, FGetSeals), "ohne MFD_ALLOW_SEALING ist F_SEAL_SEAL gesetzt");
        Assert.AreEqual(-EPERM, Call(p, Fcntl, (ulong)plain, FAddSeals, 2));
        Assert.AreEqual(-EINVAL, Call(p, Fcntl, 1, FGetSeals), "Terminal hat keine Siegel");

        int fd = Memfd(p, mem, MfdAllowSealing);
        Assert.AreEqual(0, Call(p, Fcntl, (ulong)fd, FGetSeals));
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, Page));
        ulong at = MapSharedFd(p, fd, Page);
        Assert.AreEqual(-EBUSY, Call(p, Fcntl, (ulong)fd, FAddSeals, 8), "F_SEAL_WRITE mit beschreibbarer Abbildung");
        Assert.AreEqual(0, Call(p, Munmap, at, Page));
        Assert.AreEqual(0, Call(p, Fcntl, (ulong)fd, FAddSeals, 2 | 4 | 8));
        Assert.AreEqual(14, Call(p, Fcntl, (ulong)fd, FGetSeals));
        Assert.AreEqual(-EPERM, Call(p, Ftruncate, (ulong)fd, 10));
        Assert.AreEqual(-EPERM, Call(p, Write, (ulong)fd, mem, 1));
        Assert.AreEqual(-EPERM, Call(p, Mmap, 0, Page, ProtRw, MapShared, (ulong)fd, 0));
        ulong ro = MapSharedFd(p, fd, Page, ProtR);
        Assert.AreEqual(0, Get(p, ro, 1)[0]);

        // MAP_PRIVATE bleibt die Kopie wie bei anderen Dateien.
        long priv = Call(p, Mmap, 0, Page, ProtRw, MapPrivate, (ulong)fd, 0);
        Assert.IsTrue(priv > 0);
        Assert.AreEqual(0, p.SharedRegionCount - 1);
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }

    /// <summary>
    /// V17-Review P2: mprotect darf ein Schreibsiegel nicht umgehen. Erwartungen wie Linux 6.12 auf dem Host gemessen: Auch eine
    /// PROT_READ- oder PROT_NONE-Abbildung vor dem Siegel blockiert F_SEAL_WRITE (-EBUSY); eine danach entstandene wird nie schreibbar
    /// (-EACCES), auch nicht ihr Reststück nach munmap in der Mitte.
    /// </summary>
    [TestMethod]
    public void MprotectUmgehtSchreibsiegelNicht()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem, MfdAllowSealing);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, 2 * Page));

        ulong ro = MapSharedFd(p, fd, Page, ProtR);
        Assert.AreEqual(-EBUSY, Call(p, Fcntl, (ulong)fd, FAddSeals, 8), "lesende Abbildung darf schreibbar werden");
        Assert.AreEqual(0, Call(p, Mprotect, ro, Page, ProtRw), "vor dem Siegel erlaubt");
        Assert.AreEqual(0, Call(p, Munmap, ro, Page));

        ulong none = MapSharedFd(p, fd, Page, ProtNone);
        Assert.AreEqual(-EBUSY, Call(p, Fcntl, (ulong)fd, FAddSeals, 8), "PROT_NONE zählt ebenso");
        Assert.AreEqual(0, Call(p, Munmap, none, Page));

        Assert.AreEqual(0, Call(p, Fcntl, (ulong)fd, FAddSeals, 8));
        ulong sealed_ = MapSharedFd(p, fd, 2 * Page, ProtR);
        Assert.AreEqual(-EACCES, Call(p, Mprotect, sealed_, Page, ProtRw));
        Assert.AreEqual(-EACCES, Call(p, Mprotect, sealed_ + Page, Page, 2), "PROT_WRITE allein");
        Assert.AreEqual(0, Call(p, Mprotect, sealed_, Page, ProtR));
        Assert.AreEqual(0, Call(p, Mprotect, sealed_, 2 * Page, ProtNone));
        Assert.AreEqual(0, Call(p, Munmap, sealed_ + Page, Page));
        Assert.AreEqual(-EACCES, Call(p, Mprotect, sealed_, Page, ProtRw), "Reststück bleibt lesend");
        Assert.IsFalse(p.Protect(sealed_, Page, ProtRw), "auch der Weg ohne Fehlernummer");
        Assert.IsFalse(p.TryWrite(sealed_, new byte[] { 1 }));

        // Anonymer Speicher daneben bleibt unberührt.
        Assert.AreEqual(0, Call(p, Mprotect, mem, Page, ProtRw));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }

    /// <summary>V17-Review P2: write nach lseek(LONG_MAX - 1) lief über und gab CopyLocked einen negativen Versatz (Linux: -EINVAL).</summary>
    [TestMethod]
    public void WriteHinterLongMaxLaeuftNichtUeber()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem);
        Assert.AreEqual(long.MaxValue - 1, Call(p, Lseek, (ulong)fd, (ulong)(long.MaxValue - 1), 0));
        Assert.AreEqual(-EINVAL, Call(p, Write, (ulong)fd, mem, 4));
        Assert.AreEqual(1 << 26, Call(p, Lseek, (ulong)fd, 1 << 26, 0));
        Assert.AreEqual(-EFBIG, Call(p, Write, (ulong)fd, mem, 1), "Obergrenze ist der Speicher des Erzeugers (64 MiB)");
        Assert.AreEqual((1 << 26) - 4, Call(p, Lseek, (ulong)fd, (1 << 26) - 4, 0));
        Assert.AreEqual(4, Call(p, Write, (ulong)fd, mem, 4), "genau bis zur Grenze");
        Assert.AreEqual(-EFBIG, Call(p, Write, (ulong)fd, mem, 1));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }

    /// <summary>mmap-Offset nahe 2^63 wie Linux 6.12 (file_mmap_ok): bis LONG_MAX abbildbar, darüber -EOVERFLOW; der Zugriff scheitert am Dateiende.</summary>
    [TestMethod]
    public void MmapOffsetNahe2Hoch63()
    {
        var (p, _, mem) = NewProcess(1);
        int fd = Memfd(p, mem);
        Assert.AreEqual(0, Call(p, Ftruncate, (ulong)fd, Page));
        Assert.AreEqual(-EOVERFLOW, Call(p, Mmap, 0, Page, ProtR, MapShared, (ulong)fd, 0x7fff_ffff_ffff_f000UL));
        Assert.AreEqual(-EOVERFLOW, Call(p, Mmap, 0, Page, ProtR, MapShared, (ulong)fd, 0x8000_0000_0000_0000UL));
        Assert.AreEqual(-EOVERFLOW, Call(p, Mmap, 0, Page, ProtR, MapShared, (ulong)fd, 0xffff_ffff_ffff_f000UL));
        Assert.AreEqual(-EOVERFLOW, Call(p, Mmap, 0, 2 * Page, ProtR, MapShared, (ulong)fd, 0x7fff_ffff_ffff_e000UL), "Offset plus Länge");

        ulong high = MapSharedFd(p, fd, Page, ProtR, 0x7fff_ffff_ffff_e000UL);
        ulong mid = MapSharedFd(p, fd, Page, ProtR, 0x4000_0000_0000_0000UL);
        Assert.IsFalse(p.TryRead(high, new byte[1]), "hinter dem Dateiende");
        Assert.IsFalse(p.TryRead(mid, new byte[1]));
        Assert.AreEqual(0, Call(p, Munmap, high, Page));
        Assert.AreEqual(0, Call(p, Munmap, mid, Page));
        p.Destroy();
        Assert.AreEqual(0, _store.Live.Count);
    }
}
