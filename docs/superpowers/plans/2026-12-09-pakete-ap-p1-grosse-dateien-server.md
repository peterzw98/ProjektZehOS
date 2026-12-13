# Paketentwurf P1: große Dateien direkt auf den Paketserver

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel (Sonnet 5.5 oder gleichwertig); **nicht** für ein kleines Modell; **sicherheitskritisch: Review durch zwei Reviewer, einer davon mit Sicherheitsschwerpunkt** |
| Braucht | Entscheidung zu Hosting und Upload-Zugang: **gefallen (Peter, 10.12.2026): HTTPS-Upload mit Client-Zertifikat, kein SSH von außen**; Einrichtung auf dem Produktionsserver nur durch Peter oder Lars |
| Wird gebraucht von | – |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p1-grosse-dateien-server` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf.** Vertrag und Tests sind festgelegt; die Shell-Skripte sind nicht Zeile für Zeile vorgegeben |

## Sicherheit (verbindlich, wichtiger als Bequemlichkeit)

**Der Schreibweg auf den Paketserver ist der sicherheitskritischste Teil dieses Pakets. Seine Absicherung ist Pflicht, keine Option.** Peter hat
am 10.12.2026 entschieden: Der Upload läuft über HTTPS (Port 443, kein neuer Port), **SSH bleibt von außen nicht erreichbar**. Das Verfahren darf
ruhig mehr Schutz bieten, als streng nötig wäre, solange es das Hochladen nicht spürbar erschwert. Ohne die Punkte dieses Abschnitts wird nichts
auf einem Produktionsserver eingerichtet; fehlt einer, ist das Paket nicht abnehmbar.

**Grundgedanke: Selbst ein vollständig übernommener Upload-Weg darf keine Pakete veröffentlichen.** Das ist durch das Bestehende schon so
und darf nicht aufgeweicht werden: Der private Herausgeberschlüssel liegt nie auf dem Server; ZehOS prüft Katalog- und Manifestsignatur und jede
Datei per SHA-256 (`docs/PACKAGE_FORMAT.md`); der Updater veröffentlicht nur Stände, deren Dateien zu den Hashes der signierten Manifeste passen.
Der Upload kann deshalb höchstens Müll ablegen, nie ein untergeschobenes Paket ausliefern. Die folgenden Punkte begrenzen auch den Müll und
den Angriff auf den Server selbst.

| Nr | Anforderung | Warum |
| --- | --- | --- |
| S1 | **Gegenseitiges TLS (mTLS) ist Pflicht** auf dem Upload-Zugang: `ssl_verify_client on`, Clientzertifikate nur aus einer **eigenen Upload-CA**, nicht aus der öffentlichen Kette. Ohne gültiges Zertifikat endet die Verbindung im Handshake, nie mit einer Seite. Kein Token, kein Kennwort, kein Basic-Auth als Ersatz oder Zusatz | Nur wer ein von Peter oder Lars ausgestelltes Zertifikat hat, kann überhaupt schreiben; es gibt nichts zu erraten |
| S2 | **TLS 1.3 und nur der Upload-Hostname**: eigener `server`-Block mit eigenem Namen (zum Beispiel `upload.<domain>`), nur TLS 1.3, keine alten Verfahren. Der öffentliche Block liefert weiter nur `GET` und `HEAD` und kennt keinen Schreibweg | Eine Fehlkonfiguration des öffentlichen Zugangs öffnet nie den Schreibweg |
| S3 | **Streng begrenzte Methoden und Pfade**: auf dem Upload-Block nur `PUT` und `HEAD`, nur auf Pfade der Form `/blobs/<64 Kleinbuchstaben-Hex>` (genau eine Regel, alles andere `404`/`405` ohne Hinweis), kein Verzeichnisanlegen (`create_full_put_path off`), keine Listen, keine Umleitungen | Es gibt keinen Pfad, der Verzeichnisse durchläuft oder fremde Dateien trifft |
| S4 | **nginx darf nur nach `blobs/.incoming/` schreiben**, nie nach `blobs/` und nie nach `releases/`. Dort hängt das Volume des Upload-Containers **nur lesend** (`:ro`) oder gar nicht ein. Den Schritt nach `blobs/<sha256>` macht allein ein getrenntes Programm (Abschnitt Übernahme) | Eine Lücke in nginx kann nichts Veröffentlichtes ändern |
| S5 | **Prüfen vor Übernahme, nie vertrauen**: Name der Datei muss gleich ihrem SHA-256 sein; Größe höchstens `UPLOAD_MAX_BYTES` (Standard 1,1 GiB, passend zur Grenze von 1 GiB je Paket in Format 2); stimmt etwas nicht, wird die Datei gelöscht. Ein vorhandener Blob wird **nie** überschrieben (`mv -n`) | Falsche, zu große oder doppelte Dateien kommen nie in den Bestand |
| S6 | **Begrenzte Last und Platte**: `client_max_body_size`, `client_body_timeout`, `limit_req` und `limit_conn` auf dem Upload-Block; `blobs/.incoming/` auf einem eigenen, **größenbegrenzten Volume** (Standard 8 GiB) oder mit einer Platzprüfung vor Annahme; Dateien dort älter als 24 Stunden werden gelöscht | Niemand füllt die Platte oder blockiert den Server |
| S7 | **Eigene Upload-CA, offline**: Der private Schlüssel der CA liegt **nur bei Peter oder Lars, nie auf dem Server, nie im Repository, in Logs, Tests oder Chats**. Je Person oder Rechner ein eigenes Clientzertifikat mit **höchstens 90 Tagen Laufzeit**; der private Clientschlüssel wird passwortgeschützt abgelegt. Sperren geht über eine Sperrliste (`ssl_crl`), die nach Änderung ohne Neustart neu geladen wird | Ein verlorenes Zertifikat wird in Minuten wertlos |
| S8 | **Kein Zertifikat für Agenten ohne Entscheidung von Peter oder Lars.** Wer eines bekommt, steht in einer Liste (Name, Seriennummer, Ablauf) in `deploy/package-repo/README.md`; Agenten laden nur über einen Rechner hoch, dessen Zertifikat ausdrücklich dafür ausgestellt wurde | Wer schreiben darf, ist jederzeit nachvollziehbar |
| S9 | **Alles wird protokolliert**: Zugriffslog des Upload-Blocks mit Subjekt und Seriennummer des Clientzertifikats, Pfad, Größe, Ergebnis; abgelehnte Handshakes und Hash-Fehler werden gezählt und sind im Log sichtbar. Die Logs enthalten nie Schlüssel | Missbrauch fällt auf und lässt sich zurückverfolgen |
| S10 | **Container gehärtet**: nginx und Übernahmeprogramm laufen ohne Root, mit schreibgeschütztem Wurzeldateisystem, ohne zusätzliche Fähigkeiten (`cap_drop: [ALL]`, `no-new-privileges`), jedes mit nur den Volumes, die es braucht | Eine Übernahme von nginx reicht nicht für den Rest des Rechners |
| S11 | **Keine Ortsbeschränkung des Uploads**: Der Upload ist **nicht** auf IP-Adressen beschränkt (sonst wäre er zu unbequem); der Schutz liegt in S1 bis S10. Wer es zusätzlich will, kann im Betrieb eine IP-Liste ergänzen; das ist keine Voraussetzung | Hochladen von unterwegs bleibt möglich |

Bei jedem Widerspruch zwischen diesem Abschnitt und dem Rest des Pakets gilt dieser Abschnitt.

## Ziel

Entschieden (Peter, 9.12.2026, E3): Der Branch `packages` bleibt der Ort für Katalog, Manifeste und Signaturen, mit PR und Review; **große
Inhaltsdateien** gehen direkt auf den Server. Entschieden (Peter, 10.12.2026): der Weg dorthin ist ein **HTTPS-Upload mit Clientzertifikat** (Abschnitt Sicherheit), kein SSH und kein offener
Schreibweg ohne Anmeldung. Damit fällt die 100-MB-Grenze von GitHub weg (die größte Datei im Branch hat heute rund
104,7 MB, der Branch insgesamt 1,4 GB), ohne den Kontrollpunkt „Merge veröffentlicht“ aufzugeben.

## Entwurf in einem Satz

Der Server bekommt einen Ablageort für Inhalte nach ihrem SHA-256 (`blobs/<sha256>`), in den nur ein abgesicherter HTTPS-Upload und ein
getrenntes Übernahmeprogramm schreiben können; der Updater ergänzt beim Veröffentlichen eines Standes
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

### Upload (Client)

`deploy/package-repo/publish.sh <lokales-repo> <upload-url> --cert <datei> --key <datei> --cacert <upload-ca> [--min-bytes <n>] [--dry-run]`,
zum Beispiel `https://upload.<domain>`:

1. sucht im lokalen Repository alle Inhaltsdateien ab der Schwelle, bildet je Datei den SHA-256
2. überspringt Dateien, deren Blob auf dem Server schon existiert (`HEAD /blobs/<sha256>` auf dem Upload-Zugang mit Clientzertifikat: `200` = da)
3. lädt die übrigen mit `curl --tlsv1.3 --cert … --key … --cacert … -T <datei> https://…/blobs/<sha256>` hoch (ganze Datei, bei Abbruch
   erneut; **keine Wiederaufnahme mitten in der Datei**, `PUT` kennt sie nicht)
4. prüft danach mit `HEAD`, ob der Blob mit der richtigen Größe übernommen wurde (die Übernahme geschieht serverseitig kurz nach dem Upload, siehe
   unten; `publish.sh` wartet bis zu 60 Sekunden und fragt wiederholt)
5. gibt die Liste der hochgeladenen Pfade aus und schreibt sie nach `<lokales-repo>/.uploaded` (eine Zeile je Pfad); diese Dateien werden
   **nicht** in den Branch `packages` committet (der Pfad kommt in `.gitignore` des Branches oder wird mit `git rm --cached` entfernt)

`publish.sh` verlangt `https://` und bricht bei `http://` oder einem Serverzertifikat ab, das nicht zur angegebenen CA passt; es legt die Schlüsseldatei
nie in Logs oder Ausgaben und liest sie nur über `--key`. Der private Herausgeberschlüssel wird von `publish.sh` nie berührt: Signiert ist
vorher, lokal.

### Annahme und Übernahme (Server)

- **Annahme** (nginx, getrennter Upload-Block, Anforderungen S1 bis S4, S6, S9): `PUT /blobs/<sha256>` schreibt nach `blobs/.incoming/<sha256>`;
  mehr kann nginx nicht.
- **Übernahme** (`deploy/package-repo/ingest.sh`, eigener Container oder Aufgabe im Updater-Container, ohne Netzzugang von außen; Anforderungen S5, S10):
  für jede Datei in `blobs/.incoming/`, die seit mehr als 5 Sekunden nicht mehr wächst: Größe prüfen, SHA-256 rechnen; stimmt der Name mit
  dem Hash überein und liegt die Größe unter dem Limit, dann `mv -n` nach `blobs/<sha256>` (vorhandene Blobs bleiben unberührt); sonst Datei löschen
  und die Ursache protokollieren. Außerdem werden Dateien älter als 24 Stunden gelöscht.

### Zertifikate

`deploy/package-repo/upload-certs.sh` (läuft **nur lokal bei Peter oder Lars**, fasst den Server nie an): `ca-init` legt die Upload-CA an (Schlüssel
passwortgeschützt), `issue <name> [--days <n>]` stellt ein Clientzertifikat aus (Standard und Höchstwert 90 Tage), `revoke <name>` erzeugt die Sperrliste neu.
Die Dateien werden nie ins Repository geschrieben (Pfad in `.gitignore`).

**Erneuern (die 90 Tage sind kein Betriebsaufwand auf dem Server):**

- Der Server vertraut der **CA**, nicht dem einzelnen Zertifikat. Ein neues Clientzertifikat derselben CA wird **ohne jede Änderung auf dem Server**
  akzeptiert. Erneuern heißt: `upload-certs.sh issue <name>` lokal erneut ausführen und die neuen Dateien beim Hochladenden ablegen. Der private Schlüssel
  wird dabei neu erzeugt, nicht verlängert.
- Die **CA selbst** ist langlebig (Standard 10 Jahre, nicht mehr als 15), ihr öffentliches Zertifikat liegt auf dem Server (`ssl_client_certificate`),
  ihr privater Schlüssel nie. Vor Ablauf der CA wird eine neue CA ausgestellt und beide Zertifikate liegen eine Zeit lang gemeinsam auf dem Server, bis alle
  Clientzertifikate erneuert sind.
- `upload-certs.sh list` zeigt je Zertifikat Name, Seriennummer, Ablauf und Restlaufzeit. `publish.sh` **warnt ab 14 Tagen Restlaufzeit** und
  **bricht ab, wenn das Zertifikat abgelaufen ist** (mit Hinweis, wo man ein neues bekommt); ein abgelaufenes Zertifikat endet sonst im
  Handshake ohne verständliche Meldung.
- Sperren (verlorener Schlüssel, ausgeschiedene Person): `upload-certs.sh revoke <name>`, die erzeugte Sperrliste auf den Server kopieren und nginx neu laden.
  Das ist die einzige Aktion, die den Server anfasst, und sie braucht Peter oder Lars.


## Dateien

- `deploy/package-repo/publish.sh` (neu; die README verweist schon darauf), `deploy/package-repo/ingest.sh` (neu), `deploy/package-repo/upload-certs.sh` (neu)
- `deploy/package-repo/nginx.conf` (zweiter `server`-Block für den Upload), `deploy/package-repo/docker-compose.yml` (Volumes, Härtung, Upload-Container)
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
| `test_ingest_moves_valid_blob` | Datei in `.incoming` mit Name = SHA-256: nach `ingest.sh` liegt sie unter `blobs/<sha256>`, `.incoming` ist leer |
| `test_ingest_refuses_wrong_name_or_hash` | Name stimmt nicht mit dem Hash überein: Datei gelöscht, nichts unter `blobs/` |
| `test_ingest_refuses_oversize` | größer als `UPLOAD_MAX_BYTES`: gelöscht |
| `test_ingest_never_overwrites_blob` | `blobs/<sha256>` existiert schon: Inhalt und Zeitstempel unverändert |
| `test_ingest_cleans_stale_incoming` | Datei in `.incoming` älter als 24 Stunden: gelöscht; jüngere bleibt |
| `test_certs_expire_and_limit_days` | `upload-certs.sh issue` mit `--days 91` verweigert; mit 90 stellt es aus; `revoke` erzeugt eine Sperrliste mit der Seriennummer |
| `test_publish_warns_before_expiry` | Zertifikat mit 10 Tagen Restlaufzeit: `publish.sh` warnt, läuft aber; mit abgelaufenem Zertifikat: bricht mit klarer Meldung ab, ohne zu verbinden |
| `test_certs_list_shows_expiry` | `upload-certs.sh list` nennt Name, Seriennummer, Ablauf und Restlaufzeit |

Dazu ein Rauchtest gegen einen **Testserver mit Test-CA** (`deploy/package-repo/test-upload.sh`, nie gegen `packages.pjoter.de`); jeder Fall ist ein eigener
Ausgang im Skript, einer scheitert, dann scheitert das Skript:

| Fall | Erwartung |
| --- | --- |
| `PUT` ohne Clientzertifikat | Handshake bricht ab, nichts in `.incoming` |
| `PUT` mit Zertifikat einer **fremden** CA | Handshake bricht ab |
| `PUT` mit **abgelaufenem** Zertifikat | Handshake bricht ab |
| `PUT` mit **gesperrtem** Zertifikat (Sperrliste) | Handshake bricht ab |
| `PUT` mit TLS 1.2 | abgelehnt |
| `GET /blobs/<sha256>` auf dem Upload-Zugang | `405`; der öffentliche Block liefert dagegen `GET` |
| `PUT` auf einen Pfad außerhalb `/blobs/<64 Hex>` (auch `..`, doppelte Schrägstriche, Großbuchstaben) | `404`, nichts geschrieben |
| `PUT` auf dem **öffentlichen** Block | abgelehnt (`405`/`403`), nichts geschrieben |
| `PUT` größer als das Limit | `413`, nichts geschrieben |
| gültiges `PUT` | liegt in `.incoming`; nach `ingest.sh` unter `blobs/<sha256>`; bei falschem Hash gelöscht |
| nginx-Prozess versucht, nach `blobs/` oder `releases/` zu schreiben (Test im Container) | scheitert (`Read-only file system`) |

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
- Die **Upload-CA** und ihr privater Schlüssel: nur bei Peter oder Lars. Kein Agent erzeugt oder bekommt sie. Zertifikate für Agenten: nur nach
  Entscheidung von Peter oder Lars (S8). Der Umsetzer verwendet nur eine **Test-CA** in Tests (nie dieselbe wie in Produktion, nie im Repository).
- Der Upload-Block darf auf dem Produktionsserver erst eingeschaltet werden, wenn der Rauchtest (alle Fälle oben) auf einem Testserver bestanden und
  die Sicherheitsdurchsicht durch einen zweiten Reviewer erfolgt ist.
- Der erste Merge nach `packages`, der Dateien weglässt, veröffentlicht sofort: nur auf ausdrücklichen Auftrag.
- Vorhandene große Dateien aus dem Branch zu entfernen, ändert veröffentlichte Stände nicht inhaltlich, aber die Git-Geschichte bleibt groß;
  ein Umschreiben der Geschichte ist **nicht** Teil dieses Pakets.

## Offene Punkte, die der Umsetzer klärt und im PR begründet

- ob das Volume des Updaters harte Links zwischen `blobs/` und `releases/` erlaubt (ein Volume, kein Overlay); sonst kopieren
- ob `alpine/git` im Updater-Container `sha256sum` und `ln` in der nötigen Form hat (BusyBox)
- ob das nginx-Image des Containers das Modul `dav` für `PUT` enthält (sonst ein Image mit Modul oder ein anderer Weg zur Annahme von `PUT`, dann
  begründen); ob `ssl_crl` dort ohne Neustart neu geladen werden kann (sonst `nginx -s reload`)
- wie der Upload-Hostname und sein öffentliches Serverzertifikat eingerichtet werden (Namensauflösung, Let's Encrypt mit zweitem Namen); das macht
  Peter oder Lars, der Umsetzer beschreibt es in der README
- wie `blobs/.incoming/` begrenzt wird (eigenes Volume mit Größe, Quota oder Platzprüfung) und wie der Reload der Sperrliste ausgelöst wird

## Bekannte Grenzen

- Kein automatisches Löschen alter Blobs.
- Die Git-Geschichte des Branches `packages` schrumpft nicht.
