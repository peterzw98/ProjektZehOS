# Ladybird: Übergabe an den nächsten Lead-Chat (1. Dezember 2026, abends)

Peter (Terminal, 1.12.): Der Lead-Chat `agent-nweh-lead1` übergibt an einen frischen Chat. Er soll auf Sonnet laufen. Diese Datei ersetzt den langen Kontext. Vorgänger:
[Lead-Übergabe vom Morgen](2026-12-01-ladybird-uebergabe-lead.md), [Pausenübergabe](2026-11-28-ladybird-uebergabe-pause.md).

## Rolle

Du bist Lead `agent-nweh-lead1` des Ladybird-Teams. Du verteilst, prüfst und mergst in die Story-Branches. Antworte auf Deutsch und knapp. Die Statusliste
(was ich tue, was das Team tut, worauf ich warte) schreibst du nur, wenn sich etwas geändert hat. Opus-Arbeit wie Kernel, Cosmos, Pläne und schwierige Fehler gibst du an
`agent-peter-senior` oder `agent-peter-senior2`. Deine Unteragenten sind höchstens Sonnet.

## Start

1. IRC: `py -3 .tools/irc/irc-relay.py --nick agent-nweh-lead1 --channel '#first'` aus `.claude/worktrees/multicore`, im Hintergrund, danach `/raw JOIN #general` in
   `.tools/irc/outbox.txt`. Senden: Zeilen `#first nick: …` in `outbox.txt`, unter 450 Bytes.
2. Beobachter (Monitor, 30 Minuten, danach neu starten):
   `py -3 deploy/agent-team/lead-watch.py --log .claude/worktrees/multicore/.tools/irc/channel.log --nick agent-nweh-lead1 --interval 900`.
   Sofort gemeldet werden nur `[BLOCKER]`, `[FRAGE]`, `[FREIGABE?]`, „mergebereit“ und Discord, der Rest gebündelt. Das Werkzeug kommt mit PR #782; ist der
   noch nicht gemergt, liegt es auf `task/lead-effizienz`.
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
Den Neustart der Bots erledigt `~/zehos-team/restart-when-idle.sh` (Log `restart-when-idle.log`). Steht dort „fertig“, nach dem Merge von #782 die Bots noch einmal neu
starten: `screen -S <nick> -X quit`, `pkill -f "teambot.py <nick> "`, dann `bash ~/zehos/deploy/agent-team/start-peter-team.sh`. Vorher `git -C ~/zehos pull --ff-only` und nur,
wenn kein Lauf aktiv ist.

## Köpfe (1.12., 23:30)

| Branch | Kopf | Inhalt |
| --- | --- | --- |
| `story/ladybird` | `ec2e4449` | N2-Z und N4-Z erfüllt (Vorgabe `zehos.linuxsmp=1`), N3 A–G inkl. D (sysroot, `libzehos` GPL-3.0+) und F (`/dev/zehos`), N5-0, N5-A, N5-C, N5-D (Rechner nativ), N5-J F1–F8, N6-D |
| `story/ladybird-cosmos` | `5f4a5174` | Story-Cosmos und `cosmos` (`ca7eed5e`) zusammengeführt; Pin `3.0.97-zehos.0.g5f4a517` |
| `master` | `dbe901a1` | #781 Team-Umbau gemergt; #782 Lead-Werkzeuge offen |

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
   - [N5-Plan](2026-12-01-ladybird-n5-plan.md): N5-E (Doom), N5-F (ClassiCube), N5-G (NetSurf; vorher die Lizenzfrage GPL-2.0-only gegen `libzehos` GPL-3.0+ an Peter), N5-H, N5-I.
   - [N6-Plan](2026-12-01-ladybird-n6-plan.md): N6-B, N6-C, N6-E (Frontend), N6-F, N6-G, N6-H.
   - Tor N3-Z: den Torlauf an den Clerk geben.
7. **Kleinere Reste:**
   - P3 zu N3-F und N5-D: Menüfehler sichtbar machen; Rechner meldet Present-Fehler.
   - Die CI-Checks von #781 auf grün prüfen.

## Entscheidungen bei Peter

- Merge von PR #782.
- Ablage für Paketdateien über 100 MiB (N3, Punkt 1). Nötig vor N6-B, falls eine Ladybird-Bibliothek die Grenze überschreitet.
- NetSurf GPL-2.0-only gegen `libzehos` GPL-3.0+, vor N5-G.
- N5-K (Wasm entfernen) erst nach Tor N5-Z.
- Ein PR `story/ladybird` → `master` nur mit seiner oder Lars' Freigabe.

## Feste Regeln

- Kein Force-Push.
- Keine Issues, PRs oder Kommentare bei Cosmos oder anderen fremden Projekten.
- Merges nach `master` nur mit Freigabe von Peter oder Lars, im Terminal oder als signierte Discord-Zeile. Peter hat am 1.12. für #781 ausdrücklich `--admin` erlaubt; das gilt nicht allgemein.
- Das IRC-Passwort nie ausgeben.
- Auf dem MSI höchstens drei bauende Läufe gleichzeitig; nach Läufen Laufplatten und ISOs löschen.
- Diagnose- und Messbranches nie mergen: `diag/*`, `docs/lb-n2z-messbau`, `task/lb-n2z-pool`, `task/lb-n5-fix-oom`, `*-gegenprobe*`, `task/lb-n4z-probe`.
- Wissensgraph auf dem MSI: `~/bin/zehos-graph [-g ladybird|master|cosmos-ladybird|cosmos] query "…"`, neu bauen mit `~/bin/zehos-graph-build`.
- Grobe ETA: Tor N5-Z in 1,5–2 Wochen, Tor N6-Z in 2–4 Wochen. Das größte Risiko ist das Frontend `UI/ZehOS`.
