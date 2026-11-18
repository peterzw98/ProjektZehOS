#if ZEHOS_IRQ_COUNT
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

    private static long lastStamp;
    private static long lastTicks;
    private static long lastSwitches;
    private static int lastCollections;
    private static ulong lastRuntimeNs;
    private static long frames;

    /// <summary>Vom Worker in jedem present gerufen; liefert bei einem langen Bild die Diagnosezeile.</summary>
    internal static string? Frame()
    {
        long now = Stopwatch.GetTimestamp();
        long ticks = Ticks;
        long switches = Switches;
        int collections = TotalCollections(null);
        ulong runtime = SchedulerManager.GetCpuState(0)?.CurrentThread?.TotalRuntime ?? 0;
        string? line = null;
        frames++;
        if (lastStamp != 0)
        {
            long milliseconds = (now - lastStamp) * 1000 / Stopwatch.Frequency;
            if (milliseconds >= BurstMilliseconds)
                line = $"BURST bild={frames} dt={milliseconds} ms gc=+{collections - lastCollections} ticks=+{ticks - lastTicks} " +
                       $"wechsel=+{switches - lastSwitches} worker={(runtime - lastRuntimeNs) / 1_000_000} ms gcgesamt={collections}";
        }
        lastStamp = now;
        lastTicks = ticks;
        lastSwitches = switches;
        lastCollections = collections;
        lastRuntimeNs = runtime;
        return line;
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "s_totalCollections")]
    private static extern ref int TotalCollections([UnsafeAccessorType(GcType)] object? owner);
}
#endif
