# Phase P: Paketmanager

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** Rollback, große Pakete, Veröffentlichung ohne Git-Branch und optional Komprimierung. P4 (Rollback) ist Vorbedingung für den Desktop-Umzug
(Tor GP) und Muster für das Kernelpaket.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Bestand | `PackageStore2` (899 Zeilen): Stage, Activate, Reconcile mit `.wip/.new/.old`; Pfad `/data/.zehos-packages/v2/{active2,<id>/<ver>-r<rel>}` | `Packages/PackageStore2.cs`, `docs/PACKAGE_FORMAT.md:174` |
| Rückstufen | verboten (Activate und Resolver); unbenutzte Versionen werden gleich nach Activate entfernt | `PackageStore2.cs:301` |
| Lesen | jede Formatabweichung sperrt den ganzen Bestand, nicht nur das eine Paket | `docs/PACKAGE_FORMAT.md`, „Lesen“ |
| Marker „v2 eingerichtet“ | fehlt, als offene Grenze dokumentiert | `docs/PACKAGE_FORMAT.md:178` |
| Platzprüfung | `CheckSpace`: Inhalt plus 256 KiB je Paket; ohne `freeBytes`-Delegat übersprungen | `PackageService2.cs:578` |
| HTTP | fest `GET … HTTP/1.0`, `Connection: close`, kein Range; Antworten außer `identity` abgelehnt | `Network/CosmosNetworkService.cs:336`, `Update/HttpUpdateResponse.cs:63` |
| Abbruch | löscht den Versionsordner; keine Wiederaufnahme | `PackageStore2.Stage` |
| Katalog | höchstens 4 MiB und 4096 Einträge, als `byte[]` im RAM | `PackageCatalog2.cs` |
| Manifest | strikt: feste Feldreihenfolge, unbekannte Schlüssel ungültig, Kopf `zehos-package 2`; Pfade nur `usr/`, `lib/`, `etc/` | `PackageManifest2.cs:86,91` |
| Server | `updater.sh`: `git archive` vom Branch `packages` nach `releases/<commit>`, Symlink `current`, alle 300 s; `publish.sh` fehlt | `deploy/package-repo/` |
| `pkg` | im Normalbau in Textshell und Terminals; im Recovery- und Installer-Bau abgeschaltet | `Kernel.cs:593`, `ProjektZeh.csproj:44` |
| Tests | `PackageStore2Tests` (772 Zeilen) bricht nach jedem Dateischritt ab (`CrashAfterEveryStep`) | `ProjektZeh.Tests/` |

## Blöcke

### P0: Formatfahrplan (nur Doku, ein Besitzer)

- **Ziel:** einmal festlegen, wie `zehos-package 3` aussieht, damit alte Kernel nur **einen** Bruch erleben: Feld für den Pakettyp (`kernel`),
  Feld für Komprimierung je Datei, neue Fähigkeiten (voller Dateizugriff für L2c, Systemdienste für L3, Compositor für L4d), Kennzeichen „Dienst“
  (S2), Regel für erlaubte Pfade des Typs `kernel`, Bedeutung der Größen (übertragen oder entpackt), Verhalten alter
  Kernel (lehnen am Kopf ab), Ablauf im Katalog, solange Kernel mit Format 2 im Feld sind.
- **Bereiche:** `docs/PACKAGE_FORMAT.md` (Entwurfsabschnitt), kein Code.
- **Braucht:** E12; für das Komprimierungsfeld genügt ein Platzhalter bis N5.
- **Muss regeln:** Ein aktives Format-3-Paket sperrt auf einem Kernel ohne P0b den **ganzen** Bestand. Fällt Phase K auf einen solchen Kernel
  zurück, wären alle Pakete weg, auch der Desktop. Entweder dürfen Format-3-Pakete erst aktiv werden, wenn kein Startplatz mehr einen älteren Kernel
  enthält, oder der Bestand lernt in P0b, unbekannte Pakete einzeln zu überspringen (hilft nur Kerneln ab P0b).
- **Liefert:** die Vorgabe für P0b.
- **Abnahmeskizze:** P0b, P3, K3, L2c, L3a, L4d und S2 lassen sich ohne weitere Formatfragen schneiden.

### P0b: Parser für Format 3

- **Ziel:** `PackageManifest2` liest Format 2 und Format 3 mit **allen** in P0 festgelegten Feldern und Werten. Felder ohne Umsetzung (etwa
  Komprimierung vor P3) werden gelesen und führen zu einer sauberen Ablehnung „noch nicht unterstützt“. Danach ändert kein anderer Block den Parser.
- **Bereiche:** `Packages/PackageManifest2.cs`, `PackageCatalog2.cs` (falls der Katalog den Typ kennen muss), `scripts/package2.py`,
  `PackageManifest2Tests` (725 Zeilen), `docs/PACKAGE_FORMAT.md`.
- **Braucht:** P0.
- **Abnahmeskizze:** Hosttests für jedes neue Feld (gültig, doppelt, falsche Reihenfolge, unbekannter Wert); Format-2-Pakete unverändert gültig;
  ein Kernel vor P0b lehnt Format 3 am Kopf ab (im Gast mit dem Vorgängerabbild geprüft).

### P1: Veröffentlichen ohne Git-Branch

- **Entschieden (E3):** Der Branch `packages` bleibt für Manifeste, Signaturen und Katalog, mit PR und Review wie bisher. Nur die Inhaltsdateien
  und GPL-Quellen gehen direkt auf den Server.
- **Ziel:** `publish.sh` lädt die Inhaltsdateien einer Version auf den Server; `updater.sh` führt Branch und hochgeladene Dateien zu einem Stand
  zusammen und schaltet `current` erst um, wenn jede im Manifest genannte Datei mit passendem Hash da ist; der Server lehnt Änderungen an schon
  veröffentlichten Versionen ab.
- **Bereiche:** `deploy/package-repo/` (Skripte, nginx, README), `scripts/package2.py` nur falls der Katalog anders zusammengestellt wird. Kein
  Kernelcode, solange das Verzeichnislayout bleibt.
- **Braucht:** E3. Der private Schlüssel bleibt außerhalb des Servers; signiert wird vor dem Upload.
- **Offen:** Hosting und wer den Upload-Zugang hat (Peter, Lars). Der Merge in `packages` bleibt der Moment der Veröffentlichung; ein Upload ohne
  Merge macht nichts sichtbar.
- **Abnahmeskizze:** Upload eines Testpakets auf einen Testserver; zweiter Upload derselben Version mit anderem Inhalt wird abgelehnt; `pkg update`
  im Gast sieht den neuen Stand; Zurückschalten auf den vorigen Stand geht.
- **Parallel:** zu allem; eigene Dateien.

### P5: Paketcode ohne Linux-Lauf

- **Ziel:** Bestand, Katalog, Prüfung und Abruf lassen sich in Bauten ohne Linux-Lauf einschalten. Heute schaltet `ZehOSPackages=false` in Recovery,
  Sicherheits-Recovery und Installer alles zusammen ab (`ProjektZeh.csproj:44`), und `ZehOSLinuxRun` verlangt `ZehOSPackages`.
- **Bereiche:** `ProjektZeh.csproj` (Schalter trennen), `Kernel.cs` (`#if ZEHOS_PACKAGES` an 7 Stellen), Recovery- und Installer-Bau.
- **Braucht:** nichts.
- **Wird gebraucht von:** P4c (Rollback im Recovery-Bau), K3 (Kernelpaket aus dem Katalog im Recovery-Bau), D6 (Installer befüllt den Bestand).
- **Abnahmeskizze:** Recovery-Bau mit Bestand, ohne Lauf, startet; Größe des Abbilds vorher und nachher im Bericht; Normalbau unverändert.

### P2a: HTTP Range im Client

- **Ziel:** `Exchange` kann einen Bereich anfordern, der Antwortparser versteht `206` und `Content-Range`.
- **Bereiche:** `Network/CosmosNetworkService.cs`, `Update/HttpUpdateResponse.cs`, `Packages/CosmosHttpsPackageSource.cs`, Tests. Der Client wird
  auch von Update und `fetch` benutzt: deren Verhalten bleibt.
- **Braucht:** nichts. nginx liefert Bereiche für statische Dateien; in P1 prüfen.
- **Abnahmeskizze:** Hosttests für `206`, falschen Bereich und Server ohne Range (Rückfall auf vollständiges Laden).

### P2b: Wiederaufnahme im Bestand

- **Ziel:** Ein abgebrochener Download setzt an der Teildatei fort; der Hash stimmt am Ende trotzdem.
- **Bereiche:** `PackageStore2.Stage` (Teildatei behalten, Hash-Stand neu aufbauen, weil `HashingStream` beim Schreiben hasht),
  `PackageService2`, Reconcile (Teildateien nicht als Müll löschen, aber begrenzen), Tests.
- **Braucht:** P2a, P4a (beide ändern `PackageStore2.cs`; P4a zuerst).
- **Abnahmeskizze:** Abbruch nach jedem Schritt wie in den bestehenden Tests, dazu Abbruch mitten in einer Datei; Gastlauf mit getrennter
  Verbindung bei einem Paket über 100 MB.

### P2c: Katalog

- **Ziel:** Der Katalog wird streamend gelesen oder aufgeteilt, damit 4 MiB und der Speicherbedarf beim Parsen keine Grenze für die Paketzahl sind.
- **Bereiche:** `PackageCatalog2.cs`, `scripts/package2.py`, Tests, `docs/PACKAGE_FORMAT.md`.
- **Braucht:** nichts. Aufteilen wäre eine Formatänderung und gehört dann in P0.
- **Hinweis:** Heute gibt es wenige Pakete; der Block ist erst nötig, wenn die Grenze näher rückt. Empfehlung: zurückstellen und nur messen.

### P2d: Platzprüfung nachschärfen

- **Ziel:** Die Prüfung ist Pflicht (kein Überspringen ohne Delegat im Produktweg) und rechnet behaltene Rollback-Stände und Teildateien ein.
- **Bereiche:** `PackageService2.CheckSpace`, Zusammenbau in `Kernel.cs`, Tests.
- **Braucht:** P4a.
- **Abnahmeskizze:** Installation auf fast voller Wegwerfplatte bricht vor dem Laden mit verständlicher Meldung ab; der aktive Stand bleibt.

### P3: Komprimierung je Datei (optional)

- **Ziel:** Dateien können komprimiert übertragen werden; der Hash gilt für den entpackten Inhalt; Grenzen gegen Entpackbomben.
- **Bereiche:** `PackageStore2.Stage` und `VerifyFile` (das Feld liest P0b schon), `PackageCatalog2` (Summen), `scripts/package2.py`,
  `scripts/build-native-package.py`, `docs/PACKAGE_FORMAT.md`, `docs/PAKETE_ERSTELLEN.md`, neue Bibliothek im Kernel.
- **Braucht:** P0b, N5, P2b. Freigabepunkte: neue Abhängigkeit, erster Merge komprimierter Pakete nach `packages`.
- **Abnahmeskizze:** Hosttests für beschädigten Strom, falsche Länge, Überschreiten der Entpackgrenze; Gastlauf mit einem großen Paket; alter Kernel
  lehnt das Paket sauber ab.

### P4a: Rollback im Bestand

- **Ziel:** Der Bestand behält die letzten N aktiven Stände samt ihrer Versionen, führt eine Verlaufsdatei und kann auf einen früheren Stand
  zurückschalten, absturzfest wie Activate. Dazu der Marker „v2 eingerichtet“.
- **Bereiche:** `PackageStore2.cs` (Activate, Reconcile, `CollectUnused`), Format von `active2` bzw. neue Verlaufsdatei, `PackageService2.cs`,
  `PackageStore2Tests`, `docs/PACKAGE_FORMAT.md`.
- **Braucht:** nichts.
- **Zu klären im Block:** Das Rückstufungsverbot schützt vor untergeschobenen alten Versionen. Rollback darf deshalb nur auf einen Stand gehen, der
  **lokal schon aktiv war**, nie auf eine beliebige ältere Version aus dem Netz. Laufende Programme sind an einen Indexstand gebunden (`BoundUsers`).
- **Abnahmeskizze:** `CrashAfterEveryStep` für Rollback; nach Rollback und Neustart ist der alte Stand aktiv und vollständig; die Aufräumregel
  hält genau N Stände.

### P4b: `pkg rollback` und Oberfläche

- **Ziel:** Befehl `pkg rollback` (mit Anzeige der Stände) in der Shell; optional Schaltfläche in der Paketverwaltung.
- **Bereiche:** `Shell/PackageShellCommands.cs`, `Packages/PackageOperations.cs`, optional `Apps/Packages/PackageManagerApp.cs`, Handbuch.
- **Braucht:** P4a; #1106 gemergt (ändert `PackageOperations` und die App).
- **Abnahmeskizze (Tor GP):** Im Gast ein absichtlich kaputtes Paket installieren, in der Textshell zurückrollen, Programm startet wieder.

### P4c: Rollback ohne Normalbau

- **Ziel:** Rollback ist auch erreichbar, wenn der Normalbau nicht mehr sinnvoll bedienbar ist.
- **Bereiche:** Befehlstabelle des Recovery-Baus in `Kernel.cs`, Recovery-Bau.
- **Braucht:** P4b, P5, E10.
- **Abnahmeskizze:** Recovery-Bau startet, `pkg rollback` schaltet zurück, Normalbau startet danach mit dem alten Stand.

## Reihenfolge und Parallelität

| Block | braucht | Engstelle |
| --- | --- | --- |
| P0 | E12 | `docs/PACKAGE_FORMAT.md` |
| P0b | P0 | `PackageManifest2.cs` (einziger Block, der den Parser ändert) |
| P1 | E3 | – |
| P2a | – | `Network/CosmosNetworkService.cs` |
| P2b | P2a, P4a | `PackageStore2.cs`, `PackageService2.cs` |
| P2c | – | `PackageCatalog2.cs` |
| P2d | P4a | `PackageService2.cs`, `Kernel.cs` |
| P3 | P0b, N5, P2b | `PackageStore2.cs` |
| P4a | – | `PackageStore2.cs`, `PackageService2.cs` |
| P4b | P4a | `Shell/PackageShellCommands.cs`, `PackageOperations.cs` |
| P4c | P4b, P5, E10 | `Kernel.cs` |
| P5 | – | `ProjektZeh.csproj`, `Kernel.cs` |

Gleichzeitig möglich: P0, P1, P2a, P2c, P4a, P5. `PackageStore2.cs` wird nacheinander von P4a, P2b und P3 geändert, `PackageService2.cs` von P4a,
P2d und P2b. P2c und P0b teilen `PackageCatalog2.cs` nur, wenn der Katalog den Pakettyp führen soll; dann P2c nach P0b.
`docs/PACKAGE_FORMAT.md` ändert jeder Block nur in seinem eigenen Abschnitt.
