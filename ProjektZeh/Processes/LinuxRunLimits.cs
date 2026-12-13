using System;
using System.Threading;

namespace ProjektZeh.Processes;

/// <summary>
/// #945: Plätze eines Linux-Laufs (Threads und Kinder aller Prozesse) im Cosmos-Threadregister. Jeder Platz ist ein Kernelthread
/// und belegt einen Registereintrag; ein voller Lauf darf das Register nicht leeren, sonst scheitern Kernelthreads (Netz, Eingabe,
/// Desktop, andere Apps) mit „thread registry is full“.
/// </summary>
internal static class LinuxRunLimits
{
    /// <summary>Höchstzahl gleichzeitiger Linux-Läufe. 1 = Verhalten wie bisher; mit <c>-p:ZehOSMultiRun=true</c> (<c>ZEHOS_MULTI_RUN</c>) 4.</summary>
#if ZEHOS_MULTI_RUN
    public const int MaxRuns = 4;
#else
    public const int MaxRuns = 1;
#endif

    /// <summary>
    /// Einträge des Threadregisters, <c>SchedulerThread.MaxThreadCount</c> ab Pin <c>3.0.97-zehos.6-smp.22</c> (Cosmos-Patch
    /// threadregister-512). Hier als Zahl, weil der Hostbuild Cosmos nicht kennt; <c>CosmosLinuxRun</c> bricht den nativen Bau ab,
    /// wenn beide auseinanderlaufen.
    /// </summary>
    public const int ThreadRegisterSize = 512;

    /// <summary>
    /// Einträge, die ein Linux-Lauf nie belegt. Gemessen belegte der Kernel neben Ladybird mit sechs Tabs 11 bis 15 Einträge (KVM,
    /// 1 und 4 vCPUs); 96 decken das, einen zweiten Prozess mit <see cref="LinuxUserProcess.MaxThreads"/> Threads (etwa eine SDL3-App)
    /// und Leerlaufthreads weiterer CPUs. Grenze: Mehrere gleichzeitige Läufe teilen sich das Register ohne eigene Absprache; die
    /// Reserve schützt den Kernel vor einem vollen Lauf, nicht vor allen zusammen.
    /// </summary>
    public const int KernelReserve = 96;

    /// <summary>
    /// Höchstzahl Plätze je Lauf: 416, genug für Ladybird mit acht Tabs (etwa 35 je Tab, mit sechs Tabs gemessen 241 Plätze).
    /// </summary>
    public const int MaxRunThreads = ThreadRegisterSize - KernelReserve;

    /// <summary>Kleinste Speichergrenze je Prozess; bis #973 galt sie unabhängig vom Speicher der VM.</summary>
    public const ulong MinProcessBytes = 512UL << 20;

    /// <summary>
    /// #1156: So viel lässt die Grenze oberhalb der Hälfte für alles andere frei: Desktop, Browser und die übrigen Dienste. In einer VM mit
    /// 4 GiB belegten sie beim Erreichen der alten Grenze rund 600 MiB (mit dem Kernel).
    /// </summary>
    public const ulong OthersBytes = 768UL << 20;

    /// <summary>
    /// #973, #1156: Speichergrenze je Prozess (private Seiten und seine memfds), aus dem Speicher ohne Kernel-Reserve: die Hälfte, darüber
    /// bis zu drei Viertel, solange <see cref="OthersBytes"/> frei bleiben (also erst ab 1536 MiB), mindestens <see cref="MinProcessBytes"/>.
    /// Reserve und Opferauswahl (LinuxOom.cs) ersetzen sie nicht: Die Auswahl zählt keine memfds und nimmt nie den ersten Prozess, beide
    /// könnten also erst alle anderen Prozesse des Laufs verdrängen. Außerdem führt der Kernel je Seite Einträge auf seinem Heap.
    /// </summary>
    public static ulong ProcessMaxBytes(ulong totalBytes, ulong reservedBytes)
    {
        ulong usable = totalBytes > reservedBytes ? totalBytes - reservedBytes : 0;
        ulong beside = usable > OthersBytes ? usable - OthersBytes : 0;
        ulong limit = Math.Max(MinProcessBytes, Math.Max(usable / 2, Math.Min(usable - usable / 4, beside)));
        return Math.Min(limit, long.MaxValue); // LinuxMemFile führt die Grenze als long
    }

    /// <summary>
    /// Trägt <paramref name="item"/> in den ersten freien Platz ein; -1, wenn alle belegt sind (clone, fork und posix_spawn melden dann
    /// <c>-EAGAIN</c>). Der Aufrufer hält die Sperre über <paramref name="slots"/>.
    /// </summary>
    public static int TryTake<T>(T?[] slots, T item) where T : class
    {
        int slot = Array.IndexOf(slots, null);
        if (slot >= 0)
        {
            Volatile.Write(ref slots[slot], item); // Leser außerhalb der Sperre lesen mit Volatile.Read
        }

        return slot;
    }
}
