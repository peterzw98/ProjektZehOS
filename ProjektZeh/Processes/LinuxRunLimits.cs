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
    /// #973: Speichergrenze je Prozess (private Seiten und seine memfds): die Hälfte des Speichers ohne Kernel-Reserve, mindestens
    /// <see cref="MinProcessBytes"/>. Reserve und Opferauswahl (LinuxOom.cs) ersetzen sie nicht: Die Auswahl zählt keine memfds und nimmt
    /// nie den ersten Prozess, beide könnten also erst alle anderen Prozesse des Laufs verdrängen. Außerdem führt der Kernel je Seite
    /// Einträge auf seinem Heap. Unter etwa 1,1 GiB ist die Grenze dieselbe wie vorher.
    /// </summary>
    public static ulong ProcessMaxBytes(ulong totalBytes, ulong reservedBytes) =>
        Math.Max(MinProcessBytes, totalBytes > reservedBytes ? (totalBytes - reservedBytes) / 2 : 0);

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
