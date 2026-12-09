# Paketentwurf P1: große Dateien direkt auf den Paketserver

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel (Sonnet 5.5 oder gleichwertig); **nicht** für ein kleines Modell |
| Braucht | Entscheidung von Peter und Lars zu Hosting und Upload-Zugang (Teil von E3) |
| Wird gebraucht von | – |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p1-grosse-dateien-server` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf.** Vertrag und Tests sind festgelegt; die Shell-Skripte sind nicht Zeile für Zeile vorgegeben |

## Ziel

Entschieden (Peter, 9.12.2026, E3): Der Branch `packages` bleibt der Ort für Katalog, Manifeste und Signaturen, mit PR und Review; **große
Inhaltsdateien** gehen direkt auf den Server. Damit fällt die 100-MB-Grenze von GitHub weg (die größte Datei im Branch hat heute rund
104,7 MB, der Branch insgesamt 1,4 GB), ohne den Kontrollpunkt „Merge veröffentlicht“ aufzugeben.

## Entwurf in einem Satz

Der Server bekommt einen Ablageort für Inhalte nach ihrem SHA-256 (`blobs/<sha256>`); der Updater ergänzt beim Veröffentlichen eines Standes
jede Inhaltsdatei, die im Branch fehlt, aus dieser Ablage und veröffentlicht nur, wenn **alle** Dateien aller Manifeste vorhanden sind.

## Vertrag

Verzeichnis auf dem Server (`PACKAGES_ROOT`, heute `/srv/zehos-packages`):

```text
releases/<commit>/…        wie bisher: ein vollstaendiger Stand
current -> releases/<commit>
blobs/<sha256>             neu: Inhaltsdatei, Name = SHA-256 des Inhalts (klein, 64 Zeichen); nie ueberschrieben
blobs/.incoming/           neu: Zwischenablage waehrend des Uploads
```

| Regel | Wert |
| --- | --- |
| Was darf im Branch fehlen | Dateien unter `<id>/<version>/files/…`, die ein Manifest desselben Ordners als `exec=`/`file=` nennt, und Dateien unter `sources/` (GPL-Quellen), sofern eine Liste `sources/<name>/BLOBS` sie nennt (Zeilen `<sha256> <bytes> <pfad>`) |
| Ergänzen | `updater.sh` legt für jede fehlende Datei einen **harten Link** `releases/<commit>/<pfad>` auf `blobs/<sha256>` an (dasselbe Volume). Kein symbolischer Link: nginx und der Kernel sehen eine gewöhnliche Datei |
| Prüfen | Größe der Blob-Datei gleich der Größe im Manifest; fehlt ein Blob oder passt die Größe nicht, scheitert die Veröffentlichung, der bisherige Stand bleibt (`current` unverändert) |
| Unveränderlich | ein Blob wird nach seinem Hash benannt und beim Upload geprüft; existiert `blobs/<sha256>` schon, wird nichts überschrieben |
| Aufräumen | Blobs, die kein Manifest des aktuellen und des vorigen Standes nennt, bleiben liegen (kein automatisches Löschen in diesem Paket) |
| Schwelle | `publish.sh` lädt Dateien ab 50 MiB hoch (Option `--min-bytes`); kleinere bleiben im Branch |

`deploy/package-repo/publish.sh <lokales-repo> <benutzer>@<server> [--root <pfad>] [--min-bytes <n>] [--dry-run]`:

1. sucht im lokalen Repository alle Inhaltsdateien ab der Schwelle, bildet je Datei den SHA-256
2. überspringt Dateien, deren Blob auf dem Server schon existiert (`ssh … test -f`)
3. lädt die übrigen mit `rsync --partial` nach `blobs/.incoming/<sha256>`
4. lässt auf dem Server `sha256sum` rechnen; stimmt der Hash, `mv -n` nach `blobs/<sha256>`, sonst löschen und Fehler
5. gibt die Liste der hochgeladenen Pfade aus und schreibt sie nach `<lokales-repo>/.uploaded` (eine Zeile je Pfad); diese Dateien werden
   **nicht** in den Branch `packages` committet (der Pfad kommt in `.gitignore` des Branches oder wird mit `git rm --cached` entfernt)

Der private Herausgeberschlüssel wird von `publish.sh` nie berührt: Signiert ist vorher, lokal.

## Dateien

- `deploy/package-repo/publish.sh` (neu; die README verweist schon darauf)
- `deploy/package-repo/updater.sh` (Funktion `publish_release`: Ergänzen und Prüfen vor dem Umschalten von `current`)
- `deploy/package-repo/README.md`, `deploy/package-repo/.env.example`
- `scripts/tests/test_package_repo_updater.py` (vorhandene Tests des Updaters; neue Fälle)
- `docs/PACKAGE_FORMAT.md` (Abschnitt „Server und Prüfstand“), `docs/PAKETE_ERSTELLEN.md` (Abschnitt Veröffentlichung)

Kein Kernelcode: Das Verzeichnislayout, das der Client sieht, bleibt gleich.

## Tests (in `scripts/tests/test_package_repo_updater.py`, Namen verbindlich)

| Name | Erwartung |
| --- | --- |
| `test_missing_file_is_linked_from_blobs` | Branch enthält Manifest, aber nicht `files/usr/bin/gross`; Blob liegt vor: nach `updater.sh --once` existiert die Datei im Release mit richtigem Inhalt, `current` zeigt auf den neuen Stand |
| `test_missing_blob_keeps_previous_release` | Blob fehlt: Exit ungleich 0, `current` unverändert, kein halber Ordner unter `releases/` |
| `test_wrong_size_blob_is_refused` | Blob mit falscher Größe: wie eben |
| `test_file_in_branch_wins` | Datei liegt im Branch **und** als Blob: die Datei aus dem Branch gilt |
| `test_sources_blobs_list` | `sources/<name>/BLOBS` nennt eine Datei: sie wird ergänzt |
| `test_existing_behaviour_unchanged` | Stand ohne fehlende Dateien: Ergebnis byteweise wie vorher (die vorhandenen Tests bleiben grün) |
| `test_publish_dry_run_lists_files` | `publish.sh --dry-run` gegen ein lokales Testrepo nennt genau die Dateien ab der Schwelle und lädt nichts |

Wie die vorhandenen Tests den Updater starten (lokales Git-Repository als `PACKAGES_GIT_URL`, temporäres `PACKAGES_ROOT`), steht in der
Testdatei; die neuen Fälle folgen demselben Muster.

## Prüfen

```bash
python3 -m unittest scripts/tests/test_package_repo_updater.py
sh -n deploy/package-repo/publish.sh && sh -n deploy/package-repo/updater.sh
```

Probe auf einem Testserver (nicht auf `packages.pjoter.de`): ein Paket mit einer Datei über 100 MB veröffentlichen, `pkg update` und
`pkg install` im Gast. Dazu die Probe aus P2a (`curl` mit `Range`) gegen diesen Server.

## Freigabepunkte

- Zugang zum Produktionsserver und die Umstellung dort: nur durch Peter oder Lars.
- Der erste Merge nach `packages`, der Dateien weglässt, veröffentlicht sofort: nur auf ausdrücklichen Auftrag.
- Vorhandene große Dateien aus dem Branch zu entfernen, ändert veröffentlichte Stände nicht inhaltlich, aber die Git-Geschichte bleibt groß;
  ein Umschreiben der Geschichte ist **nicht** Teil dieses Pakets.

## Offene Punkte, die der Umsetzer klärt und im PR begründet

- ob das Volume des Updaters harte Links zwischen `blobs/` und `releases/` erlaubt (ein Volume, kein Overlay); sonst kopieren
- ob `alpine/git` im Updater-Container `sha256sum` und `ln` in der nötigen Form hat (BusyBox)
- wie der Upload-Benutzer auf dem Server eingeschränkt wird (nur `rsync` in `blobs/.incoming` und der Prüfbefehl)

## Bekannte Grenzen

- Kein automatisches Löschen alter Blobs.
- Die Git-Geschichte des Branches `packages` schrumpft nicht.
