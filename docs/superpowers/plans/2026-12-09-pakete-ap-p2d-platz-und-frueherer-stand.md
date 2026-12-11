# Arbeitspaket P2d: Platzprüfung und früherer Stand

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | klein |
| Braucht | P4a im Story-Branch gemergt |
| Wird gebraucht von | D6 |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p2d-platz-frueherer-stand` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Seit P4a bleibt der frühere Paketstand auf der Platte liegen. Reicht der Platz für eine Installation oder ein Upgrade nicht, verwirft der Dienst
den früheren Stand, räumt auf und prüft noch einmal, bevor er aufgibt.

## Was die Recherche ergeben hat

- Die Platzprüfung selbst ist schon richtig: `PackageService2.CheckSpace` vergleicht den **tatsächlich freien** Platz mit der Summe der neuen
  Inhalte plus 256 KiB je Paket. Der behaltene frühere Stand steckt damit schon in der Zahl „frei“.
- Der Kernel übergibt die Abfrage des freien Platzes immer (`Kernel.cs`, Konstruktion von `packages2`). Nur Hosttests lassen sie weg.
- Es fehlt nur der Ausweg bei Platzmangel: Ohne dieses Paket könnte ein System mit kleiner Platte nicht mehr aktualisieren, weil der frühere
  Stand den Platz belegt und kein Befehl ihn freigibt.

Entscheidung des Planers (nicht mit Peter abgestimmt, im PR nennen): Der frühere Stand wird bei Platzmangel **automatisch** verworfen. Ein
Upgrade, das nur so gelingt, lässt sich danach trotzdem zurücknehmen, weil `Activate` wieder einen neuen früheren Stand schreibt.

## Vertrag aus P4a (muss im Story-Branch so vorhanden sein)

`PackageStore2` hat den Konstruktorparameter `bool keepPrevious`, die Eigenschaft `private string PreviousPath`, die Methode
`private ResultObject<ActiveLine[]> ReadPreviousLines()` und schreibt `previous2` über `PackageStore.ReplaceFileStorageLocked`.

## Vertrag dieses Pakets

```csharp
// ProjektZeh/Packages/PackageStore2.cs
/// Loescht previous2 samt Zwischenfassungen. Liefert true, wenn etwas geloescht wurde. Die Versionen entfernt erst Reconcile.
public ResultObject<bool> DropPrevious()
```

Verhalten des Dienstes (`PackageService2.RunBegun`):

| Fall | Ergebnis |
| --- | --- |
| Platz reicht | wie bisher |
| Platz reicht nicht, kein früherer Stand | wie bisher: Fehler `Zu wenig Platz: …` |
| Platz reicht nicht, früherer Stand vorhanden | `DropPrevious`, dann Aufräumen (`CollectBegun`), dann zweite Prüfung; Fortschrittsmeldung `Platz schaffen` / `frueherer Paketstand verworfen` |
| auch danach zu wenig | Fehler `Zu wenig Platz: …` mit dem Zusatz ` Der fruehere Paketstand wurde dafuer schon verworfen.` |

`ServiceStep`-Namen in diesem Fall, in dieser Reihenfolge vor `stufen …`: `frueheren Stand verwerfen`, `aufraeumen`.

## Dateien

Erlaubt:

- `ProjektZeh/Packages/PackageStore2.cs`
- `ProjektZeh/Packages/PackageService2.cs`
- `ProjektZeh.Tests/PackageService2Tests.cs`
- `docs/PACKAGE_FORMAT.md`

## Vorprüfung

```bash
grep -c 'private string PreviousPath => Path.Combine(Packages, "previous2");' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'public ResultErr Rollback(CancellationToken cancellation)' ProjektZeh/Packages/PackageStore2.cs            # 1
grep -c 'DropPrevious' ProjektZeh/Packages/PackageStore2.cs ProjektZeh/Packages/PackageService2.cs                   # je 0
grep -c 'var space = CheckSpace(entries);' ProjektZeh/Packages/PackageService2.cs                                    # 1
grep -c 'if (!space.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(space);' ProjektZeh/Packages/PackageService2.cs   # 1
grep -c 'public void FullDiskIsDetectedBeforeStagingAndDuringStaging()' ProjektZeh.Tests/PackageService2Tests.cs     # 1
```

## Schritte

Die Codeblöcke wurden nicht gebaut. Meldet der Compiler einen Fehler in einem Block, behebe ihn so, dass der Vertrag erhalten bleibt, und nenne
die Stelle im PR.

### 1. `DropPrevious` (`ProjektZeh/Packages/PackageStore2.cs`)

Füge direkt **vor** der Zeile `/// <summary>` des Dokumentationskommentars der Methode `Reconcile` (der Kommentar beginnt mit `/// Beim Einbinden und nach dem Wechsel`; steht dort
schon `Rollback` aus P4a davor, dann vor dem Kommentar von `Rollback`) ein:

```csharp
    /// <summary>
    /// P2d: Verwirft den frueheren Stand (previous2 samt Zwischenfassungen), damit <see cref="Reconcile"/> dessen Versionen entfernen
    /// kann. Liefert true, wenn etwas geloescht wurde. Der aktive Stand bleibt unberuehrt.
    /// </summary>
    public ResultObject<bool> DropPrevious()
    {
        if (!keepPrevious) return ResultObjectFactory.CreateSuccess(false);
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<bool>(begun);
        try
        {
            using var writer = BeginWrite();
            bool dropped = false;
            foreach (string suffix in new[] { "", ".wip", ".new", ".old" })
            {
                string path = PreviousPath + suffix;
                if (!StorageLock.Run(() => File.Exists(path))) continue;
                Step("previous2 entfernen" + suffix);
                StorageLock.Run(() => File.Delete(path));
                dropped = true;
            }
            return ResultObjectFactory.CreateSuccess(dropped);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<bool>(ResultCode.Failure, "Frueherer Paketstand nicht verworfen: " + exception.Message);
        }
        finally { End(); }
    }

```

### 2. Dienst (`ProjektZeh/Packages/PackageService2.cs`)

Ersetze die zwei Zeilen

```csharp
        var space = CheckSpace(entries);
        if (!space.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(space);
```

durch

```csharp
        var space = CheckSpace(entries);
        if (!space.IsOK())
        {
            // P2d: Der fruehere Stand (pkg rollback) belegt Platz. Reicht es sonst nicht, wird er verworfen und neu gerechnet.
            var dropped = store.DropPrevious();
            if (!dropped.IsOK() || !dropped.Value) return ResultObjectFactory.CreateFailure<PackageChange2>(space);
            Step("frueheren Stand verwerfen"); // erst jetzt: ohne früheren Stand läuft der Schritt nicht (Tabelle oben)
            progress?.Invoke(new PackageProgress("Platz schaffen", "frueherer Paketstand verworfen", 0, 0));
            CollectBegun();
            space = CheckSpace(entries);
            if (!space.IsOK())
                return Fail(space.Code, space.Message + " Der fruehere Paketstand wurde dafuer schon verworfen.");
        }
```

### 3. Test (`ProjektZeh.Tests/PackageService2Tests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void FullDiskIsDetectedBeforeStagingAndDuringStaging()` steht, ein:

```csharp
    [TestMethod]
    public void LowSpaceDropsPreviousStateOnceAndRetries()
    {
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        InstallChain(store);
        // Zweiter Stand, damit ein frueherer Stand existiert: musl r2.
        Publish(MuslR2);
        PublishCatalog(2, [MuslR2, FooR1, AppR1]);
        var plain = Service(store);
        Assert.IsTrue(plain.Update(Source(), CancellationToken.None).IsOK());
        Assert.IsTrue(plain.Upgrade(Source(), CancellationToken.None).IsOK());
        string previous = Path.Combine(Root, "v2", "previous2");
        Assert.IsTrue(File.Exists(previous));
        CollectionAssert.Contains(VersionDirectories(Root), "musl/1.2.5-r1");

        foreach (var pkg in new[] { FooR2, AppR2 }) Publish(pkg);
        PublishCatalog(3, [MuslR2, FooR2, AppR2]);
        Assert.IsTrue(plain.Update(Source(), CancellationToken.None).IsOK());

        // Erste Abfrage meldet zu wenig, jede weitere genug: Der Auftrag muss den frueheren Stand verwerfen und dann gelingen.
        int asked = 0;
        var steps = new List<string>();
        var progress = new List<string>();
        var service = new PackageService2(Root, store, Trust,
            () => ResultObjectFactory.CreateSuccess(asked++ == 0 ? 0L : long.MaxValue)) { ServiceStep = steps.Add };
        var upgraded = service.Upgrade(Source(), CancellationToken.None, value => progress.Add(value.Phase + ": " + value.Path));
        Assert.IsTrue(upgraded.IsOK(), upgraded.Status.Message);
        Assert.AreEqual(2, asked);
        CollectionAssert.AreEqual(new[] { "frueheren Stand verwerfen", "aufraeumen" }, steps.Take(2).ToArray());
        CollectionAssert.Contains(progress, "Platz schaffen: frueherer Paketstand verworfen");
        Assert.IsFalse(VersionDirectories(Root).Contains("musl/1.2.5-r1"), "Die Versionen des verworfenen Stands sind entfernt.");
        Assert.AreEqual("app 2.0.0-r1 requested,libfoo 1.1.0-r1 auto,musl 1.2.5-r2 auto", Describe(store));
        // Activate hat wieder einen frueheren Stand geschrieben: Das Upgrade laesst sich zuruecknehmen.
        Assert.IsTrue(File.Exists(previous));

        // Kein frueherer Stand und zu wenig Platz: Fehler wie bisher, ohne Zusatz.
        Assert.IsTrue(store.DropPrevious().Value);
        Assert.IsFalse(store.DropPrevious().Value, "Zweites Verwerfen findet nichts.");
        Publish(MuslR1 with { Version = "1.2.5-r3" });
        PublishCatalog(4, [MuslR1 with { Version = "1.2.5-r3" }, FooR2, AppR2]);
        var tight = Service(store, () => ResultObjectFactory.CreateSuccess(0L));
        Assert.IsTrue(tight.Update(Source(), CancellationToken.None).IsOK());
        var refused = tight.Upgrade(Source(), CancellationToken.None);
        Assert.IsFalse(refused.IsOK());
        StringAssert.Contains(refused.Status.Message, "Zu wenig Platz");
        Assert.IsFalse(refused.Status.Message.Contains("schon verworfen", StringComparison.Ordinal));
    }

```

Hinweis zum letzten Abschnitt des Tests: `MuslR1 with { Version = "1.2.5-r3" }` nutzt, dass die Testpakete `record`-Typen mit der Eigenschaft
`Version` sind (so steht es schon im Test `TooOldDependencyFailsBeforeAnythingIsStaged`: `FooR1 with { Version = "0.9.0-r1" }`). Lässt sich die
Zeile nicht übersetzen, anhalten und melden.

### 4. Doku (`docs/PACKAGE_FORMAT.md`)

Hänge an den Listenpunkt, der mit `- **Früherer Stand** (` beginnt (aus P4a), diesen Satz an:

```markdown
 Reicht der freie Platz für einen Auftrag nicht, verwirft der Dienst den früheren Stand, räumt auf und prüft erneut; `pkg rollback` hat danach erst wieder nach dem nächsten Wechsel einen Stand.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageService2Tests|FullyQualifiedName~PackageStore2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Gastlauf (beim Clerk bestellen, Ergebnis im PR), auf einer **kleinen** Kopie des Datenimages (so bemessen, dass zwei Versionen eines großen
Pakets passen, drei nicht): Paket installieren, zweimal nacheinander aktualisieren. Erwartet: Das zweite Upgrade gelingt, im Verlauf erscheint
`Platz schaffen`; `pkg rollback` danach stellt die mittlere Version wieder her.

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die vier erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Die Prüfung bleibt eine Schätzung; läuft die Platte trotzdem beim Schreiben voll, greift wie bisher die Längenprüfung beim Stufen.
- Versionen, die ein laufendes Programm noch benutzt, gibt das Aufräumen nicht frei.
