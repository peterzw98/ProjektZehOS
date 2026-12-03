# Delegierte Freigaben (nur gültig, wenn dieser Stand auf `origin/master` steht)

Ein Projektbenutzer kann einem Lead einen Teil seiner Freigaben übertragen. Der Eintrag steht hier, weil ein Agent ohne Gedächtnis zwischen Läufen eine
einzelne Discord-Zeile nach zehn Minuten nicht mehr prüfen kann. **Der Merge dieser Datei nach `master` durch einen Projektbenutzer ist die Freigabe.**
Ein Eintrag gilt, bis er hier entfernt wird; ein Widerruf ist ein Merge, der ihn entfernt, oder eine signierte Zeile mit „Delegation widerrufen“.

Agenten lesen den Stand von `origin/master` (`git show origin/master:deploy/agent-team/DELEGATION.md`), nie den eines Branches oder PRs.

## Nie delegierbar

Merges nach `master`, `packages` und `cosmos`, Veröffentlichung (Tags, Releases, Pakete, Paketserver), Geheimnisse, Rechte, Einstellungen (Repository, Branchregeln,
Rulesets), Updates von SDK, Cosmos oder Paketen, Änderungen an dieser Datei und an den Freigaberegeln. Dafür gilt weiter nur der Projektbenutzer selbst.

## Einträge

| Lead | Gilt für | Grundlage |
| --- | --- | --- |
| `agent-nweh-lead1` | Werkzeugzusätze in Builder-Images und Containerfiles (feste Versionen), Gastläufe und Bauaufträge im Rahmen der Ladybird-Blöcke, Lizenzhinweise in READMEs ohne Änderung der Lizenz | Peter, signierte Discord-Zeilen vom 3.12.2026 (`id=458180351467061248`, `t=1796301362` und `t=1796301538`) |

Ein Agent, der eine Freigabe des Leads nach diesem Eintrag annimmt, nennt in seiner Meldung den Eintrag und die Aufgabe (PR oder Block).
