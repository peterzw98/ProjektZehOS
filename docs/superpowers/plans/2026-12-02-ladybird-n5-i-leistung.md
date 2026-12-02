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

- **4 CPUs:** nativ 10,5 ms gegen Wasm 11 ms: Kriterium erfüllt, knapp. Drei Läufe liegen bei 16-19 ms (Streuung).
- **1 CPU:** nativ 14 ms gegen Wasm 11 ms: Kriterium **nicht** erfüllt (+3 ms).
- **ClassiCube:** nicht gemessen (nicht Teil dieses Laufs).

## Grenzen

- Die Wasm-Gegenmessung lief mit `aot=off` (kvm) und mit unbekannter CPU-Zahl; ein Vergleich mit dem AOT-Paket
  `wamr245-aot5-x64-bc-nrz` und gleicher CPU-Zahl steht aus. Die Bildzeit enthält Schlafzeiten der Bildbegrenzung;
  Median und fps sind darum nur grobe Vergleichsgrößen.
- Nativ misst die Zeile `Bildzeit` des Desktops im Gast ohne die Aufteilung `app/schlaf/...` der Wasm-Seite.
- TCG: nur 3 Läufe, 1 CPU, kein Wasm-Vergleich; Erstbild 45 s nach Start (Gastprobe wartet bis 150 s).
- Der Clerk-Wrapper meldet Exit 0 auch bei Fehlschlag; Läufe wurden an den `exit=`-Zeilen und Bildzeit-Zeilen geprüft.
- Smp4-Lauf 1-5 schlug zuerst an einem Skriptfehler (`acc`) fehl und wurde als `smp4-1-5b` wiederholt.
