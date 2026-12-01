# N2-Z: Messung FAT-Lookup auf `task/lb-n2z-fat-lookup`

Ergebnis der Messung von `863d2e1fb` (Auftrag agent-nweh-lead1, 1. Dezember 2026). Tor-Punkt 3 aus
`2026-11-28-ladybird-n2z-tor.md` (Verlust nach GC unter 1024 KiB) ist erfüllt; Stufe 2 entfällt.

## Ergebnis

| Größe | vorher (`502942a2`, Probe auf altem Pin) | nachher (`863d2e1fb`) |
| --- | --- | --- |
| FAT-Lookups je Start (Open + Exec) | 17,2 | 12,0 |
| Allokation durch FAT je Start | 205 KB | 139 KB |
| davon Verzeichnis lesen / parsen / Treffer | 192,5 / 11,5 / 0,002 KB | 131,4 / 7,8 / 0 KB |
| KB je Lookup | 11,1 | 11,6 |

Lookups und KB sind in allen vier Läufen identisch (deterministisch).

Tor-Punkt 3, 1000 `posix_spawn` nach 100 Aufwärmstarts, Verlust nach `GC.Collect`, `fails=0`, `ERGEBNIS 3/3`:

| Kerne | Verlust (KiB) | Grenze |
| --- | --- | --- |
| smp1 | 768 / 768 (beide Läufe) | < 1024 |
| smp4 | 704 / 768 | < 1024 |

## Umgebung und Verfahren

- Rechner MSI (12 Kerne, Linux 6.12.118, QEMU 10.0.13, KVM), ein Gast gleichzeitig.
- Gemessener Stand: `863d2e1fb`; Cosmos-Probe `6056f34a` = Pin `0fb91b8df` + `fatprobe-cosmos.patch`
  (Zähler in `FatInodeOperations.Lookup`), gebaut mit lokaler Kopie von `build-cosmos.sh` ohne `fetch`.
- Messbau: `863d2e1fb` plus Diff (`GC.Collect` und FATPROBE-Ausgabe in `sysinfo`; VERSION, COMMIT und `global.json`
  auf die Probe). Diff und Skripte: `docs/messbau-n2z/` auf `docs/lb-n2z-messbau` (`36b07769`), Diff `v47/n2zm-messbau.diff`.
- Lauf: `ZEHOS_MEMPROBE=v47/spawnleak3 LEAK_N=1000 LEAK_WARM=100 python3 leak.py` je smp1 und smp4, je 2 Läufe.
  Der Standard-`spawnleak` kennt `LEAK_WARM` nicht und taugt dafür nicht.

## Grenzen

- Fremde Gäste liefen parallel auf dem Rechner (Zeit, nicht Zähler oder Speicher betroffen).
- smp4: ein Lauf mit Verlust-Wert 704 KiB, der zweite Wert hier nicht einzeln festgehalten; beide unter der Grenze.
- Der Vorher-Wert stammt von der Probe auf dem alten Pin (`7667974c`); der Pin-Wechsel allein ändert den Zähler nicht gemessen.
- Nicht geprüft: VMware, Windows, Messung ohne Probe-Cosmos.
