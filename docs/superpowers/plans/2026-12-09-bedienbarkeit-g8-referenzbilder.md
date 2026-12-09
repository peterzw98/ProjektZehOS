# G8: Umlaute in der Oberfläche (Issue #1050)

Branch `feature/bedienbarkeit-g8`, Basis `origin/feature/bedienbarkeit` (zuletzt hineingemergt: d78c85dc3). Kein eigener PR (Auftrag); Merge in die Story über den Dispatcher.

## Problem

Sichtbare Beschriftungen und Meldungen der Oberfläche schrieben Umlaute als ae/oe/ue und ß als ss, obwohl die Kernelschrift (GermanFont/CosmosGermanFont) ä, ö, ü, Ä, Ö, Ü und ß darstellt.

## Änderung

- Alle Fundstellen der Plan-Suche (`"…(ae|oe|ue|Ae|Oe|Ue)…"` und getrennt `ss`) unter `Apps/`, `Graphics/`, `UI/`, `Installer/` einzeln beurteilt; umgestellt nur Knöpfe, Menüeinträge, Seitentitel, Statuszeilen, Rückfragen und Fließtexte der Oberfläche. ß nur nach Wörterbuch (Schließen, schließt, Größe, größer, groß, vergrößern, Weiß, Begrüßung, gestoßen, Schließanfrage); `muss`, `lässt`, `dass`, `Messung` usw. bleiben.
- Nicht geändert (Plan-Grenze): Kommentare, Protokolle, Shell-Ausgaben, `ResultErr`-Meldungen (auch die in Apps erzeugten, z. B. `SoundPage` „Kein Audiogeraet gefunden“ als Testtonfehler, `FileManagerApp.Shortcuts` „Kein freier Name fuer …“, `DesktopSettings` Pfad-zu-lang-Meldung), Ausnahmen, Auftragsnamen von `UiJob`/`BackgroundTaskService` („Editor: oeffnen“, sichtbar in `jobs`), Seiten-Ids (`kuerzel`), Dateinamen.
- `Installer/IInstallService.cs` bleibt ASCII: `ContentText` („moegliche Daten“) und `GptBlockedReason` gehen auch in die Shell (`setup`-Liste) und in `ResultErr`; im Setup-Assistenten kann deshalb bei einer Platte ohne Partitionstabelle mit Inhalt weiter „Moegliche Daten vorhanden.“ stehen.
- Längenabhängige Layouts: `"Übernehmen".Length` (LoginPage), `"Münzwurf".Length` (LoginScreen) rechnen mit der neuen Länge; Terminalmenü (`TerminalWorkspaceApp.MenuItems`) neu auf Spalte 19 ausgerichtet; alle übrigen Breiten werden aus der Beschriftung berechnet.
- App-Name „Einfuehrung“ → „Einführung“: gespeicherte Desktopsymbole und angeheftete Apps tragen noch den alten Namen; `Desktop.FindApplication` bildet ihn auf den neuen ab (Test `DesktopIcon_LegacyNameWithoutUmlaut_StillOpensIntro`).
- Testschrift: `ScreenshotSupport.LoadCosmosFontData` lädt die PSF jetzt über `GermanFont.Normalize` wie `CosmosGermanFont` im Kernel. Ohne das zeigten die Referenzbilder für Ä/Ö/Ü ein Rahmenzeichen (in der 16x32-Schrift liegt Ö auf 150, nicht auf 214); im Kernel war das schon richtig.
- Handbuch `docs/handbuch/BEDIENUNG.md`: zitierte Beschriftungen (Tastenkürzel, Übernehmen, Aushängen, Zurück, Rolle ändern, Löschen, Öffnen, Einfügen, Endgültig löschen, Ordner-Rückfrage) nachgezogen.
- Tests, die Beschriftungen vergleichen, mitgezogen (nur Erwartungswerte, keine Assert-Meldungstexte).

Dateien außerhalb des Kerns von G8, die Team Peter gerade ändert: `Graphics/Desktop.cs` (nur Beschriftungen, die Meldung „Energieaktion wurde nicht ausgeführt.“, `FindApplication`-Alias) und keine Änderung an `Apps/Settings/SettingsApp.cs`.

## Prüfungen (Stand 28694c1c9, frisch auf nuc)

- Hosttests aus sauberem Stand: `dotnet build ProjektZeh.Tests -c Release -warnaserror --no-incremental` 0 Warnungen, 0 Fehler; `dotnet test --no-build` 3630 bestanden, 0 fehlgeschlagen, 0 übersprungen.
- Nativer Bau (`cosmos build`, Werkzeuge 3.0.97-zehos.6-smp.23) auf 42f1573ce: erfolgreich (der Folgecommit ändert nur Tests).
- QEMU KVM `scripts/test-desktop-guest.py --accel kvm`: bestanden (Desktop nach 6 s, Anmeldung, Neuanmeldung, Ausschalten nach 51 s). Bildschirmfotos angesehen: Einführung („Startmenü“, „Kürzel“, „schließt“, „Schließen“, „Beim nächsten Anmelden“), Dateien („Öffnen“, „Löschen“, „Größe“, „Persönlich“, „Geräte“), Einstellungen („Auflösung“, „Tastenkürzel“) bei 1920x1080 mit der 16x32-Schrift, Ö/Ä/Ü korrekt.
- Recovery: `dotnet build ProjektZeh/ProjektZeh.csproj -c Release -p:ZehOSRecovery=true` erfolgreich (0 Warnungen); kein Recovery-ISO gebaut oder gestartet.
- `python3 scripts/check-doc-links.py`: alle Verweise gültig.

## Grenzen und offen

- Im Gast nicht angesehen: kleine 8x16-Schrift (niedrige Auflösung), Editor, Recovery-Setup-Assistent; VMware nicht geprüft.
- Unabhängiges Review durch einen zweiten Agenten ist noch nicht gelaufen (in diesem Lauf kein Agentenwerkzeug); vor dem Merge nachholen.
- Bewusst ASCII geblieben: `IInstallService.ContentText`/`GptBlockedReason` (auch Shell), alle `ResultErr`-Texte, Auftragsnamen; dadurch gemischte Zeilen wie „Testton fehlgeschlagen: Kein Audiogeraet gefunden“ möglich.

## Geänderte Referenzbilder (29, alle einzeln angesehen)

Neu: keine. Alle Bilder mit `ZEHOS_UPDATE_GOLDEN=1` je Testklasse getrennt erzeugt (DesktopE2ETests, SetupWizardTests, LoginScreenTests, DesktopSettingsTests, GoldenTests und alle übrigen Klassen mit `Golden.Check`); alle übrigen Referenzbilder behalten ihre Prüfsumme. Vorher/Nachher-Ausschnitte lagen beim Ansehen unter `/root/work/g8/cmp/`.

| Referenzbild | Was sich ändert (vorher → nachher) |
| --- | --- |
| `ProjektZeh.Tests/Golden/arbeitsflaeche-2.png` | Einstellungen, Seite Anzeige: Seitenleiste „Tastenkuerzel“ → „Tastenkürzel“; Hinweis „… nicht verfuegbar.“ → „… nicht verfügbar.“ Umbruch unverändert. |
| `ProjektZeh.Tests/Golden/editor-notiz.png` | Dateien-Knöpfe „Oeffnen“/„Loeschen“ → „Öffnen“/„Löschen“; Editor-Knopf „Oeffnen“ → „Öffnen“; Statuszeile „Strg+O: erneut oeffnen“ → „… öffnen“. |
| `ProjektZeh.Tests/Golden/einstellungen-anmeldebildschirm.png` | Seitenleiste „Tastenkürzel“; Hintergrundknopf „Duenen“ → „Dünen“ (schmaler, „Einfarbig“ rückt nach links); Widget „Begruessung“ → „Begrüßung“; Feldbeschriftung „Begrüßung (max. 80 Zeichen)“; Knopf „Uebernehmen“ → „Übernehmen“ (eine Glyphe schmaler, Eingabefeld entsprechend breiter). |
| `ProjektZeh.Tests/Golden/einstellungen-dunkel.png` | Personalisierung dunkel: Seitenleiste „Tastenkürzel“; Hintergrundknopf „Duenen“ → „Dünen“. |
| `ProjektZeh.Tests/Golden/einstellungen-hell.png` | wie einstellungen-dunkel im hellen Schema. |
| `ProjektZeh.Tests/Golden/einstellungen-konto.png` | Seitenleiste „Tastenkürzel“; Knöpfe „Kennwort aendern“/„Name aendern“ → „Kennwort ändern“/„Name ändern“. |
| `ProjektZeh.Tests/Golden/einstellungen-konto-kennwort.png` | Seitenleiste „Tastenkürzel“; Knopf „Zurueck“ → „Zurück“. |
| `ProjektZeh.Tests/Golden/einstellungen-konto-umbenennen.png` | Seitenleiste „Tastenkürzel“; Hinweis „… Entwuerfe gehen verloren.“ → „… Entwürfe …“; Knopf „Zurück“. |
| `ProjektZeh.Tests/Golden/einstellungen-kontrast.png` | Hoher Kontrast: Seitenleiste „Tastenkürzel“; Erklärtext „Schwarz, Weiss … fuer Fenster, Menues …“ → „Schwarz, Weiß … für Fenster, Menüs …“ (Zeilenumbruch verschiebt sich um wenige Zeichen). |
| `ProjektZeh.Tests/Golden/einstellungen-kuerzel.png` | Seitentitel und Seitenleiste „Tastenkürzel“; Liste „Startmenü öffnen“, „Kontextmenü der Kachel“, „Menü zu, sonst Textshell“, „Nächstes Fenster“. |
| `ProjektZeh.Tests/Golden/einstellungen-ton.png` | Seitenleiste „Tastenkürzel“; „Ausgabegeraet: hda“ → „Ausgabegerät: hda“; „Lautstaerke“ → „Lautstärke“. |
| `ProjektZeh.Tests/Golden/setup-800x600-2-license.png` | Setup, Hinweise: „Gewaehrleistung“, „fuer“ → „Gewährleistung“, „für“ (Umbruch angepasst); Knopf „< Zurueck“ → „< Zurück“. |
| `ProjektZeh.Tests/Golden/setup-800x600-3-disk.png` | Spaltenkopf „Groesse“ → „Größe“; Warnung „… werden geloescht.“ → „gelöscht“; Knopf „< Zurück“. |
| `ProjektZeh.Tests/Golden/setup-800x600-4-confirm.png` | Warnkasten „… unwiderruflich gelöscht.“; Kästchen „Alle Daten auf QEMU HARDDISK 0 löschen“ (Unterstrich der Fokusmarke eine Glyphe kürzer); Knopf „< Zurück“. |
| `ProjektZeh.Tests/Golden/setup-800x600-6-done.png` | „Im Bootmenue …“ → „Im Bootmenü …“. |
| `ProjektZeh.Tests/Golden/setup-800x600-7-error.png` | Titel „Setup ist auf einen Fehler gestossen“ → „gestoßen“; „Mit Zurueck kehren Sie … zurueck.“ → „Mit Zurück … zurück.“; Knopf „< Zurück“. |
| `ProjektZeh.Tests/Golden/setup-800x600-8-cancel.png` | Abbruchfrage „Moechten Sie …“ → „Möchten Sie …“. |
| `ProjektZeh.Tests/Golden/setup-1024x768-2-license.png` | wie 800x600-2 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1024x768-3-disk.png` | wie 800x600-3 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1024x768-4-confirm.png` | wie 800x600-4 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1024x768-6-done.png` | wie 800x600-6 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1024x768-7-error.png` | wie 800x600-7 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1024x768-8-cancel.png` | wie 800x600-8 in 1024x768. |
| `ProjektZeh.Tests/Golden/setup-1920x1080-2-license.png` | wie 800x600-2 in 1920x1080 (mehr Text sichtbar: zusätzlich „über UEFI“, „unterstützt“). |
| `ProjektZeh.Tests/Golden/setup-1920x1080-3-disk.png` | wie 800x600-3 in 1920x1080. |
| `ProjektZeh.Tests/Golden/setup-1920x1080-4-confirm.png` | wie 800x600-4 in 1920x1080. |
| `ProjektZeh.Tests/Golden/setup-1920x1080-6-done.png` | wie 800x600-6 in 1920x1080. |
| `ProjektZeh.Tests/Golden/setup-1920x1080-7-error.png` | wie 800x600-7 in 1920x1080. |
| `ProjektZeh.Tests/Golden/setup-1920x1080-8-cancel.png` | wie 800x600-8 in 1920x1080. |

## Geänderte Texte (Quelltext-Literale, Vorher → Nachher, je Paar einmal)

| Datei | Vorher | Nachher |
| --- | --- | --- |
| `Apps/FileManager/FileManagerApp.Create.cs` | `Kein Eintrag ausgewaehlt.` | `Kein Eintrag ausgewählt.` |
| `Apps/FileManager/FileManagerApp.Create.cs` | ` \| {n.Value} Eintraege` | ` \| {n.Value} Einträge` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Zaehle {title} ... (Esc bricht ab)` | `Zähle {title} ... (Esc bricht ab)` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `\"{title}\" wirklich loeschen? Erneut Loeschen waehlen.` | `\"{title}\" wirklich löschen? Erneut Löschen wählen.` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Der Papierkorb laesst sich nicht als Ordner loeschen; dafuer \"Papierkorb leeren\" waehlen.` | `Der Papierkorb lässt sich nicht als Ordner löschen; dafür \"Papierkorb leeren\" wählen.` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Ordner {title} mit {counted.Value} Eintraegen endgueltig loeschen? Das laesst sich nicht rueckgaengig machen.` | `Ordner {title} mit {counted.Value} Einträgen endgültig löschen? Das lässt sich nicht rückgängig machen.` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Ordner loeschen` | `Ordner löschen` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Loeschen` | `Löschen` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Loesche {title} ...` | `Lösche {title} ...` |
| `Apps/FileManager/FileManagerApp.Delete.cs` | `Geloescht: {title} mit {deleted.Value - 1} Eintraegen` | `Gelöscht: {title} mit {deleted.Value - 1} Einträgen` |
| `Apps/FileManager/FileManagerApp.Image.cs` | `Bild zu gross (Grenze {DesktopPreferences.MaximumImageBytes / (1024 * 1024)} MiB).` | `Bild zu groß (Grenze {DesktopPreferences.MaximumImageBytes / (1024 * 1024)} MiB).` |
| `Apps/FileManager/FileManagerApp.Shortcuts.cs` | `Einfuegen` | `Einfügen` |
| `Apps/FileManager/FileManagerApp.Shortcuts.cs` | `Sortieren: Groesse` | `Sortieren: Größe` |
| `Apps/FileManager/FileManagerApp.Shortcuts.cs` | ` (Strg+V fuegt ein)` | ` (Strg+V fügt ein)` |
| `Apps/FileManager/FileManagerApp.Shortcuts.cs` | `Nichts zum Einfuegen.` | `Nichts zum Einfügen.` |
| `Apps/FileManager/FileManagerApp.Shortcuts.cs` | `Eingefuegt: ` | `Eingefügt: ` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `Der Index des Papierkorbs laesst sich nicht loeschen.` | `Der Index des Papierkorbs lässt sich nicht löschen.` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `{Trash.NotStorableMessage} \"{title}\" endgueltig loeschen? Erneut Loeschen waehlen.` | `{Trash.NotStorableMessage} \"{title}\" endgültig löschen? Erneut Löschen wählen.` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `Endgueltig loeschen` | `Endgültig löschen` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `\"{title}\" wird endgueltig geloescht und laesst sich nicht wiederherstellen.` | `\"{title}\" wird endgültig gelöscht und lässt sich nicht wiederherstellen.` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `Endgueltig geloescht: ` | `Endgültig gelöscht: ` |
| `Apps/FileManager/FileManagerApp.Trash.cs` | `{entries.Length} Dateien werden endgueltig geloescht.` | `{entries.Length} Dateien werden endgültig gelöscht.` |
| `Apps/FileManager/FileManagerApp.cs` | `Oeffnen` | `Öffnen` |
| `Apps/FileManager/FileManagerApp.cs` | `Persoenlich` | `Persönlich` |
| `Apps/FileManager/FileManagerApp.cs` | `Geraete (/dev)` | `Geräte (/dev)` |
| `Apps/FileManager/FileManagerApp.cs` | `Geloescht` | `Gelöscht` |
| `Apps/FileManager/FileManagerApp.cs` | `Groesse` | `Größe` |
| `Apps/FileManager/FileManagerApp.cs` | `Kein weiteres Fenster moeglich.` | `Kein weiteres Fenster möglich.` |
| `Apps/FileManager/FileManagerApp.cs` | `Eine Textdatei auswaehlen.` | `Eine Textdatei auswählen.` |
| `Apps/FileManager/FileManagerApp.cs` | `Im Papierkorb nur Wiederherstellen oder Loeschen (Rechtsklick).` | `Im Papierkorb nur Wiederherstellen oder Löschen (Rechtsklick).` |
| `Apps/FileManager/FileManagerApp.cs` | `Eine Datei zum Umbenennen auswaehlen.` | `Eine Datei zum Umbenennen auswählen.` |
| `Apps/FileManager/FileManagerApp.cs` | `Neuer Name, Enter uebernimmt, erneuter Klick bricht ab.` | `Neuer Name, Enter übernimmt, erneuter Klick bricht ab.` |
| `Apps/FileManager/FileManagerApp.cs` | `Ungueltiger Name.` | `Ungültiger Name.` |
| `Apps/FileManager/FileManagerApp.cs` | `\"{Path.GetFileName(entry.Path)}\" wirklich loeschen? Erneut Loeschen waehlen.` | `\"{Path.GetFileName(entry.Path)}\" wirklich löschen? Erneut Löschen wählen.` |
| `Apps/FileManager/FileManagerApp.cs` | `Geloescht: ` | `Gelöscht: ` |
| `Apps/FileManager/FilePicker.cs` | `Datei oeffnen` | `Datei öffnen` |
| `Apps/FileManager/FilePicker.cs` | `Datei oeffnen (` | `Datei öffnen (` |
| `Apps/FileManager/FilePicker.cs` | `Keine passenden Eintraege.` | `Keine passenden Einträge.` |
| `Apps/Intro/IntroApp.cs` | `Startmenue: Kachel links in der Leiste, Alt+F1 oder die Win-Taste allein. Dort starten Sie Programme, suchen und schalten aus.\n\n` | `Startmenü: Kachel links in der Leiste, Alt+F1 oder die Win-Taste allein. Dort starten Sie Programme, suchen und schalten aus.\n\n` |
| `Apps/Intro/IntroApp.cs` | `Kuerzel: Win+E Dateien, Win+D Desktop zeigen, Win+I Einstellungen, Win+Pfeile Fenster andocken, maximieren oder minimieren; Alt+Tab wechselt das Fenster.\n\n` | `Kürzel: Win+E Dateien, Win+D Desktop zeigen, Win+I Einstellungen, Win+Pfeile Fenster andocken, maximieren oder minimieren; Alt+Tab wechselt das Fenster.\n\n` |
| `Apps/Intro/IntroApp.cs` | `Arbeitsflaechen: Strg+Alt+Links/Rechts oder Strg+Alt+1 bis 4; mit Umschalt wandert das Fenster mit.\n\n` | `Arbeitsflächen: Strg+Alt+Links/Rechts oder Strg+Alt+1 bis 4; mit Umschalt wandert das Fenster mit.\n\n` |
| `Apps/Intro/IntroApp.cs` | `Textshell: F4 wechselt zwischen Desktop und Textshell, Esc schliesst erst Menues und geht dann zur Textshell.\n\n` | `Textshell: F4 wechselt zwischen Desktop und Textshell, Esc schließt erst Menüs und geht dann zur Textshell.\n\n` |
| `Apps/Intro/IntroApp.cs` | `Alle Tastenkuerzel stehen in den Einstellungen unter \"Tastenkuerzel\".` | `Alle Tastenkürzel stehen in den Einstellungen unter \"Tastenkürzel\".` |
| `Apps/Intro/IntroApp.cs` | `Beim naechsten Anmelden wieder zeigen` | `Beim nächsten Anmelden wieder zeigen` |
| `Apps/Intro/IntroApp.cs` | `Schliessen` | `Schließen` |
| `Apps/Packages/PackageManagerApp.cs` | `Verfuegbar` | `Verfügbar` |
| `Apps/Packages/PackageManagerApp.cs` | `Keine Pakete verfuegbar.` | `Keine Pakete verfügbar.` |
| `Apps/Packages/PackageManagerApp.cs` | `Zuerst ein Paket waehlen.` | `Zuerst ein Paket wählen.` |
| `Apps/Packages/PackageManagerApp.cs` | `Auftrag laeuft` | `Auftrag läuft` |
| `Apps/Packages/PackageManagerApp.cs` | `Ein Paketauftrag laeuft gerade. Abbrechen und das Fenster schliessen?` | `Ein Paketauftrag läuft gerade. Abbrechen und das Fenster schließen?` |
| `Apps/Pong/PongApp.cs` | `Fuer Spiel aktivieren` | `Für Spiel aktivieren` |
| `Apps/Settings/Pages/AccessibilityPage.cs` | `Schwarz, Weiss und reine Signalfarben fuer Fenster, Menues und Taskleiste. Farbschema und Akzentfarbe ` | `Schwarz, Weiß und reine Signalfarben für Fenster, Menüs und Taskleiste. Farbschema und Akzentfarbe ` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Uebernehmen` | `Übernehmen` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Zuruecknehmen` | `Zurücknehmen` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Anzeigeinformationen sind in dieser Umgebung nicht verfuegbar.` | `Anzeigeinformationen sind in dieser Umgebung nicht verfügbar.` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Aufloesung` | `Auflösung` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Der Anzeigetreiber meldet nur diese Aufloesung und kann sie nicht zur Laufzeit wechseln.` | `Der Anzeigetreiber meldet nur diese Auflösung und kann sie nicht zur Laufzeit wechseln.` |
| `Apps/Settings/Pages/DisplayPage.cs` | ` - Bestaetigung ausstehend` | ` - Bestätigung ausstehend` |
| `Apps/Settings/Pages/DisplayPage.cs` | `Ohne Bestaetigung Rueckkehr in {display.SecondsLeft(clock())} s` | `Ohne Bestätigung Rückkehr in {display.SecondsLeft(clock())} s` |
| `Apps/Settings/Pages/KontoPage.cs` | `Kennwort aendern` | `Kennwort ändern` |
| `Apps/Settings/Pages/KontoPage.cs` | `Name aendern` | `Name ändern` |
| `Apps/Settings/Pages/KontoPage.cs` | `Zurueck` | `Zurück` |
| `Apps/Settings/Pages/KontoPage.cs` | `Die Kennwoerter stimmen nicht ueberein.` | `Die Kennwörter stimmen nicht überein.` |
| `Apps/Settings/Pages/KontoPage.cs` | `Kennwort wird geaendert ...` | `Kennwort wird geändert ...` |
| `Apps/Settings/Pages/KontoPage.cs` | `Kennwort geaendert.` | `Kennwort geändert.` |
| `Apps/Settings/Pages/KontoPage.cs` | `Konto wird in \"{newName.Text}\" umbenannt. Sie werden abgemeldet; ungespeicherte Entwuerfe gehen verloren.` | `Konto wird in \"{newName.Text}\" umbenannt. Sie werden abgemeldet; ungespeicherte Entwürfe gehen verloren.` |
| `Apps/Settings/Pages/LoginPage.cs` | `Begruessung (max. 80 Zeichen)` | `Begrüßung (max. 80 Zeichen)` |
| `Apps/Settings/Pages/NetworkPage.cs` | `Nur Administratoren aendern das Netzwerk.` | `Nur Administratoren ändern das Netzwerk.` |
| `Apps/Settings/Pages/NetworkPage.cs` | `DHCP laeuft ...` | `DHCP läuft ...` |
| `Apps/Settings/Pages/NetworkPage.cs` | `Uebernommen.` | `Übernommen.` |
| `Apps/Settings/Pages/ShortcutsPage.cs` | `Tastenkuerzel` | `Tastenkürzel` |
| `Apps/Settings/Pages/SoundPage.cs` | `Ausgabegeraet: ` | `Ausgabegerät: ` |
| `Apps/Settings/Pages/SoundPage.cs` | `Kein Audiogeraet gefunden` | `Kein Audiogerät gefunden` |
| `Apps/Settings/Pages/SoundPage.cs` | `Lautstaerke` | `Lautstärke` |
| `Apps/Settings/Pages/StoragePage.cs` | `Aushaengen` | `Aushängen` |
| `Apps/Settings/Pages/StoragePage.cs` | `Zuerst ein Laufwerk waehlen.` | `Zuerst ein Laufwerk wählen.` |
| `Apps/Settings/Pages/StoragePage.cs` | `Ausgehaengt.` | `Ausgehängt.` |
| `Apps/Settings/Pages/TimePage.cs` | `Zeitserver ungueltig (1 bis 253 Zeichen: Buchstaben, Ziffern, '.', '-').` | `Zeitserver ungültig (1 bis 253 Zeichen: Buchstaben, Ziffern, '.', '-').` |
| `Apps/Settings/Pages/UpdatesPage.cs` | `Update {found.Version} verfuegbar ({found.Size} Bytes).` | `Update {found.Version} verfügbar ({found.Size} Bytes).` |
| `Apps/Settings/Pages/UpdatesPage.cs` | `Kernel {found.Version} installieren? Die vorherige Version bleibt im Bootmenue.` | `Kernel {found.Version} installieren? Die vorherige Version bleibt im Bootmenü.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Rolle aendern` | `Rolle ändern` |
| `Apps/Settings/Pages/UsersPage.cs` | `Kontoverwaltung nicht verfuegbar.` | `Kontoverwaltung nicht verfügbar.` |
| `Apps/Settings/Pages/UsersPage.cs` | `user: Zugriff verweigert, nur fuer Administratoren.` | `user: Zugriff verweigert, nur für Administratoren.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Ungueltiger Name: 1 bis 32 Zeichen, nur a-z, A-Z, 0-9, _ und -.` | `Ungültiger Name: 1 bis 32 Zeichen, nur a-z, A-Z, 0-9, _ und -.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Hoechstens 32 Konten.` | `Höchstens 32 Konten.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Kennwortdienst nicht verfuegbar.` | `Kennwortdienst nicht verfügbar.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Konto loeschen` | `Konto löschen` |
| `Apps/Settings/Pages/UsersPage.cs` | `Konto \"{target.Name}\" loeschen? Es wird abgemeldet; seine Dateien gehen an Sie.` | `Konto \"{target.Name}\" löschen? Es wird abgemeldet; seine Dateien gehen an Sie.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Konto geloescht.` | `Konto gelöscht.` |
| `Apps/Settings/Pages/UsersPage.cs` | `Rolle geaendert.` | `Rolle geändert.` |
| `Apps/Settings/ShortcutList.cs` | `Startmenue oeffnen` | `Startmenü öffnen` |
| `Apps/Settings/ShortcutList.cs` | `Kontextmenue der Kachel` | `Kontextmenü der Kachel` |
| `Apps/Settings/ShortcutList.cs` | `Menue zu, sonst Textshell` | `Menü zu, sonst Textshell` |
| `Apps/Settings/ShortcutList.cs` | `Naechstes Fenster` | `Nächstes Fenster` |
| `Apps/Settings/ShortcutList.cs` | `Arbeitsflaechen` | `Arbeitsflächen` |
| `Apps/Settings/ShortcutList.cs` | `Vorherige / naechste` | `Vorherige / nächste` |
| `Apps/Settings/ShortcutList.cs` | `Arbeitsflaeche direkt waehlen` | `Arbeitsfläche direkt wählen` |
| `Apps/Settings/ShortcutList.cs` | `Naechster / vorheriger Tab` | `Nächster / vorheriger Tab` |
| `Apps/Settings/ShortcutList.cs` | `Aktive Ansicht schliessen` | `Aktive Ansicht schließen` |
| `Apps/Settings/ShortcutList.cs` | `Kopieren / Einfuegen` | `Kopieren / Einfügen` |
| `Apps/Settings/ShortcutList.cs` | `Verlauf rueckwaerts suchen` | `Verlauf rückwärts suchen` |
| `Apps/Settings/ShortcutList.cs` | `Ordner oder Datei oeffnen` | `Ordner oder Datei öffnen` |
| `Apps/Settings/ShortcutList.cs` | `Ruecktaste` | `Rücktaste` |
| `Apps/Settings/ShortcutList.cs` | `Eine Ebene hoeher` | `Eine Ebene höher` |
| `Apps/Settings/ShortcutList.cs` | `In den Papierkorb (sonst zweimal bestaetigen)` | `In den Papierkorb (sonst zweimal bestätigen)` |
| `Apps/Settings/ShortcutList.cs` | `Kopieren / Ausschneiden / Einfuegen` | `Kopieren / Ausschneiden / Einfügen` |
| `Apps/Settings/ShortcutList.cs` | `Menue der Liste` | `Menü der Liste` |
| `Apps/Settings/ShortcutList.cs` | `Suchen (Enter weiter, Umschalt+Enter zurueck)` | `Suchen (Enter weiter, Umschalt+Enter zurück)` |
| `Apps/Settings/ShortcutList.cs` | `Rueckgaengig / Wiederholen` | `Rückgängig / Wiederholen` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Schliessen fragt die Anwendung; ungespeicherte Inhalte bleiben geschuetzt.` | `Schließen fragt die Anwendung; ungespeicherte Inhalte bleiben geschützt.` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Schliessen...` | `Schließen...` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Uebersicht` | `Übersicht` |
| `Apps/TaskManager/TaskManagerApp.cs` | `geoeffnet` | `geöffnet` |
| `Apps/TaskManager/TaskManagerApp.cs` | `physisch nicht verfuegbar` | `physisch nicht verfügbar` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Bildrate (bei Aenderung)` | `Bildrate (bei Änderung)` |
| `Apps/TaskManager/TaskManagerApp.cs` | `laengstes Bild {desktopMetrics.MaximumFrameMilliseconds} ms` | `längstes Bild {desktopMetrics.MaximumFrameMilliseconds} ms` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Schliessanfrage gesendet; Rueckfragen in der Anwendung beantworten.` | `Schließanfrage gesendet; Rückfragen in der Anwendung beantworten.` |
| `Apps/TaskManager/TaskManagerApp.cs` | `Systemuebersicht` | `Systemübersicht` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Uebereinander      Ctrl+Shift+H` | `Übereinander       Ctrl+Shift+H` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Naechste Ansicht   Ctrl+Shift+N` | `Nächste Ansicht    Ctrl+Shift+N` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Ansicht schliessen Ctrl+Shift+W` | `Ansicht schließen  Ctrl+Shift+W` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Einfuegen          Ctrl+Shift+V` | `Einfügen           Ctrl+Shift+V` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Alles auswaehlen` | `Alles auswählen` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Schrift groesser   Ctrl++` | `Schrift größer     Ctrl++` |
| `Apps/Terminal/TerminalWorkspaceApp.cs` | `Zu wenig Platz oder bereits vier Ansichten. Fenster vergroessern.` | `Zu wenig Platz oder bereits vier Ansichten. Fenster vergrößern.` |
| `Apps/TextEditor/TextEditorApp.cs` | `Strg+O: oeffnen \| Strg+S: speichern \| Tab: Fokus` | `Strg+O: öffnen \| Strg+S: speichern \| Tab: Fokus` |
| `Apps/TextEditor/TextEditorApp.cs` | `Ungespeichert: zuerst speichern oder Fenster schliessen.` | `Ungespeichert: zuerst speichern oder Fenster schließen.` |
| `Apps/TextEditor/TextEditorApp.cs` | `Oeffne ...` | `Öffne ...` |
| `Apps/TextEditor/TextEditorApp.cs` | `Datei geoeffnet. Strg+S: speichern` | `Datei geöffnet. Strg+S: speichern` |
| `Apps/TextEditor/TextEditorApp.cs` | `Speichern laeuft noch ...` | `Speichern läuft noch ...` |
| `Apps/TextEditor/TextEditorApp.cs` | `Oeffnen laeuft noch ...` | `Öffnen läuft noch ...` |
| `Apps/TextEditor/TextEditorApp.cs` | `Gespeichert; neuere Aenderungen noch nicht. Strg+S: speichern` | `Gespeichert; neuere Änderungen noch nicht. Strg+S: speichern` |
| `Apps/TextEditor/TextEditorApp.cs` | `Gespeichert. Strg+O: erneut oeffnen` | `Gespeichert. Strg+O: erneut öffnen` |
| `Apps/TextEditor/TextEditorApp.cs` | `Speichere ... Das Fenster schliesst danach.` | `Speichere ... Das Fenster schließt danach.` |
| `Apps/TextEditor/TextEditorApp.cs` | `Ungespeicherte Aenderungen` | `Ungespeicherte Änderungen` |
| `Apps/TextEditor/TextEditorApp.cs` | `Enter: weiter \| Umschalt+Enter: zurueck \| Esc: schliessen` | `Enter: weiter \| Umschalt+Enter: zurück \| Esc: schließen` |
| `Graphics/CoinPanel.cs` | `Die Muenze faellt ...` | `Die Münze fällt ...` |
| `Graphics/Desktop.Context.cs` | `Hintergrund aendern` | `Hintergrund ändern` |
| `Graphics/Desktop.Context.cs` | `Terminal oeffnen` | `Terminal öffnen` |
| `Graphics/Desktop.Intro.cs` | `Einfuehrung` | `Einführung` |
| `Graphics/Desktop.cs` | `Es laeuft bereits eine Paket-App; zuerst beenden.` | `Es läuft bereits eine Paket-App; zuerst beenden.` |
| `Graphics/Desktop.cs` | `Es sind schon acht Fenster offen. Bitte zuerst eines schliessen.` | `Es sind schon acht Fenster offen. Bitte zuerst eines schließen.` |
| `Graphics/Desktop.cs` | `Der Bildschirm ist fuer weitere Fenster zu klein.` | `Der Bildschirm ist für weitere Fenster zu klein.` |
| `Graphics/Desktop.cs` | `Kein freier Platz fuer weitere Desktopsymbole.` | `Kein freier Platz für weitere Desktopsymbole.` |
| `Graphics/Desktop.cs` | `Energieaktion wurde nicht ausgefuehrt.` | `Energieaktion wurde nicht ausgeführt.` |
| `Graphics/Desktop.cs` | `Kein Platz fuer ein weiteres Fenster.` | `Kein Platz für ein weiteres Fenster.` |
| `Graphics/Desktop.cs` | `Lautstaerke ` | `Lautstärke ` |
| `Graphics/DesktopSettings.cs` | `Eigenes Hintergrundbild fehlt oder ist ungueltig; Standardbild aktiv.` | `Eigenes Hintergrundbild fehlt oder ist ungültig; Standardbild aktiv.` |
| `Graphics/DesktopSettings.cs` | `Bild nicht uebernommen: ` | `Bild nicht übernommen: ` |
| `Graphics/DesktopSettings.cs` | `Nur fuer diese Sitzung: Speichern fehlgeschlagen (Datenlaufwerk eingebunden?).` | `Nur für diese Sitzung: Speichern fehlgeschlagen (Datenlaufwerk eingebunden?).` |
| `Graphics/DisplaySettings.cs` | `Anzeige innerhalb von 15 Sekunden bestaetigen` | `Anzeige innerhalb von 15 Sekunden bestätigen` |
| `Graphics/DisplaySettings.cs` | `Anzeige bestaetigt` | `Anzeige bestätigt` |
| `Graphics/DisplaySettings.cs` | `Vorherige Aufloesung wiederhergestellt` | `Vorherige Auflösung wiederhergestellt` |
| `Graphics/DisplaySettings.cs` | `Rueckkehr fehlgeschlagen: ` | `Rückkehr fehlgeschlagen: ` |
| `Graphics/LoginScreen.cs` | `Muenzwurf` | `Münzwurf` |
| `Graphics/LoginScreen.cs` | `Kennwort wird geprueft ...` | `Kennwort wird geprüft ...` |
| `Graphics/LoginWidgets/GreetingWidget.cs` | `Begruessung` | `Begrüßung` |
| `Graphics/WallpaperImage.cs` | `Duenen` | `Dünen` |
| `Installer/SetupWizard.cs` | `ZehOS ist ein Lern- und Experimentierprojekt. Es wird ohne jede Gewaehrleistung bereitgestellt ` | `ZehOS ist ein Lern- und Experimentierprojekt. Es wird ohne jede Gewährleistung bereitgestellt ` |
| `Installer/SetupWizard.cs` | `und ist nicht fuer den produktiven Einsatz bestimmt.\n\n` | `und ist nicht für den produktiven Einsatz bestimmt.\n\n` |
| `Installer/SetupWizard.cs` | `Die Installation legt auf der gewaehlten Zielplatte eine neue Partitionstabelle mit einer einzigen ` | `Die Installation legt auf der gewählten Zielplatte eine neue Partitionstabelle mit einer einzigen ` |
| `Installer/SetupWizard.cs` | `ZehOS startet nur ueber UEFI. Ein Start ueber BIOS wird nicht unterstuetzt.\n\n` | `ZehOS startet nur über UEFI. Ein Start über BIOS wird nicht unterstützt.\n\n` |
| `Installer/SetupWizard.cs` | `Sichern Sie vorher alle wichtigen Daten. Verwenden Sie nach Moeglichkeit eine virtuelle Maschine ` | `Sichern Sie vorher alle wichtigen Daten. Verwenden Sie nach Möglichkeit eine virtuelle Maschine ` |
| `Installer/SetupWizard.cs` | `Mit der Installation bestaetigen Sie, dass Sie diese Hinweise gelesen haben und ZehOS auf eigenes ` | `Mit der Installation bestätigen Sie, dass Sie diese Hinweise gelesen haben und ZehOS auf eigenes ` |
| `Installer/SetupWizard.cs` | `< Zurueck` | `< Zurück` |
| `Installer/SetupWizard.cs` | `Moechten Sie Setup wirklich abbrechen? ZehOS wird nicht installiert und der Computer wird neu gestartet.` | `Möchten Sie Setup wirklich abbrechen? ZehOS wird nicht installiert und der Computer wird neu gestartet.` |
| `Installer/SetupWizard.cs` | `Alle Daten auf {target.Name} loeschen` | `Alle Daten auf {target.Name} löschen` |
| `Installer/SetupWizard.cs` | `Keine geeignete Platte gefunden. Schliessen Sie eine Platte an und waehlen Sie Aktualisieren.` | `Keine geeignete Platte gefunden. Schließen Sie eine Platte an und wählen Sie Aktualisieren.` |
| `Installer/SetupWizard.cs` | `{Capitalize(selected.ContentText)} vorhanden. Alle Daten auf dieser Platte werden geloescht.` | `{Capitalize(selected.ContentText)} vorhanden. Alle Daten auf dieser Platte werden gelöscht.` |
| `Installer/SetupWizard.cs` | `Die Platte ist leer. Es werden keine vorhandenen Daten geloescht.` | `Die Platte ist leer. Es werden keine vorhandenen Daten gelöscht.` |
| `Installer/SetupWizard.cs` | `{Capitalize(target.ContentText)} vorhanden. Alle Daten darauf, auch ein installiertes ZehOS, werden unwiderruflich geloescht.` | `{Capitalize(target.ContentText)} vorhanden. Alle Daten darauf, auch ein installiertes ZehOS, werden unwiderruflich gelöscht.` |
| `Installer/SetupWizard.cs` | `Die Platte wird fuer GPT neu eingeteilt; alle Daten darauf werden unwiderruflich geloescht.` | `Die Platte wird für GPT neu eingeteilt; alle Daten darauf werden unwiderruflich gelöscht.` |
| `Installer/SetupWizard.cs` | `GPT mit ext2-Root nicht moeglich: {reason}` | `GPT mit ext2-Root nicht möglich: {reason}` |
| `Installer/SetupWizard.cs` | `ZehOS {service.ProductVersion} wurde auf {target?.Name} installiert.\n\nEntfernen Sie das Installationsmedium und starten Sie den Computer neu. Im Bootmenue erscheint der Eintrag ZehOS.` | `ZehOS {service.ProductVersion} wurde auf {target?.Name} installiert.\n\nEntfernen Sie das Installationsmedium und starten Sie den Computer neu. Im Bootmenü erscheint der Eintrag ZehOS.` |
| `Installer/SetupWizard.cs` | `Setup ist auf einen Fehler gestossen` | `Setup ist auf einen Fehler gestoßen` |
| `Installer/SetupWizard.cs` | `Mit Zurueck kehren Sie zum vorherigen Schritt zurueck.` | `Mit Zurück kehren Sie zum vorherigen Schritt zurück.` |
| `UI/UiControl.cs` | `Tuerkis` | `Türkis` |

🤖 Generated with [Claude Code](https://claude.com/claude-code)
