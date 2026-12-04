# N7-A4: Ladybird-`js` mit und ohne JIT im Gast

Paket N7-A4 aus dem [N7-A-Plan](../plans/2026-12-02-ladybird-n7a-jit.md#n7-a4-messung). Gemessen wurde der vorhandene A3-Bau, ohne neuen Bau.

## Prüfling

- Archiv `n7a3-jit-81275eac.tar.gz` (SHA-256 `26a0a859e85cdcca6cbf5793b664edd3195e7faf5035a1cc9f2fedcc7a2ae26a`, auf MSI nachgerechnet). Es enthält das signierte Testrepo mit `ladybird 0.0.0-r2` (JIT-Bau, acht Abhängigkeiten) und das Test-ISO `ProjektZeh-5a5d29e1.iso` (SHA-256 `b3bbe7c25f61cee6c35c6ec18ef5310f5d26d82c52c504b3f49834d8f6a89dfd`).
- Skripte aus `task/lb-n7-a3-integration` @ `81275eac` (`scripts/test-linux-js.py`, `scripts/test-ladybird-package-guest.py`).

## Ablauf

Je Umgebung startete ein Gast. Er installierte die neun Pakete wie `scripts/test-linux-js.py --from-package` (`pkg native update/install --from /data/testrepo ladybird`, dann `resolve`) und öffnete das Terminal. Danach liefen Runden. Jede Runde startete drei frische `js`-Prozesse, in jeder Runde in anderer Reihenfolge:

- **V1:** `run --pkg LIBJS_JIT=off /usr/lib/ladybird/bin/js`,
- **V2:** `run --pkg /usr/lib/ladybird/bin/js` (Paketvorgabe, wirksam `LIBJS_JIT=on`),
- **V3:** `run --pkg LIBJS_JIT=sync /usr/lib/ladybird/bin/js`.

Vor den Runden zeigte `LIBJS_JIT=<variante>,help` im Gast die wirksame Einstellung: `off`, `on` und `on,…,sync`.

In jedem Prozess tippte das Skript zwei Zeilen in die REPL:

1. **sort.js:** `SORT_LINE` aus `scripts/test-linux-js.py` (10.000 MINSTD-Zahlen, numerisch sortiert, Reihenfolge geprüft). Die Zeile ist um `t0=Date.now();` vorn und `dt=Date.now()-t0;` vor dem letzten Ausdruck ergänzt. Die Ergebniszeile bleibt die von Linux und wird gegen `SORT_EXPECTED` geprüft, danach liefert `dt` die Laufzeit im Prozess.
2. **jit-loop.js** (A0): `f=Function("b","var s=0;for(var i=b;b+20000-i;i++)s+=i;return s")`, 1000 Aufrufe `z+=f(20000*k++)` in einer `while`-Schleife, erwartet `"LOOP 199999990000000"`. Die Laufzeit `du` misst ebenfalls `Date.now()`.

Dann beendete Strg+D den Prozess. Ein Lauf gilt als bestanden, wenn die Eingabeaufforderung kam, beide Ergebniszeilen stimmten und der Prozess mit `LINUXRUN END exit 0` endete. Die Zeiten sind Gastzeit aus `Date.now()` in Millisekunden. Die Host-Wanduhr misst bei diesen kurzen Proben nur das Tippen und wird nicht ausgewertet.

`sort.js` dauert unter Linux etwa 15 bis 20 ms. Der JIT kann sich dabei kaum auszahlen, deshalb steht die Schleifenprobe aus A0 mit in der Messung.

Umgebung: MSI, Intel Core i5-10500H (12 logische CPUs), Debian-Kernel 6.12.118, QEMU 10.0.13, Gast `q35`, 2048 MiB; KVM mit `-cpu qemu64,+rdrand,+rdseed`, TCG mit `-cpu max`. Während der Messung lief auf MSI kein anderer Gast. Die Linux-Referenz lief auf demselben Rechner ohne laufenden Gast.

## Ergebnisse

### ZehOS, KVM smp1

| Variante | bestanden | sort.js ms Median (Min–Max) | jit-loop ms Median (Min–Max) |
| --- | ---: | ---: | ---: |
| V1 `LIBJS_JIT=off` | 10/10 | 16 (15–45) | 144 (140–154) |
| V2 JIT (Vorgabe `on`) | 10/10 | 24 (23–27) | 97 (90–109) |
| V3 `LIBJS_JIT=sync` | 10/10 | 20.5 (18–23) | 85 (81–96) |

Faktor V2/V1 (Laufzeit, Median): sort.js 1.50, jit-loop 0.67

Faktor V3/V1 (Laufzeit, Median): sort.js 1.28, jit-loop 0.59

### ZehOS, KVM smp4

| Variante | bestanden | sort.js ms Median (Min–Max) | jit-loop ms Median (Min–Max) |
| --- | ---: | ---: | ---: |
| V1 `LIBJS_JIT=off` | 10/10 | 16 (15–29) | 144.5 (139–168) |
| V2 JIT (Vorgabe `on`) | 10/10 | 21 (20–28) | 82 (80–103) |
| V3 `LIBJS_JIT=sync` | 10/10 | 18 (17–29) | 81 (80–98) |

Faktor V2/V1 (Laufzeit, Median): sort.js 1.31, jit-loop 0.57

Faktor V3/V1 (Laufzeit, Median): sort.js 1.12, jit-loop 0.56

### ZehOS, TCG smp1

| Variante | bestanden | sort.js ms Median (Min–Max) | jit-loop ms Median (Min–Max) |
| --- | ---: | ---: | ---: |
| V1 `LIBJS_JIT=off` | 3/3 | 394 (375–418) | 3327 (3266–3392) |
| V2 JIT (Vorgabe `on`) | 3/3 | 588 (546–635) | 1770 (1751–1776) |
| V3 `LIBJS_JIT=sync` | 3/3 | 568 (566–594) | 1819 (1754–1840) |

Faktor V2/V1 (Laufzeit, Median): sort.js 1.49, jit-loop 0.53

Faktor V3/V1 (Laufzeit, Median): sort.js 1.44, jit-loop 0.55

### Linux-Referenz (MSI, ohne laufenden Gast)

Dieselben Pakete (`ladybird 0.0.0-r2` aus dem Testrepo, für V0 `0.0.0-r1` aus der N6-Ablage) entpackt in ein Verzeichnis und per `unshare -r chroot` gestartet, `js /tmp/m.js` mit denselben zwei Proben (Ausgabe per `console.log`), zehn Runden je Variante, Reihenfolge V0, V1, V2, V3. Alle 40 Läufe lieferten `ok=true` und die erwartete Schleifensumme. Nebenlast auf dem Host: einige Prozente einer der zwölf CPUs (andere Dienste), kein Gast.

| Variante | sort.js ms Median (Min–Max) | jit-loop ms Median (Min–Max) |
| --- | ---: | ---: |
| V0 OFF-Bau `0.0.0-r1` | 15.5 (15–16) | 142 (138–148) |
| V1 `LIBJS_JIT=off` | 16 (15–17) | 145.5 (139–151) |
| V2 JIT (Vorgabe `on`) | 18 (17–25) | 82 (80–92) |
| V3 `LIBJS_JIT=sync` | 18 (17–26) | 81.5 (80–87) |

Faktor V2/V1 (Laufzeit, Median): sort.js 1.13, jit-loop 0.56. V1 und V0 liegen gleichauf: Der JIT-Bau kostet abgeschaltet nichts Messbares.

### Übersicht Faktor V2/V1 (Median der Laufzeit)

| Umgebung | sort.js | jit-loop |
| --- | ---: | ---: |
| Linux (Host) | 1.13 | 0.56 |
| ZehOS KVM smp1 | 1.50 | 0.67 |
| ZehOS KVM smp4 | 1.31 | 0.57 |
| ZehOS TCG smp1 | 1.49 | 0.53 |

## Befunde

1. **Alle 69 Gastläufe bestanden** (KVM smp1 30/30, KVM smp4 30/30, TCG 9/9): Eingabeaufforderung, beide Ergebniszeilen gleich Linux, `exit 0`. Kein Absturz, kein Hänger, auch nicht mit dem asynchronen Compiler-Thread auf einer CPU.
2. **sort.js wird mit JIT langsamer**, im Gast deutlicher als unter Linux: KVM smp1 24 statt 16 ms (Faktor 1.50), smp4 21 statt 16 ms (1.31), Linux 18 statt 16 ms (1.13). Die Probe ist zu kurz, als dass sich das Übersetzen auszahlt. Der Zuschlag im Gast (+5 bis +8 ms gegen +2 ms unter Linux) ist nicht aufgeschlüsselt; naheliegend sind die Kosten von `mmap`/`mprotect` für den Code-Speicher im ZehOS-Linux-Pfad. Das ist eine Vermutung; die Zahl der Aufrufe wurde nicht gemessen.
3. **Die Schleifenprobe wird mit JIT deutlich schneller:** KVM smp4 82 statt 144.5 ms (0.57), so viel wie unter Linux (0.56). Auf smp1 bleibt der asynchrone JIT zurück (97 ms, 0.67), `sync` holt es auf (85 ms, 0.59): Der Compiler-Thread teilt sich dort die eine CPU mit dem Interpreter. Mit mehreren CPUs ist der Unterschied zwischen `on` und `sync` weg (82 gegen 81 ms).
4. **Ohne JIT läuft `js` im Gast so schnell wie unter Linux** (V1 16 ms und 144 bis 144.5 ms gegen 16 und 145.5 ms). Der Abstand bei V2 entsteht also durch den JIT-Pfad, nicht durch den Interpreter.
5. **TCG:** etwa 23- bis 25-mal langsamer als KVM, die Faktoren sind ähnlich (sort.js 1.49, jit-loop 0.53).
6. **Ausreißer:** einzelne Läufe bis 45 ms (V1, smp1, Runde 3) und 29 ms (smp4), ohne Muster nach Variante; der Median ist davon unberührt.
7. **Nebenbefund, unabhängig vom JIT:** Eine `for`-Schleife auf oberster Ebene (in `js -c` und in der REPL) bricht mit `Maximum call stack size exceeded` ab, mit r1 und r2 und auch unter Linux. Innerhalb einer Funktion geht `for`; die Messung nutzt deshalb `while` auf oberster Ebene. Nicht weiter untersucht.

**Empfehlung:** Die Vorgabe `LIBJS_JIT=on` kann bleiben: Sie gewinnt bei Rechenschleifen fast den Faktor von Linux und kostet bei kurzen Skripten einige Millisekunden. Auf einer CPU lohnt `sync` mehr als `on`; das ist für ZehOS mit mehreren CPUs nicht der Regelfall. Vor einer Änderung der Vorgabe sollte die Zahl der `mprotect`-Aufrufe je Lauf gemessen werden (Befund 2).

## Nicht geprüft

- V0 (OFF-Bau `0.0.0-r1`) im Gast: Das Archiv enthält nur r2. V0 steht nur in der Linux-Referenz.
- `js.html` im Fenster (Zeit bis zum ersten Bild), PSS aus `smaps_rollup`, Zahl der `mprotect`-Aufrufe und Abschüsse je Lauf, Threads je Prozess: nicht gemessen (Auftrag: `sort.js` mit und ohne JIT, Faktor).
- VMware, WHPX, echte Hardware.
- Je Umgebung ein Gaststart; die zehn beziehungsweise drei Läufe sind frische `js`-Prozesse im selben Gast.
