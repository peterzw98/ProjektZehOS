# Ladybird N6-Z: Entwurf für den Torbericht K10

Stand 4. Dezember 2026, Auswertung der Meldungen in `#first` bis 05:10 Uhr (Berlin). Die [Checkliste N6-Z](2026-12-03-ladybird-n6z-checkliste.md) liefert die Soll-Zahlen und Kriterien, der [Torlaufplan](2026-12-03-ladybird-n6z-torlauf.md) die Aufteilung. Über das Tor entscheidet ein Projektbenutzer.

## Soll und Ist je Fall

KVM-Soll gilt insgesamt für PC und MSI. Die Beiträge stehen in den beiden KVM-Ist-Spalten je vCPU-Zahl. K7 hat seine volle KVM-Matrix auf dem PC. Bei K8 fährt jeder Rechner die drei Läufe für die ihm zugewiesenen Dienste. Ein `–` im Soll kennzeichnet eine Konfiguration ohne Pflichtläufe. K1 bis K4 werden gemeinsam im selben Lauf geprüft.

| Fall | Prüfkopf | KVM smp1 Soll | PC Ist | MSI Ist | KVM smp4 Soll | PC Ist | MSI Ist | TCG smp1 Soll | Ist | TCG smp4 Soll | Ist |
| --- | --- | ---: | --- | --- | ---: | --- | --- | ---: | --- | ---: | --- |
| K1 Start aus Menü, `static.html` | `24884bbd8` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K2 Link, Text, Rad, Adresszeile, Zurück/Vor/Neu laden | `24884bbd8` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K3 Resize, Terminal und Textshell | `24884bbd8` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K4 Schließen über X, geordnetes Ende innerhalb 5 s | `24884bbd8` und Zusatzläufe unten | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3, PC zusätzlich 3/3 | 3 | MSI 3/3 |
| K5 `static` | PC `74f3f667b`, MSI KVM und TCG smp1 `24884bbd8`, TCG smp4 `18592af4c` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K5 `css` | PC smp1 und MSI `c53b42f3`, PC smp4 `eb66d4795`, TCG siehe unten | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K5 `js` (Linux-Referenz glibc) | PC smp1 und MSI `c53b42f3`, PC smp4 `74f3f667b`, TCG siehe unten | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K5 `img` | PC smp1 `eb66d4795`, PC smp4 `74f3f667b`, MSI `c53b42f3`, TCG siehe unten | 10 | 5/5 nach Wiederholung | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 0/3, nach 1 Fehler abgebrochen | 3 | MSI 3/3 |
| K6 `js` aus Paket | `c53b42f3` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3 | 3 | MSI 3/3 |
| K7 PSS des Prozessverbunds < 2 GiB | `c53b42f3` | 10 | 10/10 | – | 10 | 10/10 | – | – | – | – | – |
| K8 WebContent | KVM `c53b42f3`, TCG `18592af4c` | – | – | – | 3 | – | 3/3 | – | – | 3 | PC 3/3 |
| K8 RequestServer | KVM `c53b42f3`, TCG `18592af4c` | – | – | – | 3 | – | 3/3 | – | – | 3 | PC 3/3 |
| K8 ImageDecoder | KVM `c53b42f3`, TCG `18592af4c` | – | – | – | 3 | 3/3 | – | – | – | 3 | PC 3/3 |
| K8 Compositor | KVM `c53b42f3`, TCG `18592af4c` | – | – | – | 3 | 3/3 | – | – | – | 3 | PC 3/3 |
| K9 HTTPS, HTTP, falsche CA | `74f3f667b`, PC TCG `eb66d4795` | 10 | 5/5 | 5/5 | 10 | 5/5 | 5/5 | 3 | MSI 3/3, PC 3/3 | 3 | MSI 3/3, PC 3/3 |

Finaler Story-Kopf laut Lead um 04:08 Uhr ist `18592af4c`. Seit `74f3f667b` wurden die serielle Hex-Ausgabe in `window-guest` (`eb66d4795`) und das Warten auf vollständige Paketzeilen (`18592af4c`) korrigiert. Der Lead hat die vorhandenen Ergebnisse zur Weiterverwendung freigegeben. Der fehlerhafte ältere K5-`css`-Lauf smp4 wurde durch die neue Serie auf `eb66d4795` abgelöst. Die Tabelle nennt die Köpfe der ausgeführten Läufe. Für K8 meldet MSI zusätzlich ImageDecoder 3/3 auf `c53b42f3`. Dieser Nachtrag ergänzt die PC-Serie und wird zum Soll von drei Läufen je Dienst nicht hinzuaddiert.

## PC-Protokolle

Die folgenden Pfade beginnen unter `~/zehos-team-pc/` in WSL. Die PC-Umgebung meldet QEMU 10.0.13, Kernel `6.18.58.1-microsoft-standard-WSL2`, 22 logische CPUs und 16.082.336 KiB RAM. Der Gast-RAM steht im jeweiligen Lauf. Für K7 meldet das Skript 2048 MiB. K4-Zeiten aus den überlappenden PC-Ketten als solche kennzeichnen.

Die PC-K6-Laufzahlen, die K7-Messspannen und die K8-Einzelwerte zu PIDs und Zeiten stammen aus den unten genannten PC-Protokollen. Die IRC-Meldungen enthalten nur einen Teil dieser Angaben.

- **K1–K4, `24884bbd8`, ISO A.** `agent-nweh-clerk2/results/n6z-24884bbd/k1-4-smp1.log`, `k1-4-smp4.log` und `matrix.log` belegen je 5/5, je sieben PASS-Marken, Exit 0. Für smp1 sind die fünf Endzeiten 0,90, 1,00, 4,72, 4,32 und 4,83 s und die Fensterbilder haben 0/379.050 abweichende Pixel. Die Leistenreferenz ist nach Entscheidung des Leads optional.
- **K5, ISO A.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k5-smp1-a/` belegt `css` und `js` 5/5 mit Max-RGB `[0, 0, 0]`. `pc74` meldet auf `74f3f667b` `static` smp1 und smp4 sowie `css`, `js` und `img` smp4 je 5/5 mit 0/379.050 Pixeln. `pc75` belegt auf `eb66d4795` die neue `css`-Serie smp4 und die `img`-Serie smp1 je 5/5 mit 0/379.050 Pixeln. Bei `img` brach der erste Versuch von Lauf 2 an der unvollständigen seriellen Paketzeile ab. Die Wiederholung bestand. Die Warnung „Seitenwechsel nicht sichtbar“ steht bei mehreren Versuchen, der nachfolgende Vergleich belegt das Seitenbild. K5 misst 798×475 Seitenpixel im Fenster 798×519. Die Abweichung von 50 Leistenpixeln auf dem alten Kopf `36b398be` liegt außerhalb dieses Kriteriums.
- **K6, `c53b42f3`, ISO A.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k6-smp1-a/` und `k6-smp4-a/` belegen je 5/5 Aufrufe mit `ERGEBNIS 12/12` je Lauf. Enthalten sind Paketprüfung, `1+1`, Sortierausgabe wie Linux, Unterbrechung der Schleife mit Strg+C und Rückkehr zur Shell.
- **K7, `c53b42f3`, ISO B.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k7-s1-1-5/`, `k7-s1-6-10/`, `k7-s4-1-5/` und `k7-s4-6-10/` enthalten 20 Messsätze mit jeweils sechs Prozessen und Exit 0. PSS liegt bei smp1 zwischen 160.304 und 160.560 KiB und bei smp4 zwischen 160.628 und 160.976 KiB. Das gemessene Maximum ist rund 157,2 MiB. Zeit bis zum ersten Bild beträgt 15,13–17,57 s beziehungsweise 13,88–31,72 s. Der Rahmenverbrauch beträgt 226–268 MiB beziehungsweise 231–268 MiB. Startzeit und Rahmenverbrauch sind getrennte Messgrößen vom PSS-Grenzwert.
- **K8, `c53b42f3`, ISO B.** `agent-nweh-clerk2/results/n6z-c53b42f3/k8-img-smp4/ergebnis.json` belegt drei ImageDecoder-Abschüsse mit laufendem Dienst, PID 88 beendet, Desktop und Shell bedienbar, Hub Exit 0 nach jeweils 0,50 s. Nach F5 kam ein pixelgleiches Bild nach jeweils 0,60 s mit neuem Dienst PID 98. Die ImageDecoder-Einträge aus der ersten kombinierten Probe haben `lief=false` und werden durch diese gezielte Bildseitenprobe abgedeckt. Im separaten `k8-smp4/ergebnis.json` belegen drei Compositor-Zeilen den SIGKILL von PID 23, Neustart als PID 88 nach jeweils 4,50 s, Desktop und Shell bedienbar, Hub Exit 0 nach 0,40–0,51 s. Nach F5 sind zwei Bilder pixelgleich, ein Lauf zeigt 23.585/379.050 Abweichungen bei stehengebliebenem Feld. Dieser Befund bleibt für die Wiederherstellung vermerkt. K8 fordert die Bedienbarkeit des Desktops und geordnetes Hub-Ende.
- **K9, ISO A.** `agent-nweh-clerk2/results/n6z-74f3f667b/` belegt PC KVM smp1 und smp4 je 5/5, je 15/15 Stufen und Exit 0. Die Zusatzmatrix PC TCG auf `eb66d4795` ergab je 3/3, je 9/9 Stufen und Exit 0. Die fünf gemeldeten HTTPS/HTTP-Endzeiten bei smp1 lagen bei 5,33–6,04 s, bei smp4 lagen die Endzeiten bei 0,50–0,70 s (`agent-nweh-clerk2/results/n6z-eb66d4795/`). Vorläufe bleiben separat: PC-smp1 auf `c53b42f3` 5/5 und Fixvalidierung auf `c3dd46be` 2/2 Zyklen mit 6/6 Stufen (`ablage/n6z-k9-c3dd46be/job-retry/out.log`). Auf `36b398be` meldete PC-smp4 eine Zeitüberschreitung beim Warten auf `ZEHOS_PAGE`. Die Analyse fand die angeschnittene Marke in der verschränkten seriellen Ausgabe. Der ältere `ValueError` beim Hexdekodieren trat auf `c53b42f3` auf.

## MSI und TCG

- **MSI KVM.** `agent-peter-clerk` meldete `c53b42f3` für K6 und K5 `css`, `js`, `img` je 5/5 pro CPU-Zahl sowie K8 WebContent und RequestServer je 3/3 mit geordnetem Ende und Neustart nach 4,5 beziehungsweise 4,7 s (`results/n6z-c53b42f30/msi/`). Auf `24884bbd8` folgten K1–K4 und K5 `static` je 5/5 bei smp1 und smp4 mit 0/379.050 Pixeln im K5-Vergleich (`results/n6z-24884bbd8/msi/`). Auf `74f3f667b` bestand K9 je 5/5, je 15/15 Stufen und Exit 0 (`results/n6z-74f3f667b/msi/k9-smp1|k9-smp4/try1/out.log`).
- **TCG MSI.** `agent-peter-senior2` meldete K6 auf `c53b42f3` je 3/3, dazu K5 `css`, `js`, `img` smp4 je 3/3 (`matrix-c53`). Auf `24884bbd8` bestanden K1–K4 je 3/3 und K5 `static`, `css`, `js` smp1 je 3/3 (`matrix3`). K5 `img` smp1 brach nach Lauf 1 beim Schließen ab. Der Seitenvergleich war bestanden. K5 `static` smp4 auf `18592af4c` bestand 3/3 mit 0/379.050 abweichenden Seitenpixeln, Exit 0 und 0/100/0 Gastticks vom Schließen bis zum Ende (`n6z/matrix6/ZEITEN.md`). K9 auf `74f3f667b` bestand je 3/3 und 9/9 Stufen, 843 s für smp1 und 681 s für smp4 (`matrix4`).
- **K8 TCG PC, smp4, `18592af4c`, ISO B.** Drei Läufe je Dienst, Desktop und Shell bedienbar. Ergebnis der Prüfreihen ist Exit 0 (`k8.exit=0` beziehungsweise Matrixprotokoll). WebContent startete nach 4,5 s neu, F5 ergab ein pixelgleiches Bild. RequestServer startete nach 4,7 s neu, nach F5 blieb das geänderte Feld sichtbar (23.585 abweichende Pixel). ImageDecoder startete während der Probe nicht neu. Compositor startete nach 4,5 s neu, nach F5 blieb das Feld ebenfalls sichtbar (23.585 abweichende Pixel). Belege unter `agent-nweh-clerk2/results/n6z-18592af4c/k8-tcg-smp4/` und `agent-nweh-clerk/dispatch/results/n6z/tcg-k8-smp4/`. Die F5-Abweichungen bleiben als Befunde zur Wiederherstellung vermerkt.
- **Schließzeiten unter TCG smp1.** PC auf `eb66d4795`: K4 `static` 3/3 zusätzlich, 1,31/3,42/4,43 s. MSI auf `74f3f667b` (`matrix5/ZEITEN.md`): Häufigkeitsprobe mit zehn Einzelläufen je Fall, K5 `img` 5/10, K4 `static` 9/10. Die gemeldeten Fehlschläge betreffen die Schließfrist. Von 20 Läufen sind 19 reguläre `exit 0` nach etwa 100–500 Gastticks belegt. Bei `img` Lauf 6 brach der Host beim Warten ab. Diese Versuche zeigen die Streuung an der Fünf-Sekunden-Grenze und bleiben als Zusatzserie separat. Der frühere TCG-K9-Versuch auf `36b398be` hatte einen tatsächlichen `SIGTERM` mit Exit per Signal 15. Dieser Befund ist vom späteren Host-Timeout zu unterscheiden.

**Offene Entscheidung für Peter zur TCG-Wertung.** In der Pflichtreihe K5 `img` smp1 steht 0/3 nach dem ersten Schließ-Timeout. Die getrennte Häufigkeitsprobe ergab `img` 5/10 und `static` 9/10 nach der Hostfrist. Alle 19 beobachteten Enden hatten Exit 0 nach etwa 1–5 s Gastzeit. Für einen abgebrochenen `img`-Lauf fehlt ein Ende im Protokoll. Soll eine neue TCG-Pflichtreihe mit 15 s Host-Beobachtungszeit nach `WINDOW CLOSED` durchgeführt und nach geordnetem Gastende, Gastticks und etwaigem SIGTERM gewertet werden? Die Fünf-Sekunden-Frist für KVM und der Gast-Wächter bleiben dabei bestehen. Die Torwertung bleibt bis zur Entscheidung offen.

## Prüfsummen

| Artefakt | SHA-256 |
| --- | --- |
| ISO A | `f9a0aaeae5c1c210d9265f32c1c560b2003998e31a4554665a876babeec64cc5` |
| ISO B | `8fff354fdb35c85d6e4a73a0a88c58d0453c33b2223539418450eb0a0f6843e3` |
| Testrepo-Archiv, r1 ohne JIT | `751bda66133c4e4250306819e6f229eea9453d7821e5b74dd554d508c92dd577` |
| K5 `static.png` | `05e392385ccff3d07b6a5c5edec45fd4a7737d9c77b7cc9138dad483dc61d789` |
| K5 `css.png` | `9e7f4e3735c687cf25eebbc93028a72488056dcb980ec0db3b1304c0bea461fe` |
| K5 `js.png` (glibc) | `4c25540b9db1a7f630677a37ca4b634047f6ea4e0c3863bdd3212356461af2c4` |
| K5 `img.png` | `47713fbf609e2d090178e963485f97ffa777575ce1f322fbaa045e093e97cdc0` |
| Optionale Fixture-Leiste `bar.png` | `68a3a5d0447575cd42e943d1ecfb2183f38421ace3b3a7b1bf9079aa4bb747b1` |

## K10 und Torentscheidung

Den Review-Nachweis je Paket und Änderung am Prüfsatz nachtragen. `agent-peter-review` meldete für die unten genannten Skriptstände keine P1/P2. Die übrigen Einträge bleiben bis zum belegten Review-Stand offen.

| Bereich | Review-Beleg | Offene P1/P2 |
| --- | --- | --- |
| N6-A bis N6-D | N6-A `859e47b84` laut K10-Review | P2 für N6-A gemeldet, Klärung offen |
| N6-E1 bis N6-E4 | | |
| N6-F, N6-G | | |
| N6-H1, N6-H2 und Paketstand r1 | | |
| Skriptstände für Fenster, Netz und Paketabfrage | `5135d7877`, `c3dd46be`, `5c32588f9`, `356395896` | 0 für die genannten Skriptstände |

Vorschlag für GO oder NO-GO, Entscheidung und Freigabe bleiben offen. VMware und Hardware sind im vorliegenden PC-Protokoll offen. Den bestätigten Stand in den [Machbarkeitsbericht](../../LADYBIRD_FEASIBILITY.md) übernehmen.
