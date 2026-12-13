using System;
using System.Collections.Generic;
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
/// Review #862, Befund 4, und L1b: die Leases, mit denen die Linux-Läufe <c>/data</c> gegen Aushängen und Energieaktionen halten, eine je
/// Lauf. Die Lease kommt vom Aufrufer (<c>AppStorageGate.TryBeginWrite</c>, das mehrere gleichzeitige Schreiber zulässt); hier steht nur,
/// wem welche gehört und dass keine liegen bleibt. Eine vergessene Lease lehnte <c>disk unmount</c>, <c>shutdown</c> und <c>reboot</c> bis
/// zum Neustart ab; eine fremd freigegebene ließ /data unter einem laufenden Programm aushängen (N3, V5 und A6). Plattformunabhängig,
/// damit die Hosttests das prüfen.
/// </summary>
internal sealed class LinuxDataHold
{
    // Sperrreihenfolge: Blattsperre. Unter _gate läuft weder begin() noch Dispose() (die nehmen die Sperre von MigrationWriteGate).
    private readonly object _gate = new();
    // Wenige Einträge (höchstens LinuxRunLimits.MaxRuns); Vergleich nur über die Referenz, ohne Equals und GetHashCode des Besitzers.
    private readonly List<Entry> _holds = new();
    private int _count;

    private sealed class Entry(object owner, IDisposable lease)
    {
        public readonly object Owner = owner;
        public readonly IDisposable Lease = lease;
    }

    /// <summary>
    /// Review #862, Befund 3: Ob ein Lauf <c>/data</c> halten muss. Ein Paketlauf (<paramref name="hasPackageLease"/>) tut es immer: Im
    /// Legacy-Profil liest <c>PackageRootStore</c> die Paketdateien beim Seitenfehler von /data, und /save sowie das Home (beide setzen
    /// eine Paketbindung voraus) schreiben dorthin, /save gepuffert bis zum Schließen. Im Root-Profil liegen Pakete und /save auf dem
    /// Root; dort macht die Haltung die Energieaktion ablehnen (<c>RunningAppReason</c>), und das Aushängen einer Zusatzplatte lehnt
    /// während eines Laufs zusätzlich ab (vorsichtig, ein Programm läuft ohnehin nur zur Zeit). Eine Datenwurzel (<paramref name="hasRoot"/>,
    /// <c>run</c> in einem Plattenordner) hält ebenfalls.
    /// </summary>
    public static bool Needed(bool hasRoot, bool hasPackageLease) => hasRoot || hasPackageLease;

    /// <summary>Ob mindestens ein Lauf /data hält.</summary>
    public bool Held => Count > 0;

    /// <summary>Gehaltene Leases (Läufe, die /data halten).</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>
    /// Holt über <paramref name="begin"/> eine Lease und ordnet sie <paramref name="owner"/> zu. false, wenn <paramref name="begin"/> keine
    /// liefert (gesperrt) oder der Besitzer schon eine hält; die überzählige Lease wird dann sofort zurückgegeben.
    /// </summary>
    public bool TryTake(object owner, Func<IDisposable?> begin)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(begin);
        lock (_gate)
        {
            if (IndexOf(owner) >= 0)
            {
                return false;
            }
        }

        IDisposable? lease = begin();
        if (lease == null)
        {
            return false;
        }

        lock (_gate)
        {
            // Erneut prüfen: Derselbe Besitzer könnte auf einem anderen Thread zwischen beiden Sperren genommen haben.
            if (IndexOf(owner) < 0)
            {
                _holds.Add(new Entry(owner, lease));
                Volatile.Write(ref _count, _holds.Count);
                return true;
            }
        }

        lease.Dispose();
        return false;
    }

    /// <summary>Gibt die Lease von <paramref name="owner"/> zurück; ohne Lease wirkungslos (auch doppelt und von einem anderen Thread).</summary>
    public void Release(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        IDisposable lease;
        lock (_gate)
        {
            int i = IndexOf(owner);
            if (i < 0)
            {
                return;
            }

            lease = _holds[i].Lease;
            _holds.RemoveAt(i);
            Volatile.Write(ref _count, _holds.Count);
        }

        lease.Dispose();
    }

    private int IndexOf(object owner)
    {
        for (int i = 0; i < _holds.Count; i++)
        {
            if (ReferenceEquals(_holds[i].Owner, owner))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// L1b (N3, V4): Übergabe von den Threads der Läufe an die Hauptschleife, ohne dass ein später endender Lauf den Eintrag eines früheren
/// überschreibt (vorher ein Einzelplatz). Nur Liste und <c>lock</c>, wie sie der Kernel schon nutzt; <c>ConcurrentQueue</c> ist dort nicht
/// belegt. Der Leerfall (<see cref="IsEmpty"/>) liest nur einen Zähler, ohne Sperre und ohne Allokation (jede Runde der Hauptschleife).
/// Plattformunabhängig, damit die Hosttests das prüfen.
/// </summary>
internal sealed class LinuxRunHandoff<T> where T : class
{
    // Sperrreihenfolge: Blattsperre, darunter kein Aufruf nach außen.
    private readonly object _gate = new();
    private readonly List<T> _items = new();
    private int _count;

    public bool IsEmpty => Volatile.Read(ref _count) == 0;

    /// <summary>Hängt <paramref name="item"/> an (Thread des Laufs, am Laufende).</summary>
    public void Post(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            _items.Add(item);
            Volatile.Write(ref _count, _items.Count);
        }
    }

    /// <summary>Ältester Eintrag oder null (Hauptschleife).</summary>
    public T? TryTake()
    {
        if (IsEmpty)
        {
            return null;
        }

        lock (_gate)
        {
            if (_items.Count == 0)
            {
                return null;
            }

            T item = _items[0];
            _items.RemoveAt(0);
            Volatile.Write(ref _count, _items.Count);
            return item;
        }
    }
}
