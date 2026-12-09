# Arbeitspakete Pakete-Stufen: Regeln für alle Pakete

Gehört zu [Pakete, Stufen 0 bis 3: Übersicht](2026-12-09-pakete-stufen-plan.md). Jedes Arbeitspaket (Dateien `2026-12-09-pakete-ap-*.md`) setzt
diese Seite voraus. Lies sie einmal ganz, bevor du ein Paket beginnst.

Stand der Recherche: `origin/master` @ `96ac5bc6e` (nach dem Merge von PR #1106). Zeilennummern in den Paketen gelten für diesen Stand und dienen nur
zur Orientierung. **Maßgeblich ist immer der Suchtext**, der im Paket neben der Zeilennummer steht.

## 1. So arbeitest du ein Paket ab

1. Lies das Paket vollständig, bevor du etwas änderst.
2. Führe den Abschnitt „Vorprüfung“ aus. Jeder Suchtext muss genau so oft vorkommen, wie dort steht. Stimmt eine Zahl nicht: **anhalten und melden**
   (Abschnitt 5). Nicht raten, nicht „sinngemäß“ anpassen.
3. Arbeite die Schritte in der angegebenen Reihenfolge ab. Ändere nur die Dateien, die unter „Dateien“ als erlaubt stehen.
4. Führe nach dem letzten Schritt die Befehle unter „Prüfen“ aus. Alle müssen ohne Fehler und ohne Warnung enden.
5. Committe, pushe und öffne den Pull Request wie in Abschnitt 4.

Was du **nicht** tust:

- keine Datei anfassen, die nicht unter „Dateien“ steht, auch nicht zum Aufräumen oder Formatieren
- keine Tests löschen oder abschwächen, damit sie grün werden; ausgenommen sind nur die Änderungen, die das Paket wörtlich vorgibt
- keine Pakete (NuGet), SDKs oder Werkzeuge aktualisieren oder hinzufügen, außer das Paket nennt Name und Version
- keine Versionszeile in `ProjektZeh/ProjektZeh.csproj` ändern (das macht der Sammel-PR des Story-Branches)
- nichts in den Branch `packages` oder `cosmos` schreiben
- keine Issues oder PRs in fremden Repositories (Cosmos, Limine, .NET)

## 2. Branches

| Phase | Story-Branch (Ziel der PRs) | Paket-Branch |
| --- | --- | --- |
| P Paketmanager | `feature/paketmanager` | `task/<paket-kürzel>-<kurzname>`, im Paket genannt |
| K Kernel als Paket | `feature/kernel-ab` | ebenso |
| L Laufschicht | `feature/laufschicht` | ebenso |
| N Nachweise | keiner: Nachweise werden nicht gemergt | `experiment/<kürzel>-<kurzname>` |

Die Story-Branches legt der Lead von `master` an. Gibt es den Story-Branch deines Pakets noch nicht: anhalten und melden.

```bash
git fetch origin
git switch -c <paket-branch> origin/<story-branch>
```

Steht unter „Braucht“ ein anderes Paket, muss dessen PR im Story-Branch gemergt sein, bevor du beginnst. Prüfe das mit dem Suchtext aus der
Vorprüfung.

## 3. Befehle

Alle Befehle laufen vom Repository-Stamm.

| Zweck | Befehl |
| --- | --- |
| Hosttests, alle | `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror` |
| Hosttests, eine Klasse | `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~<Klassenname>"` |
| Nativer Kernel | `cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release` |
| Recovery-Bau | `dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true` |
| Bau ohne Linux-Lauf | `dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSLinuxRun=false` |

- `dotnet --version` muss eine 10.0-Version zeigen. Sonst anhalten und melden.
- Das Hostprojekt bindet `ProjektZeh/Packages/**`, `Shell/**`, `Update/**` und weitere Ordner als Quellen ein, aber **keine Datei, deren Name mit
  `Cosmos` beginnt**, und nicht `Kernel.cs`. Änderungen an solchen Dateien prüft nur der native Bau.
- Gastläufe (QEMU, VMware) führt im Team ein Clerk aus. Steht im Paket „Gastlauf“, bestellst du ihn im PR und fügst das Ergebnis dort an; du wartest
  nicht darauf, um den PR zu öffnen.

## 4. Commit und Pull Request

- Commit-Nachricht: eine Zeile `<Kürzel>: <was>` (Beispiel `P4a: Rollback im Paketbestand`), darunter zwei bis fünf Zeilen, was sich geändert hat.
- Kommentare im Code auf Deutsch, in der Schreibweise der Datei (die Paketdateien schreiben `ae`, `oe`, `ue`, `ss` in Kommentaren und Meldungen).
- Zeilenenden: Das Repository speichert Textdateien mit LF (`text=auto`); die Arbeitskopie kann CRLF haben. Ändere vorhandene Dateien mit
  gezielten Ersetzungen, schreibe sie nie als Ganzes neu. Neue Dateien legst du mit LF an. Vor dem Commit muss `git diff --stat` für jede
  geänderte Datei nur die Zeilen zeigen, die das Paket nennt; zeigt eine Datei hunderte geänderte Zeilen, hast du die Zeilenenden umgestellt:
  Änderung verwerfen (`git checkout -- <datei>`) und gezielt neu ansetzen.
- „Direkt nach dem Absatz“ heißt in Markdown: nach der letzten Zeile dieses Absatzes, vor dem nächsten Block (Absatz, Liste, Tabelle, Überschrift).
- PR gegen den Story-Branch, Titel wie die erste Commit-Zeile. Der PR-Text nennt: Problem, Änderung, ausgeführte Befehle mit Ergebnis (Zahl der
  Tests), offene Gastläufe, Abweichungen vom Paket (soll leer sein).
- Vor dem PR liest ein **anderer** Agent den Diff gegen das Paket (unabhängiges Review nach `AGENTS.md`). Befunde beheben, Prüfbefehle wiederholen.
- Reviewer auf GitHub: `larsernst`, `peterzw98`, `azazel55605`, soweit GitHub sie zulässt. Kein Merge durch dich.

## 5. Anhalten und melden

Du hältst an, wenn

- ein Suchtext der Vorprüfung nicht oder anders oft vorkommt,
- ein Test fehlschlägt, den das Paket nicht nennt,
- ein Schritt eine Datei verlangt, die es nicht gibt,
- der Bau eine Warnung oder einen Fehler meldet, den du nicht mit einem Schritt des Pakets beheben kannst,
- du für die Umsetzung etwas entscheiden müsstest, das im Paket nicht steht.

Die Meldung geht an den Lead, der dir das Paket gegeben hat (im IRC als `[BLOCKER]`, höchstens drei Zeilen), mit: Paketkürzel, Schritt, was du
erwartet hast, was du gefunden hast. Bis zur Antwort änderst du nichts weiter. Schon gemachte Änderungen bleiben auf deinem Branch liegen.

## 6. Modellstufe

Jedes Paket nennt die kleinste Modellstufe, für die es geschrieben ist:

| Stufe | Bedeutung |
| --- | --- |
| klein | reine Umsetzung nach Vorgabe; für Haiku 5.5 oder ein gleichwertiges Modell |
| mittel | Umsetzung nach Vorgabe mit längeren Dateien oder mehreren abhängigen Schritten; für Sonnet 5.5 oder gleichwertig |
| Erkundung | festes Versuchsprotokoll, aber Befunde müssen gedeutet werden; mindestens Sonnet 5.5, besser Opus 5.5 |

## 7. Verträge

Pakete, die aufeinander aufbauen, teilen einen **Vertrag**: Signaturen, Dateiformate und Meldungstexte, die wörtlich gelten. Der Vertrag steht im
Paket, das ihn einführt, und wird in jedem Paket wiederholt, das ihn benutzt. Weicht der Code im Story-Branch vom Vertrag ab: anhalten und melden.
