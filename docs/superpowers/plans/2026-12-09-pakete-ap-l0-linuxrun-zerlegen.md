# Arbeitspaket L0: `CosmosLinuxRun.cs` zerlegen

| | |
| --- | --- |
| Phase | [L Laufschicht](2026-12-09-pakete-stufen-phase-l-laufschicht.md) |
| Modellstufe | klein |
| Braucht | Freigabe des Leads, dass kein offener Branch `ProjektZeh/Runtime/CosmosLinuxRun.cs` ändert (siehe Vorprüfung) |
| Wird gebraucht von | L1a, L2a und allen weiteren Blöcken der Phase L |
| Story-Branch | `feature/laufschicht` |
| Paket-Branch | `task/l0-linuxrun-zerlegen` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Die Datei `ProjektZeh/Runtime/CosmosLinuxRun.cs` (3058 Zeilen, eine statische Klasse) wird in elf Dateien derselben `partial`-Klasse geteilt.
**Keine einzige Codezeile ändert sich**; Zeilen werden nur in andere Dateien verschoben. Danach können mehrere Blöcke der Phase L gleichzeitig an
verschiedenen Dateien arbeiten.

Du verschiebst nichts von Hand. Ein Skript erledigt die Zerlegung und prüft sich selbst.

## Ergebnis

| Datei | Inhalt | Zeilen etwa |
| --- | --- | --- |
| `CosmosLinuxRun.cs` | Kopf, Zustand (`busy`, `current`, `dataHold`), Typen `Running`, `Bridge`, `Outcome`, `Current()`, kleine Helfer | 306 |
| `CosmosLinuxRun.Start.cs` | `RunFile`, `RunPackage`, `StartForeground`, `StartFromMenu`, `Prepare`, `Run`, `Execute` | 887 |
| `CosmosLinuxRun.Files.cs` | `ReadPackageFile`, `RootFor`, `ReadFromRoot`, `PackageOf` | 172 |
| `CosmosLinuxRun.Home.cs` | `PollFinishedHome`, `HomeGrant`, `PrepareHome`, `MountHome`, `MountSave`, `SavePlan`, `PrepareSave` | 217 |
| `CosmosLinuxRun.Windows.cs` | Fensterfristen, `SerialOutput`, `WaitFinished` | 108 |
| `CosmosLinuxRun.End.cs` | `Abort`, `LeaveAll`, `LeaveProcess`, `Release`, `Describe`, `Body`, `WaitForThreads` | 234 |
| `CosmosLinuxRun.Memory.cs` | Reserve, Threadplätze (`TakeSlot`, `ReleaseSlot`), `CosmosUserPages` | 201 |
| `CosmosLinuxRun.Handlers.cs` | `Initialize`, `OnSyscall`, `OnReturnWork`, `OnFault`, Signale, fork, exec, Threads | 874 |
| `CosmosLinuxRun.Net.cs` | `AttachNetwork`, `ResolveForLinux` | 89 |
| `CosmosLinuxRun.Host.cs` | `CosmosLinuxHost` | 117 |
| `CosmosLinuxRun.KillProbe.cs` | `Probe`, `ProbePss`, `FreeFrames` (nur mit `ZEHOS_LINUX_KILL_PROBE`) | 144 |

Alle Dateien liegen in `ProjektZeh/Runtime/`. Jede beginnt mit `#if ZEHOS_LINUX_RUN`, denselben `using`-Zeilen und derselben
`#pragma warning disable COSMOS0001` wie die bisherige Datei und endet mit `#endif`. Das Projekt nimmt neue `.cs`-Dateien automatisch auf; die
Projektdatei wird nicht geändert.

## Dateien

Erlaubt:

- `ProjektZeh/Runtime/CosmosLinuxRun.cs` (wird vom Skript neu geschrieben)
- die zehn neuen Dateien `ProjektZeh/Runtime/CosmosLinuxRun.*.cs` aus der Tabelle (vom Skript erzeugt)
- `docs/LINUX_ABI.md` (genau eine Zeile, Schritt 4)

Nicht anfassen: alles andere. Insbesondere **keine** Zeile in den erzeugten Dateien nachbearbeiten, umsortieren, umformatieren oder „aufräumen“,
auch keine `using`-Zeilen entfernen, die in einer Teildatei unbenutzt sind.

## Vorprüfung

```bash
git fetch origin
# 1. Kein anderer Branch darf die Datei gegenueber master aendern. Ausgabe muss leer sein:
for b in $(git branch -r --no-merged origin/master | grep -v HEAD); do
  if [ -n "$(git diff --name-only origin/master...$b -- ProjektZeh/Runtime/CosmosLinuxRun.cs 2>/dev/null)" ]; then echo "$b"; fi
done
# 2. Die Datei muss dem geplanten Stand entsprechen:
python3 docs/superpowers/plans/2026-12-09-pakete-ap-l0-split_linuxrun.py --check
# 3. Es gibt noch keine Teildateien:
ls ProjektZeh/Runtime/CosmosLinuxRun.*.cs 2>/dev/null | wc -l          # 0
```

- Nennt Befehl 1 einen Branch: anhalten und dem Lead den Branchnamen melden. Der Lead entscheidet, ob der Branch zuerst gemergt wird
  (entschieden am 9.12.2026: erst mergen, dann zerlegen).
- Befehl 2 muss genau `OK: Datei entspricht dem erwarteten Stand; Zuordnung vollstaendig.` ausgeben. Jede Ausgabe, die mit `STOP:` beginnt,
  heißt: Die Datei wurde seit der Planung geändert. Anhalten und die Ausgabe wörtlich melden. Das Skript **nicht** anpassen.

## Schritte

### 1. Zerlegen

```bash
python3 docs/superpowers/plans/2026-12-09-pakete-ap-l0-split_linuxrun.py
```

Erwartet: elf Zeilen `geschrieben: …`, keine Zeile mit `STOP:`. Das Skript hat vor dem Schreiben geprüft, dass jede nicht leere Zeile des alten
Klassenrumpfs genau einmal in den neuen Dateien steht.

### 2. Ergebnis ansehen

```bash
git status --short ProjektZeh/Runtime/ | sort
grep -c 'internal static unsafe partial class CosmosLinuxRun' ProjektZeh/Runtime/CosmosLinuxRun*.cs
grep -L '^#if ZEHOS_LINUX_RUN' ProjektZeh/Runtime/CosmosLinuxRun.cs ProjektZeh/Runtime/CosmosLinuxRun.*.cs
```

Erwartet:

- `git status`: eine Zeile ` M ProjektZeh/Runtime/CosmosLinuxRun.cs` und zehn Zeilen `?? ProjektZeh/Runtime/CosmosLinuxRun.<Teil>.cs`. Die schon
  vorhandene Datei `CosmosLinuxRunProbe.cs` (ohne Punkt vor `Probe`) ist eine andere Klasse und darf nicht geändert sein.
- zweiter Befehl: bei allen elf Dateien die Zahl `1`.
- dritter Befehl: keine Ausgabe (jede Datei beginnt mit `#if ZEHOS_LINUX_RUN`).

### 3. Beweis, dass nur verschoben wurde

```bash
git show origin/master:ProjektZeh/Runtime/CosmosLinuxRun.cs | tr -d '\r' | sed -n '33,3056p' | grep -v '^[[:space:]]*$' | sort > /tmp/l0-alt.txt
for f in ProjektZeh/Runtime/CosmosLinuxRun.cs ProjektZeh/Runtime/CosmosLinuxRun.*.cs; do
  tr -d '\r' < "$f" | sed '1,/^{$/d' | head -n -2      # ohne Kopf bis zur ersten "{" und ohne die letzten zwei Zeilen ("}" und "#endif")
done | grep -v '^[[:space:]]*$' | sort > /tmp/l0-neu.txt
diff /tmp/l0-alt.txt /tmp/l0-neu.txt && echo GLEICH
```

Erwartet: `GLEICH` (so vom Planer an der Skriptausgabe auf `master` @ `96ac5bc6e` geprüft). Jede andere Ausgabe: anhalten und melden. Nimm die Ausgabe `GLEICH` in den PR-Text auf.

### 4. Doku (`docs/LINUX_ABI.md`)

Genau eine Stelle: die Zeile, die mit `- Brücke im Kernel: `ProjektZeh/Runtime/CosmosLinuxRun.cs`` beginnt
(`grep -c '^- Brücke im Kernel: `ProjektZeh/Runtime/CosmosLinuxRun.cs`' docs/LINUX_ABI.md` gibt 1). Ersetze darin nur den Dateinamen
`` `ProjektZeh/Runtime/CosmosLinuxRun.cs` `` durch `` `ProjektZeh/Runtime/CosmosLinuxRun.cs` und die Teildateien `CosmosLinuxRun.*.cs` (L0: nach Aufgaben geteilt) ``.
Der Rest der Zeile bleibt.

Andere Dokumente, die Zeilennummern der alten Datei nennen (`docs/N5J_PRUEFSTELLEN.md` und ältere Pläne), bleiben unverändert. Ihre Nummern
stimmten schon vorher nicht mehr; das steht unter „Bekannte Grenzen“.

## Prüfen

```bash
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRun=false
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRunProbe=true
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxKillProbe=true
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
```

Alle sechs müssen ohne Fehler und ohne Warnung enden. Die Hosttests binden die Datei nicht ein; sie laufen nur als Gegenprobe.

Der Planer konnte den nativen Bau nicht ausführen (kein Cosmos-Paketfeed auf seinem Rechner). Geprüft ist: Das Skript läuft auf dem Stand
`origin/master` @ `96ac5bc6e` durch und besteht seine Selbstprüfung. Meldet der Compiler einen Fehler, gilt:

| Fehler | Bedeutung | Was du tust |
| --- | --- | --- |
| `CS0227` (unsicherer Code) oder `CS0260` (fehlendes `partial`) | sollte nicht vorkommen | anhalten und melden |
| `CS0101`, `CS0111`, `CS0102` (doppelte Definition) | eine Zeile steht doppelt | anhalten und melden |
| `CS0103`, `CS0246` (Name nicht gefunden) in einer Teildatei | eine `using`-Zeile fehlt | anhalten und melden; **nicht** selbst `using` ergänzen |
| jede Warnung | – | anhalten und melden |

In jedem Fall gilt: nichts von Hand reparieren. Die Zerlegung ist entweder exakt oder sie wird neu geplant.

Gastlauf (beim Clerk bestellen, Ergebnis im PR), Normalbau in QEMU **und** VMware:

| Schritt | Eingabe | Erwartung |
| --- | --- | --- |
| 1 | Paket aus dem Startmenü starten (Rechner) | Fenster erscheint, Eingabe funktioniert, Schließen beendet das Programm |
| 2 | `run --pkg` für ein Paket mit Threads (Ladybird oder Doom) im Terminal | läuft wie vor der Zerlegung |
| 3 | zweiter Start, während das erste Programm läuft | Meldung „Es laeuft schon ein Programm“ (unverändert) |
| 4 | `shutdown` bei laufendem Programm | Verhalten wie vorher |
| 5 | die vorhandenen Gastskripte für den Linux-Lauf (`scripts/test-linux-root-disk-guest.py` und die Skripte, die der Clerk für den Linux-Lauf sonst fährt) | bestehen |

## Commit

Ein Commit mit genau den elf Dateien unter `ProjektZeh/Runtime/` und `docs/LINUX_ABI.md`. Das Skript unter `docs/superpowers/plans/` bleibt, wie
es ist. Commit-Nachricht:

```text
L0: CosmosLinuxRun.cs in partial-Dateien nach Aufgaben geteilt

Reine Verschiebung per Skript (docs/superpowers/plans/2026-12-09-pakete-ap-l0-split_linuxrun.py); keine Codezeile geaendert.
Zeilenvergleich alt/neu: GLEICH.
```

## Fertig, wenn

- Schritt 3 `GLEICH` meldet,
- die sechs Prüfbefehle ohne Fehler und Warnung laufen,
- `git diff --stat origin/feature/laufschicht` nur die zwölf genannten Dateien zeigt,
- der PR gegen `feature/laufschicht` offen ist, das unabhängige Review keine offenen Befunde hat und der Gastlauf bestellt ist.

## Bekannte Grenzen (in den PR-Text übernehmen)

- `git blame` zeigt für die verschobenen Zeilen diesen Commit; die Vorgeschichte findet `git log --follow` beziehungsweise `git blame -C -C`.
- Dokumente mit alten Zeilennummern (`docs/N5J_PRUEFSTELLEN.md`, ältere Pläne) werden nicht nachgezogen.
- Zwei Kommentare über dem falschen Member (`StartPathOf`, `KernelStackPages`) wurden nach dem Review von Hand korrigiert (Kommentar zu `StartForeground` verschoben, verwaiste Zeile entfernt); nur Kommentare, kein Code.
- Jeder offene Branch, der die alte Datei ändert, bekommt nach dem Merge Konflikte und muss seine Änderung in die passende Teildatei übertragen.
