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
    /// V43: Seiten, die Nutzer-Frames dem Kernel lassen (<c>UserPageTable.ReservedPages</c>): ein Achtel des Speichers, mindestens
    /// 64 MiB, höchstens 128 MiB. Ohne Reserve nahmen die Frames aller Programme (Ladybird: mehrere Prozesse je bis
    /// <see cref="ProcessMaxBytes"/>) dem Kernel-Heap die letzte Seite, und der Kernel hielt mit OutOfMemoryException an; mit ihr
    /// scheitert der Seitenfehler oder mmap des Programms.
    /// </summary>
    public static ulong KernelReservePages(ulong totalPages) => Math.Clamp(totalPages / 8, ReserveMinPages, ReserveMaxPages);

    /// <summary>Untergrenze der Reserve (<see cref="KernelReservePages"/>).</summary>
    public const ulong ReserveMinPages = (64UL << 20) / AddressSpaceMap.PageSize;

    /// <summary>Obergrenze der Reserve (<see cref="KernelReservePages"/>).</summary>
    public const ulong ReserveMaxPages = (128UL << 20) / AddressSpaceMap.PageSize;

    /// <summary>Kleinste sinnvolle Grenze des Lese-Caches (<see cref="ReadCacheBytes"/>).</summary>
    public const long MinReadCacheBytes = 16L << 20;

    /// <summary>
    /// #1122: Grenze des Lese-Caches eines Laufs (<see cref="Vfs.LinuxReadCache"/>): die halbe Kernel-Reserve, höchstens
    /// <see cref="Vfs.LinuxReadCache.DefaultMaxBytes"/>. Die Blöcke liegen auf dem Kernel-Heap, also in dem Speicher, den die Reserve
    /// freihält; die andere Hälfte bleibt dem übrigen Kernel. Gast mit 512 MiB: 32 MiB, 768 MiB: 48 MiB, ab 1 GiB: 64 MiB. Unter
    /// <see cref="MinReadCacheBytes"/> kein Cache: Ein WebContent-Start berührt etwa 5600 Dateiseiten (rund 22 MiB); ein viel kleinerer
    /// FIFO-Cache verdrängt beim Start die eigenen Seiten, Wiederholungen träfen kaum, und der Speicher wäre ohne Nutzen gebunden.
    /// Mit der heutigen Reserve (mindestens 64 MiB) tritt das nicht ein.
    /// </summary>
    public static long ReadCacheBytes(ulong reservedBytes)
    {
        long bytes = (long)Math.Min((ulong)Vfs.LinuxReadCache.DefaultMaxBytes, reservedBytes / 2);
        return bytes < MinReadCacheBytes ? 0 : bytes;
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
