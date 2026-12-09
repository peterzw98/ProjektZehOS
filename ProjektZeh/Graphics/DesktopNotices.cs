using System;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

/// <summary>Eine Meldung zur Zeit unten rechts, Verlauf hinter der Uhr (Bedienbarkeit D7). Huelle aus D0.</summary>
internal sealed class DesktopNotices
{
    public const int ShowMilliseconds = 5000, MaximumQueued = 8, MaximumHistory = 10, MaximumLength = 120;

    public DesktopNotices(UiPainter painter, Func<DateTime> getUtcNow)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(getUtcNow);
    }

    /// <summary>Kuerzt auf MaximumLength; gleiche Meldung direkt hintereinander nur einmal.</summary>
    public void Add(string text, bool error) { }

    /// <summary>true bei Wechsel der Anzeige.</summary>
    public bool Update(long milliseconds) => false;

    public bool IsHistoryOpen => false;

    public void ToggleHistory() { }

    public bool CloseHistory() => false;

    /// <summary>Bei Sitzungswechsel.</summary>
    public void Clear() { }

    /// <summary>Meldung 360 x (Zeilen + 24); Verlauf als Liste ueber der Uhr.</summary>
    public void Draw(PixelSurface surface, int width, int height, UiRect clock) { }
}
