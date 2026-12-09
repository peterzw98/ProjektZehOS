# Arbeitspaket P4a: Rollback im Paketbestand

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel |
| Braucht | nichts |
| Wird gebraucht von | P4b, P2b, P2d |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p4a-rollback-bestand` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Der Paketbestand merkt sich den aktiven Stand vor der letzten Änderung und kann genau diesen einen Stand wiederherstellen. Außerdem unterscheidet
er „noch nie eingerichtet“ von „Datei `active2` verloren“.

Entschieden (Peter, 9.12.2026): genau **ein** früherer Stand; nach einem Rollback wird nichts gesperrt.

## Vertrag (gilt wörtlich, auch für P4b, P2b, P2d)

### Dateien unter `<root>/v2/`

| Datei | Inhalt | Geschrieben von |
| --- | --- | --- |
| `active2` | unverändert | `Activate`, `Rollback` |
| `previous2` | dasselbe Format wie `active2` (Kopf `zehos-active 2`, Zeilen `package=…`, Ende `end`); der aktive Stand vor der letzten Änderung | `Activate` (nur mit `keepPrevious`) |
| `initialized2` | genau die Bytes `zehos-initialized 2\n` | `Activate`, `Reconcile` |

`previous2` wird wie `active2` über `PackageStore.ReplaceFileStorageLocked` ersetzt; es gibt also zeitweise `previous2.wip`, `.new`, `.old`.

### Signaturen in `PackageStore2`

```csharp
internal sealed class PackageStore2(string root, PackageTrust? trust, UpdateVersion kernel, Func<IDisposable?>? tryBeginWrite = null,
    bool keepPrevious = false)

internal const string NoPreviousMessage = "Kein frueherer Paketstand vorhanden.";

public ResultErr Rollback(CancellationToken cancellation)
```

### Verhalten

| Fall | Ergebnis |
| --- | --- |
| `keepPrevious == false` | alles wie bisher; `previous2` wird weder geschrieben noch gelesen; `Rollback` scheitert mit `Rollback ist in diesem Bestand nicht eingeschaltet.` |
| `Activate` ändert den Stand, `active2` existierte und war lesbar | vor dem Ersetzen von `active2` wird der bisherige Stand nach `previous2` geschrieben |
| `Activate` beim ersten Mal (kein `active2`) oder mit unverändertem Stand | `previous2` bleibt, wie es ist |
| `Reconcile` | behält zusätzlich alle Versionen, die ein lesbares `previous2` nennt; ein unlesbares `previous2` wird ignoriert |
| `Rollback` ohne `previous2`, oder `previous2` gleich `active2` | Fehler mit `NoPreviousMessage` |
| `Rollback`, eine Version aus `previous2` fehlt oder ist verändert | Fehler, `active2` und `previous2` unverändert |
| `Rollback` erfolgreich | `active2` hat den Inhalt von `previous2`; `previous2` ist gelöscht; das Rückstufungsverbot gilt hier nicht |
| `active2` fehlt (auch `.old`, `.new`), `initialized2` existiert | `ReadActive` und `Reconcile` scheitern; nichts wird gelöscht; `Rollback` funktioniert trotzdem |
| `active2` fehlt, `initialized2` fehlt | Bestand ist leer (wie bisher) |

## Dateien

Erlaubt:

- `ProjektZeh/Packages/PackageStore2.cs`
- `ProjektZeh/Kernel.cs` (genau eine Zeile, Schritt 9)
- `ProjektZeh.Tests/PackageStore2Tests.cs`
- `docs/PACKAGE_FORMAT.md`

Nicht anfassen: `PackageStore.cs`, `PackageService2.cs`, alle anderen Tests.

## Vorprüfung

Jeder Befehl muss genau die angegebene Zahl ausgeben. Sonst anhalten und melden.

```bash
grep -c 'internal sealed class PackageStore2(string root, PackageTrust? trust, UpdateVersion kernel, Func<IDisposable?>? tryBeginWrite = null)' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'EffectiveActivePathStorageLocked()' ProjektZeh/Packages/PackageStore2.cs          # 2
grep -c 'if (bytes == null) return ResultObjectFactory.CreateSuccess<ActiveLine\[\]>(\[\]);' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'byte\[\] text = Format(lines);' ProjektZeh/Packages/PackageStore2.cs               # 1
grep -c 'lock (gate) foreach (var line in lines) staged.Remove(Key(line.Id, line.Version));' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'foreach (var line in lines.Value!) keep.Add(Key(line.Id, line.Version));' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'if (!lines.IsOK()) return ResultErr.CreateFailure(ResultCode.Failure, lines.Status.Message + " Nichts aufgeraeumt.");' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -ci 'rollback\|previous2\|initialized2' ProjektZeh/Packages/PackageStore2.cs           # 0
grep -c 'packageStore2 = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites);' ProjektZeh/Kernel.cs   # 1
grep -c 'Assert.AreEqual("", Describe(Store()));' ProjektZeh.Tests/PackageStore2Tests.cs    # 2
grep -c 'File.WriteAllText(active + ".new", r2\[..^1\]);' ProjektZeh.Tests/PackageStore2Tests.cs   # 1
grep -c 'private PackageStore2 Store(string? root = null, UpdateVersion? kernel = null, Action<string>? step = null) =>' ProjektZeh.Tests/PackageStore2Tests.cs   # 1
grep -c 'VersionDirectories(snapshot), \$"Schritt {crashAt}: nur aktive Versionen nach Reconcile");' ProjektZeh.Tests/PackageStore2Tests.cs   # 1
```

## Schritte

Alle Schritte 1 bis 8 in `ProjektZeh/Packages/PackageStore2.cs`. Probelauf am 9.12.2026: Ein kleines Modell (Haiku 5.5) hat dieses Paket auf
`master` @ `96ac5bc6e` nach diesen Schritten umgesetzt; die 33 Tests der Klasse `PackageStore2Tests` liefen grün. Meldet der Compiler trotzdem
einen Fehler in einem Block, behebe ihn so, dass das Verhalten aus dem Vertrag erhalten bleibt, und nenne die Stelle im PR.

### 1. Konstruktor erweitern

Ersetze die Klassenzeile (Suchtext aus der Vorprüfung, erste Zeile) durch die Signatur aus dem Vertrag (zwei Zeilen, neuer Parameter
`bool keepPrevious = false` am Ende).

### 2. Konstanten und Pfade

Füge direkt unter der Zeile `private string ActivePath => Path.Combine(Packages, "active2");` ein:

```csharp
    private string PreviousPath => Path.Combine(Packages, "previous2");
    private string InitializedPath => Path.Combine(Packages, "initialized2");
    private const string InitializedText = "zehos-initialized 2\n";
    /// <summary>Meldung von <see cref="Rollback"/>, wenn es keinen frueheren Stand gibt (auch: previous2 gleicht active2).</summary>
    internal const string NoPreviousMessage = "Kein frueherer Paketstand vorhanden.";
```

### 3. Pfadprüfung verallgemeinern

- Benenne die Methode `EffectiveActivePathStorageLocked()` um in `EffectivePathStorageLocked(string path)` und mache sie `static`
  (neue Kopfzeile: `private static string? EffectivePathStorageLocked(string path)`); sie benutzt danach kein Feld der Instanz mehr, und der
  Analyzer verlangt `static` (CA1822).
- In ihrem Rumpf: ersetze die erste Zeile `string old = ActivePath + ".old", temporary = ActivePath + ".new";` durch
  `string old = path + ".old", temporary = path + ".new";` und die Zeile `if (File.Exists(ActivePath)) return ActivePath;` durch
  `if (File.Exists(path)) return path;`.
- In `ReadLines()`: ersetze den Aufruf `EffectiveActivePathStorageLocked()` durch `EffectivePathStorageLocked(ActivePath)`.

### 4. Marker beim Lesen beachten

In `ReadLines()` ersetze die Zeile

```csharp
        if (bytes == null) return ResultObjectFactory.CreateSuccess<ActiveLine[]>([]);
```

durch

```csharp
        // P4a: Ohne Marker war der Bestand nie aktiv und ist leer. Mit Marker ist ein fehlendes active2 ein Schaden.
        if (bytes == null)
            return StorageLock.Run(() => File.Exists(InitializedPath))
                ? Failure<ActiveLine[]>("active2 fehlt, obwohl der Bestand eingerichtet ist.")
                : ResultObjectFactory.CreateSuccess<ActiveLine[]>([]);
```

### 5. Neue Hilfsmethoden

Füge direkt hinter der Methode `ReadLines()` ein:

```csharp
    // P4a: Zeilen von previous2 (gleiches Format wie active2). Fehlt die Datei, ist das NoPreviousMessage.
    private ResultObject<ActiveLine[]> ReadPreviousLines()
    {
        byte[]? bytes;
        try
        {
            bytes = StorageLock.Run(() =>
            {
                string? path = EffectivePathStorageLocked(PreviousPath);
                return path == null ? null : ReadSmallStorageLocked(path, MaximumActiveBytes);
            });
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return Failure<ActiveLine[]>("previous2 nicht lesbar: " + exception.Message);
        }
        if (bytes == null) return Failure<ActiveLine[]>(NoPreviousMessage);
        var parsed = Parse(bytes);
        return parsed.IsOK() ? parsed : Failure<ActiveLine[]>("previous2 ist beschaedigt: " + parsed.Status.Message);
    }

    // P4a: Marker "Bestand war schon einmal aktiv". Ein Fehler hier aendert kein Ergebnis; Reconcile schreibt ihn nach.
    private void EnsureInitialized()
    {
        try
        {
            if (StorageLock.Run(() => File.Exists(InitializedPath))) return;
            Step("initialized2 schreiben");
            StorageLock.Run(() => FileService.WriteAllBytesCompleteStorageLocked(InitializedPath, Encoding.ASCII.GetBytes(InitializedText)));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { /* Reconcile schreibt den Marker beim naechsten Einbinden. */ }
    }
```

### 6. `ActivateBegun` erweitern

a) Füge **zwischen** die Zeilen `byte[] text = Format(lines);` und `Step("active2 ersetzen");` ein:

```csharp
        // P4a: Den bisherigen Stand merken, bevor er ersetzt wird; nur wenn er lesbar war, als Datei vorlag und sich aendert.
        if (keepPrevious && current.IsOK() && StorageLock.Run(() => File.Exists(ActivePath)))
        {
            byte[] before = Format(active);
            if (!before.AsSpan().SequenceEqual(text))
            {
                Step("previous2 ersetzen");
                StorageLock.Run(() => PackageStore.ReplaceFileStorageLocked(PreviousPath, before, MoveStorageLocked, textLine: true));
            }
        }
```

Die Variable muss `before` heißen: `previous` ist in der Schleife darüber schon vergeben.

b) Füge direkt **nach** der Zeile `lock (gate) foreach (var line in lines) staged.Remove(Key(line.Id, line.Version));` ein:

```csharp
        EnsureInitialized();
```

### 7. `Reconcile` erweitern

a) Direkt nach der Zeile `StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(ActivePath, true));` **in der Methode `Reconcile`**
(die gleiche Zeile steht auch in `ActivateBegun`; dort nichts ändern) einfügen:

```csharp
            if (keepPrevious) StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(PreviousPath, true));
```

b) Direkt nach der Zeile `if (!lines.IsOK()) return ResultErr.CreateFailure(ResultCode.Failure, lines.Status.Message + " Nichts aufgeraeumt.");`
einfügen:

```csharp
            if (StorageLock.Run(() => File.Exists(ActivePath))) EnsureInitialized();
```

c) Direkt nach der Zeile `foreach (var line in lines.Value!) keep.Add(Key(line.Id, line.Version));` einfügen:

```csharp
            if (keepPrevious)
            {
                var kept = ReadPreviousLines();
                if (kept.IsOK()) foreach (var line in kept.Value!) keep.Add(Key(line.Id, line.Version));
            }
```

### 8. `Rollback` hinzufügen

Füge direkt **vor** dem Dokumentationskommentar der Methode `Reconcile` (er beginnt mit `/// Beim Einbinden und nach dem Wechsel`) ein:

```csharp
    /// <summary>
    /// P4a: Macht den Stand aus previous2 wieder aktiv (genau ein frueherer Stand). Geprueft wird wie beim Aktivieren (Signatur,
    /// Manifesthash, min-kernel, Regeln ueber Paketgrenzen), aber ohne Rueckstufungsverbot: previous2 schreibt nur
    /// <see cref="Activate"/>, es nennt also nur Staende, die hier schon aktiv waren. Funktioniert auch, wenn active2 fehlt.
    /// </summary>
    public ResultErr Rollback(CancellationToken cancellation)
    {
        if (trust == null) return NoTrust();
        if (!keepPrevious) return ResultErr.CreateFailure(ResultCode.Failure, "Rollback ist in diesem Bestand nicht eingeschaltet.");
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try { return RollbackBegun(cancellation); }
        catch (OperationCanceledException) { return ResultErr.CreateFailure(ResultCode.Failure, "Rollback abgebrochen; der bisherige Bestand gilt."); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Rollback gescheitert; der bisherige Bestand gilt: " + exception.Message);
        }
        finally { End(); }
    }

    private ResultErr RollbackBegun(CancellationToken cancellation)
    {
        using var writer = BeginWrite();
        Step("active2 abschliessen");
        StorageLock.Run(() =>
        {
            PackageStore.RestorePendingStorageLocked(ActivePath, true);
            PackageStore.RestorePendingStorageLocked(PreviousPath, true);
        });
        var target = ReadPreviousLines();
        if (!target.IsOK()) return target.Status;
        byte[] text = Format(target.Value!);
        var current = ReadLines();
        if (current.IsOK() && Format(current.Value!).AsSpan().SequenceEqual(text))
            return ResultErr.CreateFailure(ResultCode.Failure, NoPreviousMessage);
        var manifests = new PackageManifest2[target.Value!.Length];
        long total = 0;
        for (int index = 0; index < manifests.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = target.Value[index];
            var loaded = Load(VersionDirectory(line.Id, line.Version), line.Id, line.Version, line.Sha256, ref total);
            if (!loaded.IsOK())
                return ResultErr.CreateFailure(ResultCode.Failure, "Frueherer Paketstand ist nicht mehr vollstaendig: " + loaded.Status.Message);
            var supported = RequireKernel(loaded.Value!);
            if (!supported.IsOK()) return supported;
            manifests[index] = loaded.Value!;
        }
        string? conflict = CheckSet(manifests);
        if (conflict != null) return ResultErr.CreateFailure(ResultCode.Failure, conflict);
        Step("active2 ersetzen");
        StorageLock.Run(() => PackageStore.ReplaceFileStorageLocked(ActivePath, text, MoveStorageLocked, textLine: true));
        // Ab hier gilt der fruehere Stand. Bleibt previous2 liegen, gleicht es active2 und zaehlt als "kein frueherer Stand".
        try
        {
            Step("previous2 entfernen");
            StorageLock.Run(() => File.Delete(PreviousPath));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { /* siehe Kommentar darueber */ }
        return ResultErr.CreateSuccess();
    }
```

### 9. Im Kernel einschalten

In `ProjektZeh/Kernel.cs` ersetze die Zeile

```csharp
        packageStore2 = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites);
```

durch

```csharp
        packageStore2 = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites, keepPrevious: true);
```

### 10. Vorhandene Tests anpassen (`ProjektZeh.Tests/PackageStore2Tests.cs`)

a) Hilfsmethode `Store`: ersetze die zwei Zeilen

```csharp
    private PackageStore2 Store(string? root = null, UpdateVersion? kernel = null, Action<string>? step = null) =>
        new(root ?? Root, Trust, kernel ?? Kernel) { FileStep = step };
```

durch

```csharp
    private PackageStore2 Store(string? root = null, UpdateVersion? kernel = null, Action<string>? step = null, bool keep = false) =>
        new(root ?? Root, Trust, kernel ?? Kernel, null, keep) { FileStep = step };
```

b) Test `HalfReplacedActiveFileIsReadLikeRestore`: Die Zeile `Assert.AreEqual("", Describe(Store()));` steht zweimal in der Datei. Ändere **nur** die,
die direkt auf die Zeile `File.WriteAllText(active + ".new", r2[..^1]);` folgt (die andere steht im Test
`MissingActiveIsEmptyAndWithoutTrustEverythingIsLocked` und bleibt). Ersetze sie durch

```csharp
        // P4a: Der Bestand war schon aktiv (Marker), also ist ein fehlendes active2 ein Fehler und kein leerer Bestand.
        var lost = Store().ReadActive();
        Assert.IsFalse(lost.IsOK());
        StringAssert.Contains(lost.Status.Message, "obwohl der Bestand eingerichtet ist");
```

c) Hilfsmethode `CrashAfterEveryStep`:

- Signatur: hänge den Parameter `bool keep = false` hinten an.
- Ersetze in ihrem Rumpf **jeden** der fünf Aufrufe `Store(baseline)`, `Store(live, step: _ =>`, `Store(live)`, `Store(snapshot)` (kommt zweimal
  vor: `rebooted` und `retry`) so, dass zusätzlich `keep: keep` übergeben wird. Beispiel: `Store(baseline, keep: keep)`,
  `Store(live, step: _ => { … }, keep: keep)`.
- Ersetze die zwei Zeilen

```csharp
            CollectionAssert.AreEqual(active.Select(package => package.Manifest.Id + "/" + package.Manifest.Version).Order(StringComparer.Ordinal).ToArray(),
                VersionDirectories(snapshot), $"Schritt {crashAt}: nur aktive Versionen nach Reconcile");
```

durch

```csharp
            CollectionAssert.AreEqual(KeptVersions(snapshot), VersionDirectories(snapshot), $"Schritt {crashAt}: nur aktive und gemerkte Versionen nach Reconcile");
```

d) Füge direkt hinter der Hilfsmethode `VersionDirectories` ein:

```csharp
    // P4a: Versionen, die Reconcile behalten muss: alle aus active2 und, falls vorhanden, aus previous2.
    private static string[] KeptVersions(string root)
    {
        var kept = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string name in new[] { "active2", "previous2" })
        {
            string path = Path.Combine(root, "v2", name);
            if (!File.Exists(path)) continue;
            foreach (string line in File.ReadAllLines(path))
                if (line.StartsWith("package=", StringComparison.Ordinal))
                {
                    string[] parts = line["package=".Length..].Split(' ');
                    kept.Add(parts[0] + "/" + parts[1]);
                }
        }
        return [.. kept];
    }

    private string PreviousFile => Path.Combine(Root, "v2", "previous2");
```

### 11. Neue Tests (`ProjektZeh.Tests/PackageStore2Tests.cs`)

Füge sie am Ende der Klasse ein, vor der letzten schließenden Klammer. Jeder Test trägt `[TestMethod]`. Vorhandene Helfer: `Store(keep: true)`,
`Install(store, …)`, `Describe(store)`, `Describe(pkg…)`, `Entry(pkg)`, `VersionDirectories(Root)`, `ManifestBytes(pkg)`, die Pakete `MuslR1`,
`MuslR2`, `Hello` (`Hello` hängt von `musl>=1.2.5-r1` ab).

| Nr. | Name | Ablauf | Erwartung |
| --- | --- | --- | --- |
| 1 | `RollbackRestoresPreviousSetAndKeepsItsVersions` | `store = Store(keep: true)`; `Install(store, MuslR1)`; `Install(store, MuslR2, Hello)`; `store.Reconcile()` | `Reconcile` ok; `VersionDirectories(Root)` gleich `{ "hello/1.0.0-r1", "musl/1.2.5-r1", "musl/1.2.5-r2" }`; `File.ReadAllText(PreviousFile)` gleich `"zehos-active 2\n" + $"package=musl 1.2.5-r1 requested {PackageTrust.Sha256Hex(ManifestBytes(MuslR1))}\n" + "end\n"` |
| | (weiter) | `store.Rollback(CancellationToken.None)` | ok; `Describe(store)` gleich `Describe(MuslR1)`; `File.Exists(PreviousFile)` falsch |
| | (weiter) | `store.Reconcile()` | ok; `VersionDirectories(Root)` gleich `{ "musl/1.2.5-r1" }` |
| | (weiter) | `store.Rollback(CancellationToken.None)` | nicht ok; `Message` gleich `PackageStore2.NoPreviousMessage` |
| 2 | `FirstActivationWritesNoPreviousState` | `store = Store(keep: true)`; `Install(store, MuslR1)` | `File.Exists(PreviousFile)` falsch; `store.Rollback(…)` nicht ok mit `NoPreviousMessage`; `Describe(store)` gleich `Describe(MuslR1)` |
| 3 | `ActivatingTheSameSetKeepsPreviousState` | `Store(keep: true)`; `Install(MuslR1)`; `Install(MuslR2)`; Text von `PreviousFile` merken; `store.Activate([Entry(MuslR2)], CancellationToken.None)` | `Activate` ok; Text von `PreviousFile` unverändert |
| 4 | `RollbackFailsWhenPreviousVersionChangedAndChangesNothing` | `Store(keep: true)`; `Install(MuslR1)`; `Install(MuslR2)`; an die Datei `Path.Combine(Root, "v2", "musl", "1.2.5-r1", "manifest")` ein Byte `(byte)'x'` anhängen (`File.AppendAllText(pfad, "x")`); `store.Rollback(…)` | nicht ok; `Message` beginnt mit `Frueherer Paketstand ist nicht mehr vollstaendig: ` und enthält `Paketsignatur ungueltig`; `Describe(store)` gleich `Describe(MuslR2)`; `File.Exists(PreviousFile)` wahr |
| 5 | `RollbackRepairsLostActiveFile` | `Store(keep: true)`; `Install(MuslR1)`; `Install(MuslR2)`; `File.Delete(Path.Combine(Root, "v2", "active2"))` | `store.ReadActive()` nicht ok, `Status.Message` enthält `obwohl der Bestand eingerichtet ist`; `store.Reconcile()` nicht ok; `VersionDirectories(Root)` enthält weiter `musl/1.2.5-r1` und `musl/1.2.5-r2` |
| | (weiter) | `store.Rollback(…)` | ok; `Describe(store)` gleich `Describe(MuslR1)` |
| 6 | `WithoutKeepPreviousNothingIsRemembered` | `store = Store()`; `Install(MuslR1)`; `Install(MuslR2)` | `File.Exists(PreviousFile)` falsch; `store.Rollback(…)` nicht ok, `Message` gleich `Rollback ist in diesem Bestand nicht eingeschaltet.` |
| 7 | `MarkerIsWrittenOnFirstActivationAndRestoredByReconcile` | `store = Store()`; vor `Install`: Datei `Path.Combine(Root, "v2", "initialized2")` existiert nicht; `Install(store, MuslR1)` | `File.ReadAllText(marker)` gleich `"zehos-initialized 2\n"` |
| | (weiter) | `File.Delete(marker)`; `Store().Reconcile()` | ok; Marker existiert wieder mit demselben Text |
| 8 | `UnreadablePreviousFileIsIgnoredByReconcile` | `Store(keep: true)`; `Install(MuslR1)`; `Install(MuslR2)`; `File.WriteAllText(PreviousFile, "kaputt\n")`; `Store(keep: true).Reconcile()` | ok; `VersionDirectories(Root)` gleich `{ "musl/1.2.5-r2" }`; `Store(keep: true).Rollback(…)` nicht ok, `Message` beginnt mit `previous2 ist beschaedigt: ` |
| 9 | `CrashDuringActivateWithPreviousKeepsOldOrNewSet` | `CrashAfterEveryStep(prepare: store => Install(store, MuslR1), operation: store => Install(store, MuslR2, Hello), oldSet: Describe(MuslR1), newSet: Describe(MuslR2, Hello), minimumSteps: 15, keep: true)` | der Helfer prüft selbst |
| 10 | `CrashDuringRollbackKeepsOldOrNewSet` | `CrashAfterEveryStep(prepare: …, operation: …, oldSet: Describe(MuslR2, Hello), newSet: Describe(MuslR1), minimumSteps: 5, keep: true)` mit `prepare` und `operation` wie unten | der Helfer prüft selbst |

Zu Test 10, wörtlich:

```csharp
            prepare: store => { Install(store, MuslR1); Install(store, MuslR2, Hello); },
            operation: store =>
            {
                // Nach einem Abbruch hinter dem Wechsel gleicht previous2 schon active2; die Wiederholung meldet dann "kein frueherer Stand".
                var rolled = store.Rollback(CancellationToken.None);
                Assert.IsTrue(rolled.IsOK() || rolled.Message == PackageStore2.NoPreviousMessage, rolled.Message);
            },
```

### 12. Doku (`docs/PACKAGE_FORMAT.md`, Abschnitt `### Bestand`)

a) Füge direkt nach dem Listenpunkt, der mit `- **Aufräumen** (` beginnt, einen neuen Listenpunkt ein:

```markdown
- **Früherer Stand** (`previous2`, nur im Kernel eingeschaltet): Vor jedem Wechsel, der den aktiven Stand ändert, schreibt `Activate` den bisherigen Stand im Format von `active2` nach `previous2` (genau ein früherer Stand; beim ersten Aktivieren keiner). `Reconcile` behält die dort genannten Versionen; ein unlesbares `previous2` wird ignoriert. `Rollback` prüft die Menge aus `previous2` wie beim Aktivieren, aber ohne Rückstufungsverbot, ersetzt `active2` und löscht `previous2`. Es gibt danach keinen weiteren früheren Stand. `Rollback` geht nur auf einen Stand, der auf diesem Gerät schon aktiv war.
```

b) Im Listenpunkt, der mit `- **Lesen** (` beginnt, ersetze den Satz `Fehlt `active2`, ist der Bestand leer.` durch
`Fehlt `active2` und auch der Marker `initialized2`, ist der Bestand leer; fehlt `active2`, obwohl der Marker existiert, ist das ein Fehler.`

c) Im Listenpunkt, der mit `- **Grenzen:**` beginnt, ersetze den Text vom Anfang bis einschließlich `später etwa über einen Marker „v2 eingerichtet“.`
durch:

```markdown
- **Grenzen:** Der Marker `initialized2` (Inhalt `zehos-initialized 2`) entsteht beim ersten Aktivieren und wird von `Reconcile` nachgeschrieben, solange `active2` existiert. Fehlen `active2` samt `.old` und `.new` **und** der Marker, ist der Bestand leer und das Aufräumen löscht alle Versionen. Bestände aus der Zeit vor dem Marker bekommen ihn beim nächsten Einbinden.
```

Der Rest dieses Listenpunkts (ab `Ob `depends` und `provides``) bleibt.

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageStore2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Erwartet: alle Tests grün, darunter die zehn neuen; keine Warnung. Schlägt ein Test fehl, der hier nicht genannt ist (etwa in
`PackageService2Tests`, `PackageIndex2Tests` oder `PackageUsageTests`): anhalten und melden. Diese Tests bauen den Bestand ohne `keepPrevious` und
dürfen sich nicht ändern.

Gastlauf (beim Clerk bestellen, Ergebnis im PR): Normalbau starten, `pkg install rechner` aus einem Testrepo, Neustart; `pkg list` zeigt das Paket
weiter. Kein Rollback im Gast; den prüft P4b.

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die vier erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Genau ein früherer Stand; ein zweites `Rollback` hintereinander gibt es nicht.
- Die Platzprüfung zählt den behaltenen Stand noch nicht mit (P2d).
- Der Dienst `PackageService2` kennt `Rollback` noch nicht (P4b); bis dahin hat die Funktion keinen Aufrufer außer den Tests.
- FAT32 garantiert keine atomaren Schritte; wie beim übrigen Bestand ist das kein Schutz bei Stromausfall mitten im Schreiben.
