# Arbeitspaket P2c: Kataloggrenzen messen (kein Umbau)

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | klein |
| Braucht | nichts |
| Wird gebraucht von | niemandem; liefert nur die Entscheidung, ob ein Umbau des Katalogs je nötig wird |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p2c-katalog-messen` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Der Plan sah vor, den Katalog „streamend zu parsen oder aufzuteilen“. Die Recherche zeigt, dass das heute nicht nötig ist: Der echte Katalog im
Branch `packages` hat **2570 Bytes** bei 16 Paketen; die Grenze liegt bei 4 MiB und 4096 Einträgen. Dieses Paket baut deshalb nichts um. Es
hält mit einem Test fest, wie viel Speicher und Zeit ein voller Katalog kostet, damit die Grenze begründet stehen bleibt.

Ein Umbau wird erst geplant, wenn der echte Katalog 1 MiB überschreitet. Diese Schwelle kommt in die Doku.

## Dateien

Erlaubt:

- `ProjektZeh.Tests/PackageCatalog2Tests.cs`
- `docs/PACKAGE_FORMAT.md`

Nicht anfassen: `ProjektZeh/Packages/PackageCatalog2.cs` und jeder andere Produktcode.

## Vorprüfung

```bash
grep -c 'internal const int MaximumBytes' ProjektZeh/Packages/PackageCatalog2.cs                  # 1
grep -c 'public static ResultObject<PackageCatalog2> Parse(byte\[\] bytes)' ProjektZeh/Packages/PackageCatalog2.cs   # 1
grep -c 'FullCatalogStaysWithinMeasuredBudget' ProjektZeh.Tests/PackageCatalog2Tests.cs           # 0
grep -c 'Ein Katalog mit 4 MiB braucht beim Parsen etwa 60 MiB Speicher' docs/PACKAGE_FORMAT.md   # 1
git show origin/packages:catalog2 | wc -c                                                          # eine Zahl; in den PR-Text
```

Gibt der zweite Befehl 0 aus, hat `Parse` eine andere Signatur: anhalten und melden.

## Schritte

### 1. Test (`ProjektZeh.Tests/PackageCatalog2Tests.cs`)

Füge am Ende der Testklasse, vor ihrer letzten schließenden Klammer, ein. Fehlende `using`-Zeilen (`System`, `System.Diagnostics`,
`System.Text`) bei den anderen `using`-Zeilen ergänzen.

```csharp
    // P2c: haelt fest, was ein Katalog an der Obergrenze kostet. Kein Leistungstest mit harter Zeitgrenze: Die Schranken sind grob,
    // damit der Test auf jedem Rechner stabil bleibt; die gemessenen Werte stehen in der Testausgabe.
    [TestMethod]
    public void FullCatalogStaysWithinMeasuredBudget()
    {
        var text = new StringBuilder("zehos-catalog 2\ngeneration=1\n");
        string hash = new string('a', 64);
        for (int index = 0; index < 4096; index++)
            text.Append("package=p").Append(index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)).Append(" 1.0.0-r1 ").Append(hash).Append(" 1048576\n");
        text.Append("end\n");
        byte[] bytes = Encoding.ASCII.GetBytes(text.ToString());
        Assert.IsTrue(bytes.Length <= PackageCatalog2.MaximumBytes, "Der Testkatalog muss unter der Grenze liegen.");

        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var parsed = PackageCatalog2.Parse(bytes);
        watch.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        Assert.AreEqual(4096, parsed.Value!.Entries.Length);
        Console.WriteLine($"P2c: Katalog {bytes.Length} Bytes, 4096 Eintraege: {allocated} Bytes allokiert, {watch.ElapsedMilliseconds} ms.");
        Assert.IsTrue(allocated < 64L * 1024 * 1024, $"Parsen allokiert {allocated} Bytes.");
        Assert.IsTrue(watch.ElapsedMilliseconds < 5000, $"Parsen dauert {watch.ElapsedMilliseconds} ms.");
    }
```

Schlägt der Test fehl, weil eine Zeile des Testkatalogs ungültig ist (etwa wegen der Paketkennung), **ändere nicht den Parser**. Sieh in
derselben Testdatei nach, wie die vorhandenen Tests eine gültige `package=`-Zeile bauen, und übernimm deren Form. Hilft das nicht: anhalten
und melden.

### 2. Messwert ablesen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~FullCatalogStaysWithinMeasuredBudget" --logger "console;verbosity=detailed"
```

Notiere die Zeile `P2c: Katalog … Bytes allokiert, … ms.` für den PR-Text und für Schritt 3.

### 3. Doku (`docs/PACKAGE_FORMAT.md`)

Füge direkt **nach** dem Listenpunkt, der mit `- **Signatur vor `Parse`:**` beginnt, einen neuen Listenpunkt ein. Setze für `<A>`, `<B>` und
`<C>` die Zahlen aus Schritt 2 und aus der Vorprüfung ein:

```markdown
- **Größe in der Praxis (P2c, Dezember 2026):** Der veröffentlichte Katalog hat <C> Bytes. Ein Katalog mit 4096 Einträgen ohne Abhängigkeiten (<A> Bytes) kostet auf dem Host <B> Bytes an Allokationen (Test `FullCatalogStaysWithinMeasuredBudget`). Die Grenzen bleiben; ein Umbau (streamendes Lesen oder Aufteilen) wird erst geplant, wenn der veröffentlichte Katalog 1 MiB überschreitet.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageCatalog2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
```

Kein nativer Bau und kein Gastlauf: Es ändert sich kein Produktcode.

## Fertig, wenn

- beide Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die zwei erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist, mit den drei Messwerten im Text.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Gemessen wird auf dem Entwicklungsrechner, nicht im Kernel; der Speicherbedarf im Gast kann abweichen.
- Der Testkatalog hat keine `depends`- und `provides`-Zeilen; ein Katalog mit vielen solchen Zeilen erreicht die 4 MiB mit weniger Paketen.
