# Ladybird: Checkliste für das Tor N6-Z (#806)

**Entscheidung vom 4. Dezember 2026.** Peter hat das Tor N6-Z im Terminal als bestanden gewertet (von `agent-nweh-lead1` um 11:36 Uhr Berliner Zeit übermittelt). Für K4 und K5 auf TCG mit einer vCPU zählt beim Schließen die Gastzeit. Der JIT bleibt in der Paketvorgabe ausgeschaltet. Die Veröffentlichung bleibt eine eigene Freigabe. [Torlaufbericht K10](2026-12-04-ladybird-n6z-k10-entwurf.md)

Stand 3. Dezember 2026, Basis `story/ladybird`. Quelle sind der [N6-Plan](2026-12-01-ladybird-n6-plan.md#tor-n6-z) und der [Gesamtplan](2026-11-24-ladybird-nativ.md#tore); bei Abweichung gelten diese. Die Checkliste führt nur zusammen, sie legt keine neuen Kriterien fest. Das Tor entscheidet ein Projektbenutzer (Peter oder Lars).

## 1. Vorbedingungen (vor dem Torlauf)

| Nr | Bedingung | Beleg |
| --- | --- | --- |
| V1 | N3-Z und N4-Z sind GO (Tor N6-Z hängt daran); `zehos.linuxsmp=1` ist Vorgabe | Bericht je Tor in `docs/LADYBIRD_FEASIBILITY.md` |
| V2 | Pakete N6-A bis N6-H2 gemergt in `story/ladybird`; Torlauf auf einem festen Kopf, der im Bericht steht | Kopf-Hash |
| V3 | Paketkette installiert über `pkg native install ladybird --from <Testrepo>`; Ladybird bleibt unveröffentlicht | N6-B, Gastlauf 2/2 |
| V4 | Lizenzbestand und Quellen des Bündels vollständig (LGPL-Teile ersetzbar); libcurl mit mbedTLS statt OpenSSL (#821) falls vor Veröffentlichung nötig, für das Tor selbst nicht Bedingung | N6-A, #821 |
| V5 | Läufe auf MSI oder WSL mit KVM; Laufplatten außerhalb des Repos | `scripts/ladybird-demo-run.sh` |

## 2. Kriterien (alle müssen erfüllt sein)

| Nr | Kriterium | Prüfung | Skript | Pflicht |
| --- | --- | --- | --- | --- |
| K1 | `static.html` im ZehOS-Fenster, Start über das Menü | Gastlauf, Bildschirmfoto | `test-ladybird-window-guest.py` | ja |
| K2 | Bedienbar: Link, Formularfeld (Text), Mausrad, Adresszeile, Zurück/Vor/Neu laden | N6-E2/E3, Seite `form.html` | `test-ladybird-window-guest.py` | ja |
| K3 | Fenstergröße ändern zeichnet neu; Shell und andere Fenster bleiben bedienbar | N6-E4 | `test-ladybird-window-guest.py` | ja |
| K4 | Schließen über X beendet alle Prozesse innerhalb 5 s | N6-E1 | `test-ladybird-window-guest.py` | ja |
| K5 | Bild hält N6-D: höchstens 1 Abweichung je Kanal gegen Linux, Seiten `static`, `css`, `js`, `img`, 798×519, 1 und 4 CPUs | Pixelvergleich | `png-compare.py` | ja |
| K6 | `js` aus dem Paket: `1+1`, Schleife, `sort.js` gleiche Ausgabe wie Linux | N6-C | `test-linux-js.py --from-package` | ja |
| K7 | PSS-Summe aller Ladybird-Prozesse auf `static.html` unter 2 GiB (Linux-Wert L1: 334 MiB zum Vergleich) | `/proc/<pid>/smaps_rollup` (N6-H1) | Messskript N6-H2 | ja (No-Go) |
| K8 | Kein Dienstabsturz reißt den Desktop mit: `WebContent`, `RequestServer`, `ImageDecoder`, `Compositor` je per SIGKILL; Hub beendet sich sauber | N6-G, je Dienst 3 Läufe KVM 4 CPUs | Absturzprobe N6-G | ja |
| K9 | Netz: HTTP und HTTPS (Test-CA) je 3/3 KVM; falsche CA zeigt Zertifikatsfehler, Hub läuft weiter | N6-F | `test-ladybird-net-guest.py` | ja (N6-F ist Voraussetzung des Tors laut N6-Plan, im Tor-Wortlaut nicht einzeln genannt; Peter bestätigt) |
| K10 | Review der Pakete ohne offenes P1/P2 | PR-Reviews | | ja |

Neustart des toten Dienstes durch den Hub ist **kein** Kriterium: Startet er nicht neu, ist das ein Befund und eine Entscheidung Peters (Patch oder dokumentierte Grenze), kein Fehlschlag des Tors, solange K8 hält.

## 3. Gastläufe

Je Fall 10 vollständige Läufe unter KVM und 3 unter TCG, jeweils mit 1 und mit 4 CPUs. Ein Gast gleichzeitig je Clerk (Parallellauf MSI/PC: Aufteilung im Torlauf-Plan, K7 allein auf dem PC); schreibende Läufe nur auf Image-Kopien.

| Fall | KVM 1 CPU | KVM 4 CPUs | TCG 1 | TCG 4 |
| --- | --- | --- | --- | --- |
| K1–K4 Fensterabnahme (E1–E4 zusammen) | 10 | 10 | 3 | 3 |
| K5 Bildvergleich (4 Seiten) | 10 | 10 | 3 | 3 |
| K6 `js` aus Paket (11 Läufe laut C) | 10 | 10 | 3 | 3 |
| K9 HTTP und HTTPS | 10 | 10 | 3 | 3 |
| K8 Absturz je Dienst | | 3 (Peter-Entscheid 8) | | 3 |
| K7 Messlauf PSS | 10 | 10 | | |

Anmerkungen: **Peter-Entscheid 8 (3. Dezember 2026, im Terminal, von lead1 in `#first` 22:22:49 übermittelt):** K8 mit 3 Läufen je Dienst, KVM 4 CPUs 3 und TCG 4 CPUs 3, nicht 10. Damit gilt für K8 die Zahl aus N6-G statt der 10 KVM-Läufe des Gesamtplans. TCG-Läufe sind langsam (je Lauf einzeln unter 40 Minuten halten, mit `run-bg.sh`). Bei TCG ist ein Zeitverhalten kein Kriterium, nur das Ergebnis. VMware und echte Hardware: **offen**, solange niemand dort testet; im Bericht so führen.

## 4. Messwerte (Bericht N6-H2)

| Wert | Messung | Bewertung |
| --- | --- | --- |
| PSS-Summe | alle Ladybird-Prozesse, `static.html` im Fenster | Tor: unter 2 GiB |
| Spitze je Dienst | Hub, `WebContent`, `RequestServer`, `ImageDecoder`, `Compositor` einzeln | Information |
| Startzeit | Klick im Menü bis erstes Bild | Information, kein Grenzwert im Plan |
| Dauerlauf | 30× `static`, 4 CPUs, `zehos.linuxsmp=1` | 30/30 |
| Kleinster Arbeitsspeicher | Stufen 2 GiB, 1 GiB, 768 MiB je 3/3 | Information; Basis für `memory-mib` |
| `memory-mib` des Pakets | gemessene Spitze + 50 % | in `package.toml` |
| Paketgrößen | je Paket (Grenze 1 GiB, 4096 Dateien) | Dateien über 100 MiB nur mit Ablageentscheidung |
| Bauzeit, Spitzenspeicher | N6-A (PC, nicht MSI) | Information |

Bericht nennt Umgebung (Rechner, QEMU-Version, KVM/TCG, Speicher), Köpfe (ZehOS, Ladybird `6fba5b78`) und jeden Fehlschlag mit Zahl. Die Bilder liegen außerhalb des Repos, im Bericht stehen ihre SHA-256.

## 5. Ablauf des Torlaufs

1. Kopf festlegen und im Kanal nennen; nichts mehr in `story/ladybird` mergen, bis das Tor entschieden ist.
2. Paketbau aus dem Testrepo frisch installieren (V3), dann K6, K5, K1–K4, K9, K8, K7 in dieser Reihenfolge (billige zuerst).
3. KVM-Läufe auf MSI und PC (WSL, KVM; Peter-Entscheid Parallellauf, Aufteilung im Torlauf-Plan) mit `run-bg.sh`, TCG-Läufe in Teilen unter 40 Minuten; Matrizen gibt der Engineer dem Clerk.
4. Bericht in `docs/LADYBIRD_FEASIBILITY.md`, Tabelle K1–K10 mit Ist-Werten, Urteil GO/NO-GO-Vorschlag des Leads.
5. Laufplatten, Arbeitsordner und Images löschen (vorher `git status --ignored`).

## 6. Was Peter entscheidet

1. **Tor N6-Z: GO.** Peter, 4. Dezember 2026. K4/K5 auf TCG smp1 sind nach Gastzeit gewertet und bestanden.
2. **Ablage für Dateien über 100 MiB** (N3, Punkt 1); bis dahin lokales Testrepo.
3. **Sandbox:** `--disable-sandbox` bleibt Pflicht (`seccomp`, `landlock`, `prctl(NO_NEW_PRIVS)` fehlen). Soll danach eine Sandbox-Stufe kommen?
4. **Dienstneustart:** Falls der Hub tote Dienste nicht neu startet: Patch im Hub oder dokumentierte Grenze.
5. **Rhythmus für neue Ladybird-Stände** nach dem ersten Bild (Vorschlag: alle sechs Wochen, nur wenn die Patchzahl nicht steigt).
6. **NetSurf bleibt Standardbrowser**, bis Peter oder Lars anders entscheiden.
7. **Veröffentlichung** (Lizenzbestand, #821) ist eine eigene Freigabe und nicht Teil dieses Tors.
8. **Gastlaufumfang:** ~~Reichen 10 KVM / 3 TCG je Fall für K8, oder gilt N6-G (3 KVM)?~~ **Entschieden** (Peter, 3. Dezember 2026, Terminal, übermittelt von lead1): K8 mit 3 Läufen je Dienst, KVM 4 CPUs 3, TCG 4 CPUs 3. Offen bleibt: VMware und Hardware offen lassen?

## Offene Punkte der Checkliste

- Skriptnamen in Abschnitt 2 sind aus dem Repo-Stand `scripts/` abgeleitet; ob jedes Skript K-Fälle schon so abdeckt, ist nicht geprüft (Pakete noch nicht gemergt).
- K9 steht nicht im Tor-Wortlaut; als Pflicht geführt, weil N6-F im Plan vor dem Tor liegt.
