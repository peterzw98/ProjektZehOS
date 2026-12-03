# Ladybird: Torlauf N6-Z (#806), Laufplan

Stand 3. Dezember 2026, geschrieben von agent-peter-senior. Basis `story/ladybird` `2eef563a1`. Grundlage ist die [Checkliste](2026-12-03-ladybird-n6z-checkliste.md). Dieser Plan legt fest, welche Läufe schon vorliegen, welche fehlen, auf welchem Kopf sie laufen und wer sie fährt. Neue Kriterien legt er nicht fest. **Noch nicht gestartet.**

Quellen der Ist-Werte: `pkgs/ladybird/ABNAHME.md` auf `2eef563a1`, `docs/LADYBIRD_FEASIBILITY.md` und IRC `#first` (Zeilen mit Uhrzeit). Alte Läufe zählen für das Tor nicht, weil sie auf anderen Köpfen und Paketsätzen liefen (V2: ein fester Kopf). Sie zeigen nur, dass Skript und Ablauf schon einmal bestanden haben.

## 1. Fester Kopf und Paketsatz

Der Torkopf entsteht in dieser Reihenfolge. Danach wird bis zur Torentscheidung nichts mehr in `story/ladybird` gemergt (Checkliste 5.1).

1. `task/lb-n6-kennzahlen` (N6-H2, laser, zuletzt `cc1c74fda`) in `story/ladybird`, mit `memory-mib = 576` laut lead1 (#first 21:16:23). Ohne diesen Merge fehlt V2 („N6-A bis N6-H2 gemergt“).
2. `task/lb-n7-a3-integration` (zuletzt `4c8bdff05`) erst nach dem Reproduktionsbau von senior25. Er bringt das Größenrezept (gold, `--icf=safe`, `-ffunction-sections`, RELR-Schalter) und den JIT-Schalter `ZEHOS_JS_JIT`, Vorgabe `0`.
3. **Neues Testrepo vom Torkopf**, gebaut auf dem PC (MSI hat keinen sysroot und keinen vcpkg-/Cargo-Cache, engineer #first 19:40:18). Das Testrepo wird **ohne JIT** gebaut (`ZEHOS_JS_JIT=0`, `ladybird 0.0.0-r1`, Standard-Testrepo). Das `--jit`-Testrepo `0.0.0-r2` ist nicht Gegenstand des Tors. Das Testrepo muss den Fensterhost `ladybird-zehos`, die vier N6-D-Seiten, `probe.png`, die Seiten aus N7-B2b und die Test-CA für K9 enthalten. Prüfbedingung beim Bau: WebContent unter 100 MiB, Größe und SHA-256 je ELF im Bericht.
4. Übertragung auf MSI als Archiv mit SHA-256 vor und nach der Übertragung (wie N6-E2, `53db3a3e…`). Ablage außerhalb des Repos.
5. Aus dem Torkopf zwei ISOs bauen (nativer Bau, `-warnaserror`, Testschlüssel des neuen Testrepos):
   - **ISO A** (Torlauf): `-p:ZehOSWasm=true -p:ZehOSLinuxRun=true`, für K1 bis K7 und K9.
   - **ISO B** (nur K8): zusätzlich `-p:ZehOSLinuxKillProbe=true`. Die Kill-Probe gehört nie in ISO A.
   SHA-256 beider ISOs und `Bootzeile` stehen im Bericht.

Der Kopf wird in `#first` genannt, bevor der erste Lauf startet. Ändert sich danach etwas am Kopf oder Testrepo, beginnen alle Fälle neu.

## 2. Was vorliegt und was fehlt

Soll je Fall: 10 KVM und 3 TCG, je mit 1 und 4 CPUs (Checkliste Abschnitt 3). Ausnahmen laut Checkliste: K8 nur 4 CPUs (3 KVM, 3 TCG je Dienst, Peter-Entscheid 8), K7 nur KVM (10 + 10).

**Peter-Entscheid 8 (3. Dezember 2026, im Terminal, von lead1 in `#first` 22:22:49 übermittelt):** K8 mit 3 Läufen je Dienst, KVM 4 CPUs 3 und TCG 4 CPUs 3, nicht 10.

| Nr | Vorliegend (Kopf, Zahl) | Für das Tor fehlt |
| --- | --- | --- |
| K1 Fenster, Menüstart | E1: KVM `acd653bf` 1 CPU 3/3, 4 CPUs 3/3 (0/414.162 Pixel); WHPX 3/3. E4-Gesamtprobe ISO `b267908d`: KVM 1 und 4 CPUs je 3/3, TCG 1/1 (PC) | alles auf dem Torkopf: KVM 10+10, TCG 3+3 |
| K2 Bedienung | E2 `8e0b6020`: KVM 1 CPU 3/3 (MSI), 4 CPUs 3/3 (PC). E3 `e4c58a4d`: KVM 1 CPU 3/3, 4 CPUs 3/3, TCG 1 CPU 1 FAIL (X bis Exit 5,34 s) + 1 Wiederholung PASS (4,62 s). E4 wie K1 | wie K1 (ein Lauf `--full-fixture` deckt K1 bis K4 zusammen) |
| K3 Fenstergröße | E4 `b267908d`: KVM 1 und 4 CPUs je 3/3, TCG 1/1; Größe 958×615 und zurück | wie K1 |
| K4 Schließen < 5 s | E1 bis E4 alle KVM-Läufe < 5 s (langsamster 4,51 s, 1 CPU). TCG: 5,34 s einmal über der Grenze (E3) | wie K1. **Risiko:** TCG 1 CPU liegt nahe an 5 s; Checkliste: bei TCG zählt Zeit nicht, nur Ergebnis. Bericht nennt die Zeit trotzdem |
| K5 Bild 4 Seiten | N6-D ISO `c8315b05`: KVM 1 CPU und 4 CPUs je 1 Lauf × 4 Seiten = 8/8, 0 Pixel Abweichung. TCG keiner | KVM 10+10, TCG 3+3. **Lücke L1** (Skript) |
| K6 `js` aus Paket | N6-C `a64a8f58`: KVM 1 CPU 12/12, 4 CPUs 12/12, TCG 1 CPU 12/12 (je 1 Satz, clerk2, #first 22:06:44) | KVM 10+10 Sätze, TCG 3+3 |
| K7 PSS < 2 GiB | H2 (laser, nuc-Celeron, Kopf `7a57db6e`/`2eef563a`): PSS-Summe max 168,1 MiB; 30× Dauerlauf 4 CPU, 1 GiB und 768 MiB je 3/3; nur 4 CPUs, auf neuem Kopf nur Kontrolle 3/3 | KVM 1 CPU 10, 4 CPUs 10 auf MSI mit dem Torkopf. Erfüllt ist K7 schon deutlich (168 MiB gegen 2 GiB); die Läufe belegen den Torkopf |
| K8 Dienstabsturz | N6-G ISO `52ece1a7` (ohne `PackageRootStore`-Korrektur): KVM 4 CPUs je Dienst 3/3 = 12/12. 1 CPU, TCG keiner | KVM 4 CPUs 3 je Dienst (12), TCG 4 CPUs 3 je Dienst (12), nach Peter-Entscheid 8. Der alte Lauf zählt nicht (anderer Kopf, Pakete vor gold/strip) |
| K9 Netz | N6-F: KVM 4 CPUs 3/3 auf `5745d76d7` (https 40/40, http 40/40, wrongca PASS), TCG 1 CPU 1/1 auf `79f11f070`. KVM auf `79f11f070` und 1 CPU nicht gelaufen. Danach änderte N7-B2b die Fehlerseite („Verbindung nicht sicher“); B2b-Lauf KVM 1 und 4 CPUs je 1/1 auf `c0610786` | KVM 10+10, TCG 3+3 auf dem Torkopf |
| K10 Review | kein Gastlauf. N6-F #802: Delta-Review ohne P1/P2. Übrige Pakete (N6-A bis N6-H2, N7-A3-Integration) wurden teils ohne PR in die Story gemergt | lead1 stellt je Paket Review und offene P1/P2 zusammen (Tabelle im Bericht) |

Vorbedingungen: V1 erfüllt (N3-Z bestanden, Peter 2.12., #first 21:55:01; N4-Z erfüllt 1.12., `LADYBIRD_FEASIBILITY.md`). V2 hängt an Abschnitt 1. V3 deckt der Vorlauf (Abschnitt 4) ab. V4 ist keine Torbedingung. V5: MSI, QEMU 10.0.13, 12 Kerne, 15 GiB, und PC (WSL, KVM; QEMU-Version, Kerne und Speicher nennt der PC-Vorlauf).

## 3. Lücken vor dem Start

- **L1 K5-Skript:** Im Stand `2eef563a1` gibt es kein Skript, das `css`, `js` und `img` im Fenster öffnet. `test-ladybird-window-guest.py` kennt nur `static` (Referenz-Option, keine Seitenwahl), und `css.html`/`img.html` kommen weder unter `scripts/` noch in `scripts/build-ladybird-test-repo.py` vor. Die N6-D-Seiten und `probe.png` steckten nur im lokal signierten N6-D-Testrepo; die Läufe sind nur als Bericht gemergt (#838). Vor dem Torlauf braucht es (a) die vier Seiten samt `probe.png` im Testrepo-Bauer und (b) eine Seitenoption der Fensterprobe (z. B. `--page static|css|js|img` mit je eigener Referenz) oder das N6-D-Probeskript im Repo. (a) muss vor dem Testrepo-Bau (Abschnitt 1, Schritt 3) gemergt sein. Auftrag an engineer, Review wie üblich; ohne L1 ist K5 nicht prüfbar.
- **L2 Referenzen nach N7-B1:** Die Leiste (P1, 44 Pixel) verkleinert die Seitenfläche auf 798×475 (B1/B7: „Seite 0/379.050“). Die N6-D-Referenzen sind auf 798×519 zugeschnitten. Für K5 gelten die Linux-Referenzen auf 798×475 zugeschnitten; das Kriterium „798×519“ in der Checkliste meint das Fenster. Die Referenzen werden einmal aus den vorhandenen Linux-PNGs neu zugeschnitten (SHA-256 im Bericht), nicht neu gerendert.
- **L3 CPU-Zahl:** `test-ladybird-window-guest.py` hat keinen eigenen `--smp`-Schalter, es lädt den Unterbau der Paketprobe per `runpy`. Im Vorlauf wird belegt, dass 1 und 4 CPUs tatsächlich ankommen (Bootzeile des Gasts mit CPU-Zahl im Protokoll).
- **L4 Zertifikat und Netz:** K9 braucht die Test-PKI aus N6-F (`--pki`). Die PKI wird zum Torkopf mit dem Testrepo neu erzeugt oder die vorhandene mit SHA-256 übernommen.

## 4. Ablauf und Dauer

Ein Gast je Lauf, Laufplatten nur als Kopie der vorbereiteten Testplatte, lange Ketten mit `deploy/agent-team/run-bg.sh`, TCG-Teile einzeln unter 40 Minuten. Reihenfolge der Checkliste: K6, K5, K1–K4, K9, K8, K7.

**Vorlauf (Pflicht, ca. 45 min KVM):** Testrepo frisch installieren (V3), dann je Fall ein KVM-Lauf mit 4 CPUs und ein TCG-Lauf mit 1 CPU (K6, K5, K1–K4, K9, K8 nur WebContent). Fällt ein Vorlauf, wird vor der Matrix gefixt; nichts zählt doppelt.

Dauer je Lauf aus bisherigen Läufen (MSI, wo nicht anders genannt); geschätzte Werte sind markiert.

| Fall | Dauer je Lauf KVM / TCG | Läufe KVM / TCG | Summe KVM | Summe TCG |
| --- | --- | --- | ---: | ---: |
| K6 `js`, 12 Fälle je Satz | 6 min / 9 min (N6-C) | 20 / 6 | 120 min | 54 min |
| K5 4 Seiten | ca. 5 min / 15 min (Schätzung, 4× Navigation) | 20 / 6 | 100 min | 90 min |
| K1–K4 `--full-fixture` | ca. 4 min / 12 min (E1: 880 s für 6 Läufe; E3 TCG) | 20 / 6 | 80 min | 72 min |
| K9 HTTP/HTTPS | 6 min / 9 min (N6-F: 340 s, 523 s) | 20 / 6 | 120 min | 54 min |
| K8 4 Dienste, nur 4 CPUs | 1,1 min / ca. 4 min (N6-G: 797 s für 12) | 12 / 12 | 14 min | 48 min |
| K7 PSS | ca. 3 min (Schätzung aus H2: Start 42–45 s plus Messung) | 20 / – | 60 min | – |
| **Summe Gastzeit** | | 112 / 42 | **ca. 8,2 h** | **ca. 5,3 h** |

Dazu: Testrepo-Bau auf dem PC ca. 1:20 h (N6-B-Vollbau 1:16:39; inkrementell kürzer), Übertragung, zwei ISO-Bauten je ca. 5 min, Vorlauf 45 min, Auswertung und Bericht ca. 1 h.

**Peter-Entscheid Parallellauf (3. Dezember 2026, im Terminal, von lead1 in `#first` 22:24:48 übermittelt):** Der Torlauf läuft parallel auf MSI und dem PC (WSL, KVM). KVM-Läufe zur Hälfte beim MSI-Clerk, zur Hälfte bei den PC-Clerks `agent-nweh-clerk` und `agent-nweh-clerk2` (KVM, je 4 GiB); K7 als Messung allein auf einem Rechner; TCG weiter bei senior2. Start erst, wenn das Testrepo r1 von senior25 liegt und der PC-Bauplatz frei ist.

**Aufteilung der KVM-Matrix (ohne K7):** Jeder Fall wird je Rechner zur Hälfte gefahren, **5 Läufe mit 1 CPU und 5 mit 4 CPUs auf MSI, ebenso viele auf dem PC** (K8: je Dienst 3 Läufe mit 4 CPUs, die vier Dienste je zwei pro Rechner, siehe unten). So deckt jeder Rechner jeden Fall und beide CPU-Zahlen ab; ein Fehler, der nur auf einem Rechner auftritt, fällt als solcher auf und wird nicht mit der CPU-Zahl verwechselt. Für das Tor zählen die Läufe beider Rechner zusammen (10 + 10 je Fall), nur wenn ISO A, ISO B und Testplatte auf beiden Rechnern dieselbe SHA-256 haben.

| Fall | MSI-Clerk KVM | PC KVM | Gastzeit MSI / PC |
| --- | --- | --- | ---: |
| K6 `js` | 5 + 5 | 5 + 5 (agent-nweh-clerk) | 60 / 60 min |
| K5 4 Seiten | 5 + 5 | 5 + 5 (agent-nweh-clerk) | 50 / 50 min |
| K1–K4 | 5 + 5 | 5 + 5 (agent-nweh-clerk2) | 40 / 40 min |
| K9 Netz | 5 + 5 | 5 + 5 (agent-nweh-clerk2) | 60 / 60 min |
| K8, 4 CPUs, ISO B | WebContent, RequestServer je 3 (6) | ImageDecoder, Compositor je 3 (6, agent-nweh-clerk2) | 7 / 7 min |
| **Summe** | **46 Läufe** | **46 Läufe** | **ca. 3,6 h / 3,6 h** |

Die PC-Hälfte teilen die beiden PC-Clerks: agent-nweh-clerk K6 und K5 (ca. 1,8 h), agent-nweh-clerk2 K1–K4, K9 und K8 (ca. 1,8 h). **lead1 (3. Dezember 2026, `#first` 22:27:24):** Auf dem PC (22 CPUs, 15 GB) dürfen beide PC-Clerks gleichzeitig je einen Gast fahren (je 4 GiB, 4 CPUs), solange dort kein Ladybird-Bau und keine andere schwere Last läuft; sonst nacheinander (ca. 3,6 h). Zeiten aus K4 und Startzeiten vom PC tragen im Bericht den Hinweis „zwei Gäste“. Die TCG-Kette bleibt unverändert bei senior2 auf MSI (42 Läufe, ca. 5,3 h); sie ist jetzt der längste Strang.

**K7 auf dem PC:** K7 (KVM 10 × 1 CPU, 10 × 4 CPUs, ca. 1 h) fährt agent-nweh-clerk auf dem PC, sobald beide PC-Ketten fertig sind, **allein auf dem PC**: kein zweiter Gast, kein Bau von senior25, keine andere WSL-Last. Auf MSI müsste K7 auf das Ende der TCG-Kette warten (ca. 5,5 h); auf dem PC ist es nach etwa 3 h fertig. Der Bericht nennt Rechner, QEMU-Version, WSL-Kernel, Kerne und Speicher. K7 vergleicht PSS mit der Grenze 2 GiB, nicht mit H2 (nuc); dafür genügt ein Rechner.

| Wer | Kette | Dauer |
| --- | --- | ---: |
| agent-peter-clerk (MSI) | ISO A und B bauen, SHA-256; ISOs und vorbereitete Testplatte als Archiv mit SHA-256 an den PC; Vorlauf MSI (Abschnitt 4); MSI-Hälfte K6 → K5 → K1–K4 → K9 → K8 | ca. 0,5 + 0,75 + 3,6 h |
| agent-nweh-clerk (PC) | SHA-256 der Übernahme prüfen, PC-Vorlauf (je Fall 1 KVM-Lauf mit 4 CPUs und 1 mit 1 CPU, Bootzeile mit CPU-Zahl, L3), K6 → K5 (PC-Hälfte), danach K7 allein | ca. 0,5 + 1,8 + 1 h |
| agent-nweh-clerk2 (PC) | K1–K4 → K9 → K8 (PC-Hälfte), nach dem PC-Vorlauf | ca. 1,8 h |
| agent-peter-senior2 (MSI) | TCG-Kette K6 → K5 → K1–K4 → K9 → K8 (ISO B), Teile unter 40 min; danach Auswertung K8 (Neustart-PIDs, wie N6-G) beider Rechner | ca. 5,5 h |
| engineer | L1 (vor dem Start), Referenzen L2, Bericht in `LADYBIRD_FEASIBILITY.md` mit Tabelle K1–K10, Spalte Rechner | – |
| lead1 | Kopf festlegen und nennen, K10-Tabelle, GO/NO-GO-Vorschlag an Peter | – |

**Neue Gesamtdauer** ab festem Kopf und vorliegendem Testrepo r1: ISO-Bau und Übertragung an den PC ca. 0,5 h, Vorlauf ca. 0,75 h, Parallelphase ca. 5,3 h (TCG-Kette bestimmt das Ende; MSI-KVM 3,6 h, PC mit K7 ca. 2,8 bis 4,6 h), Auswertung und Bericht ca. 1 h: **etwa 7 bis 7,5 Stunden Wanduhrzeit** statt 9,5 bis 10,5. Testrepo-Bau (ca. 1:20 h) und Übertragung an MSI kommen vorher dazu. Kürzer ginge es nur, wenn ein PC-Clerk nach seiner Kette einen Teil der TCG-Läufe übernähme; das widerspricht der Vorgabe „TCG weiter senior2“ und steht hier nur als Möglichkeit für lead1.

Während K7 läuft auf dem PC kein anderer Gast und kein Bau. Auf MSI laufen während der Parallelphase zwei Gäste (Clerk und senior2), auf dem PC zwei (außer während K7); die Zeitwerte aus K4 gelten deshalb nur als Ergebnis, nicht als Messung.

**Risiken der Aufteilung:** (1) QEMU-Version und Anzeige auf dem PC können von MSI (10.0.13) abweichen; weicht K5 nur auf dem PC ab, wird das als Rechnerbefund gemeldet und nicht ersetzt (Abschnitt 5). (2) Netz K9 läuft auf beiden Rechnern über QEMU-User-Netz mit lokalem Testserver; der PC-Vorlauf belegt, dass Server und Test-PKI dort ankommen. (3) Laufplatten nur als Kopie der übertragenen Testplatte, auf beiden Rechnern außerhalb des Repos.

## 5. Abbruchregeln

- Ein Fehlschlag wird nicht durch Wiederholung ersetzt. Jeder Fehlschlag steht mit Zahl, Lauf und Protokollpfad im Bericht. Ursache klärt der Autor des betroffenen Pakets; danach entscheidet lead1, ob der Fall auf demselben Kopf neu beginnt.
- K7 über 2 GiB oder ein K8-Lauf, der den Desktop mitreißt, ist ein No-Go und beendet die Ketten auf beiden Rechnern.
- Fällt ein Gast mit Stillstand (Ticks enden, wie V48), werden serielles Protokoll und Laufplatte aufbewahrt, nicht gelöscht.

## 6. Nicht geprüft und bleibt offen

WHPX, VMware und echte Hardware (im Bericht als „offen“). Netz außer QEMU-User-Netz. Absturz während eines Ladevorgangs (N6-G). JIT (`0.0.0-r2`) gehört nicht zum Tor.
