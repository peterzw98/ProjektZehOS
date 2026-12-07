using System.Collections.Generic;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Shared;

namespace ProjektZeh.Processes;

/// <summary>
/// V17: geteilte Abbildungen einer <see cref="LinuxMemFile"/> (MAP_SHARED). Die Karte (<c>_map</c>) führt Bereich und Zugriff wie bei
/// anonymen Abbildungen; zusätzlich merkt sich der Prozess je geteiltem Bereich Datei und erste Dateiseite (<c>_regions</c>) und je
/// abgebildeter Seite den geteilten Frame (<c>_shared</c>). Die Seite steht auch in <c>_frames</c>, damit Kopieren, mprotect und
/// Seitenfehler unverändert laufen; nur das Freigeben unterscheidet sich (<see cref="DropFrame"/>: Verweis zurückgeben statt Frame freigeben).
/// Alles unter <c>_memGate</c>; die Datei nimmt darin ihre eigene Sperre (Reihenfolge an <see cref="LinuxMemFile"/>).
/// </summary>
internal sealed partial class LinuxUserProcess : ILinuxSharedMemory
{
    private readonly Dictionary<ulong, LinuxSharedFrame> _shared = new();
    private readonly List<SharedRegion> _regions = new();

    /// <summary>
    /// Ein geteilter Bereich [Start, End) ab Dateiseite FirstIndex. Writable heißt „darf schreibbar werden“ (Linux: VM_MAYWRITE) und nicht
    /// „ist gerade schreibbar“: Linux 6.12 zählt jede geteilte Abbildung ohne Schreibsiegel als schreibbar, auch PROT_READ und PROT_NONE
    /// (F_SEAL_WRITE gibt dann -EBUSY), und eine nach dem Siegel entstandene bleibt für immer lesend (mprotect mit PROT_WRITE gibt -EACCES).
    /// So bleibt der Zähler der Datei bei mprotect gültig, ohne neu zu zählen (V17-Review P2, auf dem Host gegen Linux 6.12 geprüft).
    /// </summary>
    private sealed class SharedRegion(LinuxMemFile file, ulong start, ulong end, long firstIndex, bool writable)
    {
        public LinuxMemFile Mem { get; } = file;
        public ulong Start { get; } = start;
        public ulong End { get; } = end;
        public long FirstIndex { get; } = firstIndex;
        public bool Writable { get; } = writable;
    }

    /// <summary>Anzahl geteilter Bereiche (für Tests).</summary>
    public int SharedRegionCount => _vforkOf?.SharedRegionCount ?? _regions.Count;

    /// <summary>Höchstzahl geteilter Bereiche (#735 Review P3-3, wie vm.max_map_count); nur Hosttests setzen einen kleineren Wert.</summary>
    internal int SharedRegionLimit { get; set; } = AddressSpaceMap.MaxRegions;

    private int _memFiles;

    // Inode: Prozessnummer und laufende Nummer, eindeutig unter den lebenden Prozessen eines Laufs; Threads zählen atomar hoch.
    // V43b: Die Frames zählen gegen die Grenze des Erzeugers (im vfork-Kind die des Elternprozesses, dessen Speicher es benutzt).
    public LinuxMemFile CreateMemFile(string name, bool sealing) => new(_vforkOf?._pages ?? _pages, name, sealing, (long)(_maxFrames * Page),
        0x6d65_6d00_0000_0000UL | ((ulong)(uint)Pid << 24) | (uint)System.Threading.Interlocked.Increment(ref _memFiles),
        (_vforkOf ?? this)._budget);

    // Länge bis zum Ende des Benutzeradressraums: Ohne Deskriptor gibt es kein write und kein ftruncate, jeder Frame kommt über einen
    // Seitenfehler oder Kernelzugriff (PopulateShared) und zählt gegen die Grenze dieses Prozesses (V43b: gebucht wie memfd).
    public LinuxMemFile CreateAnonymousSharedFile() => new(_vforkOf?._pages ?? _pages, "dev/zero", false, 1L << 47,
        0x6d65_6d00_0000_0000UL | ((ulong)(uint)Pid << 24) | (uint)System.Threading.Interlocked.Increment(ref _memFiles),
        (_vforkOf ?? this)._budget);

    // V32: Seitenablage einer regulären Datei; Frames aus demselben Allokator wie memfd (im Kernel der gemeinsame PageAllocator).
    public LinuxMemFile CreateFilePages(LinuxSharedStoreFile backing, bool backingWritable, string path, ulong ino) =>
        new(_vforkOf?._pages ?? _pages, backing, backingWritable, path, ino);

    public long MapShared(LinuxMemFile file, ulong len, int prot, long pageOffset, bool allowWrite = true)
    {
        if (_vforkOf != null)
        {
            return _vforkOf.MapShared(file, len, prot, pageOffset, allowWrite);
        }

        lock (_memGate)
        {
            if (len == 0 || (len & (Page - 1)) != 0 || pageOffset < 0 || !TryAccess(prot, out MapAccess access))
            {
                return -LinuxSyscalls.EINVAL;
            }

            // #735 Review P3-3: Gleichartige Nachbarn verschmelzen in der Karte, ihre Grenze (V48) greift dann nicht; die Liste der
            // geteilten Bereiche bekommt dieselbe Grenze wie vm.max_map_count (Linux: ENOMEM).
            if (_regions.Count >= SharedRegionLimit)
            {
                return -LinuxSyscalls.ENOMEM;
            }

            long r = file.AddMapping((prot & ProtWrite) != 0, allowWrite, out bool mayWrite);
            if (r < 0)
            {
                return r;
            }

            ResultObject<ulong> placed = _map.Reserve(MmapBase, len, access, Placement.Hint);
            if (!placed.IsOK())
            {
                file.RemoveMapping(mayWrite);
                return -LinuxSyscalls.ENOMEM;
            }

            _regions.Add(new SharedRegion(file, placed.Value, placed.Value + len, pageOffset, mayWrite));
            return unchecked((long)placed.Value);
        }
    }

    /// <summary>
    /// mprotect mit Fehlernummer (V17): -EACCES, wenn PROT_WRITE einen geteilten Bereich trifft, der nicht schreibbar werden darf
    /// (abgebildet nach F_SEAL_WRITE), wie Linux 6.12; sonst wie <see cref="Protect"/> (0 oder -ENOMEM).
    /// </summary>
    public long ProtectShared(ulong addr, ulong len, int prot)
    {
        if (_vforkOf != null)
        {
            return _vforkOf.ProtectShared(addr, len, prot);
        }

        lock (_memGate)
        {
            if ((prot & ProtWrite) != 0 && DeniesWrite(addr, addr + len))
            {
                return -LinuxSyscalls.EACCES;
            }

            return ProtectLocked(addr, len, prot) ? 0 : -LinuxSyscalls.ENOMEM;
        }
    }

    /// <summary>Ob [start, end) einen geteilten Bereich schneidet, der nicht schreibbar werden darf; unter <c>_memGate</c>.</summary>
    private bool DeniesWrite(ulong start, ulong end)
    {
        foreach (SharedRegion r in _regions)
        {
            if (!r.Writable && r.Start < end && start < r.End)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Holt den geteilten Frame, wenn <paramref name="page"/> in einem geteilten Bereich liegt; 0 sonst oder ohne Frame.</summary>
    private ulong PopulateShared(ulong page, MapAccess access, out bool isShared, out bool busError)
    {
        isShared = false;
        busError = false;
        foreach (SharedRegion r in _regions)
        {
            if (page < r.Start || page >= r.End)
            {
                continue;
            }

            isShared = true;

            // V43b: Frames einer gebuchten Datei (memfd) zählen beim Erzeuger, die Datei prüft die Grenze selbst. Seitenablagen regulärer
            // Dateien zählen wie private Seiten gegen diesen Prozess.
            if (!r.Mem.Budgeted && !_budget.AllowsPrivate(PrivateFrames))
            {
                _noFrame = true; // V43-Review P2: wie bei privaten Seiten SIGKILL
                return 0;
            }

            // #735 Review P2-1: Der Frame kann schon da sein (kein AllocateFrame, das die Kernel-Reserve prüft), das Abbilden legt aber
            // vielleicht Seitentabellen an, die Cosmos ohne Reserve nimmt. Ist die Reserve erreicht, Speichermangel wie ohne Frame.
            if (!TablesMayGrow() || !EntryFits(_frames) || !EntryFits(_shared))
            {
                return 0;
            }

            // V32-P2: beschreibbar abgebildet zählt als geschrieben (nur solche Seiten gehen in die Datei zurück).
            LinuxSharedFrame? f = r.Mem.Acquire(r.FirstIndex + (long)((page - r.Start) / Page), access == MapAccess.ReadWrite,
                out bool noFrame, out bool frameShort, out bool tableShort);
            if (f == null)
            {
                // V43-Review P2: Ohne Frame (Grenze, Kernel-Reserve) SIGKILL wie bei privaten Seiten; nur hinter dem Dateiende oder bei
                // einem Lesefehler SIGBUS (V30-P3).
                _noFrame |= noFrame;
                _frameShort |= frameShort;
                _blockShort |= tableShort && TablesMayGrow();
                busError = !noFrame;
                return 0;
            }

            if (!_pages.Map(page, f.Frame, access))
            {
                r.Mem.Release(f);
                return 0;
            }

            _frames[page] = f.Frame;
            _shared[page] = f;
            if (f.Owner.Budgeted)
            {
                _budgetedShared++;
            }
            else
            {
                SyncBudget();
            }

            return f.Frame;
        }

        return 0;
    }

    /// <summary>Gibt den Frame einer Seite frei, deren Abbildung schon aufgehoben ist: geteilt nur den Verweis, sonst den Frame.</summary>
    private void DropFrame(ulong page)
    {
        ulong frame = _frames[page];
        _frames.Remove(page);
        if (_shared.Remove(page, out LinuxSharedFrame? f))
        {
            if (f.Owner.Budgeted)
            {
                _budgetedShared--;
            }

            f.Owner.Release(f);
        }
        else
        {
            _pages.FreeFrame(frame);
        }

        SyncBudget();
    }

    /// <summary>
    /// msync (V32): schreibt die Dateiseiten geteilter Bereiche in [addr, addr + len) zurück. Andere Bereiche (privat, anonym, memfd) haben
    /// nichts zurückzuschreiben. 0, -ENOMEM, wenn der Bereich nicht ganz abgebildet ist (wie Linux), oder der erste Schreibfehler.
    /// </summary>
    public long SyncShared(ulong addr, ulong len)
    {
        if (_vforkOf != null)
        {
            return _vforkOf.SyncShared(addr, len);
        }

        lock (_memGate)
        {
            if (len == 0)
            {
                return 0;
            }

            if (addr > ulong.MaxValue - len || !_map.IsMapped(addr, len))
            {
                return -LinuxSyscalls.ENOMEM;
            }

            long result = 0;
            foreach (SharedRegion r in _regions)
            {
                long w = FlushPart(r, addr, addr + len);
                if (result == 0 && w < 0)
                {
                    result = w;
                }
            }

            return result;
        }
    }

    /// <summary>V32: schreibt den Teil [start, end) eines geteilten Dateibereichs zurück (memfd: nichts); 0 oder -errno.</summary>
    private static long FlushPart(SharedRegion r, ulong start, ulong end)
    {
        if (!r.Mem.IsBacked || r.End <= start || r.Start >= end)
        {
            return 0;
        }

        ulong from = start > r.Start ? start : r.Start;
        ulong to = end < r.End ? end : r.End;
        return r.Mem.Flush(r.FirstIndex + (long)((from - r.Start) / Page), (long)((to - from + Page - 1) / Page));
    }

    /// <summary>true, wenn das Kürzen um [start, end) Bereiche in der Mitte teilte und die Liste damit über <see cref="SharedRegionLimit"/> brächte.</summary>
    private bool SharedSplitExceedsLimit(ulong start, ulong end)
    {
        int growth = 0;
        foreach (SharedRegion r in _regions)
        {
            if (r.Start < start && r.End > end)
            {
                growth++;
            }
        }

        return growth > 0 && _regions.Count + growth > SharedRegionLimit;
    }

    /// <summary>Kürzt geteilte Bereiche um [start, end); Reststücke links und rechts bleiben eigene Bereiche derselben Datei.</summary>
    private void TrimRegions(ulong start, ulong end)
    {
        for (int i = _regions.Count - 1; i >= 0; i--)
        {
            SharedRegion r = _regions[i];
            if (r.End <= start || r.Start >= end)
            {
                continue;
            }

            // V32: munmap schreibt den wegfallenden Teil einer Dateiabbildung zurück; der Fehler geht verloren wie bei Linux.
            _ = FlushPart(r, start, end);
            _regions.RemoveAt(i);
            if (r.Start < start)
            {
                _regions.Add(new SharedRegion(r.Mem, r.Start, start, r.FirstIndex, r.Writable));
                r.Mem.AddSplit(r.Writable);
            }

            if (r.End > end)
            {
                _regions.Add(new SharedRegion(r.Mem, end, r.End, r.FirstIndex + (long)((end - r.Start) / Page), r.Writable));
                r.Mem.AddSplit(r.Writable);
            }

            r.Mem.RemoveMapping(r.Writable);
        }
    }

    /// <summary>Beim Prozessende: alle geteilten Bereiche enden (die Frames gab <see cref="DestroyMemory"/> schon zurück).</summary>
    private void DropAllRegions()
    {
        foreach (SharedRegion r in _regions)
        {
            _ = FlushPart(r, r.Start, r.End); // V32: Prozessende schreibt geteilte Dateiseiten zurück
            r.Mem.RemoveMapping(r.Writable);
        }

        _regions.Clear();
    }
}
