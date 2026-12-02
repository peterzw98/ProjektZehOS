# N5-I Leistung: Doom nativ gegen Wasm

Stand: 2. Dezember 2026, Messkopf `181af4b87` (Messwerkzeug `78610011a`), Rechner MSI, Läufe durch den Clerk
(`results/n5i-78610011a/`, `results/n5i-181af4b87-job-tcg-1-3/`). Bildzeit = Median je Fenster (≈ 4000 Bilder);
Wasm-Seite `scripts/measure-wasm-frametimes.py`, nativ `scripts/test-doom-native-guest.py --messen 200`.

## Ergebnis Doom

| Variante | Läufe | Median 1. Fenster | Median letztes Fenster (Median über Läufe) | p95 | max |
| --- | --- | --- | --- | --- | --- |
| Wasm, KVM (`aot=off`) | 10 | 12-13 ms | 11 ms (11-12), 69,8 fps | 25-29 ms | 33-51 ms |
| nativ, KVM, 1 CPU | 10 | 19 ms (Aufwärmen, Maxima bis 330 ms) | 14 ms (12-18) | 30 ms | 37-40 ms |
| nativ, KVM, 4 CPUs | 10 | 19 ms | 10,5 ms (10-19) | 30 ms | 30-38 ms |
| nativ, TCG, 1 CPU | 3 | - | 18-20 ms | 37 ms | 198-218 ms, Erstbild nach 45 s |

## Bewertung gegen das Tor (Median nativ ≤ Median AOT)

**Kriterium wörtlich: nicht erfüllt für Doom (Tic-gedeckelt).** Der Tor-Text (Plan N5, Abschnitt N5-I) bleibt unverändert;
über das Tor N5-Z entscheidet Peter. Begründung:

- **1 CPU:** nativ 14 ms gegen Wasm 11 ms (+3 ms): nicht erfüllt.
- **4 CPUs:** nativ 10,5 ms gegen Wasm 11 ms; drei von zehn Läufen liegen bei 16-19 ms. Das liegt in der Streuung des
  Medians (siehe „Ursache“) und belegt kein Erfüllen.
- Die Gegenseite lief mit `aot=off` (wasm3), nicht mit AOT; der Vergleich gegen AOT steht aus.
- Der Median der Bildzeit misst bei Doom die Phase zwischen Tic und Scheduler-Tick, nicht die Rechenleistung (Abschnitt
  „Ursache“). Ein Vorschlag für einen anderen Nenner steht unten als Variante (a); er ändert den Tor-Text nicht.
- **ClassiCube:** nicht gemessen (nicht Teil dieses Laufs).

## Grenzen

- Die Wasm-Gegenmessung lief mit `aot=off` (kvm) und mit unbekannter CPU-Zahl; ein Vergleich mit dem AOT-Paket
  `wamr245-aot5-x64-bc-nrz` und gleicher CPU-Zahl steht aus. Die Bildzeit enthält Schlafzeiten der Bildbegrenzung;
  Median und fps sind darum nur grobe Vergleichsgrößen.
- Nativ misst die Zeile `Bildzeit` des Desktops im Gast ohne die Aufteilung `app/schlaf/...` der Wasm-Seite.
- TCG: nur 3 Läufe, 1 CPU, kein Wasm-Vergleich; Erstbild 45 s nach Start (Gastprobe wartet bis 150 s).
- Der Clerk-Wrapper meldet Exit 0 auch bei Fehlschlag; Läufe wurden an den `exit=`-Zeilen und Bildzeit-Zeilen geprüft.
- Smp4-Lauf 1-5 schlug zuerst an einem Skriptfehler (`acc`) fehl und wurde als `smp4-1-5b` wiederholt.

## Ursache (Nachmessung mit Anteilen, Kopf `8fba2cf4`)

Paket `doomgeneric_native.c` @`8fba2cf4` schreibt je 60-s-Fenster zusätzlich
`Anteile (ms, median/p95/max) app=… schlaf=… present=… fps=…`. Lauf: ISO `78610011a` (Clerk, Testschlüssel `n5g`),
KVM, QEMU 10.0.13, i5-10500H (MSI), `--messen 130` (2 Fenster), 1 CPU × 5 und 4 CPUs × 2, 7/7 Läufe Exit 0,
19 min gesamt. Andere Arbeiten auf dem Rechner wurden nicht ausgeschlossen: Zahlen sind ein Befund, keine Messung nach Senior-Regel.

| Variante | Fenster | app Median/p95 | present Median/p95 | schlaf Median/p95 | fps |
| --- | --- | --- | --- | --- | --- |
| nativ, 1 CPU (5 Läufe) | 1. (Aufwärmen) | 0,2/0,3-0,6 ms | 0,1/0,1-0,2 ms | 17,5-19,0/29,6 ms | 68,3-69,3 |
| nativ, 1 CPU (5 Läufe) | 2. | 0,1/0,2 ms | 0,1/0,1 ms | 0,0/29,5 ms | 69,9 (n=4196-4200) |
| nativ, 4 CPUs (2 Läufe) | 2. | 0,1/0,2 ms | 0,1/0,1 ms | 0,0/29,4 ms | 69,9 |
| Wasm `aot=off` (Clerk-Lauf) | letztes | 5,5 ms | - | 0,1/21 ms | 69,8 |

- Nativ rechnet je Bild **0,1 ms** (Wasm-Interpreter 5,5 ms), Darstellung 0,1 ms. Der Rest der Bildzeit ist Schlaf.
- Beide Seiten liefern **70 fps = 2 Bilder je 35-Hz-Tic**: Doom zeichnet nur nach einem neuen Tic (`TryRunTics`, sonst
  `I_Sleep(1)`). Der Schlaf endet erst im nächsten 10-ms-Scheduler-Tick (Cosmos `SchedulerManager.CheckSleepingThreads`,
  `DefaultQuantumNs` 10 ms; ZehOS `ClassRunQueues.TickNs` 10 ms). Die Abstände sind darum zweigipflig (kurz + lang = 28,6 ms),
  der Median liegt an der Grenze der beiden Gipfel und springt je nach Phase zwischen ~0 und ~19 ms (siehe Streuung 10-19 ms oben).
- Kein Unterschied 1 CPU gegen 4 CPUs. Ausreißer bis 460 ms nur im ersten Fenster (Laden, Aufwärmen), im zweiten max ≤ 58 ms.

## Variante (a): Nenner statt Bildzeit-Median (Vorschlag, Entscheidung Peter)

Der Median der Bildzeit misst bei Doom die Phase zwischen Tic und Scheduler-Tick, nicht die Leistung. Vorschlag für Peter
am Tor N5-Z (Plan N5, Abschnitt N5-I; der Plantext bleibt, bis Peter entscheidet): **fps nativ ≥ fps Wasm** (n/Fensterdauer,
zweites Fenster) **und app-Median nativ ≤ app-Median Wasm**. Mit den Zahlen oben wäre beides erfüllt: 69,9 gegen 69,8 fps,
0,1 gegen 5,5 ms (Gegenseite `aot=off`; gegen AOT noch nicht gemessen). Messweg: `scripts/test-doom-native-guest.py --messen 130`
gibt die Anteile-Zeile aus; Wasm-Seite `scripts/measure-wasm-frametimes.py`.

Offen: Vergleich mit dem AOT-Paket (`wamr245-aot5-x64-bc-nrz`) bei gleicher CPU-Zahl, ClassiCube nativ, TCG mit Anteilen,
Messung auf ruhigem Rechner im ISO-Wechsel (5 Läufe je Seite).
