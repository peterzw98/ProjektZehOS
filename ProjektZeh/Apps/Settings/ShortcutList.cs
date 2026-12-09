namespace ProjektZeh.Apps.Settings;

/// <summary>Feste Liste der Tastenkuerzel (Quelle: docs/handbuch/BEDIENUNG.md); Pakete mit neuen Kuerzeln tragen sie hier nach.</summary>
internal static class ShortcutList
{
    internal sealed record Group(string Name, (string Keys, string Action)[] Entries);

    public static readonly Group[] Groups =
    [
        new("Desktop",
        [
            ("Alt+F1", "Startmenue oeffnen"),
            ("Umschalt+F10", "Kontextmenue der Kachel"),
            ("Esc", "Menue zu, sonst Textshell"),
            ("F4", "Desktop <-> Textshell"),
        ]),
        new("Fenster",
        [
            ("Alt+Tab", "Naechstes Fenster"),
            ("Alt+Umschalt+Tab", "Vorheriges Fenster"),
        ]),
        new("Arbeitsflaechen",
        [
            ("Strg+Alt+Links/Rechts", "Vorherige / naechste"),
            ("Strg+Alt+1 bis 4", "Arbeitsflaeche direkt waehlen"),
            ("Strg+Alt+Umschalt+...", "Fenster wandert mit"),
        ]),
        new("Terminal",
        [
            ("Strg+Umschalt+T", "Neuer Tab"),
            ("Strg+Tab / Strg+Umschalt+Tab", "Naechster / vorheriger Tab"),
            ("Strg+Umschalt+E / H", "Teilen: neben- / untereinander"),
            ("Strg+Umschalt+W", "Aktive Ansicht schliessen"),
            ("Strg+Umschalt+F", "Ausgabesuche"),
            ("Strg+Umschalt+C / V", "Kopieren / Einfuegen"),
            ("Strg+Plus / Minus / 0", "Schrift +/-/Standard"),
            ("Strg+L", "Ausgabe leeren"),
            ("Strg+R", "Verlauf rueckwaerts suchen"),
            ("Bild auf / ab", "Ausgabe seitenweise rollen"),
        ]),
        new("Dateien",
        [
            ("Enter", "Ordner oder Datei oeffnen"),
            ("Ruecktaste", "Eine Ebene hoeher"),
            ("F2", "Umbenennen"),
            ("F5", "Neu laden"),
            ("Entf", "In den Papierkorb (sonst zweimal bestaetigen)"),
            ("Umschalt+Entf", "Endgueltig loeschen"),
            ("Strg+C / X / V", "Kopieren / Ausschneiden / Einfuegen"),
            ("Rechtsklick", "Menue der Liste"),
        ]),
        new("Editor",
        [
            ("Strg+O oder F3", "Datei oeffnen"),
            ("Strg+S oder F2", "Datei speichern"),
            ("Strg+F", "Suchen (Enter weiter, Umschalt+Enter zurueck)"),
            ("Strg+Z / Y", "Rueckgaengig / Wiederholen"),
            ("Strg+A", "Alles markieren"),
        ]),
    ];

    /// <summary>Je Zeile "Kuerzel  Wirkung", Gruppen mit Ueberschrift und durch eine Leerzeile getrennt.</summary>
    public static string Text()
    {
        var text = new System.Text.StringBuilder();
        foreach (var group in Groups)
        {
            if (text.Length > 0) text.Append("\n\n");
            text.Append(group.Name);
            foreach (var (keys, action) in group.Entries) text.Append('\n').Append(keys).Append("\n  ").Append(action);
        }
        return text.ToString();
    }
}
