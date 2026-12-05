using System;
using System.Threading;

namespace ProjektZeh.Processes;

/// <summary>
/// N3-B2: Belegung des einen Linux-Laufs (<c>busy</c> in <c>CosmosLinuxRun</c>) zusammen mit der Übergabe der Paketbindung.
/// Wer <see cref="TryEnter"/> eine Bindung mitgibt, hat sie abgegeben, auch wenn die Belegung scheitert; sonst bliebe der
/// Paketstand gebunden, bis der Rechner neu startet (Review B2, P2). Plattformunabhängig, damit die Hosttests das prüfen.
/// </summary>
internal static class LinuxRunGate
{
    /// <summary>Belegt <paramref name="busy"/> (0 auf 1); ist schon belegt, gibt es <paramref name="handedOver"/> frei und liefert false.</summary>
    public static bool TryEnter(ref int busy, IDisposable? handedOver)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) == 0)
        {
            return true;
        }

        handedOver?.Dispose();
        return false;
    }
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
