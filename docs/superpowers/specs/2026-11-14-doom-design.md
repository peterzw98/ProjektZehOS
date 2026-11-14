# Entwurf: Etappe 9 – Doom als Opt-in-Anwendung

Stand: 14. November 2026. Grundlage: [ROADMAP.md](../../../ROADMAP.md) Etappe 9 und [DOOM_FEASIBILITY.md](../../DOOM_FEASIBILITY.md).

## Absicht

Doom soll als Fensteranwendung im ZehOS-Desktop laufen: ein Level mit Tastatur spielbar, ohne Sound, und Doom muss sich beenden lassen, ohne ZehOS neu zu starten. Der Desktop bleibt währenddessen bedienbar. Damit wird belegt, dass ein größeres fremdes C#-Programm mit Softwaregrafik, Dateizugriff und eigenem Spieltakt im Cosmos-Kernel läuft.

## Ziele

- Opt-in-Build `-p:ZehOSDoom=true -p:ManagedDoomSource=<Pfad>` bindet die unveränderten Managed-Doom-Quellen am Commit `9365696eb44326a3aab72c4bab217f7db8a87c96` ein (ohne `src/Silk/`).
- Neue Desktopanwendung „Doom“ (nur im Opt-in-Build im Programmmenü) mit ZehOS-Adaptern für Bild, Tastatur, Zeit und Nullaudio.
- IWAD aus dem eingebundenen Datenlaufwerk, festgelegter Pfad; fehlendes oder fehlerhaftes WAD ergibt eine verständliche Meldung im Fenster.
- Spieltakt 35 Hz unabhängig von der Zeichenrate; Bewegung, Drehen, Schießen, Benutzen, Waffenwahl und Menü per Tastatur.
- Wiederholtes Starten und Beenden ohne Neustart; Speicher, Bildzeit und Desktop-Reaktion über mehrere Minuten beobachtet und dokumentiert.

## Nicht-Ziele

- Sound und Musik (Upstream `NullSound`/`NullMusic`).
- Maussteuerung im Spiel; damit entfällt eine exklusive Mausaufnahme und deren Freigabetaste (9.5 bleibt so erfüllt).
- Spielstände, Demos, Konfigurationsdatei, DeHackEd- und PWAD-Unterstützung. Werden sie im Spiel ausgelöst und scheitern, darf das nur Doom beenden, nicht den Desktop.
- Laden im Hintergrund. Das synchrone Laden blockiert die kooperative Schleife einige Sekunden; das wird gemessen und dokumentiert.
- Doom im normalen Build, in der CI oder in Release-ISOs; Weitergabe von WAD-Dateien.
- Änderungen an den Upstream-Quellen (Weg A). Siehe „Ausweichweg“.

## Anti-Ziele

- Doom-Fehler (Ausnahme beim Laden oder im Spiel) beenden den Desktop oder die Textshell.
- Esc verliert seine Rolle als Rückweg zur Textshell; F4 wird abgefangen.
- Normaler Build, Hosttests oder Recovery-Build ändern sich durch Doom (außer neuen, plattformunabhängigen Adaptertests).
- Pro Bild werden neue Vollbildpuffer angelegt.

## Randbedingungen

- Cosmos Gen3 3.0.94, .NET 10, NativeAOT. Hostbuild der Upstream-Quellen ist geprüft, Cosmos-Build nicht.
- Kooperative Ereignisschleife (`InteractiveSession`): `IApplication.Update(ms)` und `Draw(...)` laufen im Hauptpfad. Animation läuft nur, solange `Desktop.NeedsAnimation` wahr ist (bisher nur für Pong).
- Esc im Desktop schließt das Menü oder wechselt zur Textshell (`InteractiveSession.cs:50`); F4 wechselt immer. Beides bleibt unverändert.
- Managed Doom liest WAD-Dateien selbst per `FileStream` mit Seek und hält sie bis `Dispose` offen. `FileStream` wird in `FileService` bereits unter Cosmos verwendet.
- Mit `-iwad <Pfad>` umgeht `ConfigUtilities.GetWadPaths` die Suche über `Process.MainModule`. Speicherstände und Konfiguration rufen weiterhin `GetExeDirectory()` auf.
- `Renderer.Render(Doom, byte[], Fixed)` schreibt 320×200 (oder 640×400) RGBA-Pixel spaltenweise.
- Lizenz: Managed Doom GPLv2+. Die ZehOS-Adapter übernehmen Logik aus `SilkUserInput`/`SilkDoom` und liegen deshalb mit GPL-Hinweis in einem eigenen Ordner, der nur im Opt-in-Build kompiliert wird. Freedoom steht unter BSD.

## Ansätze

| | Weg | Abwägung |
| --- | --- | --- |
| **A (gewählt)** | Upstream unverändert per externem Quellpfad, nur ZehOS-Adapter | Klarste Herkunft und Lizenz, Update = neuer Commit. Risiko: einzelne Upstream-Aufrufe scheitern unter Cosmos. |
| B | Upstream plus Patchdatei im Repo, beim Build angewendet | Volle Kontrolle (Rechteprüfung, Logging), aber Pflegeaufwand und Patchschritt im Build. |
| C | Eigener Fork | Zweites Repository ohne Vorteil gegenüber B. |

Gewählt vom Nutzer: **A**. Auslieferung nur als **Opt-in-Build** (vom Nutzer entschieden).

**Ausweichweg:** Scheitert ein Upstream-Aufruf nachweislich im Gast (z. B. `Console`, `FileStream`, `Stopwatch`), wird zuerst eine Lösung auf ZehOS-Seite gesucht. Erst wenn keine besteht, wird für genau diese Stelle Weg B mit einer minimalen Patchdatei vorgeschlagen, nach Rücksprache.

## Entscheidungen

### Vom Nutzer

- Opt-in-Build statt normaler Kernel.
- Weg A.
- Direktes Öffnen der WAD durch Upstream nach der ZehOS-Rechteprüfung wird als dokumentierte Grenze akzeptiert.

### Vom Entwickler (korrigierbar)

- **Ordner:** GPL-Adapter in `ProjektZeh/Apps/Doom/ManagedDoom/` mit `COPYING`-Hinweis (GPLv2+), nur bei `ZehOSDoom=true` kompiliert, sonst per `Compile Remove` ausgeschlossen. Eigenständige Hilfslogik in `ProjektZeh/Apps/Doom/Host/`. Konstante `ZEHOS_DOOM` für die Desktopregistrierung.
- **Build-Absicherung:** Fehlt `ManagedDoomSource` oder `ManagedDoom/src/Doom/Doom.cs`, bricht der Build wie bei der Probe mit Hinweis ab. Der Quellcommit wird nicht automatisch geprüft, aber dokumentiert.
- **WAD:** Freedoom Phase 1 (`freedoom1.wad`), vom Nutzer selbst auf eine Kopie des Datenimages kopiert; im Gast unter `/data/doom/freedoom1.wad` (Datenlaufwerk ist unter `/data` eingebunden). Von außen kopierte Dateien haben keinen Rechteeintrag und werden von `FileAccessControl` abgelehnt; ein Administrator übernimmt Ordner und Datei einmalig mit dem vorhandenen `security adopt` und gibt sie bei Bedarf per `grant ... r` frei. Die Anleitung nennt diese Schritte.
- **Rechteprüfung:** Vor dem Start prüft die App über `FileService` mit der Sitzung des Desktops Existenz und Leserecht (`ReadBytes` ist ungeeignet, weil es die ganze Datei liest; verwendet wird die vorhandene Prüfung für Lesezugriff). Danach öffnet Upstream die Datei selbst per `FileStream` und umgeht damit die zentrale Prüfung; zwischen Prüfung und Öffnen gibt es keine Konsistenzgarantie. **Vom Nutzer entschieden:** Diese Umgehung wird als bekannte Grenze akzeptiert und in README/DOOM-Dokumentation genannt, weil ohne Prozessisolation (Roadmap 12.5) ohnehin jeder Kernelcode die Prüfungen umgehen kann. Ein Patch des `Wad`-Zugriffs ist nicht vorgesehen.
- **Konfiguration:** `new Config()` ohne Datei; ausdrücklich `video_highresolution = false` und `video_fpsscale = 1` setzen (Upstream-Standard ist 640×400 und doppelte Bildrate), Tastenbelegung bleibt Upstream-Standard.
- **Bild:** Eigener `IVideo`-Adapter auf Basis von Upstream `Renderer`, 320×200, ein einmalig angelegter Byte- und Int-Puffer. Umrechnung spaltenweise RGBA → zeilenweise ARGB für `PixelSurface.DrawPixels`, ganzzahlig skaliert (2× bei passender Fenstergröße). Orientierung und Farbkanäle werden in einem Hosttest mit synthetischem Puffer geprüft.
- **Tastatur:** Adapter hält einen Tastenzustand pro `PhysicalKey`/Scan-Code aus `KeyDown`/`KeyUp`, erzeugt `DoomEvent`s für Menü und Spiel und baut `TicCmd` nach Upstream-`SilkUserInput`. Bei `InputEventType.Reset`, Fokusverlust und Schließen werden alle Tasten losgelassen.
- **Belegung:** Upstream-Standard: W/S/Pfeile laufen, Pfeile links/rechts drehen, A/D strafen, Strg schießen, Leertaste benutzen, Shift rennen, Ziffern 1–7 Waffen, Enter bestätigen, Tab Karte. Alt (Strafe-Modifikator) erreicht die App nicht, weil der Desktop Alt für Alt+F1/Alt+Tab abfängt; A/D ersetzen ihn. **Doom-Menü über Backspace** (wird auf `DoomKey.Escape` abgebildet), weil Esc für den Rückweg zur Textshell reserviert bleibt. Im Doom-Texteingabefeld (nur Speicherstände, Nicht-Ziel) fehlt damit Backspace.
- **Takt:** `Update(ms)` berechnet fällige Tics aus der monotonen Zeit (35 Hz), führt höchstens 4 Tics pro Aufruf aus (danach wird die Rückstandszeit verworfen) und nur, solange das Fenster aktiv ist. Zeichnen über `Render(doom, frameFrac)` im `Draw`.
- **Animation:** `Desktop.NeedsAnimation` wird um aktive, laufende Doom-Fenster erweitert, ohne Pong-Verhalten zu ändern.
- **Fehlergrenze:** Jede Ausnahme aus Upstream in `Start`, `Update` oder `Draw` wird gefangen, ins `SystemLog` geschrieben, das Doom-Objekt verworfen und im Fenster als Meldung angezeigt. Das Fenster bleibt schließbar.
- **Beenden:** Doom-Quit (`UpdateResult.Completed`) oder Fensterschließen geben `GameContent`/`Wad` per `Dispose` frei und lösen das Schließen des Fensters aus. Neustart erzeugt alles neu.
- **Konsole:** `Console.Write` aus Upstream bleibt zunächst unverändert; im Gast wird geprüft, ob es die Anzeige stört (sonst Ausweichweg).
- **Hosttests:** Plattformunabhängige Hilfslogik (Pixelumrechnung spaltenweise → zeilenweise mit Skalierung, Tastenzustand aus ZehOS-Ereignissen, Tic-Berechnung) wird eigenständig ohne Übernahme von GPL-Code geschrieben, liegt unter `ProjektZeh/Apps/Doom/Host/` außerhalb des GPL-Ordners und wird im Testprojekt eingebunden. Nur die Übersetzung in Upstream-Typen (`TicCmd`, `DoomKey`, `IVideo`) liegt im GPL-Ordner `ProjektZeh/Apps/Doom/ManagedDoom/` und wird ausschließlich im Opt-in-Build kompiliert.
- **Visual-Studio-Startprofil (Nutzerwunsch):** Neues Profil „Doom (QEMU)“ in `ProjektZeh/Properties/launchSettings.json` nach dem Muster des VMware-Profils. Es ruft `scripts/start-doom.ps1` auf, das
  1. die Managed-Doom-Quellen unter `.tools/managed-doom` bereitstellt (fehlend → Klon am festen Commit; vorhanden → Commit prüfen, bei Abweichung Abbruch statt Überschreiben),
  2. den Opt-in-Kernel mit `cosmos build ... -p:ZehOSDoom=true -p:ManagedDoomSource=...` in ein eigenes Ausgabeverzeichnis baut, damit das normale ISO unberührt bleibt,
  3. ein eigenes Doom-Datenimage `.tools/qemu/doom-data-fat32.img` verwendet: beim ersten Mal als **Kopie** des vorhandenen, im Gast mit `disk init` formatierten `data-fat32.img` (fehlt es oder ist es unformatiert, Abbruch mit Hinweis); das Original bleibt unverändert,
  4. die WAD aus `-WadPath` (Standard `.tools/doom/freedoom1.wad`) nach `/doom/freedoom1.wad` in dieses Doom-Image schreibt, falls sie dort fehlt – über ein neues kleines Python-Werkzeug `scripts/fat32-put.py`, das eine Datei in ein bestehendes FAT32-Image einträgt (eigene Prüfungen für Platz, Namen und Vorhandensein; es überschreibt nie vorhandene Dateien),
  5. QEMU mit Doom-ISO und Doom-Image über den vorhandenen Helfer startet (`start-qemu.ps1` erhält dafür einen optionalen `-DiskPath`; ohne Angabe bleibt sein Verhalten unverändert).
  Fehlt die WAD, bricht das Skript mit Hinweis auf die Freedoom-Releases ab; es lädt nichts selbst herunter. Das Profil startet ohne Debugger; `-WaitForDebugger` wird durchgereicht. Die einmaligen Schritte im Gast (`security adopt` für `/data/doom`) stehen in der Anleitung.

## Abnahme und Prüfung

- Hosttests mit `-warnaserror` grün; normaler Release-Build und Recovery-Build unverändert lauffähig.
- Opt-in-Build per Cosmos, Start in QEMU mit Kopie des Datenimages: Titelbild, neues Spiel, E1M1 spielen (Bewegung, Drehen, Schießen, Menü), Quit über Menü, erneuter Start, mindestens fünf Minuten Spiel mit Beobachtung von Speicher, Bildzeit und Desktop-Reaktion. `GC.GetGCMemoryInfo().HeapSizeBytes` liefert im Gast 0 (COSMOS_SUPPORT.md); gemessen wird mit den Werten, die der Taskmanager tatsächlich anzeigt (z. B. belegte Seiten), vor dem ersten Start, nach jedem Beenden und während des Spiels.
- Fehlerfälle: kein Datenlaufwerk, fehlendes WAD, kaputtes WAD (abgeschnittene Kopie), Speichern im Doom-Menü.
- Esc und F4 funktionieren während Doom läuft.
- VMware und echte Hardware bleiben offen und werden so dokumentiert.

## Offen für den Umsetzenden

- Ob 2× Skalierung in die Standardfenstergröße passt oder ein größeres Startfenster nötig ist.
- Genaue Messwerte für Ladezeit und Speicher; ob der Ladeschritt als „Lade…“-Bild vor dem ersten blockierenden Aufruf sichtbar wird.
- Ob NativeAOT/Cosmos einzelne Upstream-Konstrukte (LINQ, `MemoryMarshal`, Ausnahmen) nicht unterstützt; Befunde in `docs/COSMOS_SUPPORT.md`.
