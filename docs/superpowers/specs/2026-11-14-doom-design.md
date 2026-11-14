# Entwurf: Etappe 9 – Doom als Opt-in-Anwendung

Stand: 14. November 2026 (überarbeitet nach Lizenzentscheidung). Grundlage: [ROADMAP.md](../../../ROADMAP.md) Etappe 9 und [DOOM_FEASIBILITY.md](../../DOOM_FEASIBILITY.md).

## Absicht

Doom soll als Fensteranwendung im ZehOS-Desktop laufen: ein Level mit Tastatur spielbar, ohne Sound, und Doom muss sich beenden lassen, ohne ZehOS neu zu starten. Der Desktop bleibt bedienbar. Doom wird nur ausdrücklich mitgebaut; wer es anfordert, soll ohne weitere Handgriffe spielen können: Profil wählen, starten, im Menü „Doom“ öffnen.

## Ziele

- Repository unter **GPL-2.0-or-later** (`LICENSE`), passend zu Managed Doom.
- Managed Doom am Commit `9365696eb44326a3aab72c4bab217f7db8a87c96` (`ManagedDoom/src/**` ohne `src/Silk/`) als Quellkopie unter `ProjektZeh/ThirdParty/ManagedDoom/` mit Herkunfts- und Lizenzdateien.
- Opt-in mit `-p:ZehOSDoom=true` (einzige nötige Angabe). Ohne Opt-in werden weder Managed Doom noch die WAD kompiliert oder eingebettet; normaler Build, Recovery, Hosttests, CI und Releases bleiben unverändert.
- Freedoom Phase 1 (`freedoom1.wad`) wird im Opt-in-Build automatisch aus dem offiziellen Freedoom-Release mit fester Version und SHA-256 geladen, unter `.tools/doom/` zwischengespeichert und als eingebettete Ressource in den Kernel aufgenommen. Nicht in Git.
- Neue Desktopanwendung „Doom“ (nur im Opt-in-Build) mit ZehOS-Adaptern für Bild, Tastatur, Zeit und Nullaudio.
- Visual-Studio-Profil „Doom (QEMU)“: baut den Opt-in-Kernel und startet ihn in QEMU, ohne Vorbereitung im Gast.
- Spieltakt 35 Hz unabhängig von der Zeichenrate; Bewegung, Drehen, Schießen, Benutzen, Waffenwahl und Menü per Tastatur.
- Wiederholtes Starten und Beenden ohne Neustart; Speicher, Bildzeit und Desktop-Reaktion über mehrere Minuten beobachtet und dokumentiert.

## Nicht-Ziele

- Sound und Musik (Upstream `NullSound`/`NullMusic`).
- Maussteuerung im Spiel; damit entfällt eine exklusive Mausaufnahme und deren Freigabetaste (9.5 bleibt so erfüllt).
- Spielstände, Demos aus Dateien, Konfigurationsdatei, DeHackEd/PWAD von Datenträgern. Werden Speichern oder Laden im Doom-Menü ausgelöst und scheitern, betrifft das nur Doom.
- Laden im Hintergrund. Das synchrone Laden blockiert die kooperative Schleife einige Sekunden; das wird gemessen und dokumentiert.
- Doom in normalen Builds, in der CI oder in Release-ISOs.

## Anti-Ziele

- Doom-Fehler beenden Desktop oder Textshell.
- Esc verliert seine Rolle als Rückweg zur Textshell; F4 wird abgefangen.
- Ein normaler Build lädt etwas herunter oder ändert sein Verhalten.
- Pro Bild werden neue Vollbildpuffer angelegt.
- Ein Download ohne passende Prüfsumme wird verwendet.

## Randbedingungen

- Cosmos Gen3 3.0.94, .NET 10, NativeAOT. Hostbuild der Upstream-Quellen ist geprüft, Cosmos-Build nicht.
- Kooperative Ereignisschleife (`InteractiveSession`): `IApplication.Update(ms)` und `Draw(...)` laufen im Hauptpfad. Animation läuft nur, solange `Desktop.NeedsAnimation` wahr ist (bisher fest an Pong gebunden).
- Esc im Desktop schließt das Menü oder wechselt zur Textshell (`InteractiveSession.cs:50`); F4 wechselt immer. Alt erreicht Anwendungen nicht (`Desktop.cs:250`).
- Eingebettete Ressourcen funktionieren im Kernel (`ZehOS.TlsRoots`). Ob eine Ressource von rund 28 MB sauber eingebettet und gelesen wird, ist ungeprüft.
- Upstream `Wad` öffnet nur Dateipfade per `FileStream`. `ConfigUtilities.GetExeDirectory()` nutzt `Process`; Speicherstände und Konfiguration rufen es auf.
- `cosmos build` reicht keine MSBuild-Eigenschaften durch; Opt-in-Builds laufen wie Recovery/Installer über `dotnet build`.
- Lizenzwechsel betrifft Code aller bisherigen Beitragenden (Peter, Lars Ernst, Azazel55605, „Laser“); deren Zustimmung erfolgt im PR.

## Ansätze

| | Weg | Abwägung |
| --- | --- | --- |
| A (verworfen) | Upstream unverändert per externem Quellpfad, WAD auf Datenlaufwerk | Hielt GPL aus dem Repository, erforderte aber Klonen, Image-Kopie, FAT-Werkzeug und Rechtevergabe im Gast. |
| **B (gewählt)** | Quellkopie im GPL-Repository mit kleinen markierten Anpassungen, WAD beim Build geladen und eingebettet | Start ohne Handgriffe, keine Dateirechte-Umgehung; Kernel im Opt-in-Build deutlich größer, Upstream-Updates müssen Anpassungen nachziehen. |
| C | Quellkopie, WAD per Startskript aufs Datenlaufwerk | Kleinerer Kernel, aber wieder Image-Werkzeug und Rechtevergabe. **Rückfallweg**, falls die große Ressource im Gast scheitert. |

Entschieden vom Nutzer: GPL für das Repository, Doom bleibt ausdrücklich anzufordern und funktioniert dann ohne weitere Schritte (Weg B).

## Entscheidungen

### Vom Nutzer

- Repository unter GPL; Doom nur per Opt-in.
- Opt-in-Build muss ohne Vorbereitung funktionieren (Weg B, eingebettete WAD).

### Vom Entwickler (korrigierbar)

- **Lizenzversion:** GPL-2.0-or-later (gleich wie Managed Doom). Volltext GPLv2 in `LICENSE`, Hinweis „or later“ in README.
- **Quellkopie:** `ProjektZeh/ThirdParty/ManagedDoom/` mit `ORIGIN.txt` (URL, Commit, Liste der Anpassungen) und `LICENSE_ManagedDoom.txt`. Upstream-Stil bleibt; Stilanalysen für diesen Ordner abgeschaltet, Compiler-/AOT-Analysen bleiben. Kompiliert nur bei `ZehOSDoom=true`.
- **Anpassungen an Upstream** (jeweils mit `// ZehOS:`-Kommentar, so wenige wie möglich):
  - `Wad` erhält einen Konstruktor für bereits geöffnete Streams mit Namen (`MemoryStream` über das eingebettete WAD).
  - `GameContent` erhält einen Konstruktor, der ein fertiges `Wad` übernimmt.
  - Weitere Anpassungen nur, wenn der Gast sie nachweislich braucht (z. B. `Console`, `Process` beim Speichern); jede in `ORIGIN.txt` aufgeführt.
- **WAD-Download:** MSBuild-Target nur bei `ZehOSDoom=true`: lädt das offizielle Freedoom-Release-ZIP einer festen Version (z. B. 0.13.0, URL und SHA-256 im csproj), prüft die Prüfsumme, entpackt `freedoom1.wad` nach `.tools/doom/` und verwendet die zwischengespeicherte Datei bei späteren Builds nach erneuter Prüfsummenprüfung. Fehlender Netzzugang ohne Cache → Buildfehler mit Hinweis. Einbettung als `ZehOS.Doom.Wad`.
- **Konfiguration:** `new Config()` ohne Datei; `video_highresolution = false`, `video_fpsscale = 1`; Upstream-Tastenbelegung.
- **Bild:** `IVideo`-Adapter auf Basis von Upstream `Renderer`, 320×200, einmal angelegte Puffer. Umrechnung spaltenweise RGBA → zeilenweise ARGB, ganzzahlig skaliert, für `PixelSurface.DrawPixels`.
- **Tastatur:** Tastenzustand aus `KeyDown`/`KeyUp`; Upstream-Belegung (W/S/Pfeile laufen, Pfeile drehen, A/D strafen, Strg schießen, Leertaste benutzen, Shift rennen, 1–7 Waffen, Enter, Tab Karte). **Backspace wird zu `DoomKey.Escape`** (Doom-Menü), weil Esc reserviert bleibt. Bei Reset, Fokusverlust und Schließen werden alle Tasten losgelassen.
- **Takt:** 35 Hz aus monotoner Zeit, höchstens 4 Tics pro `Update`, größerer Rückstand wird verworfen, nur bei aktivem Fenster.
- **Animation:** `IApplication.NeedsAnimation` (Standard `false`); Pong und Doom melden ihren Bedarf, Desktop fragt nur die aktive Anwendung.
- **Fehlergrenze:** Ausnahmen aus Doom beim Laden, in `Update` oder `Draw` werden gefangen; Doom wird verworfen, das Fenster zeigt die Meldung und bleibt schließbar. Der Desktop besitzt keinen `SystemLog`-Zugang; die Meldung erscheint nur im Fenster.
- **Beenden:** Doom-Quit oder Fensterschließen gibt `GameContent`/`Wad` frei; Neustart lädt neu aus der eingebetteten Ressource.
- **Desktop:** Eintrag „Doom“ nur unter `ZEHOS_DOOM`, vorhandenes Spielsymbol.
- **Startprofil:** „Doom (QEMU)“ in `launchSettings.json` ruft `scripts/start-doom.ps1` auf: `dotnet build -c Release -t:Rebuild -p:ZehOSDoom=true`, ISO nach `.tools/doom/ZehOS-Doom.iso` kopieren, Start über `scripts/start-qemu.ps1 -IsoPath`. Das normale Datenimage wird wie bei jedem QEMU-Start angehängt und von Doom nicht benutzt. `-WaitForDebugger` wird durchgereicht. Gemeinsame `bin`-Ausgabepfade wie bei Recovery/Installer; getrennte Ausgaben nur, wenn sie ohne Cosmos-Bruch möglich sind.
- **Hosttests:** Bildumrechnung, Tastenzustand, Tastenzuordnung und Takt als eigene kleine Klassen unter `ProjektZeh/Apps/Doom/` ohne Upstream-Abhängigkeit, im Testprojekt eingebunden. Die Adapter mit Upstream-Typen liegen unter `ProjektZeh/Apps/Doom/ManagedDoom/` und werden nur im Opt-in-Build kompiliert.

## Abnahme und Prüfung

- Hosttests mit `-warnaserror` grün; normaler Release- und Recovery-Build unverändert lauffähig und ohne Download.
- Opt-in-Build über das Profil auf einem frischen Klon (ohne `.tools/doom`) und erneut mit Cache; falsche Prüfsumme bricht ab.
- QEMU: Titelbild, neues Spiel, E1M1 spielen (Bewegung, Drehen, Schießen, Menü), Quit über Menü, erneuter Start, mindestens fünf Minuten Spiel mit Beobachtung von Speicher (Taskmanager-Werte; `HeapSizeBytes` ist im Gast 0), Bildzeit und Desktop-Reaktion. Esc und F4 während Doom. Speichern im Doom-Menü als Fehlerfall.
- Bootzeit und Kernelgröße mit und ohne Doom notieren.
- VMware und echte Hardware bleiben offen und werden so dokumentiert.

## Offen für den Umsetzenden

- Genaue Freedoom-Version, Download-URL und SHA-256 aus dem offiziellen Release.
- Ob die eingebettete WAD im Gast funktioniert; sonst Rückfall auf Weg C nach Rücksprache.
- Ob 2× Skalierung in die Standardfenstergröße passt.
- Messwerte für Ladezeit und Speicher; Cosmos-Befunde in `docs/COSMOS_SUPPORT.md`.
