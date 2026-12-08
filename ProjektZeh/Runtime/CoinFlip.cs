using System;
using System.Security.Cryptography;
using ProjektZeh.Shared;

namespace ProjektZeh.Runtime;

internal enum CoinSide { Kopf, Zahl }

internal enum CoinState { Choosing, Flipping, Won, Lost }

/// <summary>
/// Muenzwurf des Anmeldefensters: Das Ergebnis steht mit dem Tipp fest, der Wurf ist nur Anzeige.
/// Die Zeit kommt vom Aufrufer, damit Tests und Hauptschleife denselben Takt verwenden.
/// </summary>
internal sealed class CoinFlip(Action<byte[]> fillRandom)
{
    public const int FlipMilliseconds = 1500;
    private const int FaceMilliseconds = 100;
    // Ein Puffer fuer alle Wuerfe; der Wurf ist kein Geheimnis, das geloescht werden muesste.
    private readonly byte[] random = new byte[1];
    private CoinSide guess;
    private CoinSide result;
    private long started;

    public CoinState State { get; private set; }

    public ResultErr Choose(CoinSide guess, long milliseconds)
    {
        if (State != CoinState.Choosing)
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Die Muenze ist schon geworfen.");
        if (guess is not (CoinSide.Kopf or CoinSide.Zahl))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Unbekannte Muenzseite.");
        try
        {
            fillRandom(random);
        }
        catch (CryptographicException exception)
        {
            // Ohne echten Zufall wird nicht geworfen: Ein vorhersagbarer Wurf waere ein Weg ins Konto.
            return ResultErr.CreateFailure(ResultCode.Failure, $"Kein Muenzwurf: {exception.Message}");
        }
        this.guess = guess;
        result = (random[0] & 1) == 0 ? CoinSide.Kopf : CoinSide.Zahl;
        started = milliseconds;
        State = CoinState.Flipping;
        return ResultErr.CreateSuccess();
    }

    /// <summary>Wahr, solange geworfen wird und beim Wechsel zum Ergebnis; dann braucht es ein neues Bild.</summary>
    public bool Update(long milliseconds)
    {
        if (State != CoinState.Flipping) return false;
        if (milliseconds - started >= FlipMilliseconds)
            State = result == guess ? CoinState.Won : CoinState.Lost;
        return true;
    }

    /// <summary>Sichtbare Seite: beim Werfen alle 100 ms wechselnd, sonst das Ergebnis (vor dem Wurf Kopf).</summary>
    public CoinSide Face(long milliseconds)
    {
        if (State == CoinState.Choosing) return CoinSide.Kopf;
        long elapsed = milliseconds - started;
        if (State != CoinState.Flipping || elapsed >= FlipMilliseconds) return result;
        return Math.Max(0, elapsed) / FaceMilliseconds % 2 == 0 ? CoinSide.Kopf : CoinSide.Zahl;
    }

    /// <summary>Anteil der sichtbaren Muenzbreite in Prozent; beim Seitenwechsel steht die Muenze hochkant.</summary>
    public int WidthPercent(long milliseconds)
    {
        long elapsed = milliseconds - started;
        if (State != CoinState.Flipping || elapsed < 0 || elapsed >= FlipMilliseconds) return 100;
        int phase = (int)(elapsed % FaceMilliseconds);
        return (FaceMilliseconds / 2 - Math.Abs(FaceMilliseconds / 2 - phase)) * 100 / (FaceMilliseconds / 2);
    }

    public void Reset()
    {
        State = CoinState.Choosing;
        started = 0;
    }
}
