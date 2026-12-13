# Paketformat und Paketverwaltung

Stand: 6. Dezember 2026 (N5-K Stufe 2, #867). **Format 2** (native Linux-Pakete, Laufzeit `linux-x64-v1`, Abschnitt „Format 2“ unten) ist das einzige Format, das ZehOS installiert und startet. **Format 1** (Wasm-Pakete, Laufzeitprofil `zehos-wasm32-v1`) ist mit der Wasm-Laufzeit entfernt und nur noch lesbar. Implementierung in `ProjektZeh/Packages/`, Shellbefehle in `ProjektZeh/Shell/PackageShellCommands.cs`, Hostwerkzeuge `scripts/package2.py` (Pakete und Katalog) und `scripts/build-package.py` (daraus nutzt `package2.py` Schlüssel und Signatur; `keygen` erzeugt den Schlüssel).

## Repository

Ein Repository ist ein HTTPS-Verzeichnis (oder, mit `--from`, ein lokaler Ordner) ohne Archive:

```text
catalog2                                 signierter Katalog (Format 2)
catalog2.sig                             64-Byte-Ed25519-Signatur über catalog2
<id>/<version>-r<release>/manifest       signiertes Manifest
<id>/<version>-r<release>/manifest.sig   64-Byte-Ed25519-Signatur über manifest
<id>/<version>-r<release>/files/<pfad>   Paketdateien, genau wie im Manifest gelistet
```

Jede Datei wird mit einem eigenen `GET` ohne Umleitungen, ohne Transfer-/Inhaltscodierung und mit `Content-Length` geladen. Die Zertifikatsprüfung ist dieselbe wie bei `fetch`. Ein `catalog` (Format 1) daneben wird nicht mehr gelesen.

Teilabrufe: Der Client kann eine Inhaltsdatei mit `Range: bytes=<n>-` ab einem Versatz anfordern (Wiederaufnahme, P2b). Er nimmt dann nur Status 206 mit `Content-Range: bytes <n>-<Länge-1>/<Länge>` und passender `Content-Length` an. Antwortet der Server mit 200, gilt das als „keine Teilabrufe“, und der Client lädt die Datei von vorn. Manifest, Signatur und Katalog werden immer ganz geladen.

## Format 1 (Wasm, nur noch lesend)

Seit #867 kann ZehOS keine Wasm-Pakete mehr installieren, aktualisieren oder starten; der Wasm-Lader, WAMR, `zehos_v1` und das AOT-Format (`.aot`, `wamrc`) sind entfernt. Der Bestand früher installierter Pakete bleibt lesbar, damit der Benutzer ihn aufräumen kann:

- **Bestand:** `/data/.zehos-packages/apps/<id>/{active,<version>/{manifest,manifest.sig,files/...}}` (unverändert). `PackageManifest.Parse` und `PackageStore` lesen ihn weiter (Manifest `zehos-package 1`, `runtime=zehos-wasm32-v1`, `entry` mit Endung `.wasm`, `capability=net|storage`, `min-kernel`, `file`-Zeilen). Das Manifest ist wie bei Format 2 signiert; `PackageStore.ReadActive` prüft Signatur und Marker.
- **Anzeige:** `pkg list` zeigt ein altes Wasm-Paket als `<id> <version> installiert (Wasm, startet nicht mehr; pkg remove <id>)`.
- **Entfernen:** `pkg remove <id>` entfernt den Wasm-Bestand (und eine native Version derselben `id`, nativ zuerst). `pkg upgrade <id>` für ein nur als Wasm installiertes Paket meldet „nur als Wasm-Paket installiert“ und ändert nichts.
- **Katalog:** Ein `catalog` (v1) wird nicht mehr geladen; `pkg update` und `install` arbeiten nur mit `catalog2`.
- **Entfallen:** `pkg install-local` (Wasm-Ordner), `run --pkg <id> --wasm`, `.aot`-Dateien, neue Pakete in Format 1, die Hostdienste für Wasm-Apps (`poll_event`, `pointer_capture`, `raster_*`) und der Unterbefehl `aot` von `build-package.py` (samt `package --aot-file`, `wamrc`-Zulassung und `check-aot-redzone.py`). `build-package.py package` und `catalog` für Format 1 bleiben vorerst im Skript, haben aber keinen Installationsweg mehr (die Gastproben lehnen `--wasm-package` ab); `build-package.py` selbst bleibt, weil `scripts/package2.py` Signatur und Schlüssel daraus lädt. Neue Pakete baut `scripts/package2.py`. Die Geschichte steht in den früheren Fassungen dieser Datei (Git) und in [WASM_FEASIBILITY.md](WASM_FEASIBILITY.md).

## Vertrauensschlüssel

Pakete verwenden einen eigenen Ed25519-Schlüssel, nicht den Kernelupdate-Schlüssel. Der öffentliche Schlüssel kommt nur über `-p:ZehOSPackageKeyPath=<Datei mit Base64 der 32 Bytes>` in einen Build. Ohne ihn sind alle ändernden `pkg`-Befehle gesperrt.

Für Tests mit lokalem HTTPS-Repository ergänzt `-p:ZehOSPackageTestCaPath=<PEM>` die TLS-Wurzeln, aber nur für Paketdownloads.

## Befehle

```text
pkg list                                   installierte und verfügbare Pakete, eine Zeile je id (alte Wasm-Pakete als „startet nicht mehr“)
pkg source [<https-URL>/]                  Quelle anzeigen oder setzen (Admin)
pkg update  [--from <Verzeichnis>]         signierten Katalog catalog2 laden (Admin, Hintergrundauftrag)
pkg install [--from <Verzeichnis>] <id>... aus dem Katalog installieren, samt Abhängigkeiten (Admin, Hintergrundauftrag)
pkg upgrade [--from <Verzeichnis>] [<id>]  auf Katalogversionen aktualisieren (Admin)
pkg remove <id>                            Paket aus jedem Bestand entfernen, in dem es liegt, auch ein altes Wasm-Paket (Admin)
pkg remove --unused                        automatisch installierte Pakete ohne Nutzer entfernen (Admin)
pkg rollback                               letzten Paketwechsel zurücknehmen, genau ein Schritt (Admin, Hintergrundauftrag)
pkg resolve <pfad>                         Pfad im Paketindex nachschlagen (Diagnose)
pkg cancel                                 Abbruch des laufenden Auftrags dieser Sitzung anfordern
```

Im Recovery-Bau (`-p:ZehOSRecovery=true`, nicht im Sicherheits-Recovery und nicht im Installer) gibt es `pkg` nur als Rettungsbefehl mit `pkg list`, `pkg rollback` und `pkg cancel`. Er braucht kein Netz und startet keine Programme.

IPv4 wird beim Boot automatisch per DHCP konfiguriert; ohne DHCP-Server ist `net static` nötig. `install` und `upgrade` laden zuerst den signierten Katalog und brechen bei einem Abruffehler ab. Während des Auftrags erscheint in der aufrufenden Shell eine laufend ersetzte Statuszeile; `pkg cancel` bricht ab. `pkg install` und `pkg upgrade` laden den Katalog selbst. Native Pakete startet der Standardkernel (seit #932); ein Bau mit `-p:ZehOSLinuxRun=false` zeigt `pkg list` verfügbare Pakete mit „startet in diesem Kernel nicht“, installiert aber keine. Ergebniszeilen nennen die Version samt Revision, etwa `doom 2.0.0-r1 installiert (mit musl 1.2.6-r3).` Sicherheits-Recovery und Installer bieten keinen `pkg`-Befehl. Ein laufendes Paket lässt sich weder entfernen noch aktualisieren. Die Standardquelle ist `https://packages.pjoter.de/`.

## Paket bauen

Schlüssel erzeugen, Paket und Katalog signieren (Einzelheiten im Abschnitt „Werkzeug“ unter Format 2 und in [PAKETE_ERSTELLEN.md](PAKETE_ERSTELLEN.md)):

```bash
python3 scripts/build-package.py keygen <Schlüsselordner>
python3 scripts/package2.py package --key <Schlüsselordner>/private.pem --repo <repo> --spec <paket>.toml <datei>=<pfad> ...
python3 scripts/package2.py catalog --key <Schlüsselordner>/private.pem --repo <repo> --generation 1
```

Den privaten Schlüssel nicht ins Repository legen. Veröffentlichte Versionen sind unveränderlich; eine Änderung braucht eine neue Version oder Revision und eine höhere Katalog-Generation. Der Katalog führt je Paket nur die höchste Version; ältere Versionsordner bleiben auf dem Server liegen.

## Server und Prüfstand

Das öffentliche Repository liegt unter `https://packages.pjoter.de/`. Ausgeliefert wird es von `deploy/package-repo` (Docker-Compose mit nginx und einem `updater`, der den Branch `packages` alle 5 Minuten nachzieht). Neue Pakete werden mit dem privaten Herausgeberschlüssel gebaut und per Pull Request in den Branch `packages` gebracht; nach dem Merge übernimmt der Server sie von selbst.

**Große Dateien:** Dateien ab 50 MiB dürfen im Branch fehlen. Sie liegen auf dem Server unter `blobs/<sha256>` (Upload per HTTPS mit Clientzertifikat, `deploy/package-repo/publish.sh`, geprüft und übernommen von `ingest.sh`). Der Updater ergänzt jede Datei, die ein Manifest als `exec=`/`file=` nennt (Pfad `<id>/<version>/files/…`) oder die `sources/<name>/BLOBS` nennt, als harten Link auf den Blob und prüft die Größe; fehlt ein Blob oder stimmt die Größe nicht, scheitert die Veröffentlichung und `current` bleibt. Eine Datei im Branch gilt vor dem Blob. Das Layout, das ZehOS sieht, ist unverändert; der Hash prüft weiter der Kernel.

Gastproben der Paketverwaltung (QEMU/KVM, lokales Testrepo mit Testschlüssel): `scripts/test-package2-guest.py` (Installation, Entfernen, Neustart), `scripts/test-package2-dyn-guest.py` (dynamisch gelinktes Programm mit musl, kaputtes ELF), `scripts/test-package2-upgrade-live-guest.py` (Upgrade bei laufendem Programm), `scripts/test-package2-all.py` (alle drei als Matrix); Einzelheiten im Abschnitt „Werkzeug“ unten. Der Kernel dafür braucht `-p:ZehOSLinuxRun=true`. VMware und echte Hardware sind nicht geprüft.

Mehrere Gastläufe (auch mit verschiedenen `ZEHOS_QEMU_SMP`) arbeitet `scripts/run-guest-suite.py` im Hintergrund und parallel ab, statt sie nacheinander im Vordergrund abzuwarten. Die Suite ist eine JSON-Liste (Beispiel `scripts/guest-suites/e5j.json`, Platzhalter `{iso}` usw. kommen aus `--var`; die dortigen `note`-Felder nennen ungeprüfte Annahmen):

```powershell
py -3 scripts/run-guest-suite.py scripts/guest-suites/e5j.json --out .tools/suite-1 --var iso=<ISO> --var key=<private.pem> --detach  # gibt den Ordner aus und kehrt zurück
py -3 scripts/run-guest-suite.py --status .tools/suite-1   # summary.md; Exit 0 alles bestanden, 1 Fehlschlag, 2 läuft noch
```

E4.0-Qualifikation (`scripts/guest-suites/e4-0.json`): Standard sind **3 Wiederholungen** (nicht 5). Aufruf mit `--parallel 3` (die Wiederholungen laufen gleichzeitig); darin startet `test-storage-ext2-root.py` die Abbruchläufe mit `--parallel 2`, es laufen also bis zu 3 × 2 QEMU-Prozesse zugleich. Die QMP-Ports reserviert `free_port()` in `scripts/test-wasm-doom-desktop.py` prozessübergreifend per `flock`-Sperrdatei (`<tmp>/zehos-qmp-ports-<uid>/<port>.lock`), damit zwei Prozesse nie denselben Port ziehen.

```sh
python3 scripts/run-guest-suite.py scripts/guest-suites/e4-0.json --out .tools/suite-e40 --var iso=<ISO mit -p:ZehOSStorageRootProbe=true> --parallel 3 --detach
```

Jeder Lauf schreibt `<name>-<i>/log.txt` unter `--out`; `summary.json` und `summary.md` werden nach jedem Lauf neu geschrieben. `--parallel N` begrenzt die gleichzeitigen Läufe (Standard `min(4, CPUs/2)`), ein Lauf über seinem `timeout` wird samt Kindprozessen beendet.

`--accel whpx` läuft ohne Snapshot, weil QEMU unter WHPX kein `savevm` erlaubt; jede VM richtet sich dann selbst ein. `--accel kvm` läuft ebenfalls ohne Snapshot, weil `savevm` unter KVM nicht geprüft ist; die VM startet mit `-cpu qemu64,+rdrand,+rdseed` (siehe `COSMOS_SUPPORT.md`). Dasselbe gilt für `--no-snapshot` und für `--source` (nur Szenario `full`). Voraussetzungen sind wasi-sdk 25 (`--wasi-sdk`, sonst `WASI_SDK_PATH` oder `.tools/wasi-sdk-25.0-x86_64-windows`), OpenSSL für `build-package.py` und `qemu-img` neben QEMU. Ändern sich ISO, Repository, QEMU-Version oder Geräte, legt das Skript einen neuen Snapshot an; ändert sich der Vorbereitungsablauf im Skript, ist `SNAPSHOT_FORMAT` zu erhöhen.

## Format 2 (native Pakete)

Vorarbeit für native Pakete (Laufzeit `linux-x64-v1`, [Plan](superpowers/plans/2026-11-24-ladybird-p-paketdienst-vorarbeit.md), [Entwurf, Abschnitt 7](superpowers/specs/2026-11-24-native-pakete-design.md#7-paketdienst-v2)). Die Shell erreicht den Dienst über die gemeinsamen `pkg`-Befehle (seit PKG-B; vorher `pkg native`, Abschnitt „Dienst und Index“); gestartet werden die Pakete in jedem Kernel mit Linux-Lauf (Standardbau seit #932, nicht mit `-p:ZehOSLinuxRun=false`; `run --pkg`, Startmenü). Vertrauen und Signatur sind dieselben wie bei Version 1 (`PackageTrust`).

### Manifest

Implementierung `ProjektZeh/Packages/PackageManifest2.cs` (`PackageManifest2.Parse`, wirft nie). `Bytes` ist eine Kopie der Eingabe, aus der auch geparst wurde; die Signatur ist über genau diese Bytes zu prüfen. Fehlermeldungen geben Eingabetext nur gekürzt (höchstens 64 Zeichen) und auf druckbares ASCII gefiltert wieder. UTF-8 ohne BOM, nur LF (ein CR irgendwo ist ungültig), jede Zeile mit LF abgeschlossen, Felder genau in dieser Reihenfolge, höchstens 1 MiB:

```text
zehos-package 2
id=hello
version=1.2.3
release=4
runtime=linux-x64-v1
license=MIT OR Apache-2.0
name=Hallo Welt
entry=usr/bin/hello
capability=net
capability=storage
capability=files
memory-mib=256
min-kernel=0.5.0
depends=musl>=1.2.5-r1
provides=so:libhello.so.1
exec=<sha256 klein> <bytes> usr/bin/hello
file=<sha256 klein> <bytes> usr/lib/libhello.so.1
link=usr/lib/libhello.so libhello.so.1
end
```

- Pflicht sind `id`, `version`, `release`, `runtime`, `license` (lückenlos am Anfang) und mindestens eine `exec`- oder `file`-Zeile. Unbekannte Schlüssel, Leerzeilen, doppelte Einzelfelder und Felder an falscher Stelle sind ungültig.
- `id`, `version`: wie Version 1. `release`: Paketrevision 1–9999 ohne führende Null. Version und Revision zusammen schreiben sich kanonisch `1.2.3-r4` (`PackageVersion2`); verglichen wird erst die Version, dann die Revision.
- `runtime`: genau `linux-x64-v1`.
- `license`: SPDX-Ausdruck, 1–64 Zeichen aus `A–Z a–z 0–9 . + - ( )` und Leerzeichen. Die SPDX-Grammatik prüft der Kernel nicht.
- `name`: wie Version 1, nur zusammen mit `entry`. `entry`: Pfad einer `exec`-Zeile (nicht `file`, nicht `link`). Bibliotheken haben beides nicht; ein Programm darf `entry` ohne `name` haben.
- `capability=net|storage|files`: je höchstens einmal, in dieser Reihenfolge. `net` und `storage` wie Version 1 (`storage` als `/save`). `files` (N7-home) gibt dem Programm mit angemeldetem Konto `HOME=/home/<konto>` und die dauerhaften Ordner `~/.<id>` und `~/Downloads` aus dem Home des Kontos, sonst nichts davon; Einzelheiten in [LINUX_ABI.md](LINUX_ABI.md).
- `memory-mib`: 1–4096, nur zusammen mit `entry`. `min-kernel`: wie Version 1.
- `depends=<id>>=<version>-r<release>`: 0–64 Zeilen, ordinal nach `id`, keine doppelte `id`, nicht das eigene Paket (`PackageDependency`).
- `provides=so:<soname>`: 0–64 Zeilen, ordinal, `<soname>` 1–200 Zeichen aus `A–Z a–z 0–9 . _ + -`. `Provides` enthält den Wert samt `so:`.
- `exec`/`file`: Aufbau wie `file` in Version 1; `exec` markiert ausführbare Dateien. Beide zusammen ordinal nach Pfad, höchstens 4096, Summe höchstens 1 GiB (exakt 1 GiB ist erlaubt).
- `link=<pfad> <ziel>`: höchstens 4096, ordinal nach Pfad. Das Ziel ist kanonisch relativ zum Ordner des Links: null oder mehr führende `../`, danach mindestens eine normale Komponente (kein `.`, kein `..` mitten im Pfad, kein `/` am Anfang oder Ende). Das aufgelöste Ziel muss selbst ein gültiger Pfad nach der Regel unten sein (unter `usr/`, `lib/` oder `etc/`, höchstens 200 Zeichen); Ziele wie `/dev`, `/data`, `/save` oder `/tmp` sind damit ausgeschlossen. Weil `..` nur vorne steht und kein Link Ordner eines anderen Eintrags sein kann, entspricht die textuelle Auflösung der tatsächlichen.
- Linkketten: Der Parser folgt jedem Ziel durch die Links desselben Manifests (ohne Groß-/Kleinschreibung). Ungültig ist, wenn ein Schritt auf den Link selbst, einen seiner Ordner oder einen Pfad unter ihm zeigt, mehr als 40 Links aufeinander folgen (damit auch jeder Kreis über mehrere Links) oder der Pfad dabei länger als 200 Zeichen würde. Links auf Pfade anderer Pakete kann erst der Bestand (P3) prüfen.
- Pfade (auch von `entry` und `link`): wie Version 1, dazu `+` als Zeichen, höchstens 200 Zeichen, beginnend mit `usr/`, `lib/` oder `etc/`. Doppelte Pfade (auch nur in Groß-/Kleinschreibung verschieden, auch `link` gegen `exec`/`file`) sind ungültig, ebenso ein Pfad, der zugleich Ordner eines anderen ist.

### Format 3 (Zusätze)

Seit P0b liest der Parser neben `zehos-package 2` auch `zehos-package 3`. Format 3 ist Format 2 mit vier Zusätzen: Kernelpaket (`runtime=zehos-kernel-v1`), Dienstkennzeichen (`start=boot|login`), die Fähigkeiten `userfiles`, `system`, `compositor` und komprimierte Dateien (`packed=zstd …`). Ein Manifest im Format 3 muss `min-kernel` tragen; ein Paket ohne Zusatz bleibt Format 2. Die vollständige Festlegung steht in [specs/2026-12-09-paketformat-3.md](superpowers/specs/2026-12-09-paketformat-3.md). **Regel 4 (P0c-B, Spec §8.4):** Ein aktives Paket, dessen Manifest bei stimmender Signatur und stimmendem Hash eine neuere Kopfzeile trägt (`zehos-package 4` und höher), sperrt den Bestand nicht mehr: Es fehlt im Index, `pkg list` zeigt `<id> <version> installiert (nicht lesbar, neueres Format)`, `install` und `upgrade` übernehmen seine Zeile in `active2` unverändert, und nur `pkg remove <id>` entfernt es. Signatur- oder Hashfehler sperren weiter. Gilt erst für Kernel ab P0c; ältere sperren weiter (Regel 3 bleibt Pflicht).

Schutz beim Rückfall (P0c-A, Festlegung §8, Regeln 1 und 2): `PackageStore2` fragt über `oldestBootableKernel` die kleinste Kernelversion der Startplätze ab. Liegt sie unter `PackageManifest2.FirstFormat3Kernel`, lehnen `Activate` und `Rollback` jede Menge mit einem Format-3-Manifest ab (`<id> <version> braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS <kernel>, das dieses Format nicht lesen kann. Nach dem naechsten Kernelupdate erneut versuchen.`); `active2` und `previous2` bleiben unverändert. `null` (Zustand unbekannt) gilt als erfüllt; bis K1b die Abfrage verdrahtet, ist sie `null`.

Stand der Umsetzung: Der Parser liest alle Zusätze. Der Bestand lehnt Kernelpakete ab („Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.“) und lädt noch keine komprimierten Pakete („Komprimierte Pakete kann dieser Kernel noch nicht laden.“). `start` und die neuen Fähigkeiten haben noch keine Wirkung.

### Katalog

Implementierung `ProjektZeh/Packages/PackageCatalog2.cs` (`PackageCatalog2.Parse`, wirft nie) und `PackageResolver.cs`. Die Signatur ist wie bei Version 1 über genau die übergebenen Bytes zu prüfen (`PackageTrust`); `Parse` prüft nur die Form. Meldungen geben Eingabetext wie beim Manifest nur gekürzt und auf druckbares ASCII gefiltert wieder. UTF-8 ohne BOM, nur LF, höchstens 4 MiB und 4096 Einträge:

```text
zehos-catalog 2
generation=<n ≥ 1, ohne führende Null, höchstens zehn Ziffern>
package=<id> <version>-r<release> <sha256 des Manifests, klein> <Summe der Inhaltsbytes, höchstens 1 GiB>
depends=<id>>=<version>-r<release>
provides=so:<soname>
end
```

- **Signatur vor `Parse`:** Ein Katalog mit 4 MiB braucht beim Parsen etwa 60 MiB Speicher (gemessen vom Reviewer). Aufrufer (P3/#641, P4) prüfen deshalb zuerst die Signatur über die Rohbytes und parsen erst dann; ein ungeprüfter Katalog wird nie geparst.
- **Größe in der Praxis (P2c, Dezember 2026, Host, Release):** Der veröffentlichte Katalog hat 2570 Bytes. Ein Katalog mit 4096 Einträgen ohne `depends`/`provides` (393249 Bytes) allokiert beim Parsen 3,4 MB; der Worst Case unter der 4-MiB-Grenze (1541 Einträge mit je 64 `depends` und 64 `provides`, 4191553 Bytes) 49 MB in 106 ms. Die „etwa 60 MiB“ oben sind der Wert eines früheren Reviews für einen anderen Katalog und nicht mit diesen Zahlen vergleichbar; maßgeblich sind die Tests `FullCatalogStaysWithinMeasuredBudget` und `WorstCaseCatalogWithMaximumDependsAndProvidesStaysWithinBudget`. Der Speicherbedarf wächst etwa linear mit der Größe (rund 12× der Katalogbytes im Worst Case); die Grenzen bleiben, ein Umbau (streamendes Lesen oder Aufteilen) wird erst geplant, wenn Katalog oder Speicherbedarf im Kernel zum Problem werden. Auf dem Kernel (Gast) ist nichts gemessen.
- Einträge strikt ordinal nach `id`, keine doppelte `id`. `depends` und `provides` gehören zur `package`-Zeile darüber, erst alle `depends`, dann alle `provides`; Regeln und Grenzen (höchstens je 64, ordinal, keine doppelte Zeile, nicht das eigene Paket) wie im Manifest. Je Paket steht genau eine Version im Katalog.
- Vor der Aktivierung müssen `depends`, `provides` und die Inhaltssumme von Katalog und Manifest übereinstimmen; das prüft die Installation (Plan P3), nicht `Parse`. Für Kernel, die nur Version 1 kennen, ändert sich nichts: Der Katalog v1 bleibt eine eigene Datei mit eigener Kopfzeile.

**Auflösung** (`PackageResolver`, rein rechnerisch, noch nicht angeschlossen): Die Ergebnisse sind Pläne, keine Installationen; Signatur-, Hash- und Dateiprüfung bleiben bei der Installation.

- `Install(catalog, installed, ids)`: Einträge für die angeforderten Pakete samt Abhängigkeiten, Abhängigkeiten zuerst, sonst ordinal nach `id` (Angeforderte ordinal, Abhängigkeiten je Paket in ihrer Katalogreihenfolge); leer, wenn nichts zu tun ist. Wird ein Paket erneuert oder neu gebracht, steht es vor jedem Paket der Zielmenge, das von ihm abhängt, auch wenn der alte Bestand dessen Mindestversion schon erfüllt hätte. Ein angefordertes Paket ist erledigt, wenn die installierte Version gleich oder neuer ist, eine Abhängigkeit, wenn die installierte Version die Mindestversion erfüllt. Es wird nie auf eine kleinere Version gewechselt. Fehlt ein Paket im Katalog (NotFound), ist die Katalogversion einer Abhängigkeit kleiner als die Mindestversion („zu alt“), ist ein Zyklus von den Angeforderten aus erreichbar (auch wenn das Ziel selbst nicht darin liegt) oder liefern zwei Pakete der Zielmenge dasselbe `provides`, scheitert alles (Failure); nichts wird teilweise geplant. Zyklen, die von den Angeforderten aus nicht erreichbar sind, stören nicht. Das `provides` der installierten Pakete kennt der Resolver nicht (`InstalledPackage2` trägt es nicht); das prüft die Aktivierung.
- `Upgrade(catalog, installed)`: erneuert jedes installierte Paket mit größerer Katalogversion samt neuen oder zu alten Abhängigkeiten; scheitert eine Mindestversion der neuen Fassung, scheitert der ganze Plan.
- `CheckRemove(installed, id)`: Failure mit den abhängigen installierten Paketen (ordinal, höchstens acht genannt), NotFound, wenn `id` nicht installiert ist.
- `Unused(installed)`: nicht angeforderte Pakete, die von keinem angeforderten Paket über `depends` erreichbar sind, ordinal; eine Kette oder ein Kreis aus lauter nicht angeforderten Paketen zählt ganz dazu. Entfernen müsste in umgekehrter Abhängigkeitsreihenfolge geschehen.
- Grenzen: Bestand und Anforderungen je höchstens 4096; die Suche ist iterativ, eine Kette über 4096 Pakete braucht keinen Stack je Stufe. Ein doppelter Bestandseintrag ist InvalidArgument.

### Bestand

Implementierung `ProjektZeh/Packages/PackageStore2.cs` (`PackageStore2`). Liegt neben dem Bestand von Version 1 unter derselben Wurzel; `apps/`, `catalog.signed` und `source` werden nie angefasst.

```text
/data/.zehos-packages/v2/active2                                   aktive Menge
/data/.zehos-packages/v2/<id>/<version>-r<release>/{manifest,manifest.sig,files/...}
```

`active2` (ASCII, nur LF, höchstens 1 MiB, höchstens 4096 Pakete, ordinal nach `id`, keine `id` doppelt):

```text
zehos-active 2
package=hello 1.0.0-r1 requested <sha256 des Manifests>
package=musl 1.2.5-r1 auto <sha256 des Manifests>
end
```

- **Stufen** (`Stage`, mit `id`, Version und Manifest-Hash aus dem Katalog): Manifest und Signatur aus `<id>/<version>-r<release>/` der Quelle laden, Hash gegen den Katalog, Signatur prüfen, **erst danach** parsen (der Parser sieht nur Text des Herausgebers), Kennung und Version gegen den Katalog, `min-kernel`. Dann jede Datei unter `files/` beim Schreiben hashen und die gespeicherte Länge prüfen (Cosmos kürzt bei vollem Laufwerk still), zuletzt Manifest und Signatur ablegen. Bei Fehler oder Abbruch wird der Versionsordner entfernt; die aktive Menge bleibt unberührt. Eine bereits aktive Version wird nie neu geschrieben, nur geprüft: Ist sie verändert, schlägt das Stufen fehl (Reparatur an Ort und Stelle ist nicht Teil von P3); nennt der Katalog für sie ein anderes Manifest, ebenfalls (eigene Meldung). Ist `active2` gerade nicht lesbar, gilt jeder vorhandene Versionsordner als womöglich aktiv und wird ebenso nur geprüft, nie gelöscht. Links stehen nur im Manifest, nicht auf der Platte.
- **Aktivieren** (`Activate`, ganze Zielmenge mit `requested`/`auto`): Jede Version muss in dieser Kernelsitzung gestuft oder schon aktiv sein. Geprüft werden Signatur vor dem Parsen und Manifest-Hash (gegen die Stufe beziehungsweise `active2`), keine Rückstufung gegenüber dem aktiven Stand, `min-kernel`, alle `depends` in der Menge erfüllt, kein `provides` doppelt, kein Pfad (Datei oder Link, ohne Groß-/Kleinschreibung) in zwei Paketen, kein Pfad Ordner eines Pfads eines anderen Pakets und Linkketten über Paketgrenzen ohne Kreis, mit höchstens 40 Links und 200 Zeichen. Alle Manifeste einer Menge zusammen höchstens 16 MiB, Dateien und Links zusammen höchstens 131 072. Die Pfad- und Linkprüfung arbeitet ohne Zeichenkette je Schritt und hat ein Budget von 16 Mi Tabellenzugriffen; eine Menge darüber (etwa Tausende Links auf den Anfang einer langen Kette in sehr tiefen Ordnern) wird abgelehnt statt minutenlang geprüft. Danach wechselt nur `active2`, ersetzt mit der Sicherungslogik von Version 1 (`.wip`, `.new`, `.old`). Alte Versionen ohne Nutzer entfernt der Dienst gleich danach (N3-B3); gebundene bleiben bis nach ihrer letzten Freigabe liegen.
- **Lesen** (`ReadActive`): Fehlt `active2` und auch der Marker `initialized2`, ist der Bestand leer; fehlt `active2`, obwohl der Marker existiert, ist das ein Fehler. Jede Abweichung im Format, ein fehlender Versionsordner, eine falsche Signatur, ein abweichender Hash oder eine verletzte Regel über Paketgrenzen sperrt den ganzen Bestand (Fehler, nie leer). Lesen schreibt nichts; ein halb ersetztes `active2` wird so gelesen, wie das Aufräumen es abschließen würde. `min-kernel` prüft erst das Aktivieren (und später der Start). `VerifyFiles` hasht die Inhaltsdateien erneut.
- **Aufräumen** (`Reconcile`, beim Einbinden, nach jedem Wechsel und nach der letzten Freigabe einer Version): halb ersetztes `active2` abschließen, dann unvollständige Stufen und nicht aktive Versionen ohne Nutzer löschen. Ist `active2` unlesbar, wird nichts gelöscht. Ordner ohne gültige Kennung oder Version bleiben unberührt.
- **Früherer Stand** (`previous2`, nur im Kernel eingeschaltet): Vor jedem Wechsel, der den aktiven Stand ändert, schreibt `Activate` den bisherigen Stand im Format von `active2` nach `previous2` (genau ein früherer Stand; beim ersten Aktivieren keiner). `Reconcile` behält die dort genannten Versionen; ein unlesbares `previous2` wird ignoriert. `Rollback` prüft die Menge aus `previous2` wie beim Aktivieren, aber ohne Rückstufungsverbot, ersetzt `active2` und löscht `previous2`. Es gibt danach keinen weiteren früheren Stand. `Rollback` geht nur auf einen Stand, der auf diesem Gerät schon aktiv war. Reicht der freie Platz für einen Auftrag nicht, verwirft der Dienst den früheren Stand, räumt auf und prüft erneut; `pkg rollback` hat danach erst wieder nach dem nächsten Wechsel einen Stand.
- **Wiederaufnahme** (`resumeDownloads`, nur im Kernel eingeschaltet): Scheitert oder bricht das Laden einer Version ab, nachdem ihr Ordner `files` angelegt wurde, verschiebt `Stage` den Ordner (ein `Directory.Move`) samt Datei `resume` (SHA-256 des Manifests und `\n`) nach `v2/.partial/<id>_<version>-r<release>/`; es bleibt höchstens ein angefangenes Paket, ein älterer Parkordner wird vorher gelöscht. Nicht geparkt werden Fehler vor dem Schreiben und `Pruefsumme falsch`. Der nächste `Stage` derselben Version mit demselben Manifest holt den Ordner zurück: fertige Dateien werden nur geprüft, die angefangene wird ab ihrer Länge fortgesetzt (`offset` der Quelle; kennt der Server keine Teilabrufe, einmal von vorn), fehlende normal geladen; Fortschritt meldet dann die Phase `Fortsetzen`. Anderes Manifest: Parkordner wird gelöscht. `Reconcile` fasst `.partial` nicht an (keine gültige Paketkennung); `DropPrevious` löscht ihn bei Platzmangel mit. Ausgeschaltet bleibt `.partial` unberührt.
- **Abbruchsicherheit:** Hosttests brechen nach jedem Dateischritt von Stufen, Aktivieren und Aufräumen ab (Kopie des Zustands im Moment des Abbruchs) und prüfen nach Neustart und Aufräumen: alte oder neue Menge, nie eine Mischung, nur aktive Versionen auf der Platte, Version 1 byteweise gleich, Wiederholung gelingt. Wie bei Version 1 garantiert FAT32 keine atomaren Schritte; das ist kein Stromausfallschutz.
- **Grenzen:** Der Marker `initialized2` (Inhalt `zehos-initialized 2`) entsteht beim ersten Aktivieren und wird von `Reconcile` nachgeschrieben, solange `active2` existiert. Fehlen `active2` samt `.old` und `.new` **und** der Marker, ist der Bestand leer und das Aufräumen löscht alle Versionen. Bestände aus der Zeit vor dem Marker bekommen ihn beim nächsten Einbinden. Ob `depends` und `provides` von Katalog und Manifest übereinstimmen, prüft nicht der Bestand (`CatalogEntry2Key` trägt nur Kennung, Version und Hash), sondern die Auflösung beim Aufrufer. `ReadActive` nimmt keine Schreibsperre und kann neben einem gleichzeitigen Aufräumen derselben Instanz fälschlich „beschädigt“ melden. Schreibende Operationen einer Instanz schließen sich aus. Nutzer zählt der Bestand je Paketversion (`Acquire`/`Release`, N3-B3); er verlässt sich darauf, dass der Paketdienst `Reconcile` nur unter seinem Auftragsausschluss ruft (Beschreibung bei der Nutzungszählung unten). Die Pfadmenge im Manifestparser hasht ohne Salt (gezielte Kollisionen verlangsamen ihn); weil jede Signatur vorher geprüft wird, erreicht das nur der Herausgeber.

### Dienst und Index

`PackageService2` (N3-A) verbindet Katalog, Auflösung und Bestand; `PackageIndex2` (N3-B1) ist der Pfadindex der aktiven Menge. Shell (Administratoren für ändernde Befehle, die laufen im Hintergrund wie `pkg install`):

```text
pkg list                                   aktive Menge (angefordert/automatisch, Update) neben alten Wasm-Paketen („startet nicht mehr“)
pkg resolve <pfad>                         Pfad im Index: Paket, Version, Größe, ausführbar
pkg update  [--from <Verzeichnis>]         catalog2 + catalog2.sig laden (neben catalog)
pkg install [--from <Verzeichnis>] <id>... native ids: Zielmenge samt Abhängigkeiten, ein Wechsel von active2
pkg upgrade [--from <Verzeichnis>] [<id>]  alle neueren Katalogversionen in einem Wechsel (mit id: nur diese, ohne sie zu „angefordert“ zu machen)
pkg remove <id> | --unused                 Entfernen, Abhängigkeiten geschützt
```

Ohne `--from` gilt die HTTPS-Quelle von Version 1 (`pkg source`), `catalog2` liegt dort neben `catalog`. Mit `--from` ist die Quelle ein lokales Verzeichnis im Layout von `scripts/package2.py`. Vertraut wird in beiden Fällen nur die Signatur.

- **Index:** entsteht nur aus `ReadActive` (Signatur vor Parse, Manifest-Hash, Mengenregeln) und ist danach unveränderlich. Er bildet Datei- und Linkpfade auf die Datei unter `v2/<id>/<version>-r<release>/files/` ab; Links und Ordner sind nur Einträge des Index. Aufgelöst werden Datei- und Ordnerlinks, auch mitten im Pfad, höchstens 40 hintereinander, ohne Groß-/Kleinschreibung (ASCII, wie FAT32). Nur kanonische Pfade werden angenommen (optional führendes `/`, keine leeren, `.`- oder `..`-Komponenten); `..` wird abgewiesen statt textuell gekürzt, damit kein Pfad über einen Link aus dem Paketbaum führt. Den Inhalt prüft erst `PackageIndex2.Verify` (Größe und SHA-256 gegen das Manifest), bevor ein Start ihm vertraut.
- **Wechsel:** Nach jedem erfolgreichen `Activate` und beim Einbinden (nach `Reconcile`) baut der Dienst einen neuen Index; scheitert ein Auftrag vorher, bleibt der alte. Wer einen Stand hält, behält ihn: der Wechsel ersetzt nur einen Verweis. Ist `active2` beschädigt, gilt kein Index (Fehler, nie leer). Nach einem Neustart entsteht er aus dem gültigen `active2` neu.
- **Prozesswurzel (B2):** `PackageService2.Bind` bindet einen Start an den aktuellen Index (`PackageIndexLease`); der Lauf behält diesen Stand mit allen Kindprozessen, bis sein letzter Beteiligter endet, ein Upgrade gilt erst für den nächsten Start. Holen und Zählen liegen unter derselben Dienstsperre wie der Wechsel nach `Activate` (Sperre Start/Aktivierung; ein Blatt, darin weder Platte noch `StorageLock`). `BoundUsers` nennt die gebundenen Nutzer je Stand. `PackageRootStore` bildet daraus die Wurzel: Jeder erste Pfadteil der Indexwurzel (`usr`, `lib` …, ohne Groß-/Kleinschreibung) ist mit seinem Unterbaum schreibgeschützt (`-EROFS`, Modi 0755/0644), Links sind Symlinks mit dem Manifestziel, alles andere (`/tmp`, `/.cache`) liegt im Arbeitsspeicher. Beim ersten Öffnen einer Paketdatei je Wurzel prüft der Speicher Größe und SHA-256 auf demselben Strom, eine veränderte Datei ist `-EIO`. Testbau (`-p:ZehOSLinuxRun=true`): `run --pkg [NAME=WERT...] /usr/bin/x [argumente...]` startet ein Programm daraus.
- **Laufzeitlader (N3-E, Vorarbeit):** Auch der Interpreter (`PT_INTERP`, etwa `/lib/ld-musl-x86_64.so.1`) des ersten Programms von `run --pkg` kommt aus der gebundenen Wurzel (`LinuxInterpreterFile`: Links, Ausführrecht, höchstens 128 MiB, Inhaltsprüfung wie bei `execve`); `ld-musl` lädt die Bibliotheken danach über dasselbe Dateisystem. Fehlt der Interpreter oder ist das ELF kaputt, startet das Programm nicht; eine fehlende Bibliothek meldet `ld-musl` (Ende 127). Gastprobe mit echtem musl als Testpaket bis zum Sysroot aus N3-D: `scripts/test-package2-dyn-guest.py`.
- **Nutzungszählung (B3):** Jeder lebende Indexstand (der veröffentlichte und jeder noch gebundene) hält in `PackageStore2` einen Nutzer je enthaltener Paketversion; ein neuer Stand wird gezählt, bevor der alte freigegeben wird. Nach jedem `Activate` und dem Veröffentlichen des neuen Stands räumt der Auftrag Versionen ohne Nutzer selbst ab. Gibt ein Lauf einen alten Stand als Letzter frei, wird nur vorgemerkt (das Laufende greift nicht auf die Platte zu); `CollectUnused` entfernt die Versionen beim nächsten `run --pkg` (im Thread des Laufs, nach dem Binden; ohne Shell vor dem Binden und nach dem Lauf), beim nächsten Wechsel oder beim Einbinden. Das Einbinden geht über `PackageService2.Reconcile` (Auftragsausschluss, danach neuer Index) und darf deshalb auch laufen, während Programme alte Stände lesen. Sperrreihenfolge: `StorageLock` vor Dienstsperre vor Zählsperre des Bestands. Nur eine Bindung hält Dateien; wer bloß `CurrentIndex` geholt hat, kann nach dem nächsten Wechsel auf entfernte Dateien zeigen.
- **Grenzen (B2/B3):** Läuft während des letzten Freigebens schon ein Auftrag, räumt er selbst nach seinem Wechsel auf; ein Auftrag ohne Änderung räumt nicht auf. Endet ein Vordergrundprogramm (Terminal), bleibt die Vormerkung bis zum nächsten Anlass. Eine Datei wird je Wurzel nur beim ersten Öffnen geprüft: Wer die Ablage am Dateidienst vorbei ändert (anderes System), bleibt danach unbemerkt. Gastbeleg nur KVM, ohne laufendes Programm während eines Upgrades (das deckt der Hosttest ab); das Abräumen nach `remove` ohne Neueinbinden ist im Gast belegt (leeres `v2/` nach dem Lauf).

### Werkzeug

`scripts/package2.py` schreibt Version und Katalog des Formats 2 in einen lokalen Repository-Ordner; Schlüssel und Signatur kommen unverändert aus `scripts/build-package.py` (OpenSSL, Ed25519), dessen Befehle für Version 1 gleich bleiben. Der Branch `packages` enthält seit #885 `catalog2` (Generation 1) mit zehn nativen Paketen (Ladybird 0.0.0-r2 und seine Abhängigkeiten), signiert mit dem Herausgeberschlüssel, dazu den Quellsatz `sources/ladybird-0.0.0-r2/`; der Server liefert den Branch statisch aus. Gastprobe mit lokalem Testrepo: `scripts/test-package2-guest.py`. Alle drei Paketproben (`test-package2-guest.py`, `test-package2-dyn-guest.py`, `test-package2-upgrade-live-guest.py`) mit einem Testbau und je Stufe (Standard KVM mit 1 und 4 CPUs, TCG mit 1 CPU) in einem Aufruf, Tabelle am Ende: `python3 -I scripts/test-package2-all.py --key <test>/private.pem [--ld-musl <musl>/libc.so] [--iso <iso>] [--configs kvm:1 kvm:4 tcg:1]`; ohne `--ld-musl` entfällt die dyn-Probe sichtbar in der Tabelle.

```sh
python3 scripts/package2.py package --key <privater-Schlüssel.pem> --repo <ordner> --spec <paket>.toml <datei>=<pfad> ...
python3 scripts/package2.py catalog --key <privater-Schlüssel.pem> --repo <ordner> --generation <n>
```

Die Spec (`tomllib`) enthält die Manifestfelder ohne `exec`/`file`-Zeilen; Listen dürfen unsortiert sein, das Werkzeug schreibt die kanonische Reihenfolge. `exec` nennt nur die Pfade der ausführbaren Dateien, Hash und Größe rechnet das Werkzeug aus den Quellen `<datei>` aus:

```toml
id = "hello"
version = "1.2.3"
release = 4
runtime = "linux-x64-v1"
license = "MIT OR Apache-2.0"
name = "Hallo Welt"
entry = "usr/bin/hello"
capability = ["net"]
memory-mib = 256
min-kernel = "0.5.0"
depends = ["musl>=1.2.5-r1"]
provides = ["so:libhello.so.1"]
exec = ["usr/bin/hello"]

[link]
"usr/lib/libhello.so" = "libhello.so.1"
```

- **package** prüft alle Regeln des Manifests wie `PackageManifest2.Parse` (Pfade, Groß-/Kleinschreibung, Ordnerkonflikte, Linkziele und -ketten, Grenzen) und schreibt nur, was der Parser kanonisch annimmt. Quellen und Spec müssen reguläre Dateien sein (kein symbolischer Link, keine FIFO oder Gerätedatei; geöffnet wird nicht blockierend). Abgelehnt werden ein symbolischer Link auf dem Schreibweg im Repository, ein Schlüssel im Repository, die Schlüsseldatei selbst als Inhalt und jeder Inhalt, der irgendwo einen PEM-Kopf eines privaten Schlüssels mit folgendem Base64-Körper enthält (`-----BEGIN … PRIVATE KEY-----`, auch `ENCRYPTED`, `RSA`, `EC`, `OPENSSH`, PGP `… BLOCK`; nach dem Kopf werden Leerraum und PEM-Kopfzeilen wie `Proc-Type:` übersprungen, dann zählen mindestens 16 Base64-Zeichen; die ganze Datei wird durchsucht). Der Kopf allein als Zeichenkette, etwa im PEM-Parser von mbedTLS in `libcurl.so`, ist kein Schlüssel und wird nicht abgelehnt. Ein privater Schlüssel ohne PEM-Hülle (DER, roh) fällt dabei nicht auf. Kopiert, gehasht und durchsucht werden dieselben Bytes in einem Durchgang. Geschrieben wird in einen Ordner `.neu-…` neben der Version, signiert, die Signatur mit dem abgeleiteten öffentlichen Schlüssel gegen die geschriebenen Bytes geprüft und erst dann zu `<id>/<version>-r<release>` umbenannt; jeder Fehler, Strg+C, SIGTERM und SIGHUP entfernen den Ordner. Eine vorhandene Version wird nie überschrieben: Unter Linux benennt das Werkzeug mit `renameat2(RENAME_NOREPLACE)` um, sodass auch ein inzwischen angelegter leerer Zielordner nicht ersetzt wird; ohne diesen Aufruf (anderes System, Dateisystem ohne Unterstützung) bleibt zwischen Prüfung und `os.rename` ein kleines Fenster, in dem ein gleichzeitig angelegter leerer Ordner ersetzt würde. Bei hartem Abbruch (SIGKILL, Stromausfall) bleibt höchstens ein `.neu-…`-Ordner, den Katalog und Bestand nie als Version lesen; er ist von Hand zu löschen.
- **catalog** nimmt je Paket die höchste Version (Version, dann Revision), prüft deren Signatur vor dem Parsen, Kennung und Version gegen den Ordnernamen und jede Datei unter `files/` mit Größe und Hash (keine fehlende, zusätzliche oder verlinkte Datei). Ein symbolischer Link, dessen Name eine Paketkennung oder Version ist, bricht ab, statt still übergangen zu werden. Jede `depends`-Zeile muss im Katalog mit mindestens der verlangten Version stehen. Die Generation muss größer als die des vorhandenen `catalog2` sein. `catalog2` und `catalog2.sig` werden nach geprüfter Signatur nacheinander ersetzt; bricht der Lauf zwischen den beiden Umbenennungen ab, liegt bis zum nächsten erfolgreichen Lauf der neue Katalog neben der alten Signatur. ZehOS lehnt dieses Paar sicher ab (Signatur passt nicht), es installiert dann nichts.
- **Gerät (`PackageService2`):** `pkg update` speichert `v2/catalog2.signed` (Signatur und Katalog) und daneben den Generationsboden `v2/catalog2.floor` (Generation, SHA-256 des Katalogs, Prüfsumme), zuerst den Boden, dann den Katalog. Ist eine der beiden Dateien beschädigt, trägt die andere den Rückstufungsschutz; sind beide unlesbar, lehnt `pkg update` jeden Katalog ab (fail closed) und nennt die Dateien, die man zum Zurücksetzen löscht. Reste eines abgebrochenen Ersetzens (`.old`, `.new`, `.wip`) zählen nur, wenn die Wiederherstellung sie behielte; eine `.new` ohne Zeilenende sperrt nichts. Bricht `pkg update` zwischen Boden und Katalog ab, liegt der Katalog unter dem Boden und gilt nicht: Bis `pkg update` mit Netz erneut läuft, meldet ZehOS keinen gültigen Katalog und installiert nichts.
- Meldungen geben Eingabetext nur gefiltert wieder (druckbares ASCII, höchstens 64 Zeichen); Schlüsselinhalt und OpenSSL-Befehlszeilen erscheinen nie.
- Testdaten: `ProjektZeh.Tests/TestData/Package2` ist ein so erzeugtes Repository mit drei Paketen und Testschlüssel (nur der öffentliche Teil ist eingecheckt). `scripts/tests/test_package2.py` erzeugt es mit einem neuen Schlüssel erneut und vergleicht alles außer den Signaturen byteweise; `PackageCatalog2Tests` liest es mit den C#-Parsern.
