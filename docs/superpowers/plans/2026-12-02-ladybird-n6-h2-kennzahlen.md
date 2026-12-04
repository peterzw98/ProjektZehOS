# N6-H2 Kennzahlen: Messung

Stand 3. Dezember 2026. Basis ist `story/ladybird` `842d2191`. Die Messreihen liefen mit dem Kernel aus Commit `7a57db6e` auf `task/lb-n6-kennzahlen` (Merge `6c3dffd0` plus `lbprobe pss`, Cosmos `g46aed0c`). Nach dem Merge von `story/ladybird` `2eef563a` (Cosmos-Pin `3.0.97-zehos.6-smp.19`, `MirrorOut` in `CosmosLinuxRun.cs`) lief eine Kontrolle mit 3 Zyklen, siehe [Kontrolle auf dem neuen Kopf](#kontrolle-auf-dem-neuen-kopf). Alle Zahlen stammen aus QEMU/KVM auf `nuc`, andere Plattformen sind nicht gemessen.

## Umgebung

| Punkt | Wert |
| --- | --- |
| Rechner | `nuc`, Intel Celeron J3455 (4 Kerne, kein SMT), 7,6 GiB RAM, Debian 13 |
| QEMU | 10.0.13, KVM, `-cpu qemu64,+rdrand,+rdseed`, q35, AHCI-Datenplatte (qcow2-Overlay über einer vorbereiteten Platte) |
| ISO | Testbau `-p:ZehOSWasm=true -p:ZehOSLinuxRun=true -p:ZehOSLinuxKillProbe=true` mit dem Herausgeberschlüssel des E2-Testrepos; Cosmos `3.0.97-zehos.0.g46aed0c` lokal gebaut, SDK 10.0.404; SHA-256 `867d29bad352f813937f9b17f27bbf41a533258898e2014ba12ea5ff368987a0` |
| Paketsatz | E2-Testrepo (Archiv-SHA-256 `53db3a3e…ac63`, zehn Pakete plus `libzehos`), Ladybird `6fba5b78`, Startseite `zehos-start.html` (Formular) mit Link zu `static.html` |
| Referenz | `reference-content.png`, 798 × 519, SHA-256 `4995d609…c29f` |

Die ISO ist nicht bytegleich zur E2-Abnahme-ISO (`d8711758…0bf8`). Ein Kontrollbau aus `8e0b6020` mit demselben Schlüssel ergab ebenfalls eine andere SHA-256 (`67fd9df6…197f`). Gemessen wurde nur mit dem neueren Stand.

## Ablauf

`scripts/test-ladybird-kennzahlen-guest.py vorbereiten` installiert den Satz einmal auf einer neuen Platte (KVM, 4 CPUs, 2 GiB: 265 s) und fährt den Gast dann mit `shutdown` herunter. `messen` startet jeden Gast auf einem Wegwerf-Overlay dieser Platte. Ein Zyklus läuft so ab:

1. Ladybird über das Startmenü starten (Suche, Enter).
2. Auf das erste serielle `ZEHOS_FRAME` warten.
3. Warten, bis die Startseite sichtbar ist.
4. Den Link zu `static.html` anklicken und warten, bis das Bild pixelgleich zur Linux-Referenz ist.
5. Im Terminal (Textshell) `lbprobe pss` ausführen.
6. Über X schließen und auf `LINUXRUN END exit 0` ohne Fenstersignal warten.

`lbprobe pss` (nur im Testbau) gibt je Prozess des Laufs `Rss` und die `Pss`-Zeilen aus. Der Text ist derselbe wie bei `/proc/<pid>/smaps_rollup` (N6-H1). Ein Leseprogramm im Gast würde die Ladybird-Prozesse nicht sehen, weil `/proc` nur den eigenen Lauf zeigt. Die Prozesse werden nacheinander aufgenommen, es gibt keinen gemeinsamen Zeitpunkt.

## Ergebnisse

| Reihe | CPUs | RAM MiB | Bestanden | Erstes Bild s (min / Median / max) | PSS-Summe KiB (min / Median / max) | Frei im Gast MiB | Schließen s (max) |
| --- | ---: | ---: | ---: | --- | --- | ---: | ---: |
| Probe | 4 | 2048 | 1/1 | 45,59 | 170.928 | 1.686 | 0,57 |
| Dauerlauf (`zehos.linuxsmp=1`, Vorgabe seit N4-Z, nicht eigens gesetzt) | 4 | 2048 | **30/30** | 40,66 / 41,84 / 44,65 | 170.664 / 170.832 / 172.144 | 1.620–1.741 | 0,63 |
| RAM-Stufe | 4 | 1024 | **3/3** | 41,58 / 41,87 / 46,00 | 170.840 / 170.916 / 171.996 | 662–671 | 0,57 |
| RAM-Stufe | 4 | 768 | **3/3** | 41,36 / 42,04 / 43,90 | 170.724 / 170.828 / 172.004 | 408–412 | 0,67 |
| RAM-Stufe (Info) | 4 | 512 | 3/3 | 41,32 / 42,63 / 45,03 | 170.848 / 170.892 / 170.940 | 151–153 | 0,57 |
| RAM-Stufe (Info) | 4 | 384 | **0/3** (1 Zyklus gescheitert, 2 nicht gelaufen) | – | – | – | – |
| Startzeit | 1 | 2048 | 10/10 | 42,81 / 44,68 / 45,56 | 170.132 / 170.370 / 170.464 | 1.685–1.692 | 4,31 |

- **Stufe 2 GiB:** durch den Dauerlauf abgedeckt (30/30).
- **384 MiB:** Das Fenster erschien mit dem ersten (weißen) Bild, die Startseite aber nicht innerhalb von 90 s. Der Lauf endete nicht. Beim Start meldete der Kernel „Kernel-Reserve 64 MiB, frei 256 von 345 MiB“. Ein Lauf belegt etwa 230–300 MiB Frames (siehe Frame-Verbrauch). Abzüglich der Reserve bleiben rund 192 MiB. Das erklärt den Fehlschlag plausibel, gezielt untersucht ist er nicht.
- **Alle übrigen Zyklen:** 50 von 50 mit mindestens 512 MiB bestanden, jeder mit 0 von 414.162 abweichenden Pixeln.

**Startzeit** vom Enter im Menü bis zum ersten seriellen `ZEHOS_FRAME`, abgefragt alle 50 ms:

| CPUs | n | Median | p95 | max | Standardabweichung |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 4 | 40 | 41,93 s | 45,03 s | 46,00 s | 1,47 s |
| 1 | 10 | 44,68 s | 45,56 s | 45,56 s | 0,98 s |

Dazu einige Zwischenzeiten:

- `LINUXRUN BEGIN` kam mit 4 CPUs 7,40–8,19 s und mit 1 CPU 8,15–9,01 s nach dem Enter.
- Die Startseite war 46,6–51,6 s nach dem Enter auf dem Bildschirmfoto sichtbar.
- Vom Linkklick bis zum pixelgleichen `static.html` vergingen 2,51–2,62 s.

Der Wert ist eine obere Schranke, weil die serielle Ausgabe verzögern kann. Mit einer CPU ist der Start nur etwa 3 s langsamer. Woran die Zeit hängt, ist nicht untersucht.

**PSS-Summe** auf `static.html`: Median 166,8 MiB, größter Wert 168,1 MiB (172.144 KiB), n = 50. Damit ist Tor K7 (unter 2 GiB) erfüllt. Zum Vergleich: Linux lag in L1 bei 334 MiB. Jeder Lauf hatte 6 Prozesse. Größte Werte je Programm:

| Programm | Prozesse | PSS je Prozess max KiB | Summe je Programm max KiB |
| --- | ---: | ---: | ---: |
| `ladybird-zehos` (Fensterhost) | 1 | 49.894 | 49.894 |
| `WebContent` | 2 | 51.574 | 89.792 |
| `RequestServer` | 2 | 9.944 | 18.536 |
| `Compositor` | 1 | 14.042 | 14.042 |

`ImageDecoder` lief auf `static.html` nicht, weil die Seite kein Bild hat. Ein eigener `Hub`-Prozess tauchte im Lauf nicht auf.

**Grenze der PSS-Summe:** PSS zählt nur die Seiten der Prozesse. Seitentabellen, Kernelstacks, Kernelpuffer (etwa Fenster und Pipes) und Frames außerhalb der Adressräume fehlen darin. Den Gesamtbedarf zeigt erst der Frame-Verbrauch.

**Frame-Verbrauch** (freie Benutzerframes vor dem Start minus freie Frames mit geladenem `static.html`):

| Messung | Vorher MiB | Nachher MiB | Verbrauch MiB |
| --- | ---: | ---: | ---: |
| Erster Lauf je Gast, Kernelzeile „frei … von …“ beim Start, 2048 MiB (Dauerlauf, Probe) | 1.920 | 1.686 | 234 |
| dito 1024 MiB | 896 | 662 | 234 |
| dito 768 MiB | 640 | 408 | 232 |
| dito 512 MiB | 384 | 151 | 233 |
| dito 1 CPU, 2048 MiB | 1.923 | 1.692 | 231 |
| Dauerlauf, alle 30 Zyklen gegen den Startwert 1.920 | 1.920 | 1.620–1.741 | 179–300 |
| Kontrolle neuer Kopf, je Zyklus vorher gemessen (`lbprobe pss` ohne Lauf) | 1.968 / 1.858 / 1.915 | 1.692 / 1.748 / 1.680 | 276 / 110 / 235 |

- **Erster Lauf je Gast:** übereinstimmend 231–234 MiB, also rund 65 MiB mehr als die PSS-Summe. Der Vorher-Wert stammt hier nur aus der Kernelzeile „frei … von …“ beim Start des ersten Linux-Laufs, nicht aus `lbprobe pss` ohne Lauf.
- **Dauerlauf:** Die 179–300 MiB sind ungepaart. Der Nachher-Wert jedes Zyklus wird gegen denselben Startwert 1.920 gerechnet und ist deshalb driftanfällig.
- **Kontrolllauf:** Nur hier ist vor jedem Zyklus gepaart gemessen; der größte Wert ist 276 MiB. Die Streuung liegt im Vorher-Wert (1.858–1.968 MiB), kaum im Nachher-Wert (1.680–1.748 MiB). Das spricht für einen unterschiedlichen Zustand von Terminal und Desktop vor dem Start, nicht für einen schwankenden Bedarf von Ladybird.

**`memory-mib`: 450** = 300 MiB × 1,5. Das ist eine vorsichtige Obergrenze: Die 300 MiB stammen aus der ungepaarten Dauerlaufrechnung. Der größte gepaart gemessene Wert (276 MiB) ergäbe 414.

- **Begründung:** Die PSS-Spitze ergäbe 253. Damit bliebe der Wert unter dem tatsächlichen Frame-Verbrauch von 231–300 MiB, die 50 Prozent Reserve wären also kaum vorhanden. 450 deckt auch den ungepaarten Höchstwert ab.
- **Alternativen:** 414 aus dem gepaarten Höchstwert (276 MiB) oder 351 aus dem ersten Lauf je Gast (234 MiB).
- **Wo der Wert steht:** als `MEMORY_MIB` in `scripts/build-ladybird-test-repo.py`. Er wirkt erst in einem neu signierten Testrepo.
- **Wirkung:** Der Kernel wertet `memory-mib` bei nativen Paketen derzeit nicht aus.
- **Messart:** Die Werte sind Messpunkte nach dem Laden von `static.html`, keine laufend verfolgte Höchstmarke. Der Lauf mit 512 MiB Gast-RAM (473 MiB Benutzerframes) bestand 3/3.

**Entscheidung des Leads (agent-nweh-lead1, 3. Dezember):** `memory-mib` = 450, also 300 MiB × 1,5 als vorsichtigste Wahl. Im Gast mit 450 MiB RAM 3/3 bestanden, siehe [Gegenprobe](#gegenprobe-memory-mib-450).

## Kontrolle auf dem neuen Kopf

Der Testbau wurde auf dem aktuellen Branchkopf neu gebaut: Merge `2eef563a` plus `lbprobe pss` mit freien Frames auch ohne Lauf. Dazu gehört Cosmos `3.0.97-zehos.6-smp.19` (`156842c8`), lokal mit `scripts/build-cosmos.sh` gebaut. Der Bau lief ohne Warnungen, SHA-256 der ISO `427fbf7418340b57697609bfeb8bb4a31fe6808675439263a1eb903514ca39d0`.

Das Gastskript sucht `ZEHOS_FRAME` jetzt in der dekodierten Ausgabe aller `LINUXRUN OUT`-Zeilen. Seit `LinuxRunMirror` kann eine Ausgabe auf mehrere Zeilen verteilt sein.

Gemessen wurden KVM, 4 CPUs, 2048 MiB: **3/3**.

| Wert | Ergebnis |
| --- | --- |
| Erstes Bild | 43,31 / 42,39 / 44,81 s |
| PSS-Summe | 170.856 / 170.772 / 172.020 KiB |
| Bild `static.html` | jeweils 0 von 414.162 Pixeln abweichend |
| Schließen | 0,57 / 0,57 / 0,47 s, Exit 0 |

Die Werte liegen im Bereich der Hauptreihe. Die übrigen Reihen (Dauerlauf, RAM-Stufen, 1 CPU) wurden auf diesem Kopf nicht wiederholt.

## Gegenprobe memory-mib 450

Der Lead hat am 3. Dezember entschieden, dass `memory-mib` 450 sein soll. Den Wert habe ich als Gast-RAM nachgefahren: KVM, 4 CPUs, `--memory 450M`. Verwendet wurden dieselbe ISO (`427fbf74…39d0`, Kernelstand gleich `cc1c74fd`), das Messskript in der Fassung von `cc1c74fd` (E2-Satz ohne Leiste) und ein Wegwerf-Overlay der vorbereiteten Platte. Beim Start meldete der Kernel „Kernel-Reserve 64 MiB, frei 322 von 411 MiB“. Ergebnis: **3/3**.

| Zyklus | Erstes Bild s | PSS-Summe KiB | Frei vorher MiB | Frei nachher MiB | Frame-Verbrauch MiB | Schließen s |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 43,47 | 170.880 | 370 | 100 | 270 | 0,57 |
| 2 | 40,32 | 170.756 | 266 | 148 | 118 | 0,51 |
| 3 | 41,99 | 170.784 | 316 | 96 | 235 | 0,57 |

In jedem Zyklus war `static.html` pixelgleich zur Referenz (0 von 414.162 abweichend), und der Lauf endete mit Exit 0 ohne Fenstersignal. Auch hier streut vor allem der Vorher-Wert (266–370 MiB). Der Tiefstwert danach lag bei 96 MiB frei. Damit ist 450 als `memory-mib` im Gast belegt: Bei 450 MiB RAM bestand 3/3, bei 384 MiB 0/3. `MEMORY_MIB` bleibt 450.

Das zusammengeführte Messskript aus `story/ladybird` (`c53b42f3`) rechnet inzwischen mit der Leiste P1 (Chrome). Für den E2-Satz gilt die Fassung von `cc1c74fd`. Mit der P1-Fassung habe ich nicht gemessen.

**Schließen** über X bis Exit 0: mit 4 CPUs 0,46–0,67 s, mit 1 CPU 1,03–4,31 s (Median 1,92 s). Alle Läufe lagen unter 5 s, keiner brauchte ein Fenstersignal.

## Paketgrößen

Die Werte stammen aus den Manifesten des E2-Testrepos. Die N6-B-Werte in `pkgs/ladybird/ABNAHME.md` gelten für den älteren Satz (531.400.254 Byte `ladybird`).

| Paket | Dateien | Nutzdaten Byte | Größte Datei Byte |
| --- | ---: | ---: | --- |
| ladybird | 14 | 518.066.246 | WebContent 103.702.704 (98,9 MiB) |
| ladybird-libs | 211 | 9.598.547 | pdf.worker.mjs 2.248.830 |
| icu-data | 2 | 33.134.950 | icudt78l.dat 33.107.232 |
| fonts-dejavu | 25 | 10.226.469 | DejaVuSans.ttf 757.076 |
| openssl | 148 | 10.583.646 | libcrypto.so.3 7.280.448 |
| libcxx | 4 | 3.016.495 | libstdc++.so.6.0.34 2.804.104 |
| libcurl | 15 | 1.085.863 | libcurl.so.4 826.304 |
| musl | 2 | 676.508 | ld-musl-x86_64.so.1 670.312 |
| ca-certificates | 2 | 195.517 | ca-certificates.crt 178.791 |
| libzehos | 2 | 49.685 | COPYING 35.149 |

Zusammen sind das 586.633.926 Byte in 425 Dateien; das Testrepo belegt auf der Platte 586.691.681 Byte. Kein Paket überschreitet 1 GiB oder 4096 Dateien, keine Datei 100 MiB.

## Grenzen

- Nur QEMU/KVM auf einem Celeron J3455. TCG, WHPX, VMware und echte Hardware sind nicht gemessen. Die Startzeiten gelten nur für diesen Rechner.
- Gemessen wurde ein Testbau mit `lbprobe` (Kill-Probe), keine Produktions-ISO.
- Die Hauptreihen liefen auf `7a57db6e` (Cosmos `g46aed0c`). Auf dem aktuellen Kopf (Cosmos `smp.19`) lief nur die Kontrolle mit 3 Zyklen.
- Die PSS-Summe enthält keinen Kernelanteil. Der Frame-Verbrauch enthält ihn, ist aber nur im Kontrolllauf gepaart gemessen.
- **Rest, nicht auf dem aktuellen Kopf geprüft:**
  - Dauerlauf (30×), RAM-Stufen (1 GiB, 768 MiB, 512 MiB, 384 MiB) und die 1-CPU-Reihe liefen nur auf `7a57db6e` (Cosmos `g46aed0c`).
  - Auf `e8ad4199`/`cc1c74fd` (Cosmos `smp.19`) liefen nur 3 Kontrollzyklen mit 2 GiB und 3 Zyklen mit 450 MiB, jeweils KVM mit 4 CPUs.
  - TCG, WHPX, VMware und echte Hardware sind nicht gemessen.
- Gemessen wurde der E2-Satz ohne Leiste, nicht das E3/E4-Frontend. Mit späteren Frontends können PSS und Startzeit abweichen.
- Die PSS-Werte sind Momentwerte, je Prozess nacheinander aufgenommen, ein Messpunkt pro Lauf.
- Der Dauerlauf umfasste 30 Zyklen in einem Gast ohne Neustart; jeder Zyklus öffnete und schloss Ladybird.
