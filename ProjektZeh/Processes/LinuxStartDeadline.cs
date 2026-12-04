using System;

namespace ProjektZeh.Processes;

/// <summary>
/// Startfrist eines Laufs aus dem Startmenü (Lars-Review #862 P7): Dort gibt es kein Terminal, beendet wird über das Schließen des
/// Fensters. Hängt ein Programm, bevor es ein Fenster anlegt, gäbe es nichts zu schließen, und der einzige Platz für Linux-Läufe
/// (<c>busy</c>) bliebe bis zum Neustart belegt. Plattformunabhängig, damit die Entscheidung hostgetestet ist.
/// </summary>
internal static class LinuxStartDeadline
{
    /// <summary>
    /// Frist bis zum ersten Fenster. Großzügig, weil Ladybird unter KVM einige Sekunden, unter TCG ein Vielfaches braucht; ein
    /// zu frühes Ende wäre ein Fehler, ein spätes nur eine Wartezeit.
    /// </summary>
    public const int WindowMs = 120_000;

    /// <summary>
    /// Wartet in Scheiben von <paramref name="sliceMs"/> bis <paramref name="limitMs"/>. true, wenn der Lauf abzubrechen ist: Er ist
    /// nicht zu Ende und hat bis dahin kein Fenster angelegt. Endet der Lauf oder erscheint ein Fenster, kehrt es sofort mit false zurück.
    /// </summary>
    public static bool Expired(Func<bool> finished, Func<bool> windowCreated, int limitMs, int sliceMs, Action<int> sleep)
    {
        ArgumentNullException.ThrowIfNull(finished);
        ArgumentNullException.ThrowIfNull(windowCreated);
        ArgumentNullException.ThrowIfNull(sleep);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sliceMs);
        for (int waited = 0; ; waited += sliceMs)
        {
            if (finished() || windowCreated())
            {
                return false;
            }

            if (waited >= limitMs)
            {
                return true;
            }

            sleep(sliceMs);
        }
    }
}
