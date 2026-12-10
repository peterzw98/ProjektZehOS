using System;
using ProjektZeh.Shared;

namespace ProjektZeh.Graphics;

internal readonly record struct DisplayMode(int Width, int Height)
{
    public override string ToString() => $"{Width} x {Height}";
    // Untergrenze: Arbeitsflaeche ueber der Taskleiste muss Standardfenster von 800 x 560 aufnehmen.
    // Obergrenze des Angebots und der gespeicherten Wahl (Leistung der Software-Zeichnung, siehe docs/COSMOS_SUPPORT.md).
    public static bool IsSupportedSize(int width, int height) => width is >= 1024 and <= 3840 && height is >= 720 and <= 2400;
    // Was der Desktop beim Start hinnimmt, wenn Limine ein anderes Bild liefert als bestellt (etwa 4K-Bildschirm, 1080p nicht im Modus-Verzeichnis).
    public static bool CanStartWith(int width, int height) => width is >= 1024 and <= 3840 && height is >= 720 and <= 2160;
}

internal sealed class DisplaySettings
{
    private readonly Func<DisplayMode, ResultErr> setMode;
    private readonly Func<DisplayMode>? readMode;
    public DisplaySettings(DisplayMode current, DisplayMode[] modes, Func<DisplayMode, ResultErr> setMode, Func<DisplayMode>? readMode = null, DisplayMode? native = null)
    {
        Native = native;
        Current = current;
        Modes = modes;
        this.setMode = setMode;
        this.readMode = readMode;
    }
    private DisplayMode previous;
    /// <summary>Bevorzugte Aufloesung laut EDID, falls Limine sie lieferte.</summary>
    public DisplayMode? Native { get; }
    public DisplayMode Current { get; private set; }
    public DisplayMode[] Modes { get; }
    public bool Pending { get; private set; }
    public long Deadline { get; private set; }
    public string Status { get; private set; } = "";
    public Action? Confirmed { get; set; }
    /// <summary>Nur Treiber mit mehreren gemeldeten Modi koennen zur Laufzeit wechseln.</summary>
    public bool CanSwitch => Modes.Length > 1;
    public long SecondsLeft(long milliseconds) => Pending ? Math.Max(0, (Deadline - milliseconds + 999) / 1000) : 0;

    public ResultErr Apply(DisplayMode mode, long milliseconds)
    {
        if (Pending) return ResultErr.CreateFailure(ResultCode.Failure, "Zuerst den aktuellen Wechsel bestaetigen oder zuruecknehmen.");
        if (Array.IndexOf(Modes, mode) < 0) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Aufloesung wird vom Treiber nicht angeboten.");
        if (mode == Current) return ResultErr.CreateSuccess();
        var result = setMode(mode);
        Status = result.IsOK() ? "Anzeige innerhalb von 15 Sekunden bestätigen" : result.Message;
        if (!result.IsOK()) { Current = readMode?.Invoke() ?? Current; return result; }
        previous = Current;
        Current = mode;
        Deadline = milliseconds + 15000;
        Pending = true;
        return result;
    }

    public void Confirm()
    {
        if (!Pending) return;
        Pending = false;
        Status = "Anzeige bestätigt";
        Confirmed?.Invoke();
    }

    public ResultErr Revert()
    {
        if (!Pending) return ResultErr.CreateSuccess();
        // Ein fehlgeschlagener Rueckwechsel darf die Ereignisschleife nicht mit weiteren Versuchen blockieren.
        Pending = false;
        var result = setMode(previous);
        Status = result.IsOK() ? "Vorherige Auflösung wiederhergestellt" : "Rückkehr fehlgeschlagen: " + result.Message;
        Current = result.IsOK() ? previous : readMode?.Invoke() ?? Current;
        return result;
    }

    public void Update(long milliseconds)
    {
        if (Pending && milliseconds >= Deadline) Revert();
    }
}
