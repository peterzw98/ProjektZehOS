#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

// L0: Teil von CosmosLinuxRun (Speicherreserve, Threadplaetze und Seitentabellen-Adapter). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>
    /// V43: Seiten, die Nutzer-Frames dem Kernel lassen (<see cref="UserPageTable.ReservedPages"/>): ein Achtel des Speichers,
    /// mindestens 64 MiB, höchstens 128 MiB. Ohne Reserve nahmen die Frames aller Programme (Ladybird: mehrere Prozesse je bis
    /// <see cref="LinuxRunLimits.ProcessMaxBytes"/>) dem Kernel-Heap die letzte Seite, und der Kernel hielt mit OutOfMemoryException an; mit ihr
    /// scheitert der Seitenfehler oder mmap des Programms.
    /// </summary>
    private const ulong ReserveMinPages = (64UL << 20) / AddressSpaceMap.PageSize;

    /// <summary>Obergrenze der Reserve (<see cref="ReserveMinPages"/>).</summary>
    private const ulong ReserveMaxPages = (128UL << 20) / AddressSpaceMap.PageSize;

    /// <summary>
    /// V36: Kernelthreads aller Prozesse eines Laufs zusammen (Linux-Threads, fork-, vfork- und spawn-Kinder). Vorher galt hier die
    /// Grenze eines Prozesses (<see cref="LinuxUserProcess.MaxThreads"/>, 64); Ladybird headless braucht über alle Prozesse mehr
    /// (Host-strace V31: Hub 16, Compositor 11, RequestServer 6+4, SystemProbe 1, je WebContent 19-21), und der 65. scheiterte mit
    /// <c>-EAGAIN</c> in <c>pthread_create</c>. Je Platz läuft ein Kernelthread mit eigenem Kernelstack.
    /// #945: Jeder Platz belegt auch einen Eintrag im Cosmos-Threadregister. Ladybird füllte mit sechs Tabs (241 Laufthreads, etwa 35
    /// je Tab) das Register von 256 Einträgen; seit Pin <c>smp.22</c> hat es 512, und ein Lauf lässt dem Kernel eine Reserve
    /// (<see cref="LinuxRunLimits"/>).
    /// </summary>
    public const int MaxRunThreads = LinuxRunLimits.MaxRunThreads;

    // Bricht den Bau ab ((byte)256 ist keine Konstante), wenn LinuxRunLimits ein anderes Register annimmt als die gepinnte Cosmos-Version.
    private const byte ThreadRegisterMatchesCosmos =
        (byte)(LinuxRunLimits.ThreadRegisterSize == SchedulerThread.MaxThreadCount ? 0 : 256);

    /// <summary>#966: Warnung, wenn der freie Speicher ohne die Kernel-Reserve unter <c>memory-mib</c> des Pakets liegt; Hauptschleife, vor dem Start.</summary>
    private static string? MemoryNotice(ProjektZeh.Packages.PackageIndexLease lease, string exePath)
    {
        ulong free = UserPageTable.FreePages, reserved = KernelReservePages;
        return LinuxMemoryNotice.Low((free > reserved ? free - reserved : 0) * AddressSpaceMap.PageSize >> 20, PackageOf(exePath, lease)?.MemoryMiB);
    }

    private static ulong KernelReservePages => Math.Clamp(UserPageTable.TotalPages / 8, ReserveMinPages, ReserveMaxPages);

    // Kinder erben den Wert (fork, vfork, execve).
    private static ulong ProcessMaxBytes =>
        LinuxRunLimits.ProcessMaxBytes(UserPageTable.TotalPages * AddressSpaceMap.PageSize, KernelReservePages * AddressSpaceMap.PageSize);

    /// <summary>Setzt die Kernel-Reserve (<see cref="ReserveMinPages"/>) beim ersten Programm; Threadkontext, vor jedem Prozess.</summary>
    private static void ReserveKernelPages()
    {
        if (UserPageTable.ReservedPages != 0)
        {
            return;
        }

        ulong pages = KernelReservePages;
        UserPageTable.ReservedPages = pages;
        Serial("[linux-run] Kernel-Reserve " + (pages * AddressSpaceMap.PageSize >> 20).ToString() + " MiB, frei "
            + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20).ToString() + " von "
            + (UserPageTable.TotalPages * AddressSpaceMap.PageSize >> 20).ToString() + " MiB, Grenze je Prozess " + (ProcessMaxBytes >> 20).ToString() + " MiB");
    }

    /// <summary>Trägt den Thread in <see cref="Running.Threads"/> ein (alle Prozesse des Laufs zusammen); false, wenn voll oder abgebrochen.</summary>
    /// <summary>
    /// V43b (laser risk1 P2): Seiten des Kernelstapels eines neuen Threads (<see cref="Cosmos.Kernel.Core.Scheduler.SchedulerThread.DefaultStackSize"/>,
    /// 256 KiB). Er kommt nicht über <see cref="UserPageTable.AllocateFrame"/> und darf die Reserve deshalb nehmen; 256 Threads wären 64 MiB.
    /// </summary>
    private const ulong KernelStackPages = (ulong)Cosmos.Kernel.Core.Scheduler.SchedulerThread.DefaultStackSize / AddressSpaceMap.PageSize;

    /// <summary>
    /// Belegt einen Platz für einen neuen Thread oder Prozess; false (clone, fork, posix_spawn melden EAGAIN), wenn keiner frei ist oder sein
    /// Kernelstapel in die Kernel-Reserve griffe (V43b). Die freien Seiten sind ein Schnappschuss ohne Sperre und zählen keine
    /// zusammenhängenden Läufe; die Prüfung hält die Reserve nur von vielen Threads frei, sie garantiert sie nicht.
    /// </summary>
    private static bool TakeSlot(Running run, Bridge b)
    {
        if (!KernelStackFits())
        {
            return false;
        }

        lock (run.Threads)
        {
            int slot = run.Cancelled ? -1 : LinuxRunLimits.TryTake(run.Threads, b);
            if (slot < 0)
            {
                return false;
            }

            b.Slot = slot;
            if (slot >= run.ThreadsUsed)
            {
                Volatile.Write(ref run.ThreadsUsed, slot + 1);
            }
            Interlocked.Increment(ref run.KernelThreads);
            return true;
        }
    }

    private static bool KernelStackFits() => FreeAboveReserve(KernelStackPages);

    /// <summary>#967: 1 MiB über der Reserve für die Seiten, in die ein Aufruf schreibt; die meisten brauchen höchstens ein paar.</summary>
    private const ulong CallPages = (1UL << 20) / AddressSpaceMap.PageSize;

    private static bool CallFits() => FreeAboveReserve(CallPages);

    private static bool FreeAboveReserve(ulong pages)
    {
        ulong reserved = UserPageTable.ReservedPages;
        return reserved == 0 || UserPageTable.FreePages >= reserved + pages;
    }

    private static void ReleaseSlot(Running run, Bridge b)
    {
        lock (run.Threads)
        {
            if (run.Threads[b.Slot] == b)
            {
                Volatile.Write(ref run.Threads[b.Slot], null);
                Interlocked.Decrement(ref run.KernelThreads);
            }
        }
    }

    /// <summary>Seiten über eine <see cref="UserPageTable"/>; Frames liest und schreibt der Kernel über das HHDM.</summary>
    private sealed class CosmosUserPages : IUserPages, IUserPagesQuery, IUserPagesRange, IUserPagesReserve
    {
        /// <summary>Höchstens so viele Tabellen legt ein Abbilden an (PDPT, PD, PT; die PML4 entsteht mit der Tabelle).</summary>
        private const ulong TablesPerMap = 3;

        private readonly UserPageTable _table;

        public CosmosUserPages(UserPageTable table) => _table = table;

        public UserPageTable Table => _table;

        // V47: Sammeln vor ENOMEM geschieht nicht hier (der Aufrufer hält _memGate, _gate oder StorageLock), sondern im Aufrufer ohne Sperre.
        public ulong AllocateFrame() => UserPageTable.AllocateFrame();

        public void FreeFrame(ulong frame) => UserPageTable.FreeFrame(frame);

        public Span<byte> Frame(ulong frame) => new((void*)(frame + hhdm), (int)AddressSpaceMap.PageSize);

        public bool Map(ulong page, ulong frame, MapAccess access) =>
            access != MapAccess.None && _table.TryMap(page, frame, access == MapAccess.ReadWrite, access == MapAccess.ReadExecute);

        // #735 Review P2-1: wie AllocateFrame (Cosmos aKeepFree) die Kernel-Reserve freihalten, hier für die Tabellen eines Abbildens ohne
        // neuen Frame. Schnappschuss ohne Sperre wie TakeSlot: hält die Reserve von vielen Abbildungen frei, garantiert sie nicht.
        public bool TablesMayGrow
        {
            get
            {
                ulong reserved = UserPageTable.ReservedPages;
                return reserved == 0 || UserPageTable.FreePages >= reserved + TablesPerMap;
            }
        }

        public bool Unmap(ulong page) => _table.Unmap(page) != 0 || !_table.TryTranslate(page, false, out _);

        // N4-S2: ein Abschuss für alle Seiten (Cosmos tlb-shootdown). Frame 0 heißt "war nicht abgebildet"; abgelehnt ist eine Seite
        // nur, wenn sie danach noch abgebildet ist (wie Unmap oben).
        public void UnmapRange(ulong start, int count, Span<bool> gone)
        {
            Span<ulong> frames = stackalloc ulong[count];
            _ = _table.UnmapRange(start, count, frames);
            for (int i = 0; i < count; i++)
            {
                gone[i] = frames[i] != 0 || !_table.TryTranslate(start + (ulong)i * AddressSpaceMap.PageSize, false, out _);
            }
        }

        public bool ProtectRange(ulong start, int count, MapAccess access) =>
            access != MapAccess.None && _table.TryProtectRange(start, count, access == MapAccess.ReadWrite, access == MapAccess.ReadExecute);

        public bool MapsTo(ulong page, ulong frame, bool write) =>
            _table.TryTranslate(page, write, out ulong physical) && (physical & ~(AddressSpaceMap.PageSize - 1)) == frame;

        public void DestroyTable() => _table.Dispose();
    }
}
#endif
