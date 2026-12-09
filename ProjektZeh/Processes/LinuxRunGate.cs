using System;
using System.Threading;

namespace ProjektZeh.Processes;

/// <summary>
/// L1a: Register der Linux-Läufe (löst die Ein-Lauf-Sperre <c>busy</c> ab). Zwei Teile: ein Zähler der belegten Plätze
/// (<see cref="TryEnter"/>, <see cref="Leave"/>; belegt ab dem Start, auch bevor der <c>Running</c> existiert) und die veröffentlichten
/// Läufe (<see cref="Publish"/>), die die Handler über den Thread finden. Wer <see cref="TryEnter"/> eine Paketbindung mitgibt, hat sie
/// abgegeben, auch wenn die Belegung scheitert (N3-B2, Review B2 P2). Plattformunabhängig, damit die Hosttests das prüfen.
/// </summary>
internal sealed class LinuxRunRegistry<T> where T : class
{
    private readonly T?[] _runs;
    private readonly object _gate = new();
    private int _taken;

    public LinuxRunRegistry(int capacity) => _runs = new T?[capacity];

    public int Capacity => _runs.Length;

    /// <summary>Belegte Plätze (Läufe ab dem Start, auch noch nicht veröffentlichte).</summary>
    public int Count => Volatile.Read(ref _taken);

    /// <summary>Ob irgendein Lauf einen Platz hält.</summary>
    public bool Any => Count > 0;

    /// <summary>Belegt einen Platz; ist die Grenze erreicht, gibt es <paramref name="handedOver"/> frei und liefert false.</summary>
    public bool TryEnter(IDisposable? handedOver)
    {
        while (true)
        {
            int n = Volatile.Read(ref _taken);
            if (n >= _runs.Length)
            {
                handedOver?.Dispose();
                return false;
            }

            if (Interlocked.CompareExchange(ref _taken, n + 1, n) == n)
            {
                return true;
            }
        }
    }

    /// <summary>Gibt einen Platz frei; ohne belegten Platz wirkungslos (der Zähler sinkt nie unter 0).</summary>
    public void Leave()
    {
        while (true)
        {
            int n = Volatile.Read(ref _taken);
            if (n == 0 || Interlocked.CompareExchange(ref _taken, n - 1, n) == n)
            {
                return;
            }
        }
    }

    /// <summary>Macht <paramref name="run"/> für <see cref="Get"/> sichtbar; false, wenn kein Eintrag frei ist (nur ohne vorheriges TryEnter möglich).</summary>
    public bool Publish(T run)
    {
        lock (_gate)
        {
            return LinuxRunLimits.TryTake(_runs, run) >= 0;
        }
    }

    /// <summary>Nimmt <paramref name="run"/> wieder heraus; doppelt oder für einen unbekannten Lauf wirkungslos.</summary>
    public void Unpublish(T run)
    {
        lock (_gate)
        {
            int slot = Array.IndexOf(_runs, run);
            if (slot >= 0)
            {
                Volatile.Write(ref _runs[slot], null);
            }
        }
    }

    /// <summary>Lauf auf Platz <paramref name="slot"/> oder null; ohne Sperre und ohne Allokation (Handlerweg).</summary>
    public T? Get(int slot) => Volatile.Read(ref _runs[slot]);
}

/// <summary>
/// Review #862, Befund 4: der eine Platz, in dem der laufende Linux-Lauf <c>/data</c> gegen Aushängen und Energieaktionen hält. Die
/// Lease kommt vom Aufrufer (<c>AppStorageGate.TryBeginWrite</c>); hier steht nur, dass höchstens eine gehalten wird und keine liegen
/// bleibt. Eine vergessene Lease lehnte <c>disk unmount</c>, <c>shutdown</c> und <c>reboot</c> bis zum Neustart ab. Plattformunabhängig,
/// damit die Hosttests das prüfen.
/// </summary>
internal sealed class LinuxDataHold
{
    private IDisposable? _hold;

    /// <summary>
    /// Review #862, Befund 3: Ob ein Lauf <c>/data</c> halten muss. Ein Paketlauf (<paramref name="hasPackageLease"/>) tut es immer: Im
    /// Legacy-Profil liest <c>PackageRootStore</c> die Paketdateien beim Seitenfehler von /data, und /save sowie das Home (beide setzen
    /// eine Paketbindung voraus) schreiben dorthin, /save gepuffert bis zum Schließen. Im Root-Profil liegen Pakete und /save auf dem
    /// Root; dort macht die Haltung die Energieaktion ablehnen (<c>RunningAppReason</c>), und das Aushängen einer Zusatzplatte lehnt
    /// während eines Laufs zusätzlich ab (vorsichtig, ein Programm läuft ohnehin nur zur Zeit). Eine Datenwurzel (<paramref name="hasRoot"/>,
    /// <c>run</c> in einem Plattenordner) hält ebenfalls.
    /// </summary>
    public static bool Needed(bool hasRoot, bool hasPackageLease) => hasRoot || hasPackageLease;

    public bool Held => Volatile.Read(ref _hold) != null;

    /// <summary>
    /// Holt über <paramref name="begin"/> eine Lease und behält sie. false, wenn <paramref name="begin"/> keine liefert (gesperrt) oder der
    /// Platz schon belegt ist; die überzählige Lease wird dann sofort zurückgegeben.
    /// </summary>
    public bool TryTake(Func<IDisposable?> begin)
    {
        ArgumentNullException.ThrowIfNull(begin);
        IDisposable? hold = begin();
        if (hold == null)
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _hold, hold, null) == null)
        {
            return true;
        }

        hold.Dispose();
        return false;
    }

    /// <summary>Gibt die gehaltene Lease zurück; ohne Lease wirkungslos (auch doppelt und von einem anderen Thread).</summary>
    public void Release() => Interlocked.Exchange(ref _hold, null)?.Dispose();
}
