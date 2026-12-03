# Ladybird N7: JIT im Gast und Browser-Oberfläche (Übersicht)

> **Für ausführende Agenten:** Diese Übersicht ganz lesen, danach nur die Datei deines Blocks. Jedes Paket ist ein eigener Branch `task/lb-n7-<paket>` und wird per Merge in `story/ladybird` übernommen (Regel aus dem [Gesamtplan](2026-11-24-ladybird-nativ.md#story-branches-und-vorstellung)). Arbeitsweise: superpowers:executing-plans oder superpowers:subagent-driven-development.

Stand 2. Dezember 2026, Basis `story/ladybird` `c3713d58`. Auftrag Peter vom 2.12.: zwei neue Blöcke nach N6.

| Block | Issue-Titel | Ziel | Datei |
| --- | --- | --- | --- |
| N7-A | Ladybird N7-A: JIT von LibJS im Gast | LibJS darf seinen JIT im Gast nutzen; heute ist er abgeschaltet (`ENABLE_JS_JIT=OFF`) | [N7-A](2026-12-02-ladybird-n7a-jit.md) |
| N7-B | Ladybird N7-B: Moderne Browser-Oberfläche | eigene Browserleiste statt der Strg+L-Zeile aus N6-E3: Adresse und Suche, Navigation, Fehlerseiten, danach Tabs, Lesezeichen, Downloads | [N7-B](2026-12-02-ladybird-n7b-oberflaeche.md), Entwurf [ladybird-browser-ui.html](../../design/ladybird-browser-ui.html) |

## Ausgangslage

- N6 läuft: N6-E1 und N6-E2 sind in der Story, N6-E3 (Adresszeile, Alt+Links/Rechts, F5) liegt auf `task/lb-n6-e3-navigation` (`eef2a068`, noch nicht gemergt). N6-E4 (Fenstergröße), N6-F, N6-G und Tor N6-Z sind offen.
- Fester Ladybird-Stand bleibt `6fba5b78` ([Feste Werte](2026-11-24-ladybird-nativ.md#feste-werte)). N7 wechselt den Stand nicht. Ein neuer Stand ist eine eigene Entscheidung (N6-Plan, offener Punkt 3).
- Der Ladybird-Bau ist der Engpass. Er läuft auf dem PC oder in WSL, nie auf dem MSI, und nie zwei Bauten gleichzeitig. Das gilt auch zwischen N6, N7-A und N7-B.

## Abhängigkeit von N6

| N7-Paket | braucht aus N6 | Grund |
| --- | --- | --- |
| N7-A0, N7-A1 | nichts | Lesestudie und Kernelprobe ohne Ladybird-Bau |
| N7-A3 | N6-A/N6-B (Paketbau, vorhanden), Bauplatz | Bau mit `ENABLE_JS_JIT=ON` |
| N7-A4 | N6-C (`js` aus dem Paket), N6-H1 (`smaps_rollup`) | Messung aus dem Paket, Speicher als PSS |
| N7-B1 | N6-E3 gemergt, N6-E4 (`set_viewport_size`) | die Leiste nimmt der Seite Höhe weg, statt sie zu überdecken |
| N7-B2 | N6-F (Netz, TLS) | Zertifikats- und Verbindungsfehler gibt es erst mit Netz |
| JIT als Vorgabe, Veröffentlichung der Oberfläche | **Tor N6-Z** | vorher bleibt Ladybird unveröffentlicht; N7 ändert das nicht |

N7-Pakete dürfen vor N6-Z gebaut und getestet werden. Kein N7-Paket verschiebt eine N6-Abnahme. Kollidiert ein Bau mit N6, hat N6 Vorrang.

## Nebeneinander

| Gleichzeitig möglich | Berührte Bereiche | Bau |
| --- | --- | --- |
| N7-A0 neben allem | nur Bericht `docs/superpowers/specs/2026-12-xx-ladybird-n7a-jit-befund.md` | Linux-Hostbau von `js` mit JIT (PC, kein Gast) |
| N7-A1 neben N7-B | `scripts/jit-probe.c`, `scripts/test-jit-probe-guest.py`, Hosttests | Kernel-Testbau |
| N7-A2 nach A0/A1, neben N7-B | `ProjektZeh/Processes/`, ggf. `story/ladybird-cosmos` | Kernel |
| N7-B0 (Entwurf), N7-B2a (HTML-Seiten) neben allem | `docs/design/`, `pkgs/ladybird/zehos-seiten/` | keiner |
| N7-B1, B3, B4, B5, B6 nacheinander | je eine Patchdatei `pkgs/ladybird/patches/ui-zehos-<n>-*.patch` | Ladybird, seriell mit N6-E und N7-A3 |
| N7-B7 Gasttests mit jedem B-Paket | `scripts/test-ladybird-window-guest.py` | Clerk-Läufe |

Kurz: Der A-Block hängt am Kernel, der B-Block am Ladybird-Bau. Beide laufen nebeneinander, bis N7-A3 einen Bauplatz braucht.

## Reihenfolge

1. Sofort: N7-A0 (Lesestudie und Linux-strace), N7-A1 (Kernelprobe), N7-B0 (Entwurf abnehmen lassen), N7-B2a (Fehler- und Startseiten als HTML).
2. Nach N6-E3-Merge und N6-E4: N7-B1 (Leiste P1), dann B3 (Suche), B2b (Fehlerseiten verdrahten).
3. Nach Tor N7-A0-Z: N7-A2 (nur die Lücken, die A0/A1 zeigen), N7-A3 (Bau mit JIT), N7-A4 (Messung), N7-A5 (Sicherheitsbericht).
4. Nach Tor N6-Z: N7-B4 (Tabs, P2), danach B5 und B6 (P3).
5. Tor N7-Z.

## Rollen

Rollen wie im [N6-Plan](2026-12-01-ladybird-n6-plan.md#arbeitspakete). **Opus** markiert Pakete, die Kernel, Seitentabellen oder Cosmos berühren. Sie gehen an `agent-engineer-senior` oder an einen Opus-Agenten des Benutzers, nicht an Haiku oder Sonnet. Läufe im Gast machen Clerks.

## Tor N7-Z

- N7-A: `sort.js` mit JIT im Gast liefert dieselbe Ausgabe wie Linux, KVM 10/10 bei 1 und 4 CPUs, TCG 3/3. Der Messbericht nennt den Faktor mit und ohne JIT. Ein JIT-Fehler beendet nur den Prozess. Der Sicherheitsbericht N7-A5 liegt vor. **Peter entscheidet**, ob JIT im Paket an ist.
- N7-B: P1 abgenommen (Leiste, Suche, Fehlerseiten, Raster wie im Entwurf). P2 und P3 sind je eigene Teilabnahmen und blockieren das Tor nicht.
- Für beide: Shell, F4/Esc-Recovery und andere Fenster bleiben bedienbar. VMware und echte Hardware bleiben offen, solange dort niemand testet.

## Offene Fragen an Peter

1. **JIT-Schutzmodell** (nach N7-A0): **vorläufig entschieden (Peter, 3.12.): beides erlaubt, als WIP.** Ergibt die Recherche (N7-A0) etwas anderes, wird neu entschieden; für die Story ist noch Zeit. Ursprüngliche Frage: Ist ein Umschalten RW↔RX je Seite (W^X bleibt im Kernel) die einzige zulässige Form, oder ist auch eine Doppelabbildung derselben `memfd` (eine Sicht RW, eine RX) zulässig? Sie ist heute schon möglich (siehe N7-A, B4). Vorschlag: beide zulassen, solange keine einzelne Abbildung W+X ist.
2. **Suchmaschine** (N7-B3): entschieden, Google.
3. **Schreibbarer Ort** (N7-B5, B6): entschieden, Profilordner `/home/<benutzer>/.ladybird/`, Downloads in `/home/<benutzer>/Downloads/` (wie Firefox). Schreibbarkeit im Gast noch zu prüfen.
