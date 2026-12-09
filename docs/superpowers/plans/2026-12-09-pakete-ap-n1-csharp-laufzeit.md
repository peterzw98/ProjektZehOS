# Versuchsprotokoll N1: C#-Laufzeit (NativeAOT, musl) auf der ZehOS-ABI

| | |
| --- | --- |
| Phase | [N Nachweise](2026-12-09-pakete-stufen-phase-n-nachweise.md) |
| Modellstufe | Erkundung (mindestens Sonnet 5.5; die Schritte sind fest, die Deutung der Befunde nicht) |
| Braucht | Linux-Baurechner mit Docker oder Podman; Gastrechner mit KVM |
| Liefert | Bericht für Tor G0; Eingang für N2 |
| Branch | `experiment/n1-csharp-laufzeit` (wird **nicht** gemergt; der Bericht kommt per eigenem Doku-PR) |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Frage

Läuft ein C#-Programm, gebaut mit NativeAOT für `linux-musl-x64`, als natives Programm im ZehOS-Gast: Start, Speicherverwaltung mit vielen
GC-Läufen, mehrere Threads, Zeitgeber, Dateizugriff, Ausnahmen? Wie groß ist es, wie schnell startet es, wie viele Threads und wie viel Speicher
braucht es im Leerlauf?

## Was du **nicht** tust

- Keinen Kernelcode ändern. Fehlt in der ABI etwas, wird es im Bericht notiert, nicht eingebaut.
- Nichts in den Native-Builder (`deploy/native-builder/`) aufnehmen; das ist Block D0 nach Tor G0.
- Kein Paket veröffentlichen.

## Nicht geprüfte Annahmen (zuerst klären, Ergebnis in den Bericht)

Die folgenden Befehle stammen aus der Planung und wurden **nicht ausgeführt**. Weicht die Wirklichkeit ab, passe den Befehl an und schreibe die
funktionierende Fassung in den Bericht.

| Annahme | Prüfen mit |
| --- | --- |
| Das Abbild `mcr.microsoft.com/dotnet/sdk:10.0-alpine` existiert und enthält ein SDK der 10.0-Reihe | `docker run --rm mcr.microsoft.com/dotnet/sdk:10.0-alpine dotnet --version` |
| NativeAOT braucht in Alpine die Pakete `clang build-base zlib-dev` | Microsoft-Doku „Native AOT deployment“, Abschnitt Prerequisites |
| `-p:StaticExecutable=true` erzeugt für `linux-musl-x64` eine statisch gelinkte Datei | `file bin/…/aotprobe` zeigt `statically linked` |
| NativeAOT baut nicht von Windows für Linux | nur falls kein Linux-Baurechner da ist; sonst nicht nötig |

## Schritte

### 1. Projekt anlegen

Neuer Ordner `experiments/Csharp.AotProbe/` mit drei Dateien.

`experiments/Csharp.AotProbe/AotProbe.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>aotprobe</AssemblyName>
    <Nullable>enable</Nullable>
    <PublishAot>true</PublishAot>
    <RuntimeIdentifier>linux-musl-x64</RuntimeIdentifier>
    <InvariantGlobalization>true</InvariantGlobalization>
    <StaticExecutable>true</StaticExecutable>
    <StripSymbols>true</StripSymbols>
  </PropertyGroup>
</Project>
```

`experiments/Csharp.AotProbe/Program.cs`: ein Programm, das sein erstes Argument als Stufe liest und am Ende genau eine Zeile
`AOTPROBE <stufe> OK` schreibt (bei Fehler `AOTPROBE <stufe> FAIL <grund>` und Exit-Code 1). Stufen:

| Stufe | Inhalt | Zusätzliche Ausgabe |
| --- | --- | --- |
| `hello` | nur die OK-Zeile | – |
| `gc` | 2000 Runden: je Runde 1 MiB in kleinen Arrays anlegen und verwerfen; alle 100 Runden `GC.Collect()` | `gen0=<GC.CollectionCount(0)> gen2=<GC.CollectionCount(2)> heap=<GC.GetTotalMemory(false)>` |
| `threads` | 8 Threads, jeder zählt mit `Interlocked.Increment` bis 1.000.000 und legt dabei Objekte an; Hauptthread ruft währenddessen 50-mal `GC.Collect()` | `sum=8000000` |
| `timer` | `Thread.Sleep(200)` fünfmal, Zeit mit `Stopwatch` messen; ein `System.Threading.Timer` mit 50 ms, zehn Auslösungen abwarten | `ms=<gemessen>` (erwartet 1000 bis 1500) |
| `file` | eigene Programmdatei über `Environment.ProcessPath` öffnen, die ersten 4 Bytes lesen (`7F 45 4C 46`); Datei `probe.txt` im Arbeitsverzeichnis schreiben, zurücklesen, löschen | `elf=7F454C46` |
| `throw` | Ausnahme in einer drei Ebenen tiefen Methode werfen, außen fangen, `finally` zählt | `finally=3` |
| `idle` | schreibt die OK-Zeile sofort, wartet dann 60 s (für die Messung von Speicher und Threads im Leerlauf) | – |
| `env` | gibt `Environment.ProcessorCount`, `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` und `Environment.Version` aus | drei Werte |

`experiments/Csharp.AotProbe/README.md`: Zweck in drei Sätzen, Baubefehl aus Schritt 2, Verweis auf dieses Protokoll.

### 2. Bauen (auf dem Linux-Baurechner, vom Repository-Stamm)

```bash
docker run --rm -v "$PWD":/src -w /src/experiments/Csharp.AotProbe mcr.microsoft.com/dotnet/sdk:10.0-alpine sh -c \
  'apk add --no-cache clang build-base zlib-dev zlib-static && dotnet publish -c Release -o /src/experiments/Csharp.AotProbe/out'
file experiments/Csharp.AotProbe/out/aotprobe
ls -l experiments/Csharp.AotProbe/out/aotprobe
```

Notiere Größe und die Ausgabe von `file`. Baue danach drei Varianten und notiere je die Größe: ohne `InvariantGlobalization`, mit
`<OptimizationPreference>Size</OptimizationPreference>`, ohne `StaticExecutable` (dynamisch gegen musl).

### 3. Auf Linux gegenprüfen

```bash
for s in hello gc threads timer file throw env; do ./experiments/Csharp.AotProbe/out/aotprobe $s; echo "exit=$?"; done
strace -f -c -o /tmp/aotprobe-gc.txt ./experiments/Csharp.AotProbe/out/aotprobe gc
strace -f -c -o /tmp/aotprobe-threads.txt ./experiments/Csharp.AotProbe/out/aotprobe threads
strace -f -e trace=openat,readlink -o /tmp/aotprobe-files.txt ./experiments/Csharp.AotProbe/out/aotprobe hello
```

Alle Stufen müssen auf Linux `OK` melden; sonst ist das Programm falsch, nicht ZehOS. Aus den drei `strace`-Dateien entsteht die Liste der
benutzten Systemaufrufe und der geöffneten Dateien (`/proc/…`, `/sys/fs/cgroup/…`).

### 4. Abgleich mit der ABI (am Schreibtisch)

Erstelle eine Tabelle: jeder Systemaufruf aus Schritt 3 mit seiner Zeile in `docs/LINUX_ABI.md` (Spalten: Aufruf, Nummer, Stand in ZehOS
„vorhanden / eingeschränkt / fehlt“, Zitat der Einschränkung). Ebenso jede geöffnete Datei unter `/proc` und `/sys`. Schon bekannt:

| Punkt | Stand laut Recherche |
| --- | --- |
| `membarrier` | fehlt (`-ENOSYS`); die Laufzeit weicht auf `mprotect` aus und braucht dafür korrektes TLB-Shootdown auf allen Kernen |
| `rseq`, `clone3` | `-ENOSYS`, musl fällt zurück |
| `madvise` | die meisten Hinweise ohne Wirkung (`docs/LINUX_ABI.md:43`) |
| `/proc/self/maps` | vorhanden, ohne Programmdatei und Versatz (`docs/LINUX_ABI.md:787`) |
| `/proc/self/auxv`, cgroup-Dateien | in der ABI-Tabelle nicht belegt |
| `tgkill`, Signalmaske je Thread, `sigaltstack` | vorhanden |

### 5. Im Gast starten

```bash
mkdir -p /tmp/n1/bundle/bin && cp experiments/Csharp.AotProbe/out/aotprobe /tmp/n1/bundle/bin/
tar -C /tmp/n1/bundle -cf /tmp/n1/bundle.tar bin
python3 scripts/linux-root-disk.py /tmp/n1/bundle.tar /tmp/n1/disk.qcow2 --dest aot --free-mib 64
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSLinuxRun=true      # Testbau mit seriellem Spiegel
```

Dann je Stufe (das ISO liegt nach dem Bau unter `ProjektZeh/output-x64/ProjektZeh.iso`):

```bash
python3 scripts/test-linux-root-disk-guest.py ProjektZeh/output-x64/ProjektZeh.iso /tmp/n1/disk.qcow2 /tmp/n1/run-hello \
  --dest aot --run "bin/aotprobe hello" --expect "AOTPROBE hello OK" --status "exit 0" --smp 1
```

Wiederhole für `gc`, `threads`, `timer`, `file`, `throw`, `env`, jeweils mit `--smp 1` und `--smp 4`, mit eigenem Arbeitsordner. Für `threads`
und `gc` mit `--smp 4` je **zehn** Läufe (der `mprotect`-Ausweich für `membarrier` ist nur auf mehreren Kernen gefährdet). Für `hello` 100 Läufe
mit `--smp 4` in einer Schleife; zähle Fehlschläge.

### 6. Messen

| Größe | Wie |
| --- | --- |
| Startzeit | Abstand der Zeitstempel `LINUXRUN BEGIN` und der Zeile `AOTPROBE hello OK` in `serial.log`, Mittel aus zehn Läufen |
| Threads im Leerlauf | Stufe `idle` starten, im zweiten Terminal des Gastes `tasks` (oder die Seite Aufgaben des Taskmanagers); Zahl der Threads des Programms notieren |
| Speicher im Leerlauf | wie eben; dazu `LINUXRUN LIMIT`-Zeilen, falls vorhanden |
| Größe | aus Schritt 2 |

Lässt sich die Threadzahl im Gast nicht ablesen, notiere das und nimm ersatzweise die Zahl der `clone`-Aufrufe aus `strace -f` der Stufe `idle`
auf Linux.

### 7. VMware

Stufen `hello`, `gc`, `threads` einmal in der VMware-VM (`scripts/start-vmware.ps1`). Die VM hat kein Datenlaufwerk (`README.md`); lässt sich das
Programm dort deshalb nicht starten, steht das als „VMware offen“ im Bericht. Kein Umbau der VM.

## Beobachtungstabelle (in den Bericht)

Je Stufe und je `--smp`-Wert eine Zeile:

| Stufe | smp | Läufe | bestanden | Symptom bei Fehlschlag (letzte 20 Zeilen `program-out.txt`, `LINUXRUN FAULT`/`END`-Zeile aus `serial.log`) | vermutete Ursache (Systemaufruf, Datei) |
| --- | --- | --- | --- | --- | --- |

## Abbruchkriterien

- `hello` startet im Gast nicht: Ursache eingrenzen (statisch gegen dynamisch tauschen; `strace`-Liste gegen ABI), dann **anhalten** und
  berichten. Keine weiteren Stufen.
- Der Kernel hält an (`KERNEL PANIC`, `System halting`, `[FAILFAST]`): Lauf notieren, Stufe einmal wiederholen, weiter mit der nächsten Stufe.
- Mehr als zwei Arbeitstage Aufwand: Zwischenstand berichten.

## Bericht

Datei `docs/superpowers/specs/<Datum>-n1-csharp-laufzeit-bericht.md` auf einem Branch `docs/n1-bericht`, als Doku-PR nach `master`. Inhalt:

1. Baubefehle, die wirklich funktioniert haben, und Antworten auf die vier Annahmen oben
2. Größen der vier Bauvarianten
3. Tabelle Systemaufrufe und Dateien gegen die ABI (Schritt 4)
4. Beobachtungstabelle (Schritte 5 und 7)
5. Messwerte (Schritt 6)
6. Liste „fehlt in der ABI“ mit Schweregrad: verhindert den Start / führt zu Hängern oder Abstürzen / nur weniger effizient
7. Empfehlung zu Tor G0 in einem Absatz: trägt, trägt mit diesen Lücken (Liste), trägt nicht

Die Entscheidung über Tor G0 trifft Peter, nicht der Bericht.

## Fertig, wenn

- alle acht Stufen auf Linux laufen,
- jede Stufe im Gast mit `--smp 1` und `--smp 4` gelaufen ist (oder das Abbruchkriterium gegriffen hat),
- der Bericht als Doku-PR offen ist und `experiment/n1-csharp-laufzeit` gepusht ist.
