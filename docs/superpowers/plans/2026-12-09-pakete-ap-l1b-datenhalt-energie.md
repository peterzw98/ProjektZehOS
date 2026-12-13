# Paketentwurf L1b: `/data`-Halten je Lauf, Energieaktionen, `finishedHome` als Warteschlange

| | |
| --- | --- |
| Phase | [L Laufschicht](2026-12-09-pakete-stufen-phase-l-laufschicht.md) |
| Modellstufe | mittel: Sonnet 5.5 genügt für die Umsetzung; das Review mit Blick auf Nebenläufigkeit (Besitz von Leases, Reihenfolge beim Freigeben) bei Opus 5.5 |
| Braucht | L1a gemergt (PR #1141, `LinuxRunRegistry`, `Running` als Besitzer); Bericht N3 ([Spec](../specs/2026-12-09-n3-zweiter-lauf-bericht.md)) liegt vor |
| Wird gebraucht von | L1d (Abschalten mit mehreren Läufen im Gast), L2a (Home je Konto) |
| Story-Branch | `feature/laufschicht` |
| Paket-Branch | `task/l1b-datenhalt-energie` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf**, gelesen gegen `task/l1a-laufregister` (PR #1141, Kopf zum Zeitpunkt der Planung): `CosmosLinuxRun.cs` Z. 90-111, `.Start.cs` Z. 243/321/491/681 (`TryHoldData`), `.End.cs` Z. 124, `.Home.cs` Z. 32-60, `Kernel.cs` Z. 333/1054, `PackageStore.cs` Z. 114. Zeilen nach dem Merge von L1a neu prüfen |

## Ziel

Mit mehreren Läufen bleibt `/data` gegen Aushängen und Energieaktionen gehalten, **solange mindestens ein Lauf es braucht**, und das Home
jedes beendeten Laufs wird dem Konto zugeordnet, auch wenn zwei Läufe zwischen zwei Abfragen der Hauptschleife enden. Ohne dieses Paket ist
der Mehrfachlauf aus L1a gefährlich (N3, V5: nach einem abgewiesenen zweiten Start steht `DataHeld` auf false bei laufendem Programm,
`disk unmount` gelingt, das Programm stirbt mit `signal 2`).

Sichtbar ändert sich im Normalbau (`MaxRuns == 1`) **nichts**.

## Vertrag

```csharp
// ProjektZeh/Processes/LinuxRunGate.cs (LinuxDataHold, plattformunabhängig)
/// Eine Lease je Lauf. Held = mindestens eine Lease gehalten. Release gibt nur die des angegebenen Besitzers frei.
internal sealed class LinuxDataHold
{
    public bool Held { get; }
    public int Count { get; }
    /// Holt eine Lease und ordnet sie dem Besitzer zu; false bei gesperrtem /data oder wenn der Besitzer schon eine hält.
    public bool TryTake(object owner, Func<IDisposable?> begin);
    /// Gibt die Lease dieses Besitzers frei; ohne Lease wirkungslos (auch doppelt und von einem anderen Thread).
    public void Release(object owner);
}
```

| Regel | Wert |
| --- | --- |
| Besitz | die Lease hängt am `Running` (`TryHoldData(run)`, `FreeRun(run)`). `FreeRun` gibt **nur die eigene** frei: Ein gescheiterter Start (N3, A6) räumt nie die Haltung eines anderen Laufs ab |
| `DataHeld` | `Count > 0`; `Kernel.cs` Z. 333 und 1056 bleiben im Wortlaut, bei mehreren Läufen nennt die Meldung die Zahl (`Es laufen 2 Linux-Programme.`), nur wenn `MaxRuns > 1` |
| Reihenfolge | wie L1a: erst die eigene Lease, dann der Platz im Register; danach darf der nächste Start nicht an einer noch gehaltenen Sperre scheitern |
| `AppStorageGate` | unverändert; jede Lease ist ein eigener `TryBeginWrite`. Mehrere gleichzeitige Leases müssen dort zulässig sein: **zuerst prüfen**, im Zweifel Hosttest (Schritt 1), sonst melden statt `AppStorageGate` umzubauen |
| `finishedHome` | `ConcurrentQueue<HomeGrant>` statt Einzelplatz. `PollFinishedHome` leert die Schlange (Hauptschleife, unverändert Login/Logout-sicher) und ruft `adopt` je Eintrag. Begründung: Enden zwei Läufe verschiedener Konten vor der Abfrage, überschreibt der zweite sonst den ersten (N3, V4) |
| `RunningPackage` | `PackageStore.inUse` zählt schon je Paket; der erste Eintrag genügt für „läuft“. `RunningAppReason` nennt bei mehreren das erste Paket; mehr ist nicht Teil dieses Pakets |
| Energieaktionen | `Kernel.cs` fragt weiter `DataHeld` und `RunningPackage`; „fragen alle Läufe“ erfüllt der Zähler. Keine neue Abfrage über das Register nötig |
| Schalter | gilt unter `ZehOSMultiRun` wie L1a; im Normalbau (`MaxRuns == 1`) verhält sich der Zähler wie der Einzelplatz |

Nicht Teil: Dateisperren und `LinuxReadCache` über Läufe (N3, A1/A2) und `/save` desselben Pakets in zwei Läufen (A5). Beides gehört in L1f
beziehungsweise ein eigenes Paket; im PR unter „offen“ nennen.

## Schritte

1. **Vorprüfung `AppStorageGate`:** Lässt `TryBeginWrite` mehrere gleichzeitige Leases zu, und verhindert jede einzelne `TryBlock`
   (Aushängen, Migration)? Ergebnis als Hosttest festhalten, bevor etwas umgebaut wird.
2. **`LinuxDataHold`** auf Besitzer umstellen (Vertrag oben); die Hosttests in `AppStorageGateLeaseTests.cs` (Z. 73-99) wandern mit:
   zwei Besitzer halten beide; Freigabe des einen lässt `Held` wahr; doppelte Freigabe wirkungslos; zweiter `TryTake` desselben Besitzers
   scheitert, ohne eine Lease zu behalten; gesperrtes `/data` liefert false.
3. **Aufrufer:** vier Stellen in `CosmosLinuxRun.Start.cs` (`TryHoldData`) bekommen den `Running`; `FreeRun` und `ReleaseDataHold` in
   `CosmosLinuxRun.cs` ebenso. Jeder Startfehlerpfad gibt nur die eigene Lease frei.
4. **`finishedHome`** in `CosmosLinuxRun.Home.cs` und `.End.cs` (Z. 124) als Schlange; `PollFinishedHome` schleift. Hosttest nur, wo plattformunabhängig
   herauslösbar (kleine Klasse, wenn nötig); sonst Abnahme im Gast.
5. **Meldung** in `Kernel.cs` Z. 333 bei `MaxRuns > 1` mit Zahl (nur diese Datei in diesem Paket; sie ist Engstelle, siehe Phase L).
6. **Doku:** `docs/LINUX_ABI.md` (Zusatz bei L1a) um „`/data` wird je Lauf gehalten“; `docs/COSMOS_SUPPORT.md` nur, wenn Schritt 1 etwas Neues zeigt.

## Abnahme

| Prüfung | Erwartung |
| --- | --- |
| Normalbau (`MaxRuns == 1`) | Hosttests und Gastlauf wie vorher; `disk unmount`, `shutdown` und `reboot` mit laufendem Programm abgelehnt, nach dem Ende möglich |
| `-p:ZehOSMultiRun=true`, zwei Läufe mit Paketbindung | beide starten (kein Abweisen an `TryHoldData`); `DataHeld` bleibt wahr, bis **der letzte** Lauf endet |
| ein Lauf endet, der andere läuft | `disk unmount` und `shutdown` bleiben abgelehnt; erst nach dem zweiten Ende gehen sie |
| zweiter Start scheitert (Obergrenze, gesperrtes `/data`) | die Haltung des ersten Laufs bleibt; Programm läuft weiter |
| zwei Läufe verschiedener Konten enden vor der Abfrage | beide Home-Ordner danach dem richtigen Konto zugeordnet (Dateimanager zeigt sie) |
| `--smp 1` und `--smp 4`, QEMU | je einmal; VMware nicht verlangt |

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -warnaserror -p:ZehOSLinuxRun=true -p:ZehOSMultiRun=true
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Zwei Konten für den vorletzten Abnahmepunkt vorher anlegen; der Gastlauf läuft auf einer isolierten Kopie des Datenimages.

## Bekannte Grenzen

- Der Mehrfachlauf bleibt ein Bauschalter bis L1b bis L1f gemergt sind.
- Keine Verteilung des Speichers (L1c), keine Fensterzuordnung (L1d), keine Dateisperren über Läufe (N3, A1/A2).
