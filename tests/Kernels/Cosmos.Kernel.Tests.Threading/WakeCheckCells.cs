using System.Diagnostics;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.TestRunner.Framework;
using Sys = Cosmos.Kernel.System;
using SysThread = System.Threading.Thread;

namespace Cosmos.Kernel.Tests.Threading;

// ZehOS patch wake-checks, see PATCHES.md
/// <summary>
/// Several wake checks per tick (<see cref="SchedulerManager.WakeChecksPerTick"/>): a short sleep
/// on every CPU ends well before the tick it waited for by default, while the CPU's tick count
/// keeps the pace of the clock.
/// </summary>
internal static class WakeCheckCells
{
    private const int Sleeps = 50;
    private const uint Checks = 5;

    private static uint s_cpu;
    private static double s_meanMs;
    private static double s_ticksPerSecond;

    private static void Sleeper()
    {
        Sys.Threading.ThreadAffinity.Current = Sys.Threading.CpuSet.Single(s_cpu);
        SysThread.Sleep(30); // onto the CPU, and past the tick that takes a new divider over
        PerCpuState state = SchedulerManager.GetCpuState(s_cpu)!;

        long start = Stopwatch.GetTimestamp();
        uint ticks = state.TickCount;
        for (int i = 0; i < Sleeps; i++)
        {
            SysThread.Sleep(1);
        }

        s_meanMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency / Sleeps;
        // A window of its own, the same length whatever the sleeps took.
        while (Stopwatch.GetTimestamp() - start < Stopwatch.Frequency)
        {
            SysThread.Sleep(1);
        }

        s_ticksPerSecond = (state.TickCount - ticks) / ((Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency);
    }

    private static void Measure(uint cpu)
    {
        s_cpu = cpu;
        SysThread sleeper = new(Sleeper);
        sleeper.Start();
        Assert.True(sleeper.Join(20000), "the sleeper ends");
    }

    public static void SleepersWakeSoonerTickKeepsPace()
    {
        Assert.Equal(1u, SchedulerManager.WakeChecksPerTick, "off by default");
        foreach (uint bad in new uint[] { 0, SchedulerManager.MaxWakeChecksPerTick + 1 })
        {
            bool threw = false;
            try
            {
                SchedulerManager.WakeChecksPerTick = bad;
            }
            catch (global::System.ArgumentOutOfRangeException)
            {
                threw = true;
            }

            Assert.True(threw, "out of range throws");
        }

        try
        {
            for (uint cpu = 0; cpu < (uint)Sys.Threading.KernelCpus.Count; cpu++)
            {
                SchedulerManager.WakeChecksPerTick = 1;
                Measure(cpu);
                double coarse = s_meanMs;
                SchedulerManager.WakeChecksPerTick = Checks;
                Measure(cpu);
                Cosmos.Kernel.Core.IO.Serial.WriteString("[WakeChecks] cpu " + cpu + " sleep(1) us: " + (int)(coarse * 1000) + " -> "
                    + (int)(s_meanMs * 1000) + ", ticks/s " + (int)s_ticksPerSecond + "\n");
                Assert.True(s_meanMs * 2 < coarse, "a short sleep ends in less than half the time");
                Assert.True(s_ticksPerSecond is > 80 and < 110, "the tick keeps its period");
            }
        }
        finally
        {
            SchedulerManager.WakeChecksPerTick = 1;
        }

        Measure(0);
        Assert.True(s_meanMs > 5 && s_ticksPerSecond is > 80 and < 110, "back on the tick alone");
    }
}
