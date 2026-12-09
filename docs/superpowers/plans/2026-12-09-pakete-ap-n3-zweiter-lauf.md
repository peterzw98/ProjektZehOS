# Versuchsprotokoll N3: zweiter Linux-Lauf gleichzeitig

| | |
| --- | --- |
| Phase | [N Nachweise](2026-12-09-pakete-stufen-phase-n-nachweise.md) |
| Modellstufe | Erkundung (mindestens Opus 5.5: Eingriff in `CosmosLinuxRun`, Deutung von Kernelabstürzen) |
| Braucht | Baurechner mit Cosmos-Feed; Gastrechner mit KVM |
| Liefert | Befundliste als Eingang für L1 |
| Branch | `experiment/n3-zweiter-lauf` von `master`; wird **nie** gemergt (Entscheidung E14: Wegwerf-Versuch) |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Frage

Welche Annahmen im Kernel brechen, wenn zwei Linux-Läufe zugleich existieren? Gesucht ist **kein** funktionierender Mehrfachlauf, sondern eine
Liste: bricht, hält, unklar, je mit beobachtetem Symptom.

## Rahmen

- Der Code dieses Versuchs darf hässlich sein. Er liegt hinter einem Bauschalter, damit der Normalbau unberührt bleibt.
- Kein Aufräumen, keine Tests, kein Review-PR. Abgegeben wird nur der Bericht.
- L0 (Zerlegung der Datei) wird **nicht** vorausgesetzt; der Versuch arbeitet auf der unzerlegten Datei `ProjektZeh/Runtime/CosmosLinuxRun.cs`.

## Ausgangslage im Code (`master` @ `96ac5bc6e`, Zeilen der unzerlegten Datei)

| Nr. | Zustand | Stelle | Annahme „ein Lauf“ |
| --- | --- | --- | --- |
| V1 | `static int busy` | Z. 78; gesetzt über `LinuxRunGate.TryEnter` in `Run` (Z. 1384) und an den Starts Z. 578, 656, 810; frei über `FreeBusy` | Sperre selbst |
| V2 | `static Running? current` | Z. 137; gelesen in `Current()` Z. 2169 und Z. 1276, 1914, 1940, 2203, 2308, 2795 | alle Handler finden „den“ Lauf |
| V3 | `UserMode.SyscallHandler` und weitere | gesetzt in `Initialize` Z. 2156 bis 2158 | globale Zeiger in Cosmos, rufen `Current()` |
| V4 | `static HomeGrant? finishedHome` | Z. 94 bis 125 | „ein Platz genügt“ |
| V5 | `static readonly LinuxDataHold dataHold` | Z. 80 bis 92; `Kernel.cs:333`, `:1056` lesen `DataHeld` | höchstens eine Lease auf `/data` |
| V6 | `const int Pid = 1` | Z. 63, benutzt in `Execute` | erster Prozess jedes Laufs hat PID 1 |
| V7 | Reserve und Budget | `ReserveKernelPages` Z. 1220, `KernelReservePages` Z. 1212, `ProcessMaxBytes` Z. 1214, `TakeSlot` Z. 2017, `LinuxRunLimits.MaxRunThreads` | Reserve, OOM-Opferwahl, Threadplätze je Lauf; Cosmos hat 512 Threadregister insgesamt |
| V8 | `static AudioMixer? Audio` | Z. 72 bis 76 | ein Mischer (kennt aber Besitzer) |
| V9 | Netz | `AttachNetwork` Z. 1729; Quote 64 Verbindungen je Lauf | Loopback, Ports und DNS-Dienst je Lauf |
| V10 | Fenster | `Running.Hub` Z. 233; `StartFromMenu` Z. 801 | ein `/dev/zehos`-Hub je Lauf; Fensterhost geteilt? |
| V11 | Paketbindung | `Running.Lease`, `Release` Z. 1437, `TryCollectUnused` Z. 1235 | Freigabe räumt auf, während der andere Lauf Dateien liest |
| V12 | `static readonly CosmosLinuxHost Host` | Z. 2912; `CpuCount` und `CurrentCpu` rufen `Current()` | CPU-Menge des einen Laufs |

## Schritte

### 1. Schalter

In `ProjektZeh/ProjektZeh.csproj` neben den anderen Probeschaltern eine Zeile ergänzen:

```xml
    <DefineConstants Condition="'$(ZehOSTwoRunsProbe)' == 'true'">$(DefineConstants);ZEHOS_TWO_RUNS_PROBE</DefineConstants>
```

Alle Eingriffe unten stehen in `#if ZEHOS_TWO_RUNS_PROBE … #else <alter Code> #endif`.

### 2. Kleinster Eingriff, der einen zweiten Lauf zulässt

- V1: `busy` wird ein Zähler mit Obergrenze 2 (statt 0/1).
- V2: `current` wird ein Feld mit zwei Plätzen. `Current()` sucht den Lauf, zu dem der laufende Scheduler-Thread gehört: Jeder `Running` hat
  `Threads` (`Bridge?[]`), jede `Bridge` hat `Sched` (`SchedulerThread`); verglichen wird mit dem aktuellen Thread, so wie `CurrentBridge` es
  innerhalb eines Laufs schon tut. Findet sich kein Lauf, gilt der erste Platz.
- Alles andere bleibt zunächst, wie es ist. Der Versuch soll zeigen, **was dann bricht**.

Baue mit:

```bash
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSLinuxRun=true -p:ZehOSTwoRunsProbe=true
```

### 3. Testprogramme

Zwei Programme aus dem Bestand genügen: ein kurzes Konsolenprogramm aus `experiments/LinuxAbi` (Satz s1) und ein langes (eine Schleife, die jede
Sekunde eine Zeile schreibt; als C-Datei unter `experiments/TwoRuns/tick.c`, statisch mit `musl-gcc` gebaut). Beide auf eine Platte mit
`scripts/linux-root-disk.py` (siehe Protokoll N1, Schritt 5). Liegt das C#-Programm aus N1 schon vor, kommt es als drittes dazu.

### 4. Läufe

Jeder Lauf im Gast mit zwei Terminals des Desktops, `--smp 1` und `--smp 4`. Trage je Zeile ein, was passiert.

| Nr. | Ablauf | Prüft |
| --- | --- | --- |
| L1 | Terminal 1: `run bin/tick`; Terminal 2: `run bin/tick` | V1, V2, V3: laufen beide, kommt die Ausgabe im richtigen Terminal an? |
| L2 | wie L1, dann Terminal 1 mit Strg+C beenden | V2, V11: läuft der andere weiter? |
| L3 | wie L1, in Terminal 2 ein Programm, das sofort abstürzt (Zugriff auf Adresse 0) | V2, V3: trifft `OnFault` den richtigen Lauf? |
| L4 | Terminal 1: Paket mit Fenster aus dem Startmenü (Rechner); Terminal 2: `run bin/tick` | V10 |
| L5 | zwei Pakete mit Fenster nacheinander aus dem Startmenü | V10: zwei Fenster, Eingabe im richtigen? |
| L6 | zwei Läufe mit `fork` (Satz mit `fork` aus `experiments/LinuxAbi`) | V6: PID 1 doppelt; `kill`, `wait` |
| L7 | beide Läufe belegen Speicher bis zur Grenze | V7: wen trifft `LINUXRUN OOM`, hält der Kernel? |
| L8 | beide Läufe mit je vielen Threads | V7: Threadplätze, `TakeSlot` |
| L9 | `shutdown` bei zwei laufenden Programmen; `disk unmount` | V5 |
| L10 | Paket mit `capability=files` zweimal, nacheinander beendet | V4: `finishedHome` |
| L11 | zwei Programme mit Ton (falls zur Hand) | V8 |
| L12 | zwei Programme mit Netz (`toybox wget` oder `nc`) | V9 |
| L13 | ein Paket per `pkg upgrade` aktualisieren, während zwei Läufe es benutzen, dann beide beenden | V11 |
| L14 | C#-Programm aus N1 (Stufe `threads`) neben `bin/tick` | V12, V3 |

Nach jedem Kernelabsturz (`KERNEL PANIC`, `System halting`, `[FAILFAST]`): die letzten 60 Zeilen von `serial.log` sichern, Lauf einmal
wiederholen, dann zum nächsten.

### 5. Optional, nur wenn Zeit bleibt

Für jeden Punkt, der bricht, **einen** weiteren Eingriff ausprobieren (etwa `dataHold` als Zähler) und denselben Lauf wiederholen. Notieren, ob
der Eingriff genügt hat. Höchstens ein Versuch je Punkt.

## Abbruchkriterien

- Schon L1 führt bei jedem Versuch zum Kernelabsturz und zwei Eingriffsversuche helfen nicht: anhalten, berichten.
- Drei Arbeitstage Aufwand erreicht: berichten, was da ist.

## Bericht

Datei `docs/superpowers/specs/<Datum>-n3-zweiter-lauf-bericht.md`, Doku-PR nach `master`. Inhalt:

1. der Diff des Eingriffs aus Schritt 2 als Anhang (zur Einordnung, nicht zur Übernahme)
2. Tabelle V1 bis V12: bricht / hält / unklar, Symptom, betroffene Läufe
3. Tabelle L1 bis L14 mit Ergebnis je `--smp`-Wert
4. neu gefundene Annahmen, die nicht in V1 bis V12 stehen
5. Vorschlag, in welcher Reihenfolge L1b bis L1f die Punkte angehen sollten, und ob ein Punkt einen Cosmos-Patch braucht (nur benennen)

## Fertig, wenn

- L1 bis L14 je mindestens einmal versucht oder begründet ausgelassen sind,
- der Bericht als Doku-PR offen ist,
- `experiment/n3-zweiter-lauf` gepusht ist und im PR-Text steht, dass der Branch nicht gemergt wird.
