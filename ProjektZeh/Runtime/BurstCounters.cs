#if ZEHOS_IRQ_COUNT
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Scheduler;

#pragma warning disable COSMOS0001

namespace ProjektZeh.Runtime;

// Nur Diagnose (nie mergen): Woher kommen die Bursts in ClassiCube (ein Bild 100-300 ms, danach Abklingen)?
// Je Bild ueber BurstMilliseconds eine Zeile mit den Deltas seit dem vorigen Bild: GC-Laeufe, Timer-Ticks,
// Threadwechsel und Laufzeit des aktuellen Threads (des Wasm-Workers). Zaehler ohne Sperre: nur eine CPU.
internal static class BurstCounters
{
    private const string GcType = "Cosmos.Kernel.Core.Memory.GarbageCollector.GarbageCollector, Cosmos.Kernel.Core";
    private const long BurstMilliseconds = 100;

    internal static long Ticks;
    internal static long Switches;
    // Ticks je Thread-Id: zeigt, welcher Thread waehrend eines langen Bildes die CPU hatte.
    internal static readonly int[] TicksByThread = new int[SchedulerThread.MaxThreadCount];
    private static readonly int[] lastByThread = new int[SchedulerThread.MaxThreadCount];

    private static long lastStamp;
    private static long lastTicks;
    private static long lastSwitches;
    private static int lastCollections;
    private static ulong lastRuntimeNs;
    private static long frames;

    // Zustand des Workers zwischen zwei Bildern (Stopwatch-Ticks): blockiert (wartet auf Sperre, Schlaf, Ereignis) oder
    // bereit, aber nicht ausgewaehlt (Scheduler-Latenz). Nur unter maskierten Interrupts aus dem Scheduler geschrieben.
    private static uint workerId = uint.MaxValue;
    private static long blockedSince;
    private static long readySince;
    internal static long BlockedTicks;
    internal static long ReadyWaitTicks;
    internal static long Blocks;
    private static long lastBlocked;
    private static long lastReadyWait;
    private static long lastBlocks;

    internal static void WorkerBlocked(uint id)
    {
        if (id != workerId) return;
        blockedSince = Stopwatch.GetTimestamp();
        Blocks++;
    }

    internal static void WorkerReady(uint id)
    {
        if (id != workerId) return;
        long now = Stopwatch.GetTimestamp();
        if (blockedSince != 0) BlockedTicks += now - blockedSince;
        blockedSince = 0;
        readySince = now;
    }

    internal static void WorkerPicked(uint id)
    {
        if (id != workerId || readySince == 0) return;
        ReadyWaitTicks += Stopwatch.GetTimestamp() - readySince;
        readySince = 0;
    }

    /// <summary>Vom Worker in jedem present gerufen; liefert bei einem langen Bild die Diagnosezeile.</summary>
    internal static string? Frame()
    {
        long now = Stopwatch.GetTimestamp();
        long ticks = Ticks;
        long switches = Switches;
        int collections = TotalCollections(null);
        SchedulerThread? self = SchedulerManager.GetCpuState(0)?.CurrentThread;
        ulong runtime = self?.TotalRuntime ?? 0;
        if (self != null) workerId = self.Id;
        long blocked = BlockedTicks;
        long readyWait = ReadyWaitTicks;
        long blocks = Blocks;
        string? line = null;
        frames++;
        if (lastStamp != 0)
        {
            long milliseconds = (now - lastStamp) * 1000 / Stopwatch.Frequency;
            // Lange Bilder immer, normale als Stichprobe (jedes 200.) zum Vergleich.
            if (milliseconds >= BurstMilliseconds || frames % 200 == 0)
                line = $"{(milliseconds >= BurstMilliseconds ? "BURST" : "BILD")} bild={frames} dt={milliseconds} ms gc=+{collections - lastCollections} ticks=+{ticks - lastTicks} " +
                       $"wechsel=+{switches - lastSwitches} worker={(runtime - lastRuntimeNs) / 1_000_000} ms gcgesamt={collections}" +
                       $" self={self?.Id} ticks_je_thread={TopThreads()} blockiert={Ms(blocked - lastBlocked)} ms/{blocks - lastBlocks}x" +
                       $" bereit_wartend={Ms(readyWait - lastReadyWait)} ms idle={SchedulerManager.GetCpuState(0)?.IdleThread?.Id}";
        }
        Array.Copy(TicksByThread, lastByThread, TicksByThread.Length);
        lastStamp = now;
        lastTicks = ticks;
        lastSwitches = switches;
        lastCollections = collections;
        lastRuntimeNs = runtime;
        lastBlocked = blocked;
        lastReadyWait = readyWait;
        lastBlocks = blocks;
        return line;
    }

    private static long Ms(long ticks) => ticks * 1000 / Stopwatch.Frequency;

    // Hoechstens vier Threads mit den meisten Ticks seit dem vorigen Bild, als "id:ticks".
    private static string TopThreads()
    {
        var text = new System.Text.StringBuilder();
        Span<int> taken = stackalloc int[4];
        for (int rank = 0; rank < taken.Length; rank++)
        {
            int best = -1;
            int bestTicks = 0;
            for (int id = 0; id < TicksByThread.Length; id++)
            {
                int delta = TicksByThread[id] - lastByThread[id];
                if (delta <= bestTicks || taken[..rank].Contains(id)) continue;
                best = id;
                bestTicks = delta;
            }
            if (best < 0) break;
            taken[rank] = best;
            text.Append(rank == 0 ? "" : ",").Append(best).Append(':').Append(bestTicks);
        }
        return text.ToString();
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "s_totalCollections")]
    private static extern ref int TotalCollections([UnsafeAccessorType(GcType)] object? owner);
}
#endif
