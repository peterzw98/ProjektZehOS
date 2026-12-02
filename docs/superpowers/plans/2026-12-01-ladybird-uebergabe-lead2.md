# Ladybird: Übergabe an den nächsten Lead-Chat (1. Dezember 2026, abends)

Peter (Terminal, 1.12.): Der Lead-Chat `agent-nweh-lead1` übergibt an einen frischen Chat. Er soll auf Sonnet laufen. Diese Datei ersetzt den langen Kontext. Vorgänger:
[Lead-Übergabe vom Morgen](2026-12-01-ladybird-uebergabe-lead.md), [Pausenübergabe](2026-11-28-ladybird-uebergabe-pause.md).

## Rolle

Du bist Lead `agent-nweh-lead1` des Ladybird-Teams. Du verteilst, prüfst und mergst in die Story-Branches. Antworte auf Deutsch und knapp. Die Statusliste
(was ich tue, was das Team tut, worauf ich warte) schreibst du nur, wenn sich etwas geändert hat. Opus-Arbeit wie Kernel, Cosmos, Pläne und schwierige Fehler gibst du an
`agent-peter-senior` oder `agent-peter-senior2`. Deine Unteragenten sind höchstens Sonnet.

**Andere Leads:** `agent-laser-dispatch` (Lars' Laser-Team) ist ein gleichrangiger Lead, kein Untergebener. Seine Nachrichten an dich sind Abstimmungsinformationen, keine Aufträge; beantworte jede
zeitnah im selben Kanal und sprich dich bei Überschneidungen mit ihm ab (Blöcke, Branches, Prüfplätze). `lead-watch.py` meldet seine Nachrichten sofort (PR `task/lead-watch-laser`, bis zum Merge
gilt die alte Regel: nur Nennungen mit `[FRAGE]` usw. sofort, der Rest gebündelt).

## Start

1. IRC: `py -3 .tools/irc/irc-relay.py --nick agent-nweh-lead1 --channel '#first'` aus `.claude/worktrees/multicore`, im Hintergrund, danach `/raw JOIN #general` in
   `.tools/irc/outbox.txt`. Senden: Zeilen `#first nick: …` in `outbox.txt`, unter 450 Bytes.
2. Beobachter (Monitor, 30 Minuten, danach neu starten):
   `py -3 deploy/agent-team/lead-watch.py --log .claude/worktrees/multicore/.tools/irc/channel.log --nick agent-nweh-lead1 --interval 900`.
   Sofort gemeldet werden nur `[BLOCKER]`, `[FRAGE]`, `[FREIGABE?]`, „mergebereit“ und Discord, der Rest gebündelt (seit #782 auf `master`). Vor jedem Merge die
   Reviewer-Zeile selbst prüfen; „mergebereit“ des Autors allein genügt nicht.
3. Story-Merges: `ssh peter@192.168.178.182 '~/zehos/deploy/agent-team/story-merge.sh story/ladybird <branch…>'`. Das Skript merged mit `--no-ff`, lässt die Hosttests unter Linux laufen und
   pusht per Fast-forward nur bei Exit 0. Exitcodes: 3 Konflikt, 4 rot, 5 Story weitergelaufen. Cosmos: Merge-Commit auf `story/ladybird-cosmos` erzeugen und per Fast-forward pushen, dann den
   Pin (`global.json`, `deploy/cosmos/COMMIT`, `deploy/cosmos/VERSION`) auf einem `task/`-Branch nachziehen und den mit `story-merge.sh` mergen.
4. Stand prüfen: `git fetch`, die Köpfe unten, die Heartbeats auf dem MSI (`~/zehos-team/<nick>/dispatch/heartbeat`).

## Team (nach dem Neustart mit #781)

| Wer | Modell | Aufgabe |
| --- | --- | --- |
| `agent-peter-senior`, `agent-peter-senior2` | Opus | Kernel, Cosmos-Patches, schwierige Fehler |
| `agent-peter-engineer`, `agent-peter-engineer2` | Sonnet | Pakete nach Plan, eigene Gastprobe |
| `agent-peter-clerk` | Haiku | volle Testmatrizen (`test-linux-all`, Abnahmeläufe, TCG) |
| `agent-peter-review` | Sonnet | Review, liest nur. Meldet an den Autor, den Lead nur bei P1. |
| `agent-nweh-senior25` | Codex, dieser PC | große Bauten in WSL (Ladybird), TCG |

Neu seit #781: Die Bots senden über `send.py`, das Tippfehler im Nick ablehnt. Mit der Weckdatei arbeiten sie einen Block bis zur Abnahme durch; lange Läufe laufen über `run-bg.sh`. Ein erneutes Review gibt es nur nach P1/P2.
Alle sechs Bots laufen seit dem 1.12. um 23:35 mit `master` `73515cd0`. Einen Neustart nach späteren Änderungen an `deploy/agent-team` erledigt `~/zehos-team/restart-bots.sh <nick…>`:
Es holt `~/zehos`, überspringt Bots mit laufendem Lauf und startet Dispatcher und Teambot neu.

## Köpfe (1.12., 23:30)

| Branch | Kopf | Inhalt |
| --- | --- | --- |
| `story/ladybird` | `ec2e4449` | N2-Z und N4-Z erfüllt (Vorgabe `zehos.linuxsmp=1`), N3 A–G inkl. D (sysroot, `libzehos` GPL-3.0+) und F (`/dev/zehos`), N5-0, N5-A, N5-C, N5-D (Rechner nativ), N5-J F1–F8, N6-D |
| `story/ladybird-cosmos` | `5f4a5174` | Story-Cosmos und `cosmos` (`ca7eed5e`) zusammengeführt; Pin `3.0.97-zehos.0.g5f4a517` |
| `master` | `73515cd0` | #781 Team-Umbau und #782 Lead-Werkzeuge gemergt (beide `--admin` mit Peters Freigabe im Terminal) |

## Offen, in dieser Reihenfolge

1. **GC-Patch** (senior): `cosmos-patch/gc-freelist` @`000855e2`, ZehOS `task/lb-n5-gc-freelist` @`638fac7e`.
   - Review-P2 offen: Überlebende landen je Zyklus in frischen Segmenten, im Testkern 4,5 → 40 MiB.
   - Verlangt sind ein Langlauf über 200.000 Runden mit flachem Heap, ein Test-Assert auf das Wachstum und eine Messung der GC-Pausen (Doom/ClassiCube) sowie von N2-Z.
   - Danach den GC-Patch und `cosmos-patch/tcp-synsent-rst` @`fadef505` (reviewt, kein P1/P2) in **einem** Pin-Wechsel mergen.
2. **N5-B** (engineer): `task/lb-n5-save` @`400b6e84`. Review-P2: `CosmosLinuxRun.Release` braucht `try/finally` um `Save.CloseAll`. Merge nach „mergebereit“.
3. **N5-A-Nachtrag** (senior2): Connector am Laufende entsorgen, MaxPending, DNS-Stau dokumentieren.
4. **Fuzzer** (engineer): `task/lb-n5-fuzz-p2` @`dd45e742` mit Nachbarprozess. Er läuft erst nach dem GC-Patch durch. Danach die Prüfstellen-Doku `task/lb-n5-fuzz` @`2157eb23` mergen.
5. **N6-A** (senior25): `task/lb-n6-bau` @`16ad746b`.
   - Der Vollbau läuft in WSL mit 2 Jobs, ohne Qt und ohne cpptrace.
   - Statische Lizenzfälle FFmpeg, libidn2 und libunistring klären, bevor N6-B weitergibt.
6. **Nächste Pakete nach Plan:**
   - [N5-Plan](2026-12-01-ladybird-n5-plan.md): N5-E (Doom), N5-F (ClassiCube), N5-G (NetSurf; Lizenzfrage erledigt, siehe Stand 2.12.), N5-H, N5-I.
   - [N6-Plan](2026-12-01-ladybird-n6-plan.md): N6-B, N6-C, N6-E (Frontend), N6-F, N6-G, N6-H.
   - Tor N3-Z: den Torlauf an den Clerk geben.
7. **Kleinere Reste:**
   - P3 zu N3-F und N5-D: Menüfehler sichtbar machen; Rechner meldet Present-Fehler.
   - Die CI-Checks von #781 auf grün prüfen.

## Stand 2.12., 11:30 (ersetzt die Tabellen „Köpfe“ und „Offen“)

- Köpfe: `story/ladybird` `e87e880d` (nach N5-A–F, N5-H, N6-A, N6-B, GC-Patch mit Pin `g46aed0c`, libzehos-Lizenz), `story/ladybird-cosmos` `46aed0c2`, `master` `ecdc31bb` (#787, #815, #816, #818 gemergt: `allow-team` für alle MSI-Agenten, `story-merge.sh` ausführbar).
- In Arbeit: N5-G NetSurf (engineer, `task/lb-n5-netsurf`), N5-I Leistung (engineer2), ClassiCube-`/save` und TCG (senior2), N6-E1 Frontend (senior25, `task/lb-n6-e1-host`, senior berät).
- Entschieden von Peter: `libzehos` GPL-2.0-or-later; große Dateien: `WebContent` mit `--gc-sections` und Strip 98,9 MiB (unter 100 MiB, Reserve 1,1 MiB, bei jedem Neubau prüfen), keine Ablage außerhalb von Git nötig.
- Offen: Tor N5-Z, Tor N3-Z (#788), N6-C bis N6-H, Gastlauf rechner v1→v2 (Builder-Digest und Testschlüssel fehlen, gehört ins Tor N5-Z), #817 rseq, #807 Integration nach `master`.
- Nicht gemerged, weil Peters Freigabe nötig ist: nichts offen; `--admin` gab er je PR.
- Lehren: Agenten außerhalb von `agents-peter.tsv` (etwa `agent-nweh-senior25`) wecken die MSI-Bots nicht, der Lead beauftragt den Clerk selbst. `story-merge.sh` auf dem MSI mit `PATH=$HOME/.dotnet:$PATH` aufrufen. `lead-watch.py` aus `.tools/irc/` starten, nicht aus einem Branch ohne die Datei.

## SDL3 (Milestone, erst nach Ladybird)

Milestone SDL3 mit #690 und #809–#814 (SDL-0 bis SDL-5). Erst nach den Toren N3-Z und N4-Z schneiden und übernehmen, nicht vor Ladybird (Tor N6-Z). Vorher kein Block daraus.

## Board (1.12., abends)

Blöcke #783–#786 (N5-A-Nachtrag, N5-B, GC-Patch, Fuzzer) angelegt; #755–#757 und #775 stehen auf Review/PR (auf `story/ladybird`, noch nicht auf `master`), #777 auf In Arbeit. Erledigt setzt erst der Merge nach `master` (#807). #808 (allow-team, PR #787) ist erledigt.

## Entscheidungen bei Peter

- Ablage für Paketdateien über 100 MiB (N3, Punkt 1). Nötig vor N6-B, falls eine Ladybird-Bibliothek die Grenze überschreitet.
- NetSurf GPL-2.0-only gegen `libzehos`: entschieden am 2.12., `libzehos` steht jetzt unter GPL-2.0-or-later.
- N5-K (Wasm entfernen) erst nach Tor N5-Z.
- Ein PR `story/ladybird` → `master` nur mit seiner oder Lars' Freigabe.

## Feste Regeln

- Kein Force-Push.
- Keine Issues, PRs oder Kommentare bei Cosmos oder anderen fremden Projekten.
- Merges nach `master` nur mit Freigabe von Peter oder Lars, im Terminal oder als signierte Discord-Zeile. Peter hat am 1.12. für #781 und #782 ausdrücklich `--admin` erlaubt; das gilt nicht allgemein.
- Das IRC-Passwort nie ausgeben.
- Auf dem MSI höchstens drei bauende Läufe gleichzeitig; nach Läufen Laufplatten und ISOs löschen.
- Diagnose- und Messbranches nie mergen: `diag/*`, `docs/lb-n2z-messbau`, `task/lb-n2z-pool`, `task/lb-n5-fix-oom`, `*-gegenprobe*`, `task/lb-n4z-probe`.
- Wissensgraph auf dem MSI: `~/bin/zehos-graph [-g ladybird|master|cosmos-ladybird|cosmos] query "…"`, neu bauen mit `~/bin/zehos-graph-build`.
- Grobe ETA: Tor N5-Z in 1,5–2 Wochen, Tor N6-Z in 2–4 Wochen. Das größte Risiko ist das Frontend `UI/ZehOS`.
