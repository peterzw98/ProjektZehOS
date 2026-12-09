# Arbeitspaket P2a: Teilabruf (HTTP Range) in der Paketquelle

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | klein |
| Braucht | nichts |
| Wird gebraucht von | P2b |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p2a-http-range` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Eine Paketquelle kann eine Datei ab einem Versatz liefern. Über HTTPS geschieht das mit `Range: bytes=<n>-`, aus einem Verzeichnis durch
Vorspulen. Benutzt wird das erst in P2b; dieses Paket ändert kein sichtbares Verhalten.

## Vertrag (gilt wörtlich, auch für P2b)

```csharp
// ProjektZeh/Packages/PackageSource.cs
internal interface IPackageSource
{
    ResultObject<byte[]> Read(string path, int maximumBytes, CancellationToken cancellation);

    /// <summary>
    /// Kopiert die Bytes [offset, size) der Datei nach <paramref name="target"/>, ohne sie im Speicher zu sammeln. size ist immer
    /// die ganze Dateilaenge laut Manifest; offset ist die Zahl der Bytes, die das Ziel schon hat (0 = ganze Datei).
    /// </summary>
    ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation, long offset = 0);
}

// ProjektZeh/Update/HttpUpdateResponse.cs
/// Liest den Header der Antwort auf "Range: bytes=<offset>-" und prueft ihn. Der Body bleibt im Strom.
public static void ReadRangeHeader(Stream stream, long offset, long size)

// ProjektZeh/Network/CosmosNetworkService.cs
internal static T Download<T>(string text, byte[] roots, Func<Stream, T> read, CancellationToken token, long rangeStart = 0)
```

Regeln für `offset`:

| Fall | Ergebnis |
| --- | --- |
| `offset == 0` | Verhalten genau wie bisher (Status 200, ganze Datei) |
| `0 < offset < size` | kopiert genau `size - offset` Bytes |
| `offset < 0` oder `offset >= size` mit `offset != 0` | Fehler `InvalidArgument`, Text `<path>: Ungueltiger Versatz.`; nichts wird geschrieben |

`ReadRangeHeader` wirft `IOException` mit diesen Texten:

| Antwort des Servers | Text |
| --- | --- |
| Status 200 statt 206 | `Server liefert keine Teilabrufe (Status 200 statt 206).` |
| anderer Status als 206 | `HTTP-Download abgelehnt: <Statuszeile>` (404 weiter als `FileNotFoundException`) |
| `Content-Range` fehlt oder ist nicht genau `bytes <offset>-<size-1>/<size>` | `Content-Range passt nicht zur Anfrage.` |
| `Content-Length` ist nicht `size - offset` | `Laenge des Teilabrufs passt nicht.` |

## Dateien

Erlaubt:

- `ProjektZeh/Packages/PackageSource.cs`
- `ProjektZeh/Packages/CosmosHttpsPackageSource.cs`
- `ProjektZeh/Update/HttpUpdateResponse.cs`
- `ProjektZeh/Network/CosmosNetworkService.cs`
- `ProjektZeh.Tests/PackageService2Tests.cs` (nur die Klasse `CancelAfterFirstRead`, Schritt 5)
- `ProjektZeh.Tests/UpdateIoTests.cs`
- `ProjektZeh.Tests/PackageSourceTests.cs` (neue Datei, Schritt 7)
- `docs/PACKAGE_FORMAT.md`

Nicht anfassen: `PackageStore.cs`, `PackageStore2.cs` (beide rufen `Copy` ohne `offset` und bleiben so).

## Vorprüfung

```bash
grep -c 'ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation);' ProjektZeh/Packages/PackageSource.cs   # 1
grep -c 'public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation)' ProjektZeh/Packages/PackageSource.cs   # 1
grep -c 'public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation)' ProjektZeh/Packages/CosmosHttpsPackageSource.cs   # 1
grep -c 'public static long ReadLength(Stream stream, long maximumBytes)' ProjektZeh/Update/HttpUpdateResponse.cs   # 1
grep -c 'private static long ParseHeader(string header, long maximumBytes)' ProjektZeh/Update/HttpUpdateResponse.cs   # 1
grep -c 'return ParseHeader(header.ToString(), maximumBytes);' ProjektZeh/Update/HttpUpdateResponse.cs   # 1
grep -c 'internal static T Download<T>(string text, byte\[\] roots, Func<Stream, T> read, CancellationToken token)' ProjektZeh/Network/CosmosNetworkService.cs   # 1
grep -c 'private static T Exchange<T>(string text, byte\[\] roots, bool idleDeadline, Func<Stream, T> read, CancellationToken token)' ProjektZeh/Network/CosmosNetworkService.cs   # 1
grep -c 'Exchange(text, ' ProjektZeh/Network/CosmosNetworkService.cs   # 2
grep -c 'HTTP/1.0\\r\\nHost: {uri.Authority}\\r\\nConnection: close\\r\\n\\r\\n' ProjektZeh/Network/CosmosNetworkService.cs   # 1
grep -c 'public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation) => inner.Copy(path, size, target, cancellation);' ProjektZeh.Tests/PackageService2Tests.cs   # 1
grep -rc 'Range' ProjektZeh/Update/HttpUpdateResponse.cs   # 0
```

## Schritte

Die Codeblöcke wurden nicht gebaut. Meldet der Compiler einen Fehler in einem Block, behebe ihn so, dass der Vertrag erhalten bleibt, und nenne
die Stelle im PR.

### 1. Schnittstelle (`ProjektZeh/Packages/PackageSource.cs`)

Ersetze in `interface IPackageSource` die Dokumentationszeile über `Copy` und die Zeile `ResultErr Copy(…);` durch den Kommentar und die Signatur
aus dem Vertrag.

### 2. Verzeichnisquelle (`ProjektZeh/Packages/PackageSource.cs`, Klasse `DirectoryPackageSource`)

a) Signatur von `Copy`: hänge `, long offset = 0` an die Parameterliste.

b) Füge als **erste** Anweisung im Rumpf von `Copy` (vor `try`) ein:

```csharp
        if (offset != 0 && (offset < 0 || offset >= size)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, path + ": Ungueltiger Versatz.");
```

c) Ersetze im Rumpf den Ausdruck

```csharp
                return StorageLock.Run(() => stream.Length) == size ? CopyExactly(stream, path, size, target, cancellation)
```

durch

```csharp
                return StorageLock.Run(() => { stream.Seek(offset, SeekOrigin.Begin); return stream.Length; }) == size
                    ? CopyExactly(stream, path, size - offset, target, cancellation)
```

Die folgende Zeile (`: ResultErr.CreateFailure(ResultCode.InvalidArgument, path + ": Groesse passt nicht zum Manifest.");`) bleibt.

### 3. Antwortprüfung (`ProjektZeh/Update/HttpUpdateResponse.cs`)

a) Signatur von `ReadLength` ändern in:

```csharp
    public static long ReadLength(Stream stream, long maximumBytes, string expectedStatus = "200", string? expectedRange = null)
```

und darin die Zeile `return ParseHeader(header.ToString(), maximumBytes);` ersetzen durch
`return ParseHeader(header.ToString(), maximumBytes, expectedStatus, expectedRange);`.

b) Signatur von `ParseHeader` ändern in:

```csharp
    private static long ParseHeader(string header, long maximumBytes, string expectedStatus, string? expectedRange)
```

c) In `ParseHeader` die Bedingung `status[1] != "200"` ersetzen durch `status[1] != expectedStatus`.

d) Direkt **nach** der öffnenden Klammer des `if`-Blocks aus c) (also vor dem Kommentar `// 404 eigens`) einfügen:

```csharp
            if (expectedStatus == "206" && status.Length >= 2 && status[0] is ("HTTP/1.0" or "HTTP/1.1") && status[1] == "200")
                throw new IOException("Server liefert keine Teilabrufe (Status 200 statt 206).");
```

e) Direkt **nach** der Zeile `long size = -1;` einfügen: `string? range = null;`

f) Direkt **nach** der Zeile, die `HTTP-Inhaltscodierung wird nicht unterstuetzt.` wirft, einfügen:

```csharp
            if (name.Equals("Content-Range", StringComparison.OrdinalIgnoreCase)) range = value;
```

g) Direkt **vor** der Zeile `if (size == -1) throw new IOException("Content-Length fehlt.");` einfügen:

```csharp
        if (expectedRange != null && !string.Equals(range, expectedRange, StringComparison.Ordinal))
            throw new IOException("Content-Range passt nicht zur Anfrage.");
```

h) Direkt **nach** der Methode `ReadLength` (vor `private static long ParseHeader`) einfügen:

```csharp
    /// <summary>
    /// P2a: Header der Antwort auf "Range: bytes=offset-". Verlangt Status 206, genau den angefragten Bereich bis zum Dateiende und
    /// die passende Laenge; der Body (size - offset Bytes) bleibt im Strom.
    /// </summary>
    public static void ReadRangeHeader(Stream stream, long offset, long size)
    {
        if (offset <= 0 || offset >= size) throw new ArgumentOutOfRangeException(nameof(offset));
        long length = ReadLength(stream, size - offset, "206",
            "bytes " + offset.ToString(CultureInfo.InvariantCulture) + "-" + (size - 1).ToString(CultureInfo.InvariantCulture) + "/" + size.ToString(CultureInfo.InvariantCulture));
        if (length != size - offset) throw new IOException("Laenge des Teilabrufs passt nicht.");
    }

```

### 4. HTTPS-Quelle und Netz

a) `ProjektZeh/Network/CosmosNetworkService.cs`:

- Signatur von `Download<T>`: hänge `, long rangeStart = 0` an. Im Rumpf ersetze `return Exchange(text, roots, true, read, token);` durch
  `return Exchange(text, roots, true, read, token, rangeStart);`.
- Signatur von `Exchange<T>`: hänge `, long rangeStart = 0` an. (Der zweite Aufrufer `Fetch` bleibt unverändert und nutzt den Standardwert.)
- Ersetze die Zeile, die `byte[] request = …` bildet, durch:

```csharp
            // P2a: Teilabruf nur auf Wunsch; ohne Range bleibt die Anfrage Byte fuer Byte wie bisher.
            string range = rangeStart > 0 ? "Range: bytes=" + rangeStart.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-\r\n" : "";
            byte[] request = Encoding.ASCII.GetBytes($"GET {uri.PathAndQuery} HTTP/1.0\r\nHost: {uri.Authority}\r\n{range}Connection: close\r\n\r\n");
```

b) `ProjektZeh/Packages/CosmosHttpsPackageSource.cs`, Methode `Copy`:

- Signatur: hänge `, long offset = 0` an.
- Füge als **erste** Anweisung im Rumpf (vor `try`) dieselbe Prüfung wie in Schritt 2b ein.
- Ersetze die Zeile `if (HttpUpdateResponse.ReadLength(stream, size) != size) throw new IOException("Groesse passt nicht zum Manifest.");` durch:

```csharp
                if (offset == 0)
                {
                    if (HttpUpdateResponse.ReadLength(stream, size) != size) throw new IOException("Groesse passt nicht zum Manifest.");
                }
                else HttpUpdateResponse.ReadRangeHeader(stream, offset, size);
```

- Ersetze `for (long left = size; left > 0;)` durch `for (long left = size - offset; left > 0;)`.
- Ersetze `}, cancellation);` (das Ende des `Download`-Aufrufs) durch `}, cancellation, offset);`.

### 5. Test-Hilfsklasse anpassen (`ProjektZeh.Tests/PackageService2Tests.cs`)

Ersetze die Zeile

```csharp
        public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation) => inner.Copy(path, size, target, cancellation);
```

durch

```csharp
        public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation, long offset = 0) => inner.Copy(path, size, target, cancellation, offset);
```

### 6. Tests der Antwortprüfung (`ProjektZeh.Tests/UpdateIoTests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void Endpoint_RejectsRequestsAndInvalidPorts()` steht, ein:

```csharp
    [TestMethod]
    public void HttpRangeResponse_AcceptsOnlyTheRequestedTail()
    {
        static MemoryStream Response(string head, string body) => new(Encoding.ASCII.GetBytes(head + "\r\n\r\n" + body));

        var valid = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 3", "cde");
        HttpUpdateResponse.ReadRangeHeader(valid, 2, 5);
        Assert.AreEqual('c', valid.ReadByte(), "Der Body bleibt im Strom.");

        var full = Response("HTTP/1.1 200 OK\r\nContent-Length: 5", "abcde");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(full, 2, 5)).Message, "keine Teilabrufe");

        foreach (string head in new[]
        {
            "HTTP/1.1 206 Partial Content\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 1-4/5\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-3/5\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/6\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/*\r\nContent-Length: 3",
        })
            StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(Response(head, "cde"), 2, 5)).Message,
                "Content-Range passt nicht", head);

        var wrongLength = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 2", "cd");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(wrongLength, 2, 5)).Message, "Laenge des Teilabrufs");

        var missing = Response("HTTP/1.1 404 Not Found\r\nContent-Length: 0", "");
        Assert.ThrowsException<FileNotFoundException>(() => HttpUpdateResponse.ReadRangeHeader(missing, 2, 5));
        var rangeError = Response("HTTP/1.1 416 Range Not Satisfiable\r\nContent-Length: 0", "");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(rangeError, 2, 5)).Message, "HTTP-Download abgelehnt");

        Assert.ThrowsException<ArgumentOutOfRangeException>(() => HttpUpdateResponse.ReadRangeHeader(new MemoryStream(), 0, 5));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => HttpUpdateResponse.ReadRangeHeader(new MemoryStream(), 5, 5));

        // Ohne Range bleibt alles beim Alten: 206 ist dann ein Fehler.
        var unexpected = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 3", "cde");
        Assert.ThrowsException<IOException>(() => HttpUpdateResponse.Read(unexpected, 5));
    }

```

### 7. Test der Verzeichnisquelle (neue Datei `ProjektZeh.Tests/PackageSourceTests.cs`)

Lege die Datei neu an (das Testprojekt nimmt neue `.cs`-Dateien automatisch auf), mit genau diesem Inhalt:

```csharp
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PackageSourceTests
{
    private string work = "";

    [TestInitialize]
    public void Create() => work = Directory.CreateTempSubdirectory("zehos-source-").FullName;

    [TestCleanup]
    public void Delete() => Directory.Delete(work, true);

    [TestMethod]
    public void DirectorySourceCopiesFromOffset()
    {
        File.WriteAllBytes(Path.Combine(work, "blob"), [10, 11, 12, 13, 14]);
        var source = new DirectoryPackageSource(work);
        using var tail = new MemoryStream();
        Assert.IsTrue(source.Copy("blob", 5, tail, CancellationToken.None, 2).IsOK());
        CollectionAssert.AreEqual(new byte[] { 12, 13, 14 }, tail.ToArray());
        using var whole = new MemoryStream();
        Assert.IsTrue(source.Copy("blob", 5, whole, CancellationToken.None).IsOK());
        CollectionAssert.AreEqual(new byte[] { 10, 11, 12, 13, 14 }, whole.ToArray());
        foreach (long offset in new long[] { -1, 5, 6 })
        {
            using var none = new MemoryStream();
            var refused = source.Copy("blob", 5, none, CancellationToken.None, offset);
            Assert.AreEqual(ResultCode.InvalidArgument, refused.Code, offset.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("blob: Ungueltiger Versatz.", refused.Message);
            Assert.AreEqual(0, none.Length);
        }
        using var wrongSize = new MemoryStream();
        Assert.IsFalse(source.Copy("blob", 6, wrongSize, CancellationToken.None, 2).IsOK(), "Die Laenge der Datei muss weiter zum Manifest passen.");
    }
}
```

### 8. Doku (`docs/PACKAGE_FORMAT.md`)

Suche im Abschnitt `## Repository` den Satz, der `ohne Transfer-/Inhaltscodierung` enthält (genau eine Fundstelle:
`grep -c 'ohne Transfer-/Inhaltscodierung' docs/PACKAGE_FORMAT.md` gibt 1). Füge **nach** dem Absatz oder Listenpunkt, in dem er steht, einen
eigenen Absatz ein (davor und danach eine Leerzeile):

```markdown
Teilabrufe: Der Client kann eine Inhaltsdatei mit `Range: bytes=<n>-` ab einem Versatz anfordern (Wiederaufnahme, P2b). Er nimmt dann nur Status 206 mit `Content-Range: bytes <n>-<Länge-1>/<Länge>` und passender `Content-Length` an. Antwortet der Server mit 200, gilt das als „keine Teilabrufe“, und der Client lädt die Datei von vorn. Manifest, Signatur und Katalog werden immer ganz geladen.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~UpdateIoTests|FullyQualifiedName~PackageSourceTests|FullyQualifiedName~PackageService2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true
```

`CosmosNetworkService.cs` und `CosmosHttpsPackageSource.cs` sind nicht im Hostprojekt; ihre Änderungen prüft nur der native Bau.

Gastlauf (beim Clerk bestellen, Ergebnis im PR): `pkg update` und `pkg install rechner` gegen den vorhandenen Testserver müssen wie vorher
funktionieren (Regressionsprobe; der Teilabruf selbst wird erst mit P2b im Gast geprüft). Zusätzlich auf dem Baurechner, ohne Gast:

```bash
curl -s -o /dev/null -D - -H 'Range: bytes=100-' --http1.0 https://packages.pjoter.de/catalog2
```

Erwartet: erste Zeile `HTTP/1.0 206 Partial Content` oder `HTTP/1.1 206 Partial Content` und eine Zeile `Content-Range: bytes 100-…`. Kommt
`200`, liefert der Server hinter dem Proxy keine Teilabrufe: Ergebnis im PR nennen, **nicht** selbst am Server ändern (das klärt P1).

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die acht erlaubten Dateien zeigt,
- der PR gegen `feature/paketmanager` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Noch kein Aufrufer mit `offset > 0`; die Wiederaufnahme kommt mit P2b.
- Der Client spricht weiter HTTP/1.0 mit `Connection: close`.
