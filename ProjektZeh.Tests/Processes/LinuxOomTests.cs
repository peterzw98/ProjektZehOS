using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests.Processes;

/// <summary>#967: Wen der Kernel bei fehlenden Frames beendet, und wie der Anforderer auf dessen Speicher wartet (LinuxOom.cs).</summary>
[TestClass]
[DoNotParallelize] // Das Opfer und der Zähler freigegebener Adressräume gelten für den ganzen Kernel (ein Lauf zur Zeit).
public sealed class LinuxOomTests
{
    private const ulong Page = 4096;
    private const ulong NotPresentWrite = 0x6;
    private const int ProtRw = 3, SigKill = 9;

    /// <summary>Frames aller Prozesse aus einer Quelle mit Obergrenze, wie der Seitenverwalter des Kernels mit seiner Reserve.</summary>
    private sealed class Store
    {
        public readonly Dictionary<ulong, byte[]> Live = new();
        public ulong Next = 0x100000;
        public int Limit = int.MaxValue;

        public int Count
        {
            get { lock (Live) { return Live.Count; } }
        }
    }

    private sealed class Pages(Store store) : IUserPages
    {
        public ulong AllocateFrame()
        {
            lock (store.Live)
            {
                if (store.Live.Count >= store.Limit)
                {
                    return 0;
                }

                store.Next += Page;
                store.Live[store.Next] = new byte[Page];
                return store.Next;
            }
        }

        public void FreeFrame(ulong frame)
        {
            lock (store.Live)
            {
                Assert.IsTrue(store.Live.Remove(frame), "Frame doppelt freigegeben");
            }
        }

        public Span<byte> Frame(ulong frame)
        {
            lock (store.Live)
            {
                return store.Live[frame];
            }
        }

        public bool Map(ulong page, ulong frame, MapAccess access) => true;
        public bool Unmap(ulong page) => true;
        public void DestroyTable() { }
    }

    private sealed class Lines : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }

    /// <summary>Schlafen lässt die Beendeten enden (im Kernel ihre Threads); ohne <see cref="Work"/> passiert nichts.</summary>
    private sealed class Host : ILinuxHost
    {
        public Action? Work;
        public int Sleeps;
        public long RealtimeNanos => 0;
        public long MonotonicNanos { get => Interlocked.Read(ref _now); set => Interlocked.Exchange(ref _now, value); }
        private long _now;
        public bool TryFillRandom(Span<byte> dst) => false;

        public void SleepNanos(long ns)
        {
            Interlocked.Increment(ref Sleeps);
            Interlocked.Add(ref _now, ns);
            Work?.Invoke();
        }
    }

    private readonly Store _store = new();
    private readonly Host _host = new();
    private readonly List<LinuxUserProcess> _killed = new();
    private readonly List<(int Pid, long Frames)> _reported = new();
    private LinuxUserProcess? _forked;

    private LinuxUserProcess Root(ulong maxBytes = 64 << 20)
    {
        var term = new TerminalDescriptor(new Lines());
        var p = new LinuxUserProcess(new Pages(_store), term, 1, maxBytes, _host, new LinuxFileSystem(new MemoryFileStore(), term));
        p.MinVictimFrames = 1; // die Prozesse hier haben nur ein paar Seiten
        Wire(p);
        return p;
    }

    private void Wire(LinuxUserProcess p)
    {
        p.CreatePages = () => new Pages(_store);
        p.StartFork = (child, _) =>
        {
            Wire(child);
            _forked = child;
            return true;
        };
        p.OnKilled = _ => { lock (_killed) { _killed.Add(p); } };
        p.OnOomVictim = (victim, frames) => { lock (_reported) { _reported.Add((victim.Pid, frames)); } };
    }

    private LinuxUserProcess Child(LinuxUserProcess parent, int pages)
    {
        var a = new SyscallArgs { Number = LinuxSyscalls.Fork };
        Assert.IsTrue(LinuxSyscalls.Dispatch(ref a, parent) > 0);
        Fill(_forked!, pages);
        return _forked!;
    }

    private static void Fill(LinuxUserProcess p, int pages)
    {
        ulong at = p.MapAnonymous((ulong)pages * Page, ProtRw);
        Assert.IsTrue(p.TryWrite(at, new byte[pages * (int)Page]));
    }

    /// <summary>Was ProcessBody im Kernel tut, sobald kein Thread des Prozesses mehr läuft.</summary>
    private void FinishKilled()
    {
        LinuxUserProcess[] ended;
        lock (_killed)
        {
            ended = _killed.ToArray();
            _killed.Clear();
        }

        foreach (LinuxUserProcess p in ended)
        {
            p.ReleaseMemoryBeforeReport();
            p.ReportEnd(p.WaitStatusOf(SigKill));
            p.Destroy();
        }
    }

    private static bool Fault(LinuxUserProcess p, out bool outOfMemory) =>
        p.HandlePageFault(p.MapAnonymous(Page, ProtRw), NotPresentWrite, out _, out outOfMemory);

    /// <summary>#973: An der Grenze je Prozess endet der Anforderer selbst, mit einer Meldung; freier Speicher und andere Prozesse ändern daran nichts.</summary>
    [TestMethod]
    public void ProcessLimitEndsOnlyTheRequesterAndReportsOnce()
    {
        LinuxUserProcess root = Root(32 * Page);
        LinuxUserProcess other = Child(root, 20), self = Child(root, 4);
        var limits = new List<(long Frames, long Files)>();
        self.OnMemoryLimit = (frames, files) => limits.Add((frames, files));
        Fill(self, 28);
        Assert.AreEqual(0, limits.Count, "genau an der Grenze, noch kein Fehler");

        Assert.IsFalse(Fault(self, out bool outOfMemory));
        Assert.IsFalse(Fault(self, out _), "zweiter Thread");

        Assert.IsTrue(outOfMemory, "SIGKILL wie bisher");
        CollectionAssert.AreEqual(new[] { (32L, 0L) }, limits);
        Assert.AreEqual(0, _reported.Count, "kein Opfer");
        Assert.IsNull(other.ExitCode);
    }

    [TestMethod]
    public void FrameShortageIsNotReportedAsProcessLimit()
    {
        LinuxUserProcess root = Root();
        int limits = 0;
        root.OnMemoryLimit = (_, _) => limits++;
        _store.Limit = _store.Count;

        Assert.IsFalse(Fault(root, out bool outOfMemory));

        Assert.IsTrue(outOfMemory);
        Assert.AreEqual(0, limits);
    }

    /// <summary>#973: Beim Beenden im Speichermangel darf keine Liste aller Seiten entstehen; private und geteilte Seiten werden trotzdem alle frei.</summary>
    [TestMethod]
    public void ReleasingMemoryCopiesNoPageList()
    {
        const int PrivatePages = 8192, SharedPages = 16;
        LinuxUserProcess p = Root();
        LinuxMemFile file = p.CreateAnonymousSharedFile();
        Assert.AreEqual(0, file.Truncate(SharedPages * (long)Page));
        long shared = p.MapShared(file, SharedPages * Page, ProtRw, 0);
        Assert.IsTrue(shared > 0);
        Assert.IsTrue(p.TryWrite((ulong)shared, new byte[SharedPages * (int)Page]));
        Fill(p, PrivatePages);
        Assert.AreEqual(PrivatePages + SharedPages, p.FrameCount);

        long before = GC.GetAllocatedBytesForCurrentThread();
        p.ReleaseMemoryBeforeReport();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(0, p.FrameCount);
        Assert.AreEqual(SharedPages, _store.Count, "die Datei hält ihre Frames, bis sie schließt");
        file.Close();
        Assert.AreEqual(0, _store.Count);
        Assert.IsTrue(allocated < PrivatePages * sizeof(ulong), "belegt: " + allocated);
    }

    /// <summary>#973: Scheitert das Wachsen der Seitenliste, ist das Speichermangel (SIGKILL) ohne verlorenen Frame, auch bei geteilten Seiten.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FailedGrowthOfThePageListIsAFrameShortage(bool sharedPage)
    {
        LinuxUserProcess p = Root();
        LinuxMemFile file = p.CreateAnonymousSharedFile();
        Assert.AreEqual(0, file.Truncate(64 * (long)Page));
        int failures = 0, limits = 0;
        p.OnMemoryLimit = (_, _) => limits++;
        p.BeforeFrameGrowth = () =>
        {
            failures++;
            throw new InsufficientMemoryException(); // abgeleitet von OutOfMemoryException
        };

        ulong at = 0;
        bool handled = true, outOfMemory = false;
        for (int i = 0; handled && i < 64; i++)
        {
            at = sharedPage ? (ulong)p.MapShared(file, Page, ProtRw, i) : p.MapAnonymous(Page, ProtRw);
            handled = p.HandlePageFault(at, NotPresentWrite, out _, out outOfMemory);
        }

        Assert.IsFalse(handled);
        Assert.IsTrue(outOfMemory, "SIGKILL statt SIGSEGV");
        Assert.IsTrue(failures > 1, "nach der Sammlung noch einmal versucht");
        Assert.AreEqual(0, limits, "nicht die Grenze je Prozess");
        Assert.AreEqual(p.FrameCount, _store.Count, "kein Frame verloren");

        p.BeforeFrameGrowth = null;
        Assert.IsTrue(p.HandlePageFault(at, NotPresentWrite, out _, out _), "mit Speicher geht derselbe Zugriff");
    }

    [TestMethod]
    public void LargestLeafEndsAndTheFaultIsRetried()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess small = Child(root, 4), big = Child(root, 20), middle = Child(root, 10);
        Fill(root, 40); // der erste Prozess ist größer, sein Ende risse aber alle mit
        _host.Work = FinishKilled;
        _store.Limit = _store.Count;

        Assert.IsTrue(Fault(small, out _), "nach dem Ende des Opfers ist ein Frame da");

        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.AreEqual(0, big.FrameCount);
        Assert.IsNull(root.ExitCode);
        Assert.IsNull(small.ExitCode);
        Assert.IsNull(middle.ExitCode, "ein Opfer genügt");
        CollectionAssert.AreEqual(new[] { (big.Pid, 20L) }, _reported);
    }

    [TestMethod]
    public void MemfdFramesDoNotMakeAVictim()
    {
        // Der Erzeuger einer memfd (Ladybirds Compositor) gibt ihre Frames mit seinem Ende nicht sicher frei.
        LinuxUserProcess root = Root();
        LinuxUserProcess creator = Child(root, 2), tab = Child(root, 10);
        LinuxMemFile file = creator.CreateMemFile("bild", false);
        Assert.AreEqual(30L * (long)Page, file.Write(new byte[30 * (int)Page]));
        _host.Work = FinishKilled;
        _store.Limit = _store.Count;

        Assert.IsTrue(Fault(creator, out _));
        Assert.AreEqual((int?)SigKill, tab.TerminatedBySignal);
        Assert.IsNull(creator.ExitCode);
    }

    [TestMethod]
    public void RequesterThatIsTheLargestEndsItselfAndNobodyElse()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), other = Child(root, 10);
        _store.Limit = _store.Count;

        Assert.IsFalse(Fault(big, out bool noMemory));
        Assert.IsTrue(noMemory, "die Brücke beendet ihn wie bisher mit SIGKILL");
        Assert.IsFalse(Fault(big, out noMemory), "ein zweiter Thread desselben Prozesses");
        Assert.IsTrue(noMemory);
        Assert.IsNull(other.ExitCode);
        CollectionAssert.AreEqual(new[] { (big.Pid, 20L) }, _reported, "eine Meldung, nicht je Thread");
        Assert.AreEqual(0, _host.Sleeps);

        // Ein anderer Prozess wartet auf seinen Speicher, statt ein weiteres Opfer zu wählen.
        _host.Work = big.ReleaseMemoryBeforeReport;
        Assert.IsTrue(Fault(other, out _));
        Assert.AreEqual(1, _reported.Count);
    }

    [TestMethod]
    public void FirstProcessAndParentsAreNeverVictims()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess parent = Child(root, 20);
        LinuxUserProcess leaf = Child(parent, 1); // fork kopiert die 20 Seiten mit
        leaf.Destroy();
        Assert.IsFalse(leaf.ExitCode.HasValue, "lebt für den Baum weiter, hält aber nichts");
        _store.Limit = _store.Count;

        Assert.IsFalse(Fault(root, out bool noMemory));
        Assert.IsTrue(noMemory, "kein geeignetes Opfer: bisheriges Verhalten");
        Assert.IsNull(parent.ExitCode);
        Assert.AreEqual(0, _reported.Count);
        Assert.AreEqual(0, _host.Sleeps);
    }

    [TestMethod]
    public void ProcessThatAlreadyEndsIsAwaitedInsteadOfASecondVictim()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess ending = Child(root, 2), big = Child(root, 20);
        ending.Exit(0);
        _host.Work = () => { if (_host.Sleeps == 3) { ending.ReleaseMemoryBeforeReport(); } };
        _store.Limit = _store.Count;

        Assert.IsTrue(Fault(root, out _));
        Assert.AreEqual(3, _host.Sleeps);
        Assert.IsNull(big.ExitCode);
        Assert.AreEqual(0, _reported.Count);
    }

    /// <summary>#974: Ein Opfer, das beim Beenden hängt, kostet eine Frist; danach endet das nächste, statt dass der Anforderer endet.</summary>
    [TestMethod]
    public void VictimThatDoesNotEndCostsOneDeadlineAndThenTheNextEnds()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), next = Child(root, 10), small = Child(root, 5);
        _store.Limit = _store.Count;
        _host.Work = () =>
        {
            if (next.TerminatedBySignal != null)
            {
                Assert.IsTrue(_host.Sleeps > 100, "erst nach der Frist");
                next.ReleaseMemoryBeforeReport();
            }
        };

        Assert.IsTrue(Fault(root, out _));
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.AreEqual((int?)SigKill, next.TerminatedBySignal);
        Assert.IsNull(small.ExitCode);

        // Auf den hängenden Prozess wartet danach niemand mehr.
        int sleeps = _host.Sleeps;
        small.WaitForOomVictim();
        Assert.IsTrue(Fault(small, out _));
        Assert.AreEqual(sleeps, _host.Sleeps);
        Assert.AreEqual(2, _reported.Count);
    }

    [TestMethod]
    public void FaultWaitsTwoDeadlinesAtMostWhenNobodyEnds()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), next = Child(root, 10), small = Child(root, 5);
        _store.Limit = _store.Count;

        Assert.IsFalse(Fault(root, out bool noMemory));
        Assert.IsTrue(noMemory);
        Assert.AreEqual(1000, _host.Sleeps);
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.AreEqual((int?)SigKill, next.TerminatedBySignal);
        Assert.IsNull(small.ExitCode);
    }

    /// <summary>Aufrufe warten höchstens einmal die Frist, das Opfer selbst und wer Speicher freigibt gar nicht.</summary>
    [TestMethod]
    public void CallsWaitOneDeadlineForAVictimThatDoesNotEnd()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), other = Child(root, 10);
        _store.Limit = _store.Count;
        Assert.IsFalse(Fault(big, out _), "wählt sich selbst, endet aber nicht");

        big.WaitForOomVictim();
        other.WaitForOomVictim(LinuxSyscalls.Munmap);
        Assert.AreEqual(0, _host.Sleeps);
        other.WaitForOomVictim();
        Assert.AreEqual(500, _host.Sleeps);
        other.WaitForOomVictim();
        Assert.AreEqual(500, _host.Sleeps);
    }

    /// <summary>#974: Reicht der Speicher eines Opfers nicht, hat der Lauf eine Pause, bevor das nächste endet; für Seitenfehler und clone.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SmallVictimsDoNotEndInQuickSuccession(bool clone)
    {
        LinuxUserProcess root = Root();
        for (int i = 0; i < 6; i++)
        {
            _ = Child(root, 2);
        }

        var at = new List<long>();
        _host.Work = () =>
        {
            FinishKilled();
            _store.Limit = _store.Count; // ein anderer nimmt den Speicher sofort
            if (at.Count < _reported.Count)
            {
                at.Add(_host.MonotonicNanos);
            }
        };
        _store.Limit = _store.Count;

        if (clone)
        {
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(root.ReclaimForThread(static () => false));
            }

            Assert.AreEqual(3, at.Count);
        }
        else
        {
            Assert.IsFalse(Fault(root, out _));
            Assert.AreEqual(6, at.Count);
        }

        for (int i = 1; i < at.Count; i++)
        {
            Assert.IsTrue(at[i] - at[i - 1] >= 250_000_000, "Abstand " + (at[i] - at[i - 1]));
        }
    }

    /// <summary>#974: Prozesse unter 1 MiB enden nicht für einen Anforderer, dem ihr Speicher nicht hilft.</summary>
    [TestMethod]
    public void TinyProcessesAreNoVictims()
    {
        LinuxUserProcess root = Root();
        root.MinVictimFrames = new LinuxUserProcess(new Pages(_store), new TerminalDescriptor(new Lines()), 1, 0).MinVictimFrames;
        LinuxUserProcess tiny = Child(root, 255);
        _host.Work = FinishKilled;
        _store.Limit = _store.Count;

        Assert.IsFalse(Fault(root, out bool noMemory));
        Assert.IsTrue(noMemory);
        Assert.IsNull(tiny.ExitCode);

        _store.Limit++;
        Fill(tiny, 1);
        Assert.IsTrue(Fault(root, out _), "ab 1 MiB schon");
        Assert.AreEqual((int?)SigKill, tiny.TerminatedBySignal);
    }

    /// <summary>#974: Fehlt nur der Block für eine Seitenliste, endet höchstens ein anderer Prozess und dann der Anforderer.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MissingBlockForAPageListEndsOneProcessAtMost(bool memfd)
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), next = Child(root, 10), small = Child(root, 5);
        LinuxMemFile file = root.CreateAnonymousSharedFile();
        Assert.AreEqual(0, file.Truncate(64 * (long)Page));
        _host.Work = FinishKilled;
        bool missing = true;
        void Grow()
        {
            if (missing)
            {
                throw new InsufficientMemoryException();
            }
        }

        root.BeforeFrameGrowth = memfd ? null : Grow;
        file.BeforeTableGrowth = memfd ? Grow : null;
        ulong at = 0;
        bool handled = true, noMemory = false;
        for (int i = 0; handled && i < 64; i++)
        {
            at = memfd ? (ulong)root.MapShared(file, Page, ProtRw, i) : root.MapAnonymous(Page, ProtRw);
            handled = root.HandlePageFault(at, NotPresentWrite, out _, out noMemory);
        }

        Assert.IsFalse(handled);
        Assert.IsTrue(noMemory);
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.IsNull(next.ExitCode);
        Assert.IsNull(small.ExitCode);

        missing = false;
        Assert.IsTrue(root.HandlePageFault(at, NotPresentWrite, out _, out _));
    }

    /// <summary>#974: Scheitert das Wachsen der memfd-Tabelle, ist das Speichermangel (SIGKILL) ohne verlorenen Frame und ohne Buchung.</summary>
    [TestMethod]
    public void FailedGrowthOfTheMemfdTableLosesNothing()
    {
        LinuxUserProcess p = Root(32 * Page);
        LinuxMemFile file = p.CreateMemFile("bild", false);
        Assert.AreEqual(0L, file.Truncate(32 * (long)Page));
        long at = p.MapShared(file, 32 * Page, ProtRw, 0);
        Assert.IsTrue(at > 0);
        file.BeforeTableGrowth = static () => throw new InsufficientMemoryException();

        Assert.IsFalse(p.HandlePageFault((ulong)at, NotPresentWrite, out bool bus, out bool noMemory));
        Assert.IsTrue(noMemory, "SIGKILL statt SIGSEGV");
        Assert.IsFalse(bus);
        Assert.AreEqual(0, _store.Count, "kein Frame verloren");
        Assert.AreEqual(-28L, file.Write(new byte[8]), "write meldet ENOSPC wie ohne Frame");

        file.BeforeTableGrowth = null;
        for (ulong i = 0; i < 32; i++)
        {
            Assert.IsTrue(p.HandlePageFault((ulong)at + i * Page, NotPresentWrite, out _, out _), "keine Buchung verloren, Seite " + i);
        }
    }

    /// <summary>#974: An der Grenze des Erzeugers wächst die memfd-Tabelle nicht, und ein fehlender Block kostet dort keinen anderen Prozess.</summary>
    [TestMethod]
    public void MemfdTableDoesNotGrowAtTheLimitOfItsCreator()
    {
        LinuxUserProcess root = Root(32 * Page);
        LinuxUserProcess child = Child(root, 5);
        LinuxMemFile full = root.CreateMemFile("voll", false), file = root.CreateMemFile("bild", false);
        Assert.AreEqual(32 * (long)Page, full.Write(new byte[32 * Page]), "die Grenze ist ausgeschöpft");
        Assert.AreEqual(0L, file.Truncate((long)Page));
        long at = root.MapShared(file, Page, ProtRw, 0);
        Assert.IsTrue(at > 0);
        int grown = 0;
        file.BeforeTableGrowth = () =>
        {
            grown++;
            throw new InsufficientMemoryException();
        };
        _host.Work = FinishKilled;

        Assert.IsFalse(root.HandlePageFault((ulong)at, NotPresentWrite, out bool bus, out bool noMemory));
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);
        Assert.AreEqual(0, grown);
        Assert.IsNull(child.ExitCode);
    }

    /// <summary>#974: Fehlt nach Buchung und Frame der Speicher für den Eintrag der memfd, gehen beide zurück, und es ist Speichermangel.</summary>
    [TestMethod]
    public void FailedEntryOfAMemfdLosesNothing()
    {
        LinuxUserProcess p = Root(32 * Page);
        LinuxMemFile file = p.CreateMemFile("bild", false);
        Assert.AreEqual(0L, file.Truncate(32 * (long)Page));
        long at = p.MapShared(file, 32 * Page, ProtRw, 0);
        Assert.IsTrue(at > 0);
        file.BeforeNewEntry = static () => throw new InsufficientMemoryException();

        Assert.IsFalse(p.HandlePageFault((ulong)at, NotPresentWrite, out bool bus, out bool noMemory));
        Assert.IsTrue(noMemory, "SIGKILL statt SIGBUS");
        Assert.IsFalse(bus);
        Assert.AreEqual(0, _store.Count, "kein Frame verloren");
        Assert.AreEqual(-28L, file.Write(new byte[8]), "write meldet ENOSPC wie ohne Frame");

        file.BeforeNewEntry = null;
        for (ulong i = 0; i < 32; i++)
        {
            Assert.IsTrue(p.HandlePageFault((ulong)at + i * Page, NotPresentWrite, out _, out _), "keine Buchung verloren, Seite " + i);
        }
    }

    /// <summary>#974: Ein kleiner Bereich kostet nicht den Durchgang über alle Seiten; gezählt werden die angefassten Einträge, keine Zeit.</summary>
    [TestMethod]
    public void SmallRangesDoNotWalkAllPagesOfTheProcess()
    {
        const int Pages = 1 << 12;
        var p = new LinuxUserProcess(new OneFrame(), new TerminalDescriptor(new Lines()), 1, Pages * 2 * Page);
        ulong at = p.MapAnonymous(Pages * Page, ProtRw);
        for (ulong i = 0; i < Pages; i++)
        {
            Assert.IsTrue(p.HandlePageFault(at + i * Page, NotPresentWrite));
        }

        ulong empty = p.MapAnonymous(1UL << 40, ProtRw);
        long Steps(Func<bool> call)
        {
            long before = p.PageListSteps;
            Assert.IsTrue(call());
            return p.PageListSteps - before;
        }

        Assert.AreEqual(Pages, Steps(() => p.Discard(empty, 1UL << 40)), "ein riesiger leerer Bereich geht über die Seiten, nicht über den Bereich");
        for (ulong i = 0; i < 100; i++)
        {
            ulong page = at + 3 * i * Page;
            Assert.AreEqual(1, Steps(() => p.Discard(page, Page)), "madvise");
            Assert.AreEqual(1, Steps(() => p.Protect(page + Page, Page, 1)), "mprotect");
            Assert.AreEqual(1, Steps(() => p.Unmap(page + 2 * Page, Page)), "munmap");
        }

        Assert.AreEqual(Pages - 200, p.FrameCount, "madvise und munmap geben genau ihre Seiten frei");
    }

    private sealed class OneFrame : IUserPages
    {
        private readonly byte[] _frame = new byte[Page];
        public ulong AllocateFrame() => Page;
        public void FreeFrame(ulong frame) { }
        public Span<byte> Frame(ulong frame) => _frame;
        public bool Map(ulong page, ulong frame, MapAccess access) => true;
        public bool Unmap(ulong page) => true;
        public void DestroyTable() { }
    }

    [TestMethod]
    public void CallWaitsUntilTheVictimHasFreedItsMemory()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), other = Child(root, 10);
        _store.Limit = _store.Count;
        bool waited = false;
        _host.Work = () =>
        {
            if (waited)
            {
                FinishKilled();
                return;
            }

            // Während root auf das Opfer wartet, beginnt ein anderer Prozess einen Aufruf.
            waited = true;
            other.WaitForOomVictim();
            Assert.AreEqual(0, big.FrameCount);
            Fill(other, 1);
        };

        Assert.IsTrue(Fault(root, out _));
        Assert.IsTrue(waited);
        int sleeps = _host.Sleeps;
        other.WaitForOomVictim();
        Assert.AreEqual(sleeps, _host.Sleeps, "ohne Opfer kein Warten");
    }

    [TestMethod]
    public void NewThreadMakesRoomButNeverEndsItsOwnProcess()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), other = Child(root, 10);
        int full = _store.Count;
        bool Enough() => _store.Count < full;

        Assert.IsFalse(big.ReclaimForThread(Enough), "selbst der größte: -EAGAIN wie bisher");
        Assert.IsNull(big.ExitCode);
        Assert.AreEqual(0, _reported.Count);

        _host.Work = FinishKilled;
        Assert.IsTrue(root.ReclaimForThread(Enough));
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.IsNull(other.ExitCode);
    }

    [TestMethod]
    public void CallMakesRoomBeforeItWritesIntoANewPage()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20), other = Child(root, 10);
        _store.Limit = _store.Count;
        bool Enough() => _store.Count < _store.Limit;
        ulong fresh = other.MapAnonymous(Page, ProtRw);
        Assert.IsFalse(other.TryWrite(fresh, new byte[8]), "mitten im Aufruf gibt es kein Opfer, nur -EFAULT");

        other.MakeRoomForCall(LinuxSyscalls.Munmap, Enough);
        Assert.IsNull(big.ExitCode, "ein Aufruf, der selbst freigibt, kostet niemanden");

        _host.Work = FinishKilled;
        other.MakeRoomForCall(LinuxSyscalls.Read, Enough);
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.IsTrue(other.TryWrite(fresh, new byte[8]));
        Assert.IsNull(root.ExitCode);
    }

    [TestMethod]
    public void CallWithoutVictimPausesInsteadOfCollectingEveryTime()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess big = Child(root, 20);
        int asked = 0;
        bool Never() { asked++; return false; }

        big.MakeRoomForCall(LinuxSyscalls.Read, Never);
        Assert.IsTrue(asked > 0);
        Assert.IsNull(big.ExitCode, "der Aufrufer endet nie selbst");
        int first = asked;
        big.MakeRoomForCall(LinuxSyscalls.Read, Never);
        Assert.AreEqual(first, asked, "gleich danach kein neuer Versuch");
        _host.MonotonicNanos = 2_000_000_000;
        big.MakeRoomForCall(LinuxSyscalls.Read, Never);
        Assert.IsTrue(asked > first);
        Assert.AreEqual(0, _reported.Count);
    }

    [TestMethod]
    public void OneCallEndsAtMostOneProcess()
    {
        LinuxUserProcess root = Root();
        for (int i = 0; i < 6; i++)
        {
            _ = Child(root, 20);
        }

        _host.Work = FinishKilled;
        int full = _store.Count;
        bool Enough() => _store.Count <= full - 256;

        root.MakeRoomForCall(3, Enough);
        Assert.AreEqual(0, _reported.Count, "close schreibt nicht in Benutzerspeicher");
        root.MakeRoomForCall(LinuxSyscalls.Read, Enough);
        Assert.AreEqual(1, _reported.Count);
    }

    [TestMethod]
    public void CallsInARowEndOneProcessPerPause()
    {
        LinuxUserProcess root = Root();
        var kids = new List<LinuxUserProcess>();
        for (int i = 0; i < 6; i++)
        {
            kids.Add(Child(root, 20 + i));
        }

        _host.Work = FinishKilled;
        for (int round = 1; round <= 3; round++)
        {
            // Auch Aufrufe verschiedener Prozesse zählen zusammen; kids[0] ist der kleinste und lebt am längsten.
            for (int i = 0; i < 10; i++)
            {
                root.MakeRoomForCall(LinuxSyscalls.Read, static () => false);
                kids[0].MakeRoomForCall(LinuxSyscalls.Recvmsg, static () => false);
            }

            Assert.AreEqual(round, _reported.Count);
            _host.MonotonicNanos += 2_000_000_000;
        }
    }

    [TestMethod]
    public void CollectionThatJustHelpedIsNotRepeatedByTheNextCall()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess other = Child(root, 10);
        int asked = 0;
        bool AfterCollection() => ++asked > 1;

        root.MakeRoomForCall(LinuxSyscalls.Read, AfterCollection);
        Assert.AreEqual(2, asked);
        asked = 0;
        other.MakeRoomForCall(LinuxSyscalls.Read, AfterCollection);
        Assert.AreEqual(0, asked);
        Assert.IsNull(other.ExitCode);
    }

    [TestMethod]
    public void ProcessThatNeverFreesItsMemoryHoldsCallsUpOnlyOnce()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess ending = Child(root, 20), other = Child(root, 10);
        ending.Exit(0);

        other.MakeRoomForCall(LinuxSyscalls.Read, static () => false);
        int once = _host.Sleeps;
        Assert.IsTrue(once > 100, "einmal die Frist");
        for (int i = 0; i < 3; i++)
        {
            _host.MonotonicNanos += 2_000_000_000;
            other.WaitForOomVictim();
            other.MakeRoomForCall(LinuxSyscalls.Read, static () => false);
            Assert.IsFalse(other.ReclaimForThread(static () => false), "auch clone wartet nicht noch einmal");
        }

        Assert.AreEqual(once, _host.Sleeps);
        Assert.AreEqual(0, _reported.Count);

        // #974: Der hängende Prozess sperrt die Auswahl eines anderen nicht.
        _host.Work = FinishKilled;
        root.MakeRoomForCall(LinuxSyscalls.Read, static () => false);
        Assert.AreEqual((int?)SigKill, other.TerminatedBySignal);
    }

    [TestMethod]
    public void KillSendsThreadsOutBeforeItWakesThem()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess child = Child(root, 1);
        bool? awake = null;
        child.OnKilled = _ => awake = child.IsAborted;

        var a = new SyscallArgs { Number = LinuxSyscalls.Kill, A0 = (ulong)child.Pid, A1 = SigKill };
        Assert.AreEqual(0L, LinuxSyscalls.Dispatch(ref a, root));
        Assert.AreEqual((bool?)false, awake, "geweckte Threads riefen futex im Ring 3 sonst gleich wieder auf");
        Assert.IsTrue(child.IsAborted);
    }

    [TestMethod]
    public void ExitGroupSendsThreadsOutBeforeItWakesThem()
    {
        LinuxUserProcess process = Root();
        bool? awake = null;
        process.OnExit = _ => awake = process.IsAborted;

        var a = new SyscallArgs { Number = LinuxSyscalls.ExitGroup };
        _ = LinuxSyscalls.Dispatch(ref a, process);
        Assert.AreEqual((bool?)false, awake, "#990: geweckte Threads riefen poll und futex im Ring 3 sonst gleich wieder auf");
        Assert.IsTrue(process.IsAborted);
    }

    [TestMethod]
    public void ProcessLimitEndsNobodyElse()
    {
        LinuxUserProcess root = Root(maxBytes: 8 * Page);
        LinuxUserProcess full = Child(root, 8), other = Child(root, 4);
        Assert.IsFalse(Fault(full, out bool noMemory));
        Assert.IsTrue(noMemory);

        // Grenze des Erzeugers einer memfd, getroffen von einem anderen Prozess: ebenso kein Mangel des Kernels.
        LinuxMemFile file = full.CreateMemFile("voll", false);
        Assert.AreEqual(0L, file.Truncate((long)Page));
        long at = other.MapShared(file, Page, ProtRw, 0);
        Assert.IsTrue(at > 0);
        Assert.IsFalse(other.HandlePageFault((ulong)at, NotPresentWrite, out bool bus, out noMemory));
        Assert.IsTrue(noMemory);
        Assert.IsFalse(bus);
        Assert.IsNull(full.ExitCode);
        Assert.AreEqual(0, _reported.Count);
    }

    [TestMethod]
    public void TwoCpusWithoutMemoryEndOneProcess()
    {
        LinuxUserProcess root = Root();
        LinuxUserProcess a = Child(root, 2), b = Child(root, 2), big = Child(root, 30), other = Child(root, 20);
        _store.Limit = _store.Count;
        _host.Work = () =>
        {
            Thread.Sleep(1);
            if (_host.Sleeps > 10)
            {
                FinishKilled();
            }
        };

        bool okA = false, okB = false;
        using var start = new Barrier(2);
        var ta = new Thread(() => { start.SignalAndWait(); okA = Fault(a, out _); });
        var tb = new Thread(() => { start.SignalAndWait(); okB = Fault(b, out _); });
        ta.Start();
        tb.Start();
        Assert.IsTrue(ta.Join(30_000) && tb.Join(30_000), "keine Verklemmung");
        Assert.IsTrue(okA && okB);
        Assert.AreEqual((int?)SigKill, big.TerminatedBySignal);
        Assert.IsNull(other.ExitCode);
        Assert.AreEqual(1, _reported.Count);
    }
}
