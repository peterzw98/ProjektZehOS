# ProjektZeh

> **Projekt abgeschlossen.** ZehOS war ein Projekt für die Duale Hochschule Gera-Eisenach (DHGE). Es wird nicht weiterentwickelt: keine Änderungen, Releases oder Unterstützung mehr.

[![Build and tests](https://github.com/peterzw98/ProjektZehOS/actions/workflows/ci.yml/badge.svg)](https://github.com/peterzw98/ProjektZehOS/actions/workflows/ci.yml)

ProjektZeh ist ein Cosmos-Gen3-Kernel für x64 mit einem grafischen Desktop und einer kleinen Shell in unabhängigen Terminalfenstern. Der Taskmanager zeigt die CPU-Topologie.

Die Ladybird-Integration ist auf `master`: Der Browser läuft als natives Linux-Programm in einem ZehOS-Fenster. Seit #932 enthält der Standardkernel (und damit das Release-Image) den Linux-Lauf (`ZehOSLinuxRun`, abschaltbar mit `-p:ZehOSLinuxRun=false`); Recovery und Installer bauen ohne. Voraussetzungen, Bedienung und belegte Grenzen stehen im [App-Handbuch](docs/handbuch/APPS.md#ladybird-native-pakete).

## Handbuch

| Teil | Inhalt |
| --- | --- |
| [Bedienung](docs/handbuch/BEDIENUNG.md) | Shell, Benutzer und Dateirechte, Desktop und Fenster, Dateibetrachter, Texteditor und Pong, Moderne Konsole, Netzwerk in der Shell |
| [Apps als Pakete](docs/handbuch/APPS.md) | Apps als Pakete installieren |
| [Entwicklung, Tests und Debuggen](docs/handbuch/ENTWICKLUNG.md) | Dateisystem in QEMU, Hintergrundaufgaben und Round-Robin, Desktop-Dateifehler gezielt prüfen, Automatische Builds und Codeprüfung, Debuggen in Visual Studio mit QEMU, Start in VMware Player aus Visual Studio, Entwicklungsplan |
| [Installation, Updates und Releases](docs/handbuch/INSTALLATION.md) | UEFI-Installation und signierte Kernelupdates, Releases und Updates |
| [Roadmap](ROADMAP.md) | Ziele, Etappen, Abnahme |
| [Cosmos-Unterstützung](docs/COSMOS_SUPPORT.md) | geprüfte Cosmos-Schnittstellen und Grenzen |
| [Pakete erstellen](docs/PAKETE_ERSTELLEN.md) | Native Apps bauen und veröffentlichen |

## Voraussetzungen

- .NET SDK 10; `global.json` wählt die neueste installierte 10.0-Featureversion. Ein allein installiertes SDK 11 reicht für den Cosmos-Bau nicht aus.
- Git, Bash und Netz für den Cosmos-Quellbau. `scripts/build-cosmos.sh` verlangt genau das SDK aus `deploy/cosmos/SDK` (derzeit 10.0.404) und bricht bei einem anderen ab; `--any-sdk` ist nur für lokale Versuche gedacht.
- Cosmos Gen3 CLI und native Bauwerkzeuge (`cosmos check` muss erfolgreich sein)
- Für die Arbeit in Visual Studio: Visual Studio 2026 (Version 18.0 oder neuer). Visual Studio 2022 kann dieses `net10.0`-Projekt nicht bauen.
- Für Breakpoints in Visual Studio: die [Cosmos-Visual-Studio-Erweiterung](https://github.com/CosmosOS/CosmosVsExtension/releases) und der Visual-Studio-Workload **Linux and embedded development with C++**. Der Workload stellt die GDB-Debugengine bereit.

Der Kernel verwendet Cosmos aus dem eigenen Branch `cosmos`; `deploy/cosmos/COMMIT` und `VERSION` legen Quellstand und Paketversion fest. Vor dem ersten Kernelbau und nach jeder Änderung von `COMMIT` im Repository-Stamm ausführen:

```bash
scripts/build-cosmos.sh
export PATH="$PWD/.tools/cosmos-tools/$(cat deploy/cosmos/VERSION):$PATH"
cosmos install --auto --tools
cosmos check
```

Das Skript baut den lokalen Paketfeed und installiert CLI und Patcher je Arbeitskopie unter `.tools/cosmos-tools/<version>`. Den passenden Ordner in jeder Shell vor den Kernelbau an den Anfang von `PATH` setzen, insbesondere bei mehreren Arbeitskopien. `cosmos install` immer mit `--tools` aufrufen; ohne diese Option ersetzt es den Patcher durch die offizielle Version. Für Visual Studio und F5 zusätzlich `scripts/build-cosmos.sh --global` ausführen; nach einem Versionswechsel wiederholen. Unter Windows prüft der Kernelbau die Patcher-Version nicht automatisch; das Skript setzt `core.longpaths` für seine Git-Aufrufe selbst (siehe [Befund](docs/COSMOS_SUPPORT.md#cosmos-aus-quelle-18-november-2026)). Einzelheiten und Voraussetzungen: [Cosmos-Quellbau](deploy/cosmos/README.md). Die offizielle Installationsanleitung steht unter <https://cosmosos.github.io/articles/user/install.html>.

**Fehlermeldung `Unable to find package Cosmos.Sdk with version (= 3.0.97-zehos.1)` oder `The SDK 'Cosmos.Sdk' specified could not be found`:** Der lokale Paketfeed fehlt noch (oder ist veraltet). Abhilfe: `scripts/build-cosmos.sh` im Repository-Stamm ausführen (die Version steht in `deploy/cosmos/VERSION`) und den Werkzeugordner wie oben in `PATH` setzen. `cosmos build` nimmt keine zusätzlichen MSBuild-Eigenschaften (`-p:…`) an; dafür nach dem Setzen von `PATH` direkt `dotnet build` verwenden (siehe Installer-Build).

Die Solution `ProjektZeh.sln` muss ausdrücklich in Visual Studio 2026 geöffnet werden. Visual Studio 2022 meldet bei diesem Projekt einen Fehler zum .NET-10-Ziel und gegebenenfalls einen Folgefehler zur Assembly-Kürzung.

Die Solution in Visual Studio 2026 bauen (`Strg+Umschalt+B`). Das ISO liegt unter `ProjektZeh\bin\Debug\net10.0\linux-x64\cosmos\ProjektZeh.iso`. Die Zielplattform `linux-x64` ist für den Kernel festgelegt.

## Bauen und starten

Im Wurzelverzeichnis des Repositories:

```powershell
cosmos build --project ProjektZeh\ProjektZeh.csproj --arch x64
cosmos run --iso ProjektZeh\output-x64\ProjektZeh.iso --arch x64 --memory 6144 -- -action shutdown=poweroff,reboot=reset -device qemu-xhci,id=tabletbus -device usb-tablet,bus=tabletbus.0
```

Die ZehOS-Version entsteht beim Bau aus Git: `<ZehOSVersionPrefix>.<ZehOSPatchBase + first-parent-Commits seit der letzten Änderung dieser beiden Zeilen in ProjektZeh.csproj>`. Ein Bau braucht deshalb einen Git-Arbeitsbaum mit vollständiger Historie; ein flacher Klon bricht mit einer Meldung ab (`git fetch --unshallow`), ohne Git hilft `-p:Version=X.Y.Z`. Die Version eines Stands zeigt `dotnet msbuild ProjektZeh/ProjektZeh.csproj -t:GetAssemblyVersion -getProperty:Version`.

Der erste Befehl erzeugt `ProjektZeh\output-x64\ProjektZeh.iso`. Für einen Start ohne grafisches QEMU-Fenster kann `cosmos run` vor `--` mit `--headless` ausgeführt werden. Die eigentliche Konsole wird dann nicht angezeigt, weil sie auf dem Framebuffer gezeichnet wird.

### Ton

Der Kernel spielt über Intel HDA (`HdAudioDriver`). `scripts/start-qemu.ps1` hängt `intel-hda` und `hda-duplex` an jeden Start; hörbar wird es mit `-AudioBackend` (unter Windows `dsound`), sonst bleibt QEMU stumm. Ohne Audiogerät startet ZehOS ohne Ton und meldet das im Systemlog. Bedienung: Lautsprechersymbol in der Taskleiste (Regler und „Stumm“, Rechtsklick öffnet Einstellungen → Ton), dort auch „Testton“ und die Lautstärke je Programm; in der Shell `audio [status | volume <0-100> | mute on|off | test]`. Native Programme erreichen den Ton über `/dev/dsp` und SDL3 ([PAKETE_ERSTELLEN](docs/PAKETE_ERSTELLEN.md#ton)). **VMware:** Ton über `hdaudio` seit dem Cosmos-Pin `smp.24` (Patch `vmware-hda-corbrp`, [#1093](https://github.com/peterzw98/ProjektZehOS/pull/1093)); belegt mit VMware Workstation 26 unter Linux (Testton in der Aufnahme am Host). `start-vmware.ps1` setzt `hdaudio`; ein Lauf damit unter Windows ist nicht belegt. Gastprobe: `scripts/test-audio-guest.py`.

### Gastproben

Proben bauen den Kernel mit einer Konstante und melden Ergebnisse seriell; die Skripte unter `scripts/` starten das ISO plattenlos unter QEMU. Die SMP-Probe (E6-D) prüft auf mehreren CPUs Zähler, Parallelität, Migration, Sperren, Warten mit Frist (`timedwait`), GC und Threadstart/-ende:

```bash
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSSmpProbe=true -warnaserror
ZEHOS_QEMU_SMP=4 python3 scripts/test-smp-probe.py --iso <ISO> --accel kvm   # ZEHOS_QEMU_SMP leer = eine CPU
```

Erwartet wird `SMP_PROBE PASS`; die CPU-Zahl muss der ersten Zahl aus `ZEHOS_QEMU_SMP` entsprechen, und unter KVM mit mindestens zwei Worker-CPUs muss `parallel speedup_permille` mindestens 1500 betragen. Die Probe übergibt je Sperrenpaar 10.000 Nachrichten.

Die Schritte `placement` und `smt` (E7-D) brauchen Hyperthreading im Gast (`ZEHOS_QEMU_SMP=4,cores=2,threads=2`; ohne `threads=2` meldet `smt` SKIP, das Skript lässt das zu). `placement` belegt, dass ein Interaktiv- und ein Normal-Thread auf getrennten Kernen rechnen. `smt` lässt so viele Threads rechnen wie Worker-CPUs und meldet `INFO smt off=<0|1> used=<CPUs> second=<n>`: Mit `zehos.smt=off` (Zeile `cmdline: zehos.smt=off` im Limine-Eintrag des ISO, nicht committen) darf nie ein zweiter logischer Prozessor eines Kerns auftauchen (`second=0`, sonst FAIL); ohne den Schalter treten sie bei voller Last auf (Messung KVM, 4 CPUs als 2 Kerne × 2: `used=1,2,3 second=2` gegen `used=2 second=0`). `placement` meldet mit dem Schalter SKIP, weil unter den Worker-CPUs nur ein Kern bleibt.

Die Panic-Probe (E7-B) belegt, dass eine Panic alle CPUs anhält (Cosmos-Patch `panic-stop-cpus`): Ein Thread schreibt alle 50 ms `SMP_PROBE tick`, nach 1 s löst ein Thread auf einer anderen CPU einen #PF aus.

```bash
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSSmpProbePanic=true -warnaserror
ZEHOS_QEMU_SMP=4 python3 scripts/test-smp-probe.py --panic --iso <ISO> --accel kvm --runs 5
```

Erwartet werden mindestens fünf `tick`-Zeilen vor dem Fehler, danach `System halted.` und 2 s lang keine weitere `tick`-Zeile. Ein ISO mit `ZehOSSmpProbePanic` führt nur den Schritt `cpus` und die Panic-Probe aus, keinen der übrigen Schritte; `SMP_PROBE PASS` erscheint dort nie, weil das System anhält (das Urteil fällt `--panic`). Gegenprobe: Mit einem Cosmos ohne den Patch `panic-stop-cpus` muss `--panic` FAIL melden (Ticks laufen nach `System halted.` weiter).

### Mehrere CPUs (Entwurf, Stand 25. November 2026)

> **Entwurf zu E7-F (#399).** Gilt nur für den Integrationsbranch `task/mc-e5-smp` (Cosmos-Pin `3.0.97-zehos.6-smp.13`), nicht für `master`. E7-A (#564), E7-E (#566, #657) und der Pin smp.13 (#678) sind dort gemergt; offen bleiben die Handtests (VMware, WHPX, echte Hardware), die einmal als Gesamttest in #610 laufen.

- **Parameter der VM:** `ZEHOS_QEMU_SMP` (z. B. `4`, `4,cores=2,threads=2`) setzt `-smp` für `scripts/start-qemu.ps1` (dort auch `-Smp`) und die Testskripte; leer bleibt die QEMU-Vorgabe. Unter Windows beschleunigt `start-qemu.ps1` ohne `-Smp` und ohne `-WaitForDebugger` mit WHPX (sonst Software-Nachbildung). VMware: `scripts/start-vmware.ps1 -Cpus <n>` (Standard 1).
- **Kernel-Schalter** `zehos.cpus=<n>` und `zehos.smt=off` stehen in der [Entwicklungsanleitung](docs/handbuch/ENTWICKLUNG.md#kommandozeilenschalter-des-kernels). Seit E7-A (#564, gemergt auf `task/mc-e5-smp`) laufen auch Oberfläche und Hauptschleife auf den Compute-CPUs (Doom `full` mit `2`, `4`, `4,cores=2,threads=2` und `8,cores=4,threads=2` bestanden, Quelle PR #564); ohne `-smp` oder mit `zehos.cpus=1` bleibt alles auf CPU 0, der Recovery-Pfad bleibt auf CPU 0.
- **Diagnose:** `tasks scheduler` und der Taskmanager (Abschnitt System) zeigen die CPU-Topologie; die Bootzeile nennt `CPUs online=<n>` und den Hyperthreading-Zustand. Mit E7-A nennt die Bootzeile zusätzlich „Oberflaeche und Worker auf CPU …“ (Quelle PR #564). `Environment.ProcessorCount` wird von CoreLib vor jedem ZehOS-Code gelesen und bleibt dabei: Anzahl der CPUs ohne CPU 0 (4 CPUs: 3, 1 CPU: 1; Probe zu Issue #662).
- **Gastproben:** `SMP_PROBE` (Abschnitt Gastproben oben); Doom, Isolation, Netz und Speicher laufen mit `ZEHOS_QEMU_SMP=4` (Zahlen in [COSMOS_SUPPORT](docs/COSMOS_SUPPORT.md#mehrere-cpus-smp-stand-und-grenzen-entwurf-e7-f-25-november-2026)).
- **Energieaktionen mit mehreren CPUs:** `scripts/test-power-commands.py` (Linux/KVM, PR #563) prüft `reboot` und `shutdown`. Abnahme E7-C (Kommentar in #396): `ZEHOS_QEMU_SMP=4`, KVM, `reboot`, zweite Shell, `shutdown` mit Exit 0, 5 von 5 bestanden; mit zwei laufenden Hintergrundaufgaben vor `reboot` 8 von 8. Nicht Teil der Abnahme: Doom-Last, ext2-Root-Platte, der `-WithDebugger`-Zweig der ps1, Windows.
- **Grenzen:** Dass VMware dem Gast keine Hyperthreads zeigt, ist eine Annahme des Plans und **offen** (E7-E, #398: QEMU TCG/KVM mit 1 bis 8 CPUs mit E7-A und Pin smp.13 90/90 bestanden (Kopf `7976c322c`, KVM, Quelle Kommentar in #398; Vorstand ohne smp.13: 80/80 auf `3b6fe4203`, PR #657); VMware, WHPX und Hardware nicht geprüft, sie laufen im Gesamttest #610 und blockieren #398 nicht, das laut Kommentar abgenommen ist). Leistungsaussagen zu Hyperthreading gelten nur für die gemessene QEMU/KVM-Umgebung; echte Hardware ist **nicht geprüft**. Ein QEMU-Ergebnis belegt kein VMware.

## Lizenz

ZehOS steht unter der GNU General Public License Version 3 ([LICENSE](LICENSE)). Eingebundene Fremdbestandteile behalten ihre eigenen Lizenzen:

- BouncyCastle (MIT) als NuGet-Paket
- Cosmos (BSD-3-Clause) als NuGet-Pakete; übernommene Teile aus Cosmos.Network.Http in `ProjektZeh/ThirdParty/CosmosHttp` mit `LICENSE.txt` und `THIRD-PARTY-NOTICES.txt` (darin auch die Mozilla-Zertifikatsliste `cacert.pem`, MPL-2.0)
- Die Doom-Plattformschicht in `experiments/Wasm.DoomProbe` steht wie doomgeneric unter GPL-2.0-or-later ([LICENSE](experiments/Wasm.DoomProbe/LICENSE)).

Das Doom-Paket enthält doomgeneric (GPL-2.0-or-later) und die Spieldaten von Freedoom (BSD), jeweils mit ihren Lizenztexten. Die Quellen liegen öffentlich: doomgeneric am festen Commit sowie Plattformschicht und Buildskript in diesem Repository.
