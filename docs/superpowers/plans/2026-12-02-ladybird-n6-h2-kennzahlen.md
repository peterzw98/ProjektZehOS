# N6-H2 Kennzahlen: Stand und Blocker

Stand 2. Dezember 2026, Basis `story/ladybird` `1944d672`. **Es liegen keine Messwerte vor.** Die Messreihe ist auf diesem Host nicht möglich.

## Voraussetzungen auf dem Stand

| Voraussetzung | Befund |
| --- | --- |
| `smaps_rollup` (N6-H1) | vorhanden (`9f9694a5`, `0042ab90`, `docs/LINUX_ABI.md` Zeile `smaps_rollup`) |
| Fensterhost E1 | vorhanden (`ui-zehos-1-host.patch`, `scripts/test-ladybird-window-guest.py`, Abnahme in `pkgs/ladybird/ABNAHME.md`: Bild im Fenster, Schließen) |
| E2 Eingabe, E3 Navigation, E4 Größe | **nicht gemergt**; Issues #799, #800, #801 offen, nur `origin/task/lb-n6-e2-eingabe` existiert |
| Paketschnitt N6-B | im Stand (`pkgs/ladybird`, `scripts/build-ladybird-test-repo.py`), Issue #796 aber noch offen |
| Binärdateien (`WebContent`, `ladybird-zehos` und weitere) und signiertes Testrepo | **nicht auf diesem Host**. Der Bau lief unter WSL auf dem PC (2.814 Ninja-Schritte, 1:16:39, 6,46 GiB). `story/ladybird-bin` enthält nur das statische `js` |

Ohne die Binärdateien lässt sich weder `static.html` im Fenster starten noch PSS, Startzeit, Dauerlauf oder kleinster RAM messen. Das Fenster läuft laut ABNAHME bisher nur unter WHPX (1 vCPU, 2.048 MiB) und beim Clerk auf MSI. Der Dauerlauf mit `zehos.linuxsmp=1` und 4 CPUs setzt zudem N4-Z voraus.

## Paketgrößen (aus `pkgs/ladybird/ABNAHME.md`, nicht neu gemessen)

| Paket | Dateien | Nutzdaten in Byte |
| --- | ---: | ---: |
| ladybird | 13 | 531.400.254 |
| ladybird-libs | 209 | 9.584.618 |
| icu-data | 2 | 33.134.950 |
| fonts-dejavu | 25 | 10.226.469 |
| musl | 2 | 676.508 |
| libcxx | 4 | 3.016.495 |
| openssl | 148 | 10.583.646 |
| libcurl | 15 | 1.085.863 |
| ca-certificates | 2 | 195.517 |

Summe der neun Pakete 599.904.320 Byte. Größte Einzeldatei WebContent 166.473.608 Byte. Mit dem Fensterhost (E1, 49.428.312 Byte) kommt ein zehntes Paket hinzu. Übertragenes Archiv 244.692.631 Byte.

## Geliefert

- `scripts/ladybird-kennzahlen.py`: rechnet `smaps_rollup`-Texte je Prozess zur PSS-Summe, bildet Median, p95, Streuung und `memory-mib` (größte Spitze plus 50 Prozent, aufgerundet). Test `scripts/tests/test_ladybird_kennzahlen.py` (4 Tests, bestanden).

## Offen, Reihenfolge für die Messung

1. E2 bis E4 mergen (Fenstergröße, Eingabe), ISO und signiertes Testrepo beim Clerk oder PC bereitstellen.
2. PSS: im Gast nach dem ersten Bild `cat /proc/<pid>/smaps_rollup` für alle Ladybird-Prozesse, Summe mit dem Skript.
3. Startzeit: Menüklick bis zum ersten `ZEHOS_FRAME`, mindestens 10 Läufe KVM.
4. Dauerlauf 30x mit 4 CPUs, danach 2 GiB, 1 GiB, 768 MiB je 3/3.
5. `memory-mib` setzen, Umgebung nennen (QEMU, CPU, Köpfe).
