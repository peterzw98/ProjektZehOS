using System.Threading;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// Review #862 Befund 20: Grenze für Kernelpuffer, die Programme eines Laufs mit Daten füllen (Unix-Sockets und Pipes). Ohne sie band
/// ein Prozess mit 1024 socketpair-Richtungen zu je 208 KiB rund 208 MiB Kernel-Heap, und nach fork jeder weitere Prozess noch einmal so
/// viel; <see cref="LinuxFrameBudget"/> zählt nur Seiten des Programms. Gezählt wird, was der Puffer auf dem Heap hält: bei Sockets jedes
/// Nachrichtenarray in voller Länge plus <see cref="LinuxUnixSocket.MessageOverhead"/>, bis die Nachricht ganz gelesen ist (Befund 26: auch
/// teilgelesen), bei Pipes der Ringpuffer über die Anfangsgröße hinaus. Ist die Grenze erreicht, wartet ein blockierender Schreiber wie bei vollem Puffer, ein nicht blockierender
/// bekommt -EAGAIN (Linux kennt dafür die Grenze sk_sndbuf je Socket und pipe-user-pages-soft je Benutzer).
/// <para>
/// Ein Objekt je Lauf (<see cref="LinuxOpenFiles.Buffers"/>), alle Prozesse teilen es. Keine Sperre: Buchen und Freigeben sind atomar
/// (Interlocked) und laufen unter den Blattsperren von Socket und Pipe. Geht ein Puffer verloren, ohne freigegeben zu werden (Kreis über
/// SCM_RIGHTS, LINUX_ABI.md), endet die Buchung mit dem Lauf.
/// </para>
/// </summary>
internal sealed class LinuxBufferBudget
{
    /// <summary>Wie die Grenze für /tmp eines Laufs.</summary>
    public const long DefaultMaxBytes = 64L * 1024 * 1024;

    private readonly long _max;
    private long _used;

    public LinuxBufferBudget(long maxBytes = DefaultMaxBytes) => _max = maxBytes;

    public long MaxBytes => _max;

    /// <summary>Gebuchte Bytes (Tests, Messung).</summary>
    public long Used => Volatile.Read(ref _used);

    /// <summary>Noch freie Bytes; kann sich sofort ändern, nur als Hinweis (poll).</summary>
    public long Available => _max - Volatile.Read(ref _used);

    /// <summary>Bucht <paramref name="bytes"/> ganz oder gar nicht; false, wenn die Grenze sonst überschritten würde.</summary>
    public bool TryCharge(long bytes)
    {
        while (true)
        {
            long used = Volatile.Read(ref _used);
            if (bytes > _max - used)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _used, used + bytes, used) == used)
            {
                return true;
            }
        }
    }

    /// <summary>Gibt gebuchte Bytes zurück.</summary>
    public void Uncharge(long bytes)
    {
        if (bytes != 0)
        {
            Interlocked.Add(ref _used, -bytes);
        }
    }
}

/// <summary>Optional neben <see cref="ILinuxFiles"/>: die Puffergrenze des Laufs (<see cref="LinuxBufferBudget"/>). Ohne sie gilt keine.</summary>
internal interface ILinuxBufferBudget
{
    LinuxBufferBudget BufferBudget { get; }
}
