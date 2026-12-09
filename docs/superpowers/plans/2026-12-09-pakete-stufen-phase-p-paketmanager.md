# Phase P: Paketmanager

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** Rollback, große Pakete, Veröffentlichung ohne Git-Branch und optional Komprimierung. P4 (Rollback) ist Vorbedingung für den Desktop-Umzug
(Tor GP) und Muster für das Kernelpaket.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Bestand | `PackageStore2` (899 Zeilen): Stage, Activate, Reconcile mit `.wip/.new/.old`; Pfad `/data/.zehos-packages/v2/{active2,<id>/<ver>-r<rel>}` | `Packages/PackageStore2.cs`, `docs/PACKAGE_FORMAT.md:174` |
| Rückstufen | verboten (Activate und Resolver); unbenutzte Versionen werden gleich nach Activate entfernt | `PackageStore2.cs:256` |
| Marker „v2 eingerichtet“ | fehlt, als offene Grenze dokumentiert | `docs/PACKAGE_FORMAT.md:178` |
| Platzprüfung | `CheckSpace`: Inhalt plus 256 KiB je Paket; ohne `freeBytes`-Delegat übersprungen | `PackageService2.cs:578` |
| HTTP | fest `GET … HTTP/1.0`, `Connection: close`, kein Range; Antworten außer `identity` abgelehnt | `Network/CosmosNetworkService.cs:336`, `Update/HttpUpdateResponse.cs:63` |
| Abbruch | löscht den Versionsordner; keine Wiederaufnahme | `PackageStore2.Stage` |
| Katalog | höchstens 4 MiB und 4096 Einträge, als `byte[]` im RAM | `PackageCatalog2.cs` |
| Manifest | strikt: feste Feldreihenfolge, unbekannte Schlüssel ungültig, Kopf `zehos-package 2`; Pfade nur `usr/`, `lib/`, `etc/` | `PackageManifest2.cs:86,91` |
| Server | `updater.sh`: `git archive` vom Branch `packages` nach `releases/<commit>`, Symlink `current`, alle 300 s; `publish.sh` fehlt | `deploy/package-repo/` |
| `pkg` | im Normalbau in Textshell und Terminals; im Recovery- und Installer-Bau abgeschaltet | `Kernel.cs:591`, `ProjektZeh.csproj:44` |
| Tests | `PackageStore2Tests` (772 Zeilen) bricht nach jedem Dateischritt ab (`CrashAfterEveryStep`) | `ProjektZeh.Tests/` |

## Blöcke

### P0: Formatfahrplan (nur Doku, ein Besitzer)

- **Ziel:** einmal festlegen, wie `zehos-package 3` aussieht, damit alte Kernel nur **einen** Bruch erleben: Feld für den Pakettyp (`kernel`),
  Feld für Komprimierung je Datei, Regel für erlaubte Pfade des Typs `kernel`, Bedeutung der Größen (übertragen oder entpackt), Verhalten alter
  Kernel (lehnen am Kopf ab), Ablauf im Katalog, solange Kernel mit Format 2 im Feld sind.
- **Bereiche:** `docs/PACKAGE_FORMAT.md` (Entwurfsabschnitt), kein Code.
- **Braucht:** E12; für das Komprimierungsfeld genügt ein Platzhalter bis N5.
- **Liefert:** die Vorgabe für P3 und K3. `PackageManifest2.cs` bekommt danach **einen** Besitzer je Zeitpunkt.
- **Abnahmeskizze:** P3 und K3 lassen sich ohne weitere Formatfragen schneiden.

### P1: Veröffentlichen ohne Git-Branch

- **Ziel:** `publish.sh` lädt einen fertigen, signierten Stand nach `releases/<n>` und schaltet `current` um, wie `updater.sh` es heute tut; der
  Server lehnt Änderungen an schon veröffentlichten Versionen ab; GPL-Quellen liegen daneben, ohne die 100-MB-Grenze von GitHub.
- **Bereiche:** `deploy/package-repo/` (Skripte, nginx, README), `scripts/package2.py` nur falls der Katalog anders zusammengestellt wird. Kein
  Kernelcode, solange das Verzeichnislayout bleibt.
- **Braucht:** E3. Der private Schlüssel bleibt außerhalb des Servers; signiert wird vor dem Upload.
- **Offen:** Bleibt der Branch `packages` als Archiv und Review-Weg, oder ersetzt der Upload ihn? Wie wird „nur auf ausdrücklichen Auftrag“
  durchgesetzt, wenn kein PR mehr dazwischen liegt?
- **Abnahmeskizze:** Upload eines Testpakets auf einen Testserver; zweiter Upload derselben Version mit anderem Inhalt wird abgelehnt; `pkg update`
  im Gast sieht den neuen Stand; Zurückschalten auf den vorigen Stand geht.
- **Parallel:** zu allem; eigene Dateien.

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
- **Bereiche:** `PackageManifest2.cs`, `PackageStore2.Stage` und `VerifyFile`, `PackageCatalog2` (Summen), `scripts/package2.py`,
  `scripts/build-native-package.py`, `docs/PACKAGE_FORMAT.md`, `docs/PAKETE_ERSTELLEN.md`, neue Bibliothek im Kernel.
- **Braucht:** P0, N5, P2b. Freigabepunkte: neue Abhängigkeit, erster Merge komprimierter Pakete nach `packages`.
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
- **Bereiche:** `ProjektZeh.csproj` (Schalter), `Kernel.cs` (`#if ZEHOS_PACKAGES`), Recovery-Bau.
- **Braucht:** P4b, E10. Heute hängen `pkg` und der Linux-Lauf am selben Schalter; gebraucht wird der Bestand ohne Netz und ohne Lauf.
- **Abnahmeskizze:** Recovery-Bau startet, `pkg rollback` schaltet zurück, Normalbau startet danach mit dem alten Stand.

## Reihenfolge und Parallelität

| Block | P0 | P1 | P2a | P2b | P2c | P2d | P3 | P4a | P4b | P4c |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| braucht | E12 | E3 | – | P2a, P4a | – | P4a | P0, N5, P2b | – | P4a | P4b, E10 |
| Engstelle | `PACKAGE_FORMAT.md` | – | `CosmosNetworkService.cs` | `PackageStore2.cs` | `PackageCatalog2.cs` | `PackageService2.cs` | `PackageStore2.cs`, `PackageManifest2.cs` | `PackageStore2.cs` | `PackageShellCommands.cs` | `Kernel.cs` |

Gleichzeitig möglich: P0, P1, P2a, P2c, P4a. `PackageStore2.cs` wird nacheinander von P4a, P2b und P3 geändert, in dieser Reihenfolge.
`docs/PACKAGE_FORMAT.md` ändert jeder Block nur in seinem eigenen Abschnitt.
