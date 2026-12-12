# Paketentwurf L1a: Laufregister statt Ein-Lauf-Sperre

| | |
| --- | --- |
| Phase | [L Laufschicht](2026-12-09-pakete-stufen-phase-l-laufschicht.md) |
| Modellstufe | Erkundung bis mittel: mindestens Opus 5.5 für den Entwurf der Handler-Zuordnung, Sonnet 5.5 für den Rest; **nicht** für ein kleines Modell |
| Braucht | L0 gemergt; der Bericht aus N3 sollte vorliegen (weiche Kante) |
| Wird gebraucht von | L1b bis L1f, L2a, L4c, L5 |
| Story-Branch | `feature/laufschicht` |
| Paket-Branch | `task/l1a-laufregister` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf.** Dieses Paket lässt sich vor N3 nicht bis auf die Zeile festlegen: Welche Stellen brechen, zeigt erst der Versuch. Festgelegt sind Vertrag, Grenzen und Abnahme. Vorprüfung (nur gelesen) gegen `feature/laufschicht` @ `2ab38068d` (L0 drin): Stellen und Meldungstexte unten nachgeführt; `MaxRuns`, `ZehOSMultiRun` und `RunsGate` gibt es noch nicht (Teil dieses Pakets) |

## Ziel

Der Kernel verwaltet mehrere Linux-Läufe gleichzeitig in einem Register. `busy` und `current` verschwinden; jeder Handler findet den Lauf, zu
dem der gerade laufende Thread gehört. **Sichtbar ändert sich in diesem Paket nur eines:** Ein zweiter Start wird nicht mehr abgelehnt, solange
die Obergrenze nicht erreicht ist.

Alles, was über das Register hinausgeht, gehört in die Folgepakete und bleibt hier ausdrücklich unverändert:

| Thema | Paket |
| --- | --- |
| `/data`-Halten als Zähler, Energieaktionen, `finishedHome` je Lauf | L1b |
| Speicherreserve, OOM-Opferwahl, Threadplätze über Läufe | L1c |
| Fenster- und Terminalzuordnung, Startmenü | L1d |
| `/dev/dsp` je Lauf | L1e |
| Netzquote je Lauf | L1f |

Solange L1b bis L1f fehlen, darf der Mehrfachlauf **nicht** im Normalbau an sein. Dieses Paket führt deshalb einen Schalter ein.

## Vertrag

```csharp
// ProjektZeh/Processes/LinuxRunLimits.cs
/// Hoechstzahl gleichzeitiger Linux-Laeufe. 1 = Verhalten wie bisher.
internal const int MaxRuns = 1;      // im Normalbau; mit -p:ZehOSMultiRun=true 4
```

```csharp
// ProjektZeh/Runtime/CosmosLinuxRun.cs (nach L0: Zustand)
/// Alle laufenden Laeufe; Plaetze 0..MaxRuns-1, null = frei. Nur unter RunsGate lesen und schreiben, ausser in Handlern (siehe unten).
private static readonly Running?[] runs = new Running?[LinuxRunLimits.MaxRuns];
private static readonly object RunsGate = new();

/// Belegt einen freien Platz oder liefert -1 (ersetzt LinuxRunGate.TryEnter auf busy).
private static int TryTakeRun(Running run, IDisposable? handedOver)
/// Gibt den Platz frei (ersetzt FreeBusy).
private static void FreeRun(Running run)
/// Der Lauf des aufrufenden Threads oder null (ersetzt das Lesen von current).
private static Running? Current()
/// true, wenn irgendein Lauf existiert (fuer Aufrufer, die bisher busy oder current != null prueften).
internal static bool AnyRunning { get; }
```

| Regel | Wert |
| --- | --- |
| Schalter | `-p:ZehOSMultiRun=true` definiert `ZEHOS_MULTI_RUN`; ohne ihn ist `MaxRuns == 1` und jedes Verhalten bleibt, wie es ist (auch die Meldung „Es laeuft schon ein Programm“) |
| Meldung an der Grenze | mit `MaxRuns > 1`: `Es laufen schon <n> Programme; mehr gehen nicht gleichzeitig.`; die serielle Zeile `LINUXRUN REFUSED busy` bleibt |
| Zuordnung Thread zu Lauf | jeder `Running` kennt seine Threads (`Threads`, `Bridge.Sched`). `Current()` vergleicht den aktuellen Scheduler-Thread damit, so wie `CurrentBridge` es innerhalb eines Laufs schon tut. Kein Allokieren und kein Sperren im Handlerweg (`OnSyscall`, `OnReturnWork`, `OnFault` laufen mit `UnmanagedCallersOnly`) |
| Aufrufer außerhalb von Programmthreads | Stellen, die `current` vom Shell- oder Desktopthread aus lasen (Fristen, Abbruch, `PollFinishedHome`, Energie), bekommen ihren `Running` ausdrücklich übergeben oder laufen über alle Plätze. Welche das sind, listet der Umsetzer vollständig auf (siehe Schritt 1) |
| PID | jeder Lauf behält seinen eigenen PID-Raum mit erstem Prozess 1 |
| globale Handler | die Zeiger `UserMode.SyscallHandler` und weitere bleiben global; sie rufen `Current()` (die direkten `Volatile.Read(ref current)` in `Handlers.cs` werden darauf umgestellt) |
| Sperre je Sitzung | `shell.HasForeground` (`Start.cs` Z. 228/306, Meldung in `ShellForeground.cs` Z. 58 „In dieser Sitzung läuft…“, serielle Zeile `REFUSED session`) bleibt **je Sitzung** bestehen: für zwei Terminals ausreichend, ändert sich hier nicht |
| Meldungen | alle vier Stellen mit der Ein-Lauf-Meldung ändern sich bei `MaxRuns > 1`: `run: es laeuft schon ein Programm` (`Start.cs` Z. 236, 314), `Es laeuft schon ein Programm; zuerst beenden.` (Z. 460), `es laeuft schon ein Programm` (Z. 675); der Wortlaut im Vertrag oben meint sie alle |
| Einzelstellen | `dataHold` (`LinuxDataHold`, ein Platz) und `finishedHome` sind Einzelwerte: Beim zweiten Lauf scheitert `TryHoldData`, ein zweiter Lauf mit Paket oder Datenwurzel startet dann nicht. **Vor Umsetzung entscheiden:** L1a macht `LinuxDataHold` mindestens zu einem Zähler (sonst ist „zwei Terminals, `run bin/tick`“ nur ohne `/data`-Halten erfüllbar), der Rest bleibt L1b. Ebenso Einzelwert: `RunningAppReason`/`PackageStore.RunningPackage` (`Kernel.cs` Z. 1054); als offen für L1b notieren |

## Schritte

1. **Inventur.** Liste jede Stelle, die `busy`, `current`, `Current()`, `FreeBusy` oder `LinuxRunGate.TryEnter` benutzt, mit Datei (nach L0),
   Methode und dem Thread, auf dem sie läuft (Programmthread, Shell, Desktop, Zeitgeber). Ausgang auf `feature/laufschicht` @ `2ab38068d`
   (nach L0-Split; die Zeilen der unzerlegten Datei auf `master` @ `96ac5bc6e` sind veraltet):
   `busy` in `Runtime/CosmosLinuxRun.cs` Z. 67, 84-87; `Start.cs` Z. 233, 311, 457, 673 (`TryEnter`), `FreeBusy` Z. 291, 359, 441, 514, 605; `End.cs` Z. 136.
   `current`: `CosmosLinuxRun.cs` Z. 91 und 275 (`Current()`); `Handlers.cs` Z. 165, 270, 757 (lesen `Volatile.Read(ref current)` direkt, nicht über `Current()`);
   `KillProbe.cs` Z. 44; `Start.cs` Z. 851 und 877 (Schreiben). Die Liste kommt in den PR.
2. **Schalter** in `ProjektZeh/ProjektZeh.csproj` (neben `ZehOSLinuxRun`) und `LinuxRunLimits.MaxRuns`.
3. **Register** mit `TryTakeRun`, `FreeRun`, `AnyRunning`; `LinuxRunGate.TryEnter` bleibt als Baustein für die Übergabe der Paketbindung
   (`handedOver` wird freigegeben, wenn kein Platz frei ist), arbeitet aber auf dem Register.
4. **`Current()`** nach der Regel oben; jede Stelle aus der Inventur umstellen.
5. **Hosttests** für alles, was ohne Cosmos prüfbar ist (der Test `LinuxRunGate` in `PackageRootStoreTests.cs` Z. 62-72 und der Eintrag in `ProjektZeh.Tests.csproj` Z. 73 wandern mit der neuen `TryEnter`-Signatur mit): Der Kern des Registers (Belegen, Freigeben, Grenze, Freigabe der übergebenen
   Bindung) kommt als plattformunabhängige Klasse nach `ProjektZeh/Processes/` (wie `LinuxRunGate`), damit das Testprojekt ihn einbindet.
6. **Doku:** `docs/LINUX_ABI.md` (es gibt keinen wörtlichen Satz „ein Programm zur Zeit“; die Stelle ist Z. 188 „ein Programm zugleich“) bekommt den Zusatz „im Normalbau; mit `ZehOSMultiRun`
   bis zu vier, noch ohne die Punkte aus L1b bis L1f“.

## Abnahme

| Prüfung | Erwartung |
| --- | --- |
| Normalbau (`MaxRuns == 1`) | Gastläufe wie nach L0: unverändertes Verhalten, auch die Ablehnung des zweiten Starts |
| `-p:ZehOSMultiRun=true`, zwei Terminals, je `run bin/tick` | beide laufen, Ausgabe im richtigen Terminal, jedes lässt sich einzeln mit Strg+C beenden |
| wie eben, ein Programm stürzt ab | das andere läuft weiter; `LINUXRUN FAULT` nennt den richtigen Lauf |
| fünfter Start bei `MaxRuns == 4` | neue Meldung, `LINUXRUN REFUSED busy` |
| `--smp 1` und `--smp 4`, QEMU und VMware | je einmal |
| Hosttests | Register: Belegen bis zur Grenze, Freigeben, doppelte Freigabe ist wirkungslos, übergebene Bindung wird bei vollem Register freigegeben |

Was in dieser Abnahme **nicht** verlangt ist (weil L1b bis L1f fehlen): Abschalten mit zwei Läufen, Speicherdruck, Fenster zweier Läufe, Ton,
Netz. Schlägt einer dieser Fälle fehl, steht er im PR unter „offen für L1b bis L1f“.

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRun=true -p:ZehOSMultiRun=true
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRun=false
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRunProbe=true
```

## Freigabepunkt

Braucht die Zuordnung Thread zu Lauf etwas, das Cosmos nicht anbietet (etwa einen Zeiger je Thread), ist das ein Cosmos-Patch: anhalten,
melden, Freigabe abwarten. Keine Issues oder PRs im Cosmos-Repository.

## Bekannte Grenzen

- Der Mehrfachlauf ist ein Bauschalter und im Normalbau aus, bis L1b bis L1f gemergt sind.
- Kein IPC zwischen Läufen (Entscheidung E5).
