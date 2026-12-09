# Arbeitspaket P4b: Befehl `pkg rollback`

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | klein |
| Braucht | P4a im Story-Branch gemergt |
| Wird gebraucht von | P4c, D4 (Tor GP) |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p4b-pkg-rollback` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Administratoren nehmen mit `pkg rollback` den letzten Paketwechsel zurück. Der Befehl läuft wie `pkg upgrade` als Hintergrundauftrag und meldet
den wiederhergestellten Stand.

## Vertrag aus P4a (muss im Story-Branch so vorhanden sein)

```csharp
// ProjektZeh/Packages/PackageStore2.cs
internal const string NoPreviousMessage = "Kein frueherer Paketstand vorhanden.";
public ResultErr Rollback(CancellationToken cancellation)
```

`Rollback` ersetzt `active2` durch den Stand aus `previous2` und löscht `previous2`. Ohne früheren Stand scheitert es mit `NoPreviousMessage`.

## Vertrag dieses Pakets

```csharp
// ProjektZeh/Packages/PackageService2.cs
/// Liefert nach Erfolg die jetzt aktiven Pakete als "<id> <version>", nach id sortiert.
public ResultObject<string[]> Rollback(CancellationToken cancellation)

// ProjektZeh/Packages/PackageOperations.cs
public ResultObject<string> Rollback(CancellationToken token)
```

Meldungstexte (wörtlich):

| Fall | Text |
| --- | --- |
| Erfolg, Pakete aktiv | `Paketstand zurueckgesetzt (nativ): <id> <version>, <id> <version>. pkg upgrade wuerde die zurueckgenommenen Versionen erneut installieren.` |
| Erfolg, keine Pakete aktiv | `Paketstand zurueckgesetzt (nativ): keine Pakete aktiv. pkg upgrade wuerde die zurueckgenommenen Versionen erneut installieren.` |
| kein früherer Stand | `Kein frueherer Paketstand vorhanden.` |
| kein Administrator | `pkg rollback erfordert Administratorrechte.` (kommt aus der vorhandenen Prüfung) |
| Argument hinter `rollback` | `Verwendung: ` + Hilfetext, Code `InvalidArgument` (vorhandene Prüfung) |

Schritte des Dienstes für `ServiceStep` (Testnaht), in dieser Reihenfolge: `zuruecksetzen`, `index`, `aufraeumen`.

## Dateien

Erlaubt:

- `ProjektZeh/Packages/PackageService2.cs`
- `ProjektZeh/Packages/PackageOperations.cs`
- `ProjektZeh/Shell/PackageShellCommands.cs`
- `ProjektZeh.Tests/PackageService2Tests.cs`
- `ProjektZeh.Tests/PackageIndex2Tests.cs`
- `docs/PACKAGE_FORMAT.md`
- `docs/handbuch/APPS.md`

Nicht anfassen: `PackageStore2.cs`, `Apps/Packages/PackageManagerApp.cs` (die Oberfläche bekommt den Befehl nicht in diesem Paket).

## Vorprüfung

```bash
grep -c 'public ResultErr Rollback(CancellationToken cancellation)' ProjektZeh/Packages/PackageStore2.cs      # 1
grep -c 'internal const string NoPreviousMessage' ProjektZeh/Packages/PackageStore2.cs                          # 1
grep -c 'Rollback' ProjektZeh/Packages/PackageService2.cs                                                       # 0
grep -c 'Rollback' ProjektZeh/Packages/PackageOperations.cs                                                     # 0
grep -c 'rollback' ProjektZeh/Shell/PackageShellCommands.cs                                                     # 0
grep -c '+ "|upgrade \[--from <Verzeichnis>\] \[<id>\]|remove <id>|remove --unused|resolve <pfad>|cancel";' ProjektZeh/Shell/PackageShellCommands.cs   # 1
grep -c '"remove" => rest.Count == 1,' ProjektZeh/Shell/PackageShellCommands.cs                                 # 1
grep -c 'return Remove(argument, output);' ProjektZeh/Shell/PackageShellCommands.cs                             # 1
grep -c 'private ResultObject<PackageChange2> Shrink(' ProjektZeh/Packages/PackageService2.cs                   # 1
grep -c 'internal bool IsWasmInstalled(string id)' ProjektZeh/Packages/PackageOperations.cs                     # 1
grep -c 'pkg remove --unused                        automatisch installierte Pakete ohne Nutzer entfernen (Admin)' docs/PACKAGE_FORMAT.md   # 1
grep -c 'public void ShellCommandsUpdateInstallResolveUpgradeAndRemoveNative()' ProjektZeh.Tests/PackageIndex2Tests.cs   # 1
grep -c 'public void UpgradeSwitchesWholeChainAtOnceAndKeepsFlags()' ProjektZeh.Tests/PackageService2Tests.cs   # 1
```

## Schritte

Die Codeblöcke wurden nicht gebaut. Meldet der Compiler einen Fehler in einem Block, behebe ihn so, dass Vertrag und Meldungstexte erhalten
bleiben, und nenne die Stelle im PR.

### 1. Dienst (`ProjektZeh/Packages/PackageService2.cs`)

Füge direkt **vor** der Zeile `private ResultObject<PackageChange2> Shrink(` ein:

```csharp
    /// <summary>
    /// <c>pkg rollback</c> (P4b): macht den Stand vor dem letzten Wechsel wieder aktiv (<see cref="PackageStore2.Rollback"/>), baut
    /// den Index neu und raeumt auf. Liefert die jetzt aktiven Pakete als "id version", nach id sortiert. Der Katalog bleibt, wie er
    /// ist: Ein spaeteres pkg upgrade bietet die zurueckgenommenen Versionen wieder an.
    /// </summary>
    public ResultObject<string[]> Rollback(CancellationToken cancellation)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<string[]>(NoTrust());
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(begun);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            Step("zuruecksetzen");
            var rolled = store.Rollback(cancellation);
            if (!rolled.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(rolled);
            var switched = Switched(new PackageChange2([], [], true));
            if (!switched.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(switched.Status);
            var active = store.ReadActive();
            if (!active.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(active.Status);
            var names = new string[active.Value!.Length];
            for (int index = 0; index < names.Length; index++)
                names[index] = active.Value[index].Manifest.Id + " " + active.Value[index].Manifest.Version;
            return ResultObjectFactory.CreateSuccess(names);
        }
        catch (OperationCanceledException)
        {
            return ResultObjectFactory.CreateFailure<string[]>(ResultCode.Failure, "Paketauftrag abgebrochen; der bisherige Bestand gilt.");
        }
        finally { End(); }
    }

```

### 2. Kern (`ProjektZeh/Packages/PackageOperations.cs`)

Füge direkt **vor** der Zeile `internal bool IsWasmInstalled(string id)` ein:

```csharp
    /// <summary>Wie pkg rollback: nimmt den letzten Wechsel des nativen Bestands zurueck und liefert den Meldungstext der Shell.</summary>
    public ResultObject<string> Rollback(CancellationToken token)
    {
        var rolled = native.Rollback(token);
        if (!rolled.IsOK()) return ResultObjectFactory.CreateFailure<string>(rolled.Status);
        string state = rolled.Value!.Length == 0 ? "keine Pakete aktiv" : string.Join(", ", rolled.Value);
        return ResultObjectFactory.CreateSuccess($"Paketstand zurueckgesetzt (nativ): {state}. pkg upgrade wuerde die zurueckgenommenen Versionen erneut installieren.");
    }

```

### 3. Shell (`ProjektZeh/Shell/PackageShellCommands.cs`)

a) Hilfetext: ersetze in der Konstanten `Usage` den Teil `|remove <id>|remove --unused|resolve <pfad>|cancel` durch
`|remove <id>|remove --unused|rollback|resolve <pfad>|cancel`.

b) In der Tabelle `bool known = command switch` füge direkt **nach** der Zeile `"remove" => rest.Count == 1,` ein:

```csharp
            "rollback" => rest.Count == 0,
```

c) Im zweiten `switch (command)` (der mit `case "source":` und `case "remove":`) füge direkt **nach** der Zeile
`return Remove(argument, output);` ein:

```csharp
            case "rollback":
                return Start(output, token => Text(Operations.Rollback(token)));
```

Sonst nichts ändern: Die Prüfungen auf Paketschlüssel und Administrator stehen schon davor und gelten damit auch für `rollback`.

### 4. Test des Dienstes (`ProjektZeh.Tests/PackageService2Tests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void UpgradeSwitchesWholeChainAtOnceAndKeepsFlags()` steht, ein:

```csharp
    [TestMethod]
    public void RollbackRestoresPreviousChainAndUpgradeWorksAgain()
    {
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        InstallChain(store);
        foreach (var pkg in new[] { MuslR2, FooR2, AppR2 }) Publish(pkg);
        PublishCatalog(2, [MuslR2, FooR2, AppR2]);
        var steps = new List<string>();
        var service = new PackageService2(Root, store, Trust) { ServiceStep = steps.Add };
        Assert.IsTrue(service.Update(Source(), CancellationToken.None).IsOK());
        Assert.IsTrue(service.Upgrade(Source(), CancellationToken.None).IsOK());
        Assert.AreEqual("app 2.0.0-r1 requested,libfoo 1.1.0-r1 auto,musl 1.2.5-r2 auto", Describe(store));
        // Der fruehere Stand bleibt nach dem Upgrade liegen.
        CollectionAssert.AreEqual(new[] { "app/1.0.0-r1", "app/2.0.0-r1", "libfoo/1.0.0-r1", "libfoo/1.1.0-r1", "musl/1.2.5-r1", "musl/1.2.5-r2" },
            VersionDirectories(Root));

        steps.Clear();
        var rolled = service.Rollback(CancellationToken.None);
        Assert.IsTrue(rolled.IsOK(), rolled.Status.Message);
        CollectionAssert.AreEqual(new[] { "app 1.0.0-r1", "libfoo 1.0.0-r1", "musl 1.2.5-r1" }, rolled.Value);
        CollectionAssert.AreEqual(new[] { "zuruecksetzen", "index", "aufraeumen" }, steps);
        Assert.AreEqual(ChainR1, Describe(store));
        CollectionAssert.AreEqual(new[] { "app/1.0.0-r1", "libfoo/1.0.0-r1", "musl/1.2.5-r1" }, VersionDirectories(Root));
        var index = service.CurrentIndex();
        Assert.IsTrue(index.IsOK(), index.Status.Message);
        Assert.AreEqual(3, index.Value!.Packages.Length);

        var again = service.Rollback(CancellationToken.None);
        Assert.IsFalse(again.IsOK());
        Assert.AreEqual(PackageStore2.NoPreviousMessage, again.Status.Message);
        Assert.AreEqual(ChainR1, Describe(store));

        // Nichts ist gesperrt: Das Upgrade installiert die zurueckgenommenen Versionen erneut.
        var upgraded = service.Upgrade(Source(), CancellationToken.None);
        Assert.IsTrue(upgraded.IsOK(), upgraded.Status.Message);
        Assert.IsTrue(upgraded.Value!.Changed);
        Assert.AreEqual("app 2.0.0-r1 requested,libfoo 1.1.0-r1 auto,musl 1.2.5-r2 auto", Describe(store));
    }

```

### 5. Test der Shell (`ProjektZeh.Tests/PackageIndex2Tests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void ShellCommandsUpdateInstallResolveUpgradeAndRemoveNative()` steht, ein:

```csharp
    [TestMethod]
    public void ShellRollbackRestoresPreviousSetForAdministratorsOnly()
    {
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        var tasks = new Scheduling.BackgroundTaskService();
        var logged = new List<string>();
        var session = Session(v1, service, tasks, logged, nativeRun: true);
        var pkg = session.Commands.Single();
        var output = new Output();
        try
        {
            Assert.IsTrue(pkg.Execute(["update", "--from", Repo], output).IsOK());
            Assert.AreEqual("Katalog geladen (Generation 1, 3 Pakete).", Result(session));
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(session));
            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(session));

            Assert.AreEqual(ResultCode.InvalidArgument, pkg.Execute(["rollback", "musl"], output).Code);
            var guest = Session(v1, service, tasks, null, nativeRun: true, administrator: false).Commands.Single();
            var denied = guest.Execute(["rollback"], output);
            Assert.IsFalse(denied.IsOK());
            Assert.AreEqual("pkg rollback erfordert Administratorrechte.", denied.Message);

            Assert.IsTrue(pkg.Execute(["rollback"], output).IsOK());
            Assert.AreEqual("Paketstand zurueckgesetzt (nativ): app 1.0.0-r1, libfoo 1.0.0-r1, musl 1.2.5-r1. pkg upgrade wuerde die zurueckgenommenen Versionen erneut installieren.",
                Result(session));
            logged.Clear();
            Assert.IsTrue(pkg.Execute(["list"], output).IsOK());
            CollectionAssert.AreEqual(new[] { "app 1.0.0-r1 installiert (nativ, angefordert)", "libfoo 1.0.0-r1 installiert (nativ, automatisch)",
                "musl 1.2.5-r1 installiert (nativ, automatisch, Update 1.2.5-r2)" }, logged);

            Assert.IsTrue(pkg.Execute(["rollback"], output).IsOK());
            Assert.AreEqual("Kein frueherer Paketstand vorhanden.", Result(session));
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

```

### 6. Doku

a) `docs/PACKAGE_FORMAT.md`: füge direkt **nach** der Zeile
`pkg remove --unused                        automatisch installierte Pakete ohne Nutzer entfernen (Admin)` ein (gleiche Spaltenbreite):

```text
pkg rollback                               letzten Paketwechsel zurücknehmen, genau ein Schritt (Admin, Hintergrundauftrag)
```

b) `docs/handbuch/APPS.md`: füge direkt **nach** dem Absatz, der mit `Ändernde `pkg`-Befehle sind Administratoren vorbehalten` beginnt, einen
neuen Absatz ein (davor und danach eine Leerzeile):

```markdown
`pkg rollback` nimmt den letzten Paketwechsel zurück: Nach einer Installation, einem Upgrade oder einem Entfernen gilt wieder der Stand davor. Es gibt genau einen Schritt zurück; ein zweites `pkg rollback` meldet „Kein frueherer Paketstand vorhanden.“ Gesperrt wird dabei nichts: `pkg upgrade` installiert die zurückgenommenen Versionen wieder, wenn man es aufruft. Programme, die gerade laufen, behalten ihren Stand bis zum Beenden.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageService2Tests|FullyQualifiedName~PackageIndex2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSLinuxRun=false
```

Erwartet: alle Tests grün, darunter die zwei neuen; keine Warnung in beiden Bauten.

Gastlauf (beim Clerk bestellen, Ergebnis im PR; das ist **Tor GP** des Plans), auf einer Kopie des Datenimages, als Administrator:

| Schritt | Eingabe | Erwartung |
| --- | --- | --- |
| 1 | `pkg install --from <Testrepo> rechner` (Version A) | `rechner … installiert (nativ…)`; `run --pkg rechner` startet |
| 2 | Testrepo auf Version B stellen, deren Programm absichtlich sofort mit Fehler endet; `pkg upgrade --from <Testrepo>` | `rechner … aktualisiert (nativ).`; `run --pkg rechner` scheitert |
| 3 | `pkg rollback` in der **Textshell** (mit F4 dorthin wechseln) | `Paketstand zurueckgesetzt (nativ): … rechner <Version A> …` |
| 4 | `run --pkg rechner` | startet wieder |
| 5 | Neustart, dann `pkg list` | zeigt Version A mit `Update <Version B>` |
| 6 | `pkg rollback` | `Kein frueherer Paketstand vorhanden.` |

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die sieben erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist, das unabhängige Review keine offenen Befunde hat und der Gastlauf bestellt ist.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Kein Knopf in der Paketverwaltung des Desktops; nur der Shellbefehl.
- Im Recovery-Bau gibt es `pkg` nicht (P5, P4c).
- Nach einem Rollback bietet `pkg upgrade` die zurückgenommene Version wieder an (so entschieden).
