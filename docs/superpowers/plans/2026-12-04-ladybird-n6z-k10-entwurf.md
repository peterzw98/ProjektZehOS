# Ladybird N6-Z: Entwurf für den Torbericht K10

Stand 4. Dezember 2026, 01:48 Uhr (Berlin). Die [Checkliste N6-Z](2026-12-03-ladybird-n6z-checkliste.md) liefert die Soll-Zahlen und Kriterien, der [Torlaufplan](2026-12-03-ladybird-n6z-torlauf.md) die Aufteilung. Die Ist-Felder enthalten belegte PC-Ergebnisse. Leere Felder warten auf die zuständigen Clerks. Über das Tor entscheidet ein Projektbenutzer.

## Soll und Ist je Fall

KVM-Soll gilt insgesamt für PC und MSI. Die Beiträge stehen in den beiden KVM-Ist-Spalten je vCPU-Zahl. K7 hat seine volle KVM-Matrix auf dem PC. Bei K8 fährt jeder Rechner die drei Läufe für die ihm zugewiesenen Dienste. Ein `–` im Soll kennzeichnet eine Konfiguration ohne Pflichtläufe. K1 bis K4 werden gemeinsam im selben Lauf geprüft.

| Fall | Prüfkopf | KVM smp1 Soll | PC Ist | MSI Ist | KVM smp4 Soll | PC Ist | MSI Ist | TCG smp1 Soll | Ist | TCG smp4 Soll | Ist |
| --- | --- | ---: | --- | --- | ---: | --- | --- | ---: | --- | ---: | --- |
| K1 Start aus Menü, `static.html` | `24884bbd8` | 10 | 5/5 | | 10 | 3/5 belegt, läuft | | 3 | | 3 | |
| K2 Link, Text, Rad, Adresszeile, Zurück/Vor/Neu laden | `24884bbd8` | 10 | 5/5 | | 10 | 3/5 belegt, läuft | | 3 | | 3 | |
| K3 Resize, Terminal und Textshell | `24884bbd8` | 10 | 5/5 | | 10 | 3/5 belegt, läuft | | 3 | | 3 | |
| K4 Schließen über X, geordnetes Ende innerhalb 5 s | `24884bbd8` | 10 | 5/5 | | 10 | 3/5 belegt, läuft | | 3 | | 3 | |
| K5 `static` | `24884bbd8` | 10 | | | 10 | | | 3 | | 3 | |
| K5 `css` | `c53b42f3` PC smp1, `24884bbd8` PC smp4 | 10 | 5/5 | | 10 | | | 3 | | 3 | |
| K5 `js` (Linux-Referenz glibc) | `c53b42f3` PC smp1, `24884bbd8` PC smp4 | 10 | 5/5 | | 10 | | | 3 | | 3 | |
| K5 `img` | `c53b42f3` PC smp1, `24884bbd8` PC smp4 | 10 | 5/5 | | 10 | | | 3 | | 3 | |
| K6 `js` aus Paket | `c53b42f3` | 10 | 5/5 | | 10 | 5/5 | | 3 | | 3 | |
| K7 PSS des Prozessverbunds < 2 GiB | `c53b42f3` | 10 | 10/10 | – | 10 | 10/10 | – | – | – | – | – |
| K8 WebContent | `c53b42f3` | – | – | – | 3 | – | | – | – | 3 | |
| K8 RequestServer | `c53b42f3` | – | – | – | 3 | – | | – | – | 3 | |
| K8 ImageDecoder | `c53b42f3` | – | – | – | 3 | 3/3 | – | – | – | 3 | |
| K8 Compositor | `c53b42f3` | – | – | – | 3 | 3/3 | – | – | – | 3 | |
| K9 HTTPS, HTTP, falsche CA | `74f3f667b` | 10 | | | 10 | | | 3 | | 3 | |

Der Lead hat um 01:39 Uhr `74f3f667b` als finalen Story-Kopf benannt. Der Netztest braucht diesen Skriptstand. Die Fenster- und Bildläufe auf `24884bbd8` bleiben gültig. Für unveränderte Fälle bleiben die entsprechenden Belege auf `c53b42f3` gültig. Die Köpfe für ausstehende MSI- und TCG-Zahlen pro Beleg nachtragen, insbesondere bei den K5-Seiten mit weiterverwendeten und neu angesetzten Läufen.

## PC-Protokolle

Die folgenden Pfade beginnen unter `~/zehos-team-pc/` in WSL. Die PC-Umgebung meldet QEMU 10.0.13, Kernel `6.18.58.1-microsoft-standard-WSL2`, 22 logische CPUs und 16.082.336 KiB RAM. Der Gast-RAM steht im jeweiligen Lauf. Für K7 meldet das Skript 2048 MiB. K4-Zeiten aus den überlappenden PC-Ketten als solche kennzeichnen.

- **K1–K4, `24884bbd8`, ISO A.** `agent-nweh-clerk2/results/n6z-24884bbd/k1-4-smp1.log` und `k1-4-smp1.exit` belegen 5/5 mit Exit 0. Alle fünf Fensterbilder haben Max-RGB `[0, 0, 0]` und 0/379.050 abweichende Pixel. Die fünf Endzeiten in Sekunden sind 0,90, 1,00, 4,72, 4,32 und 4,83. `k1-4-smp4.log` enthält zum Stichtag drei vollständige Läufe mit jeweils 0/379.050 Pixeln und Endzeiten von 0,50, 0,50 und 0,40 s. Der Lead hat um 01:45 Uhr die optionale Leistenreferenz für K1–K4 bestätigt.
- **K5, ISO A.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k5-smp1-a/` enthält je fünf vollständige PC-Läufe für `css`, `js`, `img` mit Max-RGB `[0, 0, 0]` und 0/379.050 Pixeln auf `c53b42f3`. Der Vergleich umfasst die 798×475 Pixel unter der 44 Pixel hohen Leiste im Fenster von 798×519. `pc54/k5-static-smp1/` und `pc54/k5-static-smp4/` zeigen ebenfalls je fünf Bilder mit null Abweichung auf dem überholten `36b398be`. Die 50 Leistenpixel aus dem zusätzlichen Versuch `pc54/k5-static-bar-smp1/` sind außerhalb des K5-Kriteriums. Der Lead bewertet K5 seit 01:42 Uhr anhand des Seitenbilds. `static` für beide CPU-Zahlen und `css`, `js`, `img` für smp4 stehen auf dem neuen PC-Prüfstand noch aus.
- **K6, `c53b42f3`, ISO A.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k6-smp1-a/` und `k6-smp4-a/` belegen je 5/5 Aufrufe mit `ERGEBNIS 12/12` je Lauf. Enthalten sind Paketprüfung, `1+1`, Sortierausgabe wie Linux, Unterbrechung der Schleife mit Strg+C und Rückkehr zur Shell.
- **K7, `c53b42f3`, ISO B.** `agent-nweh-clerk/dispatch/results/n6z/pc53/k7-s1-1-5/`, `k7-s1-6-10/`, `k7-s4-1-5/` und `k7-s4-6-10/` enthalten 20 Messsätze mit jeweils sechs Prozessen und Exit 0. PSS liegt bei smp1 zwischen 160.304 und 160.560 KiB und bei smp4 zwischen 160.628 und 160.976 KiB. Das gemessene Maximum ist rund 157,2 MiB. Zeit bis zum ersten Bild beträgt 15,13–17,57 s beziehungsweise 13,88–31,72 s. Der Rahmenverbrauch beträgt 226–268 MiB beziehungsweise 231–268 MiB. Startzeit und Rahmenverbrauch sind getrennte Messgrößen vom PSS-Grenzwert.
- **K8, `c53b42f3`, ISO B.** `agent-nweh-clerk2/results/n6z-c53b42f3/k8-img-smp4/ergebnis.json` belegt drei ImageDecoder-Abschüsse mit laufendem Dienst, PID 88 beendet, Desktop und Shell bedienbar, Hub Exit 0 nach jeweils 0,50 s. Nach F5 kam ein pixelgleiches Bild nach jeweils 0,60 s mit neuem Dienst PID 98. Die ImageDecoder-Einträge aus der ersten kombinierten Probe haben `lief=false` und werden durch diese gezielte Bildseitenprobe abgedeckt. Im separaten `k8-smp4/ergebnis.json` belegen drei Compositor-Zeilen den SIGKILL von PID 23, Neustart als PID 88 nach jeweils 4,50 s, Desktop und Shell bedienbar, Hub Exit 0 nach 0,40–0,51 s. Nach F5 sind zwei Bilder pixelgleich, ein Lauf zeigt 23.585/379.050 Abweichungen bei stehengebliebenem Feld. Dieser Befund bleibt für die Wiederherstellung vermerkt. K8 fordert die Bedienbarkeit des Desktops und geordnetes Hub-Ende.
- **K9, ISO A.** Auf PC belegt `ablage/n6z-k9-c3dd46be/job-retry/out.log` den Skriptfix `c3dd46be` mit 2/2 Vorabzyklen und 6/6 Stufen. Die Matrix auf `74f3f667b` steht separat aus. Die früheren PC-smp1-Läufe auf `c53b42f3` waren 5/5. Der Lead hat für den PC nach dem Fix smp4 neu angesetzt. Die Wertung des alten PC-smp1-Belegs ist für den Torbericht noch zu klären. Der alte PC-smp4-Abbruch auf `36b398be` betraf die verschränkte serielle URL-Ausgabe.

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

Den Review-Nachweis je Paket und Änderung am Prüfsatz nachtragen. Für den K9-Skriptfix `c3dd46be` hat `agent-peter-review` um 01:30 Uhr keine P1/P2 gemeldet. Die folgenden Felder bleiben bis zum belegten Review-Stand offen.

| Bereich | Review-Beleg | Offene P1/P2 |
| --- | --- | --- |
| N6-A bis N6-D | | |
| N6-E1 bis N6-E4 | | |
| N6-F, N6-G | | |
| N6-H1, N6-H2 und Paketstand r1 | | |
| Skriptstände, einschließlich Fenster und Netz | K9 `c3dd46be` geprüft | |

Vorschlag für GO oder NO-GO, Entscheidung und Freigabe bleiben offen. VMware und Hardware sind im vorliegenden PC-Protokoll offen. Den bestätigten Stand in den [Machbarkeitsbericht](../../LADYBIRD_FEASIBILITY.md) übernehmen.
