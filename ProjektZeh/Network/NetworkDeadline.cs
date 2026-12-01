using System;
using System.Diagnostics;

namespace ProjektZeh.Network;

/// <summary>
/// Frist eines Netzabrufs (Shell) oder eines App-Verbindungsaufbaus. Die Rechenzeit der eigenen Zertifikatspruefung
/// im Handshake zaehlt nicht gegen sie, aber hoechstens <see cref="MaximumCreditMilliseconds"/> je Frist.
/// </summary>
/// <remarks>
/// Die Frist soll einen schweigenden oder troepfelnden Server begrenzen, nicht die eigene CPU. Unter TCG mit einer CPU
/// dauerte die Kettenpruefung des ersten Abrufs 11 s und damit laenger als die 10-s-Frist (Spec 2026-11-29 §4.3).
/// Die Gutschrift ist gedeckelt, weil die Kette vom Server kommt: Eine lange oder teure Kette kann die Frist so um
/// hoechstens den Deckel verlaengern, nicht beliebig. Die Pruefung selbst ist nicht unterbrechbar; Frist und Abbruch
/// greifen beim naechsten Lesen oder Schreiben danach, wie bisher.
/// Die Gutschrift gilt fuer die ganze Frist, auch wenn sie bei Downloads nach jedem Block neu beginnt. Waehrend die
/// Pruefung laeuft, steht die Frist still (bis zum Deckel): Apps fragen sie im eigenen Thread ab, waehrend der
/// Netzworker prueft, und saehen sonst eine Fristueberschreitung, bevor die Gutschrift gebucht ist.
/// </remarks>
internal sealed class NetworkDeadline
{
    /// <summary>Hoechste Gutschrift je Frist; knapp das Dreifache der laengsten gemessenen Pruefung (11 s, TCG mit 1 CPU).</summary>
    internal const long MaximumCreditMilliseconds = 30000;

    private static readonly Stopwatch Monotonic = Stopwatch.StartNew();

    // App-Verbindungen lesen die Frist im App-Thread und schreiben die Gutschrift im Netzworker.
    private readonly object gate = new();
    private readonly Func<long> milliseconds;
    private readonly long limit;
    private long start;
    private bool running;
    private long credit;
    private long granted;
    private bool computing;
    private long computeStart;

    internal NetworkDeadline(long limitMilliseconds) : this(limitMilliseconds, () => Monotonic.ElapsedMilliseconds) { }

    /// <summary>Fuer Hosttests mit eigener Zeitquelle (Millisekunden, monoton).</summary>
    internal NetworkDeadline(long limitMilliseconds, Func<long> milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limitMilliseconds);
        limit = limitMilliseconds;
        this.milliseconds = milliseconds;
    }

    internal static NetworkDeadline StartNew(long limitMilliseconds)
    {
        var deadline = new NetworkDeadline(limitMilliseconds);
        deadline.Start();
        return deadline;
    }

    internal long LimitMilliseconds => limit;

    internal bool IsRunning { get { lock (gate) return running; } }

    /// <summary>Verstrichene Zeit ohne gutgeschriebene Rechenzeit; vor dem Start 0.</summary>
    internal long ElapsedMilliseconds { get { lock (gate) return ElapsedLocked(); } }

    internal bool Expired => ElapsedMilliseconds >= limit;

    /// <summary>Startet die Frist; ein zweiter Aufruf aendert nichts.</summary>
    internal void Start()
    {
        lock (gate)
        {
            if (running) return;
            start = milliseconds();
            running = true;
        }
    }

    /// <summary>Beginnt die Frist neu (Downloads nach jedem Block); die schon gewaehrte Gutschrift bleibt verbraucht.</summary>
    internal void Restart()
    {
        lock (gate)
        {
            start = milliseconds();
            running = true;
            credit = 0;
            if (computing) computeStart = start;
        }
    }

    /// <summary>Die Zertifikatspruefung beginnt; bis <see cref="EndComputation"/> steht die Frist bis zum Deckel still.</summary>
    internal void BeginComputation()
    {
        lock (gate)
        {
            // Eine schon abgelaufene Frist lebt durch die Gutschrift nicht wieder auf.
            if (!running || computing || ElapsedLocked() >= limit) return;
            computing = true;
            computeStart = milliseconds();
        }
    }

    /// <summary>Die Pruefung ist fertig: Ihre Dauer bleibt bis zum Deckel gutgeschrieben, danach laeuft die Frist weiter.</summary>
    internal void EndComputation()
    {
        lock (gate)
        {
            if (!computing) return;
            long grant = OngoingCreditLocked(milliseconds());
            computing = false;
            granted += grant;
            credit += grant;
        }
    }

    /// <summary>Bisher gewaehrte Gutschrift, einschliesslich einer laufenden Pruefung.</summary>
    internal long CreditedMilliseconds { get { lock (gate) return granted + (computing ? OngoingCreditLocked(milliseconds()) : 0); } }

    private long OngoingCreditLocked(long now) => Math.Max(0, Math.Min(now - computeStart, MaximumCreditMilliseconds - granted));

    private long ElapsedLocked()
    {
        if (!running) return 0;
        long now = milliseconds();
        return now - start - credit - (computing ? OngoingCreditLocked(now) : 0);
    }
}
