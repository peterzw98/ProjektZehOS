# Ladybird-Prüfungen auf dem Laser-Host (KVM) am 29. November 2026

Auftrag Lars (29.11.): offene Punkte aus [Peters Pausenübergabe](2026-11-28-ladybird-uebergabe-pause.md) unter KVM erledigen. Ergänzt die [PC-Prüfungen](2026-11-28-ladybird-uebergabe-pc-pruefungen.md). Peters Branches wurden nur gelesen und gebaut (abgekoppelte Arbeitskopien), nichts dorthin gepusht, kein Produktcode geändert, nichts gemergt.

## Ergebnis

- `task/lb-n2z-fat-lookup`: nativer Bau grün, `test-linux-all` KVM mit 4 und 1 vCPU 32/32, `test-package2-all` kvm:4 3/3.
- FAT-Messung je `posix_spawn`: 23 auf 16 Lookups, rund 456.000 auf 377.000 Bytes Allokation (rund −79.000 Bytes, −17 %).
- Tor-Punkt 3 mit eigenem Messprogramm: alle 12 Läufe unter 1 MiB, **auch ohne die Änderung**. Das ist nicht mit Peters Zahlen vergleichbar (siehe Grenzen).
- `task/lb-n4-irq-signal`: `test-linux-all` KVM 1 und 4 vCPUs mit `--linuxsmp 0` 32/32 und mit `--linuxsmp 1` 32/32, Hosttests 2382/2382.
- In den Gastläufen gab es keinen roten Lauf.

## Stände

| Zweck | ZehOS-Kopf | Cosmos-Pin und Paketversion |
| --- | --- | --- |
| FAT-Änderung | `863d2e1fb643e40c918370077555b4114fb53c4d` | `0fb91b8df67dd76bd975c60160a333e4ccf98d56`, `3.0.97-zehos.0.g0fb91b8` |
| FAT-Basis ohne Änderung | `2f495337798c3abf5beb449feecef9c8d8ba6533` (Merge-Basis mit `story/ladybird`; Differenz zu `863d2e1f` ist nur die FAT-Änderung) | wie oben |
| IRQ-Signal | `369822544d8ab46498b300c77fdd2062e248309f` | `2ecd10951ae935641c2832798c67ab8fcf7d87ff`, `3.0.97-zehos.0.g2ecd109` |
| Zählbau (nur lokal) | die beiden FAT-Stände mit Messwerkzeug | lokaler Commit `d19eab44` (`0fb91b8d` plus `fatprobe-cosmos.patch`), `3.0.97-zehos.0.gfatprobe`, nicht gepusht |

Jede Cosmos-Version hatte eine eigene Versionsnummer, einen eigenen Feed je Arbeitskopie; die Paketangaben im NuGet-Cache nennen je Version den erwarteten Commit. Das Paket `g0fb91b8` samt Werkzeugen stammt aus einer früheren lokalen Arbeitskopie (Stempeldatei mit dem vollen Pin), `g2ecd109` und `gfatprobe` wurden heute mit `scripts/build-cosmos.sh` gebaut.

Host: Intel Celeron J3455 (4 CPUs), rund 7,6 GiB RAM, Linux 6.12.90, KVM, QEMU 10.0.13, .NET SDK 10.0.404, `musl-gcc` (GCC 14.2.0). Der Host wurde mit anderen Agenten geteilt; Bauten und Gäste liefen nacheinander unter einer gemeinsamen Sperre.

## 1. `task/lb-n2z-fat-lookup`

### Befehle

```sh
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
python3 -I scripts/test-linux-all.py --sets <Gruppe> --configs kvm:4 kvm:1 --linuxsmp 0 --work <ordner>
python3 -I scripts/test-package2-all.py --key <wegwerf>/private.pem --ld-musl /usr/lib/x86_64-linux-musl/libc.so --configs kvm:4 --work <ordner>
```

`test-linux-all` lief in Gruppen, die zusammen alle 16 Standardsätze abdecken. `UseSharedCompilation=false` war als Umgebungsvariable gesetzt.

### Gastläufe

| Prüfung | Ergebnis |
| --- | --- |
| Nativer Release-Bau | erfolgreich, ISO SHA-256 `c1943693c11e8cba9a80d8148ba254e3f9087d5480af8c4acd1adaa51843baf3` (nicht gestartet) |
| `test-linux-all` KVM, 4 und 1 vCPU | 32/32 (Kernelbauten mit `-warnaserror`) |
| `test-package2-all` kvm:4 | `guest`, `dyn`, `live` 3/3, 662 s |

Belege: [Gastläufe](ladybird-belege-laser-kvm/fat-gastlaeufe.txt).

### Messung Lookups und Allokation je Start

Messwerkzeug von `docs/lb-n2z-messbau` (`36b07769`), nur lokal angewendet: die Zähler aus `git diff 502942a2 36b07769 -- ProjektZeh` (`git apply --3way`, ohne Konflikt auf beiden Ständen) und `docs/messbau-n2z/fatprobe-cosmos.patch` in Cosmos. Dazu das Zeitlimit der Bündelprobe lokal von 60 auf 1700 s. Peters Gastprogramme und `leak.py` liegen nicht im Repository; stattdessen [starts.c](ladybird-belege-laser-kvm/starts.c.txt): 10 Aufwärmstarts, `sysinfo` (erzwingt im Messbau eine GC), 100 Starts, `sysinfo`; ausgewertet mit [parse.py](ladybird-belege-laser-kvm/parse.py.txt) als Differenz der Zählerstände. Programme liegen unter `/data/linuxrun/<name>/bin/<name>` auf der Datenplatte.

```sh
musl-gcc -static -fno-pie -no-pie -O1 -Wall -Wextra -Werror -std=gnu11 -DMODE=<0..4> -DWARM=10 -DN=100 -o c<MODE> starts.c
python3 -I scripts/test-linux-run.py bundle <buendel> c0 c1 c2 c3 c4
dotnet build ProjektZeh/ProjektZeh.csproj -c Release -warnaserror -p:ZehOSLinuxRunProbe=true -p:ZehOSLinuxRunBundle=<buendel>
python3 -I scripts/test-linux-run.py run --iso <iso> --status c0="exit 0" ... --programs c0 c1 c2 c3 c4 --accel kvm --smp <1|4> --timeout 1800
```

Je Stand 3 Läufe mit 1 und 3 mit 4 vCPUs. Die Lookups waren in allen Läufen gleich; Allokation gesamt und `rd_open` streuten bei `posix_spawn` und `fork`+`execve` je Stand um weniger als 100 Bytes. Bytes je Start, Werte für 1 vCPU, erster Lauf:

| Programm und Zähler | ohne Änderung | mit Änderung | Differenz |
| --- | ---: | ---: | ---: |
| `posix_spawn`: Lookups mit Verzeichnisscan | 23,0 | 16,0 | −7 |
| `posix_spawn`: Allokation gesamt | 456.075 | 377.111 | −78.964 (−17 %) |
| `posix_spawn`: Programm öffnen (`rd_open`) | 255.222 | 176.279 | −78.944 |
| darin Pfadauflösung (`open_resolve_T`) | 123.390 | 44.447 | −78.944 (−64 %) |
| darin Öffnen im Speicher (`open_store_T`) | 131.472 | 131.472 | 0 |
| Verzeichnis lesen (`fat_read`) | 238.120 | 164.224 | −73.896 |
| `fork`+`execve`: Lookups | 23,0 | 16,0 | −7 |
| `fork`+`execve`: Allokation gesamt | 460.815 | 380.735 | −80.080 (−17 %) |

`fork`+`_exit` (21.760 Bytes), `vfork`+`_exit` (15.993 Bytes) und Thread anlegen und einsammeln (rund 5.455 Bytes) machen keine Lookups und sind in beiden Ständen gleich. Alle Zellen mit Min und Max: [Lookup-Auswertung](ladybird-belege-laser-kvm/fat-lookups.txt), [Rohzeilen](ladybird-belege-laser-kvm/fat-alloc-auszug.txt).

Mit 4 vCPUs zerschnitten in der Basisreihe Kernelmeldungen vier serielle `ALLOC`-Zeilen. Zwei davon gehen in die Auswertung ein, beide bei `c1` (ohne `execve`); daher stammt der unplausible Höchstwert `fat_parse` bei `c1` in der Min/Max-Liste. Die für `c0` und `c4` benutzten Zeilen sind vollständig.

### Tor N2-Z Punkt 3: 1000 Starts

Dasselbe Programm mit `-DMODE=0 -DWARM=100 -DN=1000`, Bau aus `2f495337` und `863d2e1f` mit dem Pin `0fb91b8d` ohne Zähler, nur `docs/messbau-n2z/messbau-gc.patch` (GC bei `sysinfo`) und dem verlängerten Zeitlimit. KVM, 512 MiB, je Runde abwechselnd Basis und Änderung. Verlust ist die Abnahme von `freeram` über die 1000 Starts.

| vCPUs | Stand | Verlust je Lauf in KiB | Dauer der 1000 Starts in ms |
| --- | --- | --- | --- |
| 1 | ohne | 312, 184, 568 | 25.233, 24.263, 25.263 |
| 1 | mit | 260, 132, 260 | 21.177, 21.274, 21.741 |
| 4 | ohne | 240, 304, 304 | 27.933, 27.296, 27.964 |
| 4 | mit | 128, 128, 128 | 22.269, 22.812, 24.980 |

Die 1000 Starts dauerten mit der Änderung in jeder Runde kürzer (rund 11 bis 20 % bei gleicher vCPU-Zahl).

Beleg: [Speicherverlust](ladybird-belege-laser-kvm/fat-speicherverlust.txt).

## 2. `task/lb-n4-irq-signal`

```sh
python3 -I scripts/test-linux-all.py --sets <Gruppe> --configs kvm:1 kvm:4 --linuxsmp <0|1> --work <ordner>
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
```

| Prüfung | Ergebnis |
| --- | --- |
| `test-linux-all` KVM 1 und 4 vCPUs, `--linuxsmp 0`, alle 16 Sätze | 32/32 |
| dasselbe mit `--linuxsmp 1` | 32/32 |
| `n4smp` (in beiden Reihen, wird immer mit SMP gebaut) | bestanden; `sig_spin` mit 1 und 4 vCPUs Exit 0; `smp_two_cpus` meldet mit 4 vCPUs `two-cpus ok`, mit 1 vCPU erwartungsgemäß `one-cpu` |
| Hosttests | 2382 bestanden, 0 fehlgeschlagen, 0 übersprungen |

Belege: [Gastläufe und Hosttests](ladybird-belege-laser-kvm/n4-gastlaeufe.txt). Programm- und ISO-Prüfsummen der Messungen: [sha256.txt](ladybird-belege-laser-kvm/sha256.txt).

## Grenzen

- Die Vorher-Werte aus der Übergabe (17,2 Lookups und 205 KB je Start) sind nicht nachgestellt: anderes Gastprogramm, anderer Programmpfad (tieferer Pfad unter `/data/linuxrun`) und anderer Stand. Vergleichbar sind nur die beiden hier gemessenen Stände untereinander.
- Der gemessene Wert je Start ist die Allokation (`GC.GetTotalAllocatedBytes`), kein dauerhaft belegter Speicher.
- Tor-Punkt 3: Das Messprogramm startet nur per `posix_spawn` ein kleines statisches Programm. Peters Messung (852 bis 1236 KiB auf `502942a2`) lief mit `leak.py` und `spawnleak3`, die nicht vorliegen. Die Werte unter 1 MiB belegen das Tor deshalb nicht in Peters Messart. Bei nur 3 Läufen je Zelle und einer Streuung bis 384 KiB (Basis, 1 vCPU) ist der Unterschied beim Verlust mit 1 vCPU nicht sicher; mit 4 vCPUs überlappen die Werte nicht. Keine 10.000er-Reihe.
- Die FAT- und IRQ-Köpfe liegen hinter dem aktuellen `story/ladybird` (`41c1b01f`); der zusammengeführte Stand wurde nicht gebaut oder geprüft, auch nicht beide Branches zusammen.
- Für IRQ keine neue Gegenprobe ohne den Clear und keine gezielte Probe für das erneute Anstoßen beim Ende von `Enter` (P3 aus dem PC-Review bleibt offen).
- Nicht geprüft: TCG, VMware, echte Hardware, Desktopabläufe, Recovery-Bau.
