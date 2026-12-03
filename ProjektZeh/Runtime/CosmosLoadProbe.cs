#if ZEHOS_LOAD_PROBE
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Threading;
using CpuSet = Cosmos.Kernel.System.Threading.CpuSet;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // KernelCpus und ThreadAffinity gelten als Vorschau.

/// <summary>
/// Messprobe Ladybird N1-A (<c>-p:ZehOSLoadProbe=true</c>, nur Messbau, #733): rechengebundene Lasten ohne Bildobergrenze fuer
/// den Vergleich von Cosmos mit und ohne Ring-3-Patches. Alles laeuft in Ring 0 und nutzt nur Schnittstellen, die es in
/// beiden Cosmos-Staenden gibt. Auswertung mit <c>scripts/measure-ring3-load.py</c>. Nach der Probe haelt der Kernel an.
/// </summary>
internal static unsafe partial class CosmosLoadProbe
{
    private const int Repeats = 3;
    private const ulong IntIterations = 1_200_000_000;
    private const int MatrixSize = 200;
    private const int MatrixRounds = 120;
    private const int ThreadsPerCpu = 4;
    private const ulong IterationsPerCpu = 800_000_000;
    private const int Allocations = 12_000_000;
    private const int Interrupts = 2_000_000;
    private const byte BreakpointVector = 3;

    private const string IrqDelegate = "Cosmos.Kernel.Core.CPU.InterruptManager+IrqDelegate, Cosmos.Kernel.Core";

    private delegate void Handler(nint frame);

    private static int breakpoints;

    [LibraryImport("*", EntryPoint = "zehos_load_probe_breakpoints"), SuppressGCTransition]
    private static partial void Breakpoints(int count);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "SetHandler")]
    private static extern void SetHandler([UnsafeAccessorType("Cosmos.Kernel.Core.CPU.InterruptManager, Cosmos.Kernel.Core")] object? owner, byte vector,
        [UnsafeAccessorType(IrqDelegate)] object? handler);

    // Cosmos uebergibt den Rahmen per ref, also als Adresse; der eigene Delegat bekommt den Typ von Cosmos (wie CosmosUserModeProbe).
    private static object CosmosHandler(Handler source)
    {
        object target = source;
        ref nint type = ref Unsafe.Subtract(ref Unsafe.As<byte, nint>(ref Unsafe.As<Raw>(target).First), 1);
        type = Type.GetType(IrqDelegate, throwOnError: true)!.TypeHandle.Value;
        return target;
    }

    private sealed class Raw { public byte First; }

    private static void OnBreakpoint(nint frame) => breakpoints++;

    /// <summary>Immer false: nach der Probe haelt der Kernel an.</summary>
    internal static bool Run()
    {
        try
        {
            Write("info cpus=" + KernelCpus.Count + " tsc_hz=" + Stopwatch.Frequency);
            uint cpu = (uint)KernelCpus.Count - 1;
            // Ein Anlauf, damit Erstzugriffe und der erste GC-Lauf nicht in die erste Messung fallen.
            Pinned(cpu, () => Mix(IntIterations / 20, 1));
            for (int repeat = 0; repeat < Repeats; repeat++)
            {
                Measure("int", repeat, () => Pinned(cpu, () => Mix(IntIterations, 1)));
                Measure("fp", repeat, () => Pinned(cpu, Matrix));
                Measure("mt", repeat, Threads);
                Measure("alloc", repeat, () => Pinned(cpu, Allocate));
                // Keine Rechenlast, sondern Diagnose: die reinen Kosten des Interruptstubs.
                Measure("irq", repeat, () => Pinned(cpu, SoftwareInterrupts));
            }
            Write("done");
        }
        catch (Exception exception)
        {
            Write("FAIL " + exception.GetType().Name + ": " + exception.Message);
        }
        return false;
    }

    private static void Write(string text) => Log.WriteString("LOAD_PROBE " + text + "\n");

    private static void Measure(string name, int repeat, Func<ulong> load)
    {
        long start = Stopwatch.GetTimestamp();
        ulong check = load();
        long ticks = Stopwatch.GetTimestamp() - start;
        Write("result " + name + " repeat=" + repeat + " ticks=" + ticks + " check=0x" + check.ToString("X"));
    }

    private static ulong Pinned(uint cpu, Func<ulong> body)
    {
        ulong result = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                ThreadAffinity.Current = CpuSet.Single(cpu);
                while (KernelCpus.Current != cpu) Thread.Sleep(1);
                result = body();
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
        return result;
    }

    private static ulong Mix(ulong iterations, ulong seed)
    {
        ulong x = seed * 0x9E3779B97F4A7C15UL | 1, sum = 0;
        for (ulong i = 0; i < iterations; i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            sum += x;
        }
        return sum;
    }

    private static ulong Matrix()
    {
        const int n = MatrixSize;
        double[] a = new double[n * n], b = new double[n * n], c = new double[n * n];
        for (int i = 0; i < n * n; i++)
        {
            a[i] = i % 7 + 0.5;
            b[i] = i % 5 + 0.25;
        }
        for (int round = 0; round < MatrixRounds; round++)
            for (int i = 0; i < n; i++)
                for (int k = 0; k < n; k++)
                {
                    double factor = a[i * n + k];
                    for (int j = 0; j < n; j++) c[i * n + j] += factor * b[k * n + j];
                }
        double sum = 0;
        foreach (double value in c) sum += value;
        return (ulong)BitConverter.DoubleToInt64Bits(sum);
    }

    // Mehr Threads als CPUs: Der Tick wechselt laufend, jeder Wechsel sichert den FPU-Zustand.
    private static ulong Threads()
    {
        int count = ThreadsPerCpu * KernelCpus.Count;
        var results = new ulong[count];
        var threads = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            int index = i;
            threads[i] = new Thread(() => results[index] = Mix(IterationsPerCpu / ThreadsPerCpu, (ulong)index + 1));
            threads[i].Start();
        }
        ulong sum = 0;
        for (int i = 0; i < count; i++)
        {
            threads[i].Join();
            sum ^= results[i];
        }
        return sum;
    }

    private static ulong Allocate()
    {
        var keep = new byte[1024][];
        ulong sum = 0;
        for (int i = 0; i < Allocations; i++)
        {
            var block = new byte[32 + i % 224];
            block[0] = (byte)i;
            keep[i & 1023] = block;
            sum += (ulong)block.Length + (ulong)(keep[i * 7 & 1023]?[0] ?? 0);
        }
        return sum;
    }

    private static ulong SoftwareInterrupts()
    {
        Handler handler = OnBreakpoint;
        object installed = CosmosHandler(handler);
        breakpoints = 0;
        SetHandler(null, BreakpointVector, installed);
        Breakpoints(Interrupts);
        // Der Kernel haelt nach der Probe an; den Eintrag von Cosmos stellt die Probe nicht wieder her.
        SetHandler(null, BreakpointVector, null);
        GC.KeepAlive(installed);
        GC.KeepAlive(handler);
        return (ulong)breakpoints;
    }
}
#endif
