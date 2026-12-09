using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Eine Seite der Einstellungen (Bedienbarkeit S0). SettingsApp haelt alle Seiten in fester Reihenfolge, zeigt nur sichtbare in der
/// Seitenleiste und fuegt deren Steuerelemente einmal seinem UiPanel hinzu; die Sichtbarkeit wird beim Oeffnen des Fensters bestimmt.
/// </summary>
internal abstract class SettingsPage
{
    /// <summary>"system", "konto", "anzeige", "personalisierung", "bedienhilfen", "desktop", "ton", "netzwerk", "zeit", "speicher",
    /// "updates", "benutzer", "anmeldung", "kuerzel".</summary>
    public abstract string Id { get; }
    /// <summary>Text in der Seitenleiste und als Ueberschrift.</summary>
    public abstract string Title { get; }
    /// <summary>false: nicht in der Seitenleiste.</summary>
    public virtual bool Visible => true;
    /// <summary>Alle Steuerelemente der Seite in Tab-Reihenfolge; SettingsApp fuegt sie einmal seinem UiPanel hinzu
    /// (Seiten mit UiScrollView nennen die Ansicht in ScrollView; dann nutzt SettingsApp panel.Add(item, view)).</summary>
    public abstract IReadOnlyList<UiControl> Controls { get; }
    public virtual UiScrollView? ScrollView => null;
    /// <summary>Setzt Bounds in Fensterkoordinaten; area ist der Bereich rechts der Seitenleiste unter der Ueberschrift bis ueber die Statuszeile.</summary>
    public abstract void Layout(UiRect area, UiPainter painter);
    /// <summary>Vor jedem Zeichnen und nach jeder Eingabe: Enabled/Selected der Steuerelemente; active = diese Seite ist gewaehlt.
    /// Eine nicht aktive Seite setzt alle ihre Steuerelemente auf Enabled = false.</summary>
    public abstract void Refresh(bool active);
    /// <summary>x/y ist der Ursprung des Fensterinhalts, area dieselbe wie in Layout.</summary>
    public abstract void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active);
    /// <summary>Jeden Takt, auch fuer nicht gewaehlte Seiten (z. B. UiJob.Poll).</summary>
    public virtual void Update(long milliseconds) { }
    /// <summary>Nur fuer die gewaehlte Seite, vor dem Panel; true = verbraucht (offene Rueckfrage).</summary>
    public virtual bool Handle(InputEvent value) => false;
    /// <summary>true, solange eine UiConfirm der Seite offen ist.</summary>
    public virtual bool CapturesEscape => false;
    public virtual string Status => "";
    public virtual bool StatusIsError => false;
    /// <summary>Beim Schliessen des Fensters (UiJob.Close, Eingaben verwerfen).</summary>
    public virtual void Close() { }
}

/// <summary>Huelle einer Seite, die ein spaeteres Paket fuellt: unsichtbar, ohne Steuerelemente.</summary>
internal abstract class SettingsPageShell(SettingsServices services) : SettingsPage
{
    /// <summary>Die Dienste, die die fertige Seite nutzt; die Seitenpakete uebernehmen den Konstruktor unveraendert.</summary>
    protected SettingsServices Services { get; } = services;
    public override bool Visible => false;
    public override IReadOnlyList<UiControl> Controls => [];
    public override void Layout(UiRect area, UiPainter painter) { }
    public override void Refresh(bool active) { }
    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active) { }
}
