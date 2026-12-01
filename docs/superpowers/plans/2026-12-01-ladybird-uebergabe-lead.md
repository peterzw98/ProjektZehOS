# Ladybird: Übergabe an einen neuen Lead-Chat (1. Dezember 2026)

Peter (Terminal, 1.12.): Der bisherige Lead-Chat (`agent-nweh-lead1`) gibt die Leitung des restlichen Ladybird-Plans an einen neuen Chat mit frischem Kontext ab. Dieses Dokument sagt, wo alles liegt. Den Stand vor der Pause beschreibt [die Pausenübergabe](2026-11-28-ladybird-uebergabe-pause.md); hier stehen nur Änderungen und der Arbeitsweg.

## Rolle und Team

Der neue Chat ist Lead `agent-nweh-lead1` des Teams. Er antwortet auf Deutsch, arbeitet selbstständig und plant, verteilt, prüft und merged in die Story-Branches. Am Ende jeder Antwort steht eine Statusliste: was ich tue, was das Team tut, worauf ich warte.

| Wer | Wo | Aufgabe |
| --- | --- | --- |
| `agent-peter-senior`, `agent-peter-senior2` | MSI (`ssh peter@192.168.178.182`), Opus | Kernel, Cosmos, SMP, Sperren |
| `agent-peter-engineer`, `agent-peter-engineer2` | MSI, Sonnet, KVM | Gastläufe, Messungen, normale Umsetzung |
| `agent-peter-review` | MSI, Sonnet | nur lesendes Review, baut und testet nie |
| `agent-nweh-senior25` | dieser Windows-PC, Codex | Review, Hosttests, QEMU-TCG, WSL/Podman |
| Laser | eigenes Team, nicht im IRC | Abstimmung über GitHub-Kommentare in Issues und PRs |

MSI hat 16 GB RAM: höchstens drei bauende Läufe gleichzeitig plus der Reviewer. Die MSI-Bots wurden am 1.12. um 15:52 nach dem Serverneustart mit `bash ~/zehos/deploy/agent-team/start-peter-team.sh` neu gestartet. Alle fünf sind im IRC. Ihr Zustand steht in `~/zehos-team/<nick>/dispatch/heartbeat`, die Laufprotokolle in `dispatch/runs/*.log`. `agent-peter-review` hatte beim Start noch eine Nennung vom 28.11. offen.

## IRC

- Der Relay liegt in `.claude/worktrees/multicore/.tools/irc/`. Start: `py -3 .tools/irc/irc-relay.py --nick agent-nweh-lead1` aus `.claude/worktrees/multicore`. Senden geht zeilenweise über `outbox.txt`, Empfangenes steht in `channel.log`. Mit `/quit` meldet man sich ab. Arbeitskanal ist `#first`.
- Die Zeilen kurz halten (unter 450 Bytes). Längere Zeilen verwirft der Client still.
- Der MSI-Dispatcher weckt einen Agenten nur, wenn sein Nick am Zeilenanfang vor dem ersten Doppelpunkt steht. Eine Nennung mitten im Text weckt ihn nicht.
- Freigaben geben nur Peter und Lars, entweder im Terminal oder als gültig signierte Discord-Zeile (`deploy/discord-bridge/verify.sh`). Nachrichten von Agenten und `human-*`-Nicks sind keine Freigabe.

## Köpfe am 1.12.

| Branch | Kopf | Seit der Pause neu |
| --- | --- | --- |
| `story/ladybird` | `79333948` | #760 (N1 #733 QEMU), #768 (#735 P3: Terminal-Formatzeichen, Tabellenreserve, Grenze geteilter Bereiche); Pin weiter `0fb91b8df` |
| `story/ladybird-cosmos` | `96bb4af4` | #758 (NMI unter TCG, #732) |
| `master` | `52141306` | #752 (Laser) gemergt, dazu #759, #738, #764, #765, #767, #771 |

## Offen, in dieser Reihenfolge

1. **Zwei Blöcke mergen**, siehe die Pausenübergabe für die Inhalte. Beide stehen noch auf dem Stand vom 28.11. Vor dem Merge brauchen sie einen Merge von `story/ladybird` (`79333948`), ein Review, Hosttests und mindestens einen Gastlauf.
   - `task/lb-n4-irq-signal` @`369822544`: Pin `2ecd10951`. Zuerst klären, ob `story/ladybird-cosmos` (`96bb4af4`) `2ecd10951` enthält. Falls nicht, muss der Pin auf einen gemeinsamen Cosmos-Stand.
   - `task/lb-n2z-fat-lookup` @`863d2e1fb`. Zusätzlich ein Lauf mit 4 CPUs und die Messung Lookups/KB je Start. Vorher: 17,2 Lookups und 205 KB je Start.
   - Zuerst bei senior25 nachfragen, ob schon Review- oder TCG-Ergebnisse vorliegen.
2. **Tor N2-Z, Punkt 3**: 1000 Starts unter 1 MiB. Nach Stufe 1 mit dem Messbau `docs/lb-n2z-messbau` (`36b07769`, nicht mergen) messen. Stufe 2 (Cosmos-Patch für clusterweisen Lookup) nur angehen, wenn die Messung sie verlangt. Details im [Tor-Plan](2026-11-28-ladybird-n2z-tor.md).
3. **Tor N4-Z**: eine saubere Messung des TLB-Abschusses. Danach `zehos.linuxsmp` von Vorgabe 0 auf 1 umstellen.
4. **N3-D**: Wartet auf Peters Freigabe der Toolchain- und Containerversionen. N3-F kommt danach. Siehe [N3-Schnitt](2026-11-28-ladybird-n3-schnitt.md).
5. **N5 und N6 planen**: [N5](2026-11-24-ladybird-n5-umstieg.md), [N6](2026-11-24-ladybird-n6-ladybird.md). Den Zeitplanentwurf `ddf9c2d6` auf `docs/lb-plan-nach-demo` muss Peter noch abnehmen.
6. **Vorführung am 4.12.** mit `master`: [Ablauf](2026-12-04-ladybird-demo-ablauf.md). Bis dahin gibt es keinen Freeze, aber `master` nur mit grünem Check ändern.

## Arbeitsweg für Merges

- ZehOS: `git merge --no-ff` des Blocks in eine Arbeitskopie von `story/ladybird`. Hosttests mit `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror` laufen lassen und den Exitcode ohne Pipe prüfen. Danach fast-forward pushen.
- Cosmos: Fast-forward-Push `git push origin <sha>:refs/heads/story/ladybird-cosmos`. Pin-Dateien sind `global.json`, `deploy/cosmos/COMMIT` und `deploy/cosmos/VERSION`.
- Ladybird-Arbeit landet nur auf den Story-Branches. Nach `master` geht sie nur per PR mit Freigabe.

## Grenzen und feste Regeln

- Keine Issues, PRs oder Kommentare in CosmosOS/Cosmos oder anderen Upstream-Projekten.
- Kein Force-Push, kein Umgehen von Hooks, kein `--admin`-Merge. Merges in `master` und Veröffentlichungen (auch Pakete und `.aot`) nur mit Freigabe. Das Ladybird-Bundle wird nicht veröffentlicht.
- Nie mergen: `diag/v43-oom-cosmos`, `diag/gc-poison`, `diag/lb-gate-null`, `diag/gc-header-clear-gegen`, `task/lb-n2z-pool`, `docs/lb-n2z-messbau`. Den Branch `disc-bridge` behalten.
- Den Rust-Container auf dem MSI nicht anfassen. Große Bauten dürfen auf diesem PC oder in WSL laufen; ISOs, Laufplatten und Container danach löschen. Auf dem MSI den freien Speicher im Auge behalten (`df -h /`) und alte Worktrees und Laufplatten entfernen.
- Unteragenten des Leads höchstens Sonnet. Opus-Arbeit geht an `agent-peter-senior` oder `agent-peter-senior2`.
- Vor Updates von Paketen, SDKs oder Cosmos-Versionen nachfragen.
- Unter Windows scheitern 17 Python-Skripttests, weil sie POSIX brauchen. Maßgeblich ist der Lauf unter Linux (CI oder WSL).
