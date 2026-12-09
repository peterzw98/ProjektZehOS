# Arbeitspaket P4c (mit P5): `pkg rollback` im Recovery-Bau

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | klein |
| Braucht | P4b im Story-Branch gemergt |
| Wird gebraucht von | D4 |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p4c-rollback-recovery` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Im Recovery-Bau (`-p:ZehOSRecovery=true`) gibt es einen eingeschränkten Befehl `pkg` mit genau drei Unterbefehlen: `list`, `rollback`, `cancel`.
Damit lässt sich ein kaputter Paketwechsel zurücknehmen, wenn der Normalbau nicht mehr sinnvoll bedienbar ist.

Entschieden (Peter, 9.12.2026, E10): Rollback im Recovery-Bau, ohne Netz und ohne Programmstart.

## Warum P5 hier aufgeht

Der Plan sah einen eigenen Block P5 („Paketcode ohne Linux-Lauf“) vor. Die Recherche zeigt: Den Paketcode gibt es schon in **jedem** Bau.
`Kernel.cs` baut `packages`, `packageStore2`, `packages2` und `packageCommands` ohne `#if`, der Paketschlüssel `Packages/package-key.pub` wird in
jeden Bau eingebettet, und `ReconcilePackages()` läuft bei jedem Einbinden. Abgeschaltet ist in Recovery nur die **Eintragung** des Befehls in die
Befehlstabelle (`#if ZEHOS_PACKAGES`). P5 schrumpft damit auf Schritt 2 dieses Pakets. Für K3 und D6 gilt dasselbe: Sie können `packages2` in
jedem Bau benutzen.

## Vertrag aus P4b (muss im Story-Branch so vorhanden sein)

```csharp
// ProjektZeh/Packages/PackageOperations.cs
public ResultObject<string> Rollback(CancellationToken token)
```

Im Shellbefehl gibt es den Zweig `case "rollback": return Start(output, token => Text(Operations.Rollback(token)));`.

## Vertrag dieses Pakets

```csharp
// ProjektZeh/Shell/PackageShellCommands.cs
/// Befehlstabelle fuer Bauten ohne Paketverwaltung (Recovery): nur list, rollback, cancel.
public ShellCommand[] RescueCommands { get; }
```

| Eingabe | Ergebnis |
| --- | --- |
| `pkg list` | wie im Normalbau |
| `pkg rollback` | wie im Normalbau (Administrator nötig, Hintergrundauftrag) |
| `pkg cancel` | wie im Normalbau |
| alles andere, auch `pkg install …` | Fehler `InvalidArgument`, Text `Verwendung: pkg list|rollback|cancel` |

## Dateien

Erlaubt:

- `ProjektZeh/Shell/PackageShellCommands.cs`
- `ProjektZeh/Kernel.cs`
- `ProjektZeh.Tests/PackageIndex2Tests.cs`
- `docs/PACKAGE_FORMAT.md`
- `docs/handbuch/APPS.md`

Nicht anfassen: `ProjektZeh/ProjektZeh.csproj` (kein neuer Schalter nötig).

## Vorprüfung

```bash
grep -c 'case "rollback":' ProjektZeh/Shell/PackageShellCommands.cs                                   # 1
grep -c 'RescueCommands' ProjektZeh/Shell/PackageShellCommands.cs                                     # 0
grep -c 'public ShellCommand\[\] Commands => \[new("pkg", Usage,' ProjektZeh/Shell/PackageShellCommands.cs   # 1
grep -c 'private ResultErr Execute(string\[\] arguments, ITextOutput output)' ProjektZeh/Shell/PackageShellCommands.cs   # 1
grep -c '            .. packageCommands.Commands,' ProjektZeh/Kernel.cs                                # 1
grep -c '// Recovery, Sicherheits-Recovery und Installer verwalten keine App-Pakete (N5-K Stufe 2, ZehOSPackages).' ProjektZeh/Kernel.cs   # 1
grep -c 'public void ShellRollbackRestoresPreviousSetForAdministratorsOnly()' ProjektZeh.Tests/PackageIndex2Tests.cs   # 1
```

## Schritte

Die Codeblöcke wurden nicht gebaut. Meldet der Compiler einen Fehler in einem Block, behebe ihn so, dass der Vertrag erhalten bleibt, und nenne
die Stelle im PR.

### 1. Rettungstabelle (`ProjektZeh/Shell/PackageShellCommands.cs`)

Füge direkt **vor** der Zeile `private ResultErr Execute(string[] arguments, ITextOutput output)` ein:

```csharp
    private const string RescueUsage = "pkg list|rollback|cancel";

    /// <summary>
    /// P4c: Befehlstabelle fuer Bauten ohne Paketverwaltung (Recovery). Nur ansehen und den letzten Wechsel zuruecknehmen; installiert,
    /// aktualisiert und entfernt wird dort nichts, und kein Unterbefehl braucht das Netz.
    /// </summary>
    public ShellCommand[] RescueCommands => [new("pkg", RescueUsage,
        "Rettungsmodus: zeigt native Pakete und nimmt den letzten Paketwechsel zurueck.", true, ExecuteRescue)];

    private ResultErr ExecuteRescue(string[] arguments, ITextOutput output)
    {
        if (arguments.Length == 1 && (arguments[0] is "list" or "rollback" or "cancel")) return Execute(arguments, output);
        return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: " + RescueUsage);
    }

```

### 2. Im Recovery-Bau eintragen (`ProjektZeh/Kernel.cs`)

Ersetze die vier Zeilen

```csharp
#if ZEHOS_PACKAGES
            // Recovery, Sicherheits-Recovery und Installer verwalten keine App-Pakete (N5-K Stufe 2, ZehOSPackages).
            .. packageCommands.Commands,
#endif
```

durch

```csharp
#if ZEHOS_PACKAGES
            // Recovery, Sicherheits-Recovery und Installer verwalten keine App-Pakete (N5-K Stufe 2, ZehOSPackages).
            .. packageCommands.Commands,
#elif ZEHOS_RECOVERY && !ZEHOS_SECURITY_RECOVERY
            // P4c: Recovery darf den letzten Paketwechsel zuruecknehmen (pkg list|rollback|cancel), sonst nichts.
            .. packageCommands.RescueCommands,
#endif
```

### 3. Test (`ProjektZeh.Tests/PackageIndex2Tests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void ShellRollbackRestoresPreviousSetForAdministratorsOnly()` steht, ein:

```csharp
    [TestMethod]
    public void RescueCommandsAllowOnlyListRollbackAndCancel()
    {
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        var tasks = new Scheduling.BackgroundTaskService();
        var logged = new List<string>();
        // Installieren geht nur in einem Kernel mit Linux-Lauf; die Rettungstabelle laeuft danach wie im Recovery-Bau ohne ihn.
        var setup = Session(v1, service, tasks, null, nativeRun: true);
        var normal = setup.Commands.Single();
        var session = Session(v1, service, tasks, logged, nativeRun: false);
        var rescue = session.RescueCommands.Single();
        var output = new Output();
        try
        {
            Assert.AreEqual("pkg", rescue.Name);
            Assert.AreEqual("pkg list|rollback|cancel", rescue.Usage);
            // Ausgangslage ueber die normale Tabelle: installieren, dann musl aktualisieren.
            Assert.IsTrue(normal.Execute(["update", "--from", Repo], output).IsOK());
            Result(setup);
            Assert.IsTrue(normal.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(setup));
            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            Assert.IsTrue(normal.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(setup));

            foreach (string[] refused in new[] { new[] { "install", "app" }, new[] { "upgrade" }, new[] { "remove", "app" }, new[] { "update" },
                new[] { "source" }, new[] { "resolve", "/usr/bin/app" }, new[] { "rollback", "x" }, Array.Empty<string>() })
            {
                var result = rescue.Execute(refused, output);
                Assert.AreEqual(ResultCode.InvalidArgument, result.Code, string.Join(" ", refused));
                Assert.AreEqual("Verwendung: pkg list|rollback|cancel", result.Message);
            }

            logged.Clear();
            Assert.IsTrue(rescue.Execute(["list"], output).IsOK());
            CollectionAssert.Contains(logged, "musl 1.2.5-r2 installiert (nativ, automatisch, startet in diesem Kernel nicht)");
            Assert.IsTrue(rescue.Execute(["rollback"], output).IsOK());
            StringAssert.StartsWith(Result(session), "Paketstand zurueckgesetzt (nativ): app 1.0.0-r1, libfoo 1.0.0-r1, musl 1.2.5-r1.");
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

```

### 4. Doku

a) `docs/PACKAGE_FORMAT.md`: füge direkt **nach** dem schließenden ```` ``` ```` des Befehlsblocks, der die Zeile `pkg rollback` enthält, einen
Absatz ein (davor und danach eine Leerzeile):

```markdown
Im Recovery-Bau (`-p:ZehOSRecovery=true`, nicht im Sicherheits-Recovery und nicht im Installer) gibt es `pkg` nur als Rettungsbefehl mit `pkg list`, `pkg rollback` und `pkg cancel`. Er braucht kein Netz und startet keine Programme.
```

b) `docs/handbuch/APPS.md`: hänge an den Absatz, der mit `` `pkg rollback` nimmt den letzten Paketwechsel zurück`` beginnt, diesen Satz an:

```markdown
 Im Recovery-System steht `pkg rollback` ebenfalls bereit, dort zusammen mit `pkg list` als einzige Paketbefehle.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageIndex2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSSecurityRecovery=true
```

Erwartet: alle Tests grün; keine Warnung in den drei Bauten.

Gastlauf (beim Clerk bestellen, Ergebnis im PR), auf einer Kopie des Datenimages mit dem Stand nach Schritt 2 des Gastlaufs aus P4b (kaputte
Version B aktiv):

| Schritt | Eingabe | Erwartung |
| --- | --- | --- |
| 1 | Recovery-Abbild starten, als Administrator anmelden, `pkg list` | zeigt `rechner <Version B> installiert (…startet in diesem Kernel nicht)` |
| 2 | `pkg install rechner` | `Verwendung: pkg list|rollback|cancel` |
| 3 | `pkg rollback` | `Paketstand zurueckgesetzt (nativ): … rechner <Version A> …` |
| 4 | Normalbau mit derselben Platte starten, `run --pkg rechner` | startet |

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die fünf erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist, das unabhängige Review keine offenen Befunde hat und der Gastlauf bestellt ist.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Sicherheits-Recovery und Installer haben weiterhin kein `pkg`.
- Die Größe des Recovery-Abbilds kann wachsen: Der Paketcode wird zwar schon gebaut, aber NativeAOT entfernt Unerreichbares, und der
  Befehlsweg wird erst jetzt erreichbar. Im PR die Größe von `ProjektZeh/output-x64/ProjektZeh.elf` vorher und nachher nennen.
