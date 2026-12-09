# Arbeitspaket P0b: Parser für Paketformat 3

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel (viele kleine Eingriffe in einen strengen Parser mit Rangnummern) |
| Braucht | nichts im Code; die Festlegung [Paketformat 3](../specs/2026-12-09-paketformat-3.md) |
| Wird gebraucht von | P3, K3, L2c, L3a, L4d, S2 |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p0b-parser-format-3` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **nicht gebaut, nicht probeweise umgesetzt**; nur aus dem Code abgeleitet. Vorprüfung (nur gelesen) gegen `feature/paketmanager` @ `2a6b84d67`: alle Suchtexte und Namen stimmen |

## Ziel

`PackageManifest2.Parse` liest `zehos-package 2` unverändert und zusätzlich `zehos-package 3` mit den vier Zusätzen aus der Festlegung:
Kernelpaket, `start=`, drei neue Fähigkeiten, `packed=`-Zeilen. Der Paketbestand lehnt Kernelpakete und komprimierte Pakete sauber ab. Kein
anderer Block ändert danach den Parser.

**Nicht in diesem Paket** (eigenes Paket „P0c“, noch nicht geschnitten): die Abfrage `oldestBootableKernel` in `Activate` und das Überspringen
einzelner Manifeste mit unbekannter Kopfzeile (Festlegung, Abschnitt 8, Regeln 1 und 4), sowie die Werkzeuge `scripts/package2.py` und
`scripts/build-native-package.py` (Abschnitt 9).

## Vertrag (gilt wörtlich für alle Folgepakete)

Neue öffentliche Mitglieder von `PackageManifest2`:

```csharp
internal const string KernelRuntime = "zehos-kernel-v1";
internal const string KernelId = "zehos-kernel";
internal const string KernelPath = "boot/kernel.elf";

/// 2 oder 3 (Kopfzeile).
public int Format { get; }
/// true bei runtime=zehos-kernel-v1.
public bool IsKernel { get; }
/// null, "boot" oder "login".
public string? Start { get; }
public bool AllowsUserFiles { get; }
public bool AllowsSystem { get; }
public bool AllowsCompositor { get; }
/// packed-Zeilen in Manifestreihenfolge; leer, wenn keine.
public PackagePacked[] Packed { get; }
```

Neuer Typ in derselben Datei, neben `PackageLink`:

```csharp
/// <summary>packed-Zeile (Format 3): die Datei Path liegt auf dem Server komprimiert vor; Sha256 und Size beschreiben die uebertragene Datei.</summary>
internal sealed record PackagePacked(string Path, string Algorithm, long Size, string Sha256);
```

Fehlermeldungen des Parsers (Zusatz ` (Zeile n)` hängt der Parser bei Zeilenfehlern selbst an):

| Fall | Text |
| --- | --- |
| Zusatz in einem Manifest mit Kopf 2 (`start`, neue Fähigkeit, `packed`, Kernel-Laufzeit) | `Nur in Format 3 erlaubt.` |
| Format 3 ohne `min-kernel` | `Format 3 verlangt min-kernel.` |
| `start` mit anderem Wert | `Ungueltiger Start (boot oder login).` |
| `start` ohne `entry` | `start ist nur zusammen mit entry erlaubt.` |
| `files` und `userfiles` zusammen | `Faehigkeit files ist in userfiles enthalten.` |
| Fähigkeiten doppelt oder in falscher Reihenfolge | `Faehigkeiten doppelt oder nicht in der Reihenfolge net, storage, files, userfiles, system, compositor.` |
| `packed` fehlerhaft aufgebaut, anderer Algorithmus als `zstd`, Größe 0 | `Ungueltige packed-Zeile: <gekürzter Text>` |
| `packed` nicht sortiert oder doppelt | `packed-Zeilen sind nicht nach Pfad sortiert oder doppelt: <pfad>` |
| `packed` nennt keinen `exec`/`file`-Pfad | `packed-Zeile ohne passende Datei: <pfad>` |
| `packed` größer als die entpackte Datei | `Komprimierte Datei ist groesser als die entpackte: <pfad>` |
| Kernelpaket verletzt eine Regel aus Abschnitt 3 der Festlegung | `Kernelpaket: <regel>` mit `<regel>` aus der Tabelle in Schritt 6 |

Meldungen des Bestands:

| Fall | Text |
| --- | --- |
| `Stage` oder `Activate` mit Kernelpaket | `Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.` |
| `Stage` mit `packed`-Zeilen | `Komprimierte Pakete kann dieser Kernel noch nicht laden.` |

## Dateien

Erlaubt:

- `ProjektZeh/Packages/PackageManifest2.cs`
- `ProjektZeh/Packages/PackageStore2.cs` (zwei Prüfungen, Schritt 8)
- `ProjektZeh.Tests/PackageManifest3Tests.cs` (neu)
- `docs/PACKAGE_FORMAT.md`

## Vorprüfung

```bash
grep -c 'private const string Header = "zehos-package 2";' ProjektZeh/Packages/PackageManifest2.cs      # 1
grep -c '\["id", "version", "release", "runtime", "license", "name", "entry", "capability", "memory-mib", "min-kernel",' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'private const int RankLicense = 4, RankCapability = 7, RankDepends = 10, RankProvides = 11, RankContent = 12, RankLink = 13;' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'if (!NextLine(text, ref position, out var header) || !header.SequenceEqual(Header)) return Invalid("Unbekanntes Manifestformat.");' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'bool repeatable = lineRank is RankCapability or RankDepends or RankProvides or RankContent or RankLink;' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c '            case 8:' ProjektZeh/Packages/PackageManifest2.cs                                       # 1
grep -c '            case 9:' ProjektZeh/Packages/PackageManifest2.cs                                       # 1
grep -c '                return ReadLink(fields, value);' ProjektZeh/Packages/PackageManifest2.cs           # 1
grep -c 'return value.SequenceEqual(Runtime) ? null : "Nicht unterstuetztes Laufzeitprofil.";' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'int capability = value is "net" ? 0 : value is "storage" ? 1 : value is "files" ? 2 : -1;' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'if (fields.Files.Count == 0) return "Paket enthaelt keine Datei.";' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'internal sealed record PackageLink(string Path, string Target);' ProjektZeh/Packages/PackageManifest2.cs   # 1
grep -c 'var supported = RequireKernel(manifest);' ProjektZeh/Packages/PackageStore2.cs                    # 1
grep -c 'var supported = RequireKernel(loaded.Value!);' ProjektZeh/Packages/PackageStore2.cs               # 2 (Stand 2a6b84d67, P4a drin: StageBegun ruft es mit manifest, ActivateBegun und Rollback mit loaded.Value!; nur die Stelle in ActivateBegun aendern, PackageStore2.cs Z. 314)
ls ProjektZeh.Tests/PackageManifest3Tests.cs 2>/dev/null | wc -l                                           # 0
```

## Schritte

Schritte 1 bis 7 in `ProjektZeh/Packages/PackageManifest2.cs`.

### 1. Typ und Konstanten

a) Direkt nach der Zeile `internal sealed record PackageLink(string Path, string Target);` den Typ `PackagePacked` aus dem Vertrag einfügen
(mit seinem Kommentar, davor eine Leerzeile).

b) Ersetze `private const string Header = "zehos-package 2";` durch

```csharp
    private const string Header = "zehos-package 2";
    private const string Header3 = "zehos-package 3";
    internal const string KernelRuntime = "zehos-kernel-v1";
    internal const string KernelId = "zehos-kernel";
    internal const string KernelPath = "boot/kernel.elf";
    internal const int MaximumPacked = 4096;
```

c) Ersetze die drei Zeilen mit `Keys` und den Rangkonstanten durch

```csharp
    private static readonly string[] Keys =
        ["id", "version", "release", "runtime", "license", "name", "entry", "start", "capability", "memory-mib", "min-kernel",
         "depends", "provides", "exec", "link", "packed"];
    private const int RankLicense = 4, RankStart = 7, RankCapability = 8, RankMemory = 9, RankMinKernel = 10, RankDepends = 11,
        RankProvides = 12, RankContent = 13, RankLink = 14, RankPacked = 15;
```

### 2. Eigenschaften und Konstruktor

a) Direkt nach der Zeile `public bool AllowsFiles { get; }` einfügen:

```csharp
    public bool AllowsUserFiles { get; }
    public bool AllowsSystem { get; }
    public bool AllowsCompositor { get; }
    /// <summary>2 oder 3 (Kopfzeile).</summary>
    public int Format { get; }
    /// <summary>true bei runtime=zehos-kernel-v1 (Format 3): nur das Kernelupdate verarbeitet solche Pakete.</summary>
    public bool IsKernel { get; }
    /// <summary>Dienstkennzeichen (Format 3): null, "boot" oder "login".</summary>
    public string? Start { get; }
    /// <summary>packed-Zeilen (Format 3) in Manifestreihenfolge.</summary>
    public PackagePacked[] Packed { get; }
```

b) Im Konstruktor direkt nach `AllowsFiles = fields.AllowsFiles;` einfügen:

```csharp
        AllowsUserFiles = fields.AllowsUserFiles;
        AllowsSystem = fields.AllowsSystem;
        AllowsCompositor = fields.AllowsCompositor;
        Format = fields.Format;
        IsKernel = fields.Kernel;
        Start = fields.Start;
        Packed = [.. fields.Packed];
```

c) In der Klasse `Fields` direkt nach `public bool AllowsNetwork, AllowsStorage, AllowsFiles;` einfügen:

```csharp
        public bool AllowsUserFiles, AllowsSystem, AllowsCompositor, Kernel;
        public int Format = 2;
        public string? Start;
        public readonly List<PackagePacked> Packed = [];
```

### 3. Kopfzeile

Ersetze in `Parse` die Zeilen

```csharp
        if (!NextLine(text, ref position, out var header) || !header.SequenceEqual(Header)) return Invalid("Unbekanntes Manifestformat.");
        var fields = new Fields();
```

durch

```csharp
        if (!NextLine(text, ref position, out var header) || !(header.SequenceEqual(Header) || header.SequenceEqual(Header3)))
            return Invalid("Unbekanntes Manifestformat.");
        var fields = new Fields { Format = header.SequenceEqual(Header3) ? 3 : 2 };
```

### 4. Rangprüfung

Ersetze die Zeile mit `bool repeatable = …` durch

```csharp
            bool repeatable = lineRank is RankCapability or RankDepends or RankProvides or RankContent or RankLink or RankPacked;
```

### 5. `ReadField`

a) Ersetze die Zeile `return value.SequenceEqual(Runtime) ? null : "Nicht unterstuetztes Laufzeitprofil.";` durch

```csharp
                if (value.SequenceEqual(Runtime)) return null;
                if (!value.SequenceEqual(KernelRuntime)) return "Nicht unterstuetztes Laufzeitprofil.";
                if (fields.Format < 3) return "Nur in Format 3 erlaubt.";
                fields.Kernel = true;
                return null;
```

b) Direkt **vor** `case RankCapability:` einfügen:

```csharp
            case RankStart:
                if (fields.Format < 3) return "Nur in Format 3 erlaubt.";
                if (value is not ("boot" or "login")) return "Ungueltiger Start (boot oder login).";
                fields.Start = value.ToString();
                return null;
```

c) Ersetze `case 8:` durch `case RankMemory:` und `case 9:` durch `case RankMinKernel:`.

d) Ersetze die zwei Zeilen

```csharp
            default:
                return ReadLink(fields, value);
```

durch

```csharp
            case RankLink:
                return ReadLink(fields, value);
            default:
                return ReadPacked(fields, value);
```

### 6. Fähigkeiten, Inhalt, `packed`, Gesamtprüfung

a) Ersetze den **ganzen Rumpf** von `ReadCapability` durch

```csharp
        int capability = value is "net" ? 0 : value is "storage" ? 1 : value is "files" ? 2
            : value is "userfiles" ? 3 : value is "system" ? 4 : value is "compositor" ? 5 : -1;
        if (capability < 0) return "Unbekannte Faehigkeit: " + Quote(value);
        if (capability >= 3 && fields.Format < 3) return "Nur in Format 3 erlaubt.";
        // Feste Reihenfolge; eine Wiederholung ist damit ebenfalls ausgeschlossen.
        if (capability <= fields.LastCapability)
            return "Faehigkeiten doppelt oder nicht in der Reihenfolge net, storage, files, userfiles, system, compositor.";
        fields.LastCapability = capability;
        switch (capability)
        {
            case 0: fields.AllowsNetwork = true; break;
            case 1: fields.AllowsStorage = true; break;
            case 2: fields.AllowsFiles = true; break;
            case 3: fields.AllowsUserFiles = true; break;
            case 4: fields.AllowsSystem = true; break;
            default: fields.AllowsCompositor = true; break;
        }
        return fields.AllowsFiles && fields.AllowsUserFiles ? "Faehigkeit files ist in userfiles enthalten." : null;
```

Hinweis: Nach Vorprüfung erwartet **kein** Test den alten Text `…Reihenfolge net, storage, files.` (`grep -n 'Reihenfolge net, storage, files' ProjektZeh.Tests/*.cs`
ist leer); eine Teständerung entfällt. Findet der Befehl doch etwas, ersetze den erwarteten Text im Test und nenne die Stelle im PR.

b) In `ReadContent` ersetze in der Bedingung den Teil `|| !IsValidPath(path))` durch
`|| !(fields.Kernel ? path.SequenceEqual(KernelPath) : IsValidPath(path)))`.

c) Füge direkt **nach** der Methode `ReadLink` (nach ihrer schließenden Klammer) ein:

```csharp
    // Format 3: "packed=zstd <sha256> <bytes> <pfad>". Ob der Pfad eine Datei des Manifests nennt, prueft CheckWhole.
    private static string? ReadPacked(Fields fields, ReadOnlySpan<char> value)
    {
        if (fields.Format < 3) return "Nur in Format 3 erlaubt.";
        const string prefix = "zstd ";
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return "Ungueltige packed-Zeile: " + Quote(value);
        var rest = value[prefix.Length..];
        int first = rest.IndexOf(' ');
        int second = first < 0 ? -1 : rest[(first + 1)..].IndexOf(' ');
        if (second < 0) return "Ungueltige packed-Zeile: " + Quote(value);
        second += first + 1;
        var hash = rest[..first];
        var path = rest[(second + 1)..];
        if (hash.Length != 64 || !IsLowerHex(hash) || !TryParseSize(rest[(first + 1)..second], out long size) || size < 1 || !IsValidPath(path))
            return "Ungueltige packed-Zeile: " + Quote(value);
        if (fields.Packed.Count == MaximumPacked) return "Mehr als 4096 packed-Zeilen.";
        if (fields.Packed.Count > 0 && fields.Packed[^1].Path.AsSpan().SequenceCompareTo(path) >= 0)
            return "packed-Zeilen sind nicht nach Pfad sortiert oder doppelt: " + Quote(path);
        fields.Packed.Add(new PackagePacked(path.ToString(), "zstd", size, hash.ToString()));
        return null;
    }
```

d) In `CheckWhole` direkt **nach** der Zeile `if (fields.Files.Count == 0) return "Paket enthaelt keine Datei.";` einfügen:

```csharp
        if (fields.Format >= 3 && fields.MinimumKernel == null) return "Format 3 verlangt min-kernel.";
        if (fields.Start != null && fields.Entry == null) return "start ist nur zusammen mit entry erlaubt.";
        foreach (var packed in fields.Packed)
        {
            var file = fields.Files.Find(candidate => candidate.Path == packed.Path);
            if (file == null) return "packed-Zeile ohne passende Datei: " + Quote(packed.Path);
            if (packed.Size > file.Size) return "Komprimierte Datei ist groesser als die entpackte: " + Quote(packed.Path);
        }
        if (fields.Kernel)
        {
            string? rule = fields.Id != KernelId ? "Kennung muss zehos-kernel sein."
                : fields.Name != null || fields.Entry != null || fields.Start != null ? "name, entry und start sind nicht erlaubt."
                : fields.LastCapability >= 0 ? "Faehigkeiten sind nicht erlaubt."
                : fields.MemoryMiB != null ? "memory-mib ist nicht erlaubt."
                : fields.Dependencies.Count > 0 || fields.Provides.Count > 0 ? "depends und provides sind nicht erlaubt."
                : fields.Links.Count > 0 || fields.Packed.Count > 0 ? "link und packed sind nicht erlaubt."
                : fields.Files.Count != 1 || fields.Files[0].Executable ? "genau eine file-Zeile boot/kernel.elf."
                : fields.Files[0].Size > ProjektZeh.Update.UpdateManifest.MaximumKernelBytes ? "Kernel ist groesser als 64 MiB."
                : null;
            if (rule != null) return "Kernelpaket: " + rule;
        }
```

Ist `PackageFile2` ein Typ ohne `Find`-fähige Liste (`fields.Files` ist `List<PackageFile2>`, dann geht `Find`), oder heißt die Größe nicht
`Size`: Deklaration von `PackageFile2` in derselben Datei nachsehen und die Namen angleichen; sonst anhalten und melden.

### 7. Dokumentationskommentar der Klasse

Im Kommentar über `internal sealed class PackageManifest2` den ersten Satz ergänzen: hinter `(native Pakete, Laufzeit linux-x64-v1)` einfügen
` und des Formats 3 (Zusaetze: Kernelpaket, start, weitere Faehigkeiten, packed; docs/superpowers/specs/2026-12-09-paketformat-3.md)`.

### 8. Bestand (`ProjektZeh/Packages/PackageStore2.cs`)

a) In `StageBegun` direkt **vor** der Zeile `var supported = RequireKernel(manifest);` (mit ihrem Kommentar davor) einfügen:

```csharp
        if (manifest.IsKernel)
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.");
        if (manifest.Packed.Length > 0)
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure, "Komprimierte Pakete kann dieser Kernel noch nicht laden.");
```

b) In `ActivateBegun` direkt **vor** der Zeile `var supported = RequireKernel(loaded.Value!);` einfügen:

```csharp
            if (loaded.Value!.IsKernel)
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.");
```

### 9. Tests (neue Datei `ProjektZeh.Tests/PackageManifest3Tests.cs`)

Lege die Datei an. Gerüst:

```csharp
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PackageManifest3Tests
{
    private const string H = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Head = "id=hello\nversion=1.2.3\nrelease=4\nruntime=linux-x64-v1\nlicense=MIT\n";

    private static PackageManifest2 Ok(string text)
    {
        var parsed = PackageManifest2.Parse(Encoding.UTF8.GetBytes(text));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        return parsed.Value!;
    }

    private static void Bad(string text, string expected)
    {
        var parsed = PackageManifest2.Parse(Encoding.UTF8.GetBytes(text));
        Assert.IsFalse(parsed.IsOK(), text);
        StringAssert.Contains(parsed.Status.Message, expected, text);
    }
}
```

Füge diese Testmethoden ein (jede mit `[TestMethod]`). `F` steht für `$"exec={H} 3 usr/bin/hello\n"`.

| Name | Eingabe (nach der Kopfzeile, vor `end\n`) | Erwartung |
| --- | --- | --- |
| `Format2StaysUnchanged` | Kopf 2: `Head + F` | `Format == 2`, `IsKernel == false`, `Start == null`, `Packed.Length == 0`, alle drei neuen `Allows…` falsch |
| `Format3NeedsMinKernel` | Kopf 3: `Head + F` | Fehler `Format 3 verlangt min-kernel.` |
| `Format3PlainPackage` | Kopf 3: `Head + "min-kernel=0.9.0\n" + F` | ok, `Format == 3` |
| `StartNeedsFormat3AndEntry` | Kopf 2: `Head + "name=Hallo\nentry=usr/bin/hello\nstart=boot\n" + F` | Fehler `Nur in Format 3 erlaubt.` |
| (weiter) | Kopf 3: `Head + "name=Hallo\nentry=usr/bin/hello\nstart=login\nmin-kernel=0.9.0\n" + F` | ok, `Start == "login"` |
| (weiter) | Kopf 3: `Head + "start=boot\nmin-kernel=0.9.0\n" + F` | Fehler `start ist nur zusammen mit entry erlaubt.` |
| (weiter) | Kopf 3: `Head + "name=Hallo\nentry=usr/bin/hello\nstart=immer\nmin-kernel=0.9.0\n" + F` | Fehler `Ungueltiger Start` |
| `NewCapabilitiesInOrder` | Kopf 3: `Head + "capability=net\ncapability=userfiles\ncapability=system\ncapability=compositor\nmin-kernel=0.9.0\n" + F` | ok; `AllowsNetwork`, `AllowsUserFiles`, `AllowsSystem`, `AllowsCompositor` wahr; `AllowsFiles` falsch |
| (weiter) | Kopf 3: `… "capability=system\ncapability=userfiles\n" …` | Fehler `Faehigkeiten doppelt oder nicht in der Reihenfolge` |
| (weiter) | Kopf 3: `… "capability=files\ncapability=userfiles\n" …` | Fehler `Faehigkeit files ist in userfiles enthalten.` |
| (weiter) | Kopf 2: `Head + "capability=system\n" + F` | Fehler `Nur in Format 3 erlaubt.` |
| `PackedLines` | Kopf 3: `Head + "min-kernel=0.9.0\n" + F + $"packed=zstd {H} 2 usr/bin/hello\n"` | ok; `Packed.Length == 1`, `Packed[0]` gleich `new PackagePacked("usr/bin/hello", "zstd", 2, H)` |
| (weiter) | wie eben mit Größe `4` | Fehler `Komprimierte Datei ist groesser als die entpackte` |
| (weiter) | wie eben mit Pfad `usr/bin/fehlt` | Fehler `packed-Zeile ohne passende Datei` |
| (weiter) | wie eben mit `packed=gzip …` | Fehler `Ungueltige packed-Zeile` |
| (weiter) | wie eben mit Größe `0` | Fehler `Ungueltige packed-Zeile` |
| (weiter) | zwei gleiche `packed`-Zeilen | Fehler `packed-Zeilen sind nicht nach Pfad sortiert oder doppelt` |
| (weiter) | Kopf 2 mit einer `packed`-Zeile | Fehler `Nur in Format 3 erlaubt.` |
| (weiter) | Kopf 3: `packed`-Zeile **vor** der `exec`-Zeile | Fehler `steht an falscher Stelle oder doppelt` |
| `KernelPackage` | Kopf 3: `"id=zehos-kernel\nversion=0.9.3\nrelease=1\nruntime=zehos-kernel-v1\nlicense=MIT\nmin-kernel=0.9.0\n" + $"file={H} 1000 boot/kernel.elf\n"` | ok; `IsKernel`, `Id == "zehos-kernel"`, `Files.Length == 1`, `Files[0].Path == "boot/kernel.elf"` |
| (weiter) | wie eben mit `id=hello` | Fehler `Kernelpaket: Kennung muss zehos-kernel sein.` |
| (weiter) | wie eben mit `exec=` statt `file=` | Fehler `Kernelpaket: genau eine file-Zeile boot/kernel.elf.` |
| (weiter) | wie eben mit Pfad `usr/bin/kernel` | Fehler `Ungueltige Dateizeile` |
| (weiter) | wie eben mit `capability=net\n` vor `min-kernel` | Fehler `Kernelpaket: Faehigkeiten sind nicht erlaubt.` |
| (weiter) | wie eben mit Größe `67108865` | Fehler `Kernelpaket: Kernel ist groesser als 64 MiB.` |
| (weiter) | Kopf 2 mit `runtime=zehos-kernel-v1` | Fehler `Nur in Format 3 erlaubt.` |
| (weiter) | gewöhnliches Paket (Kopf 3, `runtime=linux-x64-v1`) mit `file={H} 3 boot/kernel.elf` | Fehler `Ungueltige Dateizeile` |
| `UnknownHeaderIsRejected` | Kopf `zehos-package 4` | Fehler `Unbekanntes Manifestformat.` |

Jeder Fall wird als Text `"zehos-package <2|3>\n" + <Eingabe> + "end\n"` an `Ok` oder `Bad` gegeben.

Tests für den Bestand kommen in `ProjektZeh.Tests/PackageStore2Tests.cs` **nicht** in diesem Paket: Die Hilfsmethoden dort bauen nur
Format-2-Manifeste. Die zwei Prüfungen aus Schritt 8 bekommen ihre Tests mit P3 (komprimiert) und K3 (Kernel); im PR als offen nennen.

### 10. Doku (`docs/PACKAGE_FORMAT.md`)

Füge direkt **vor** der Überschrift `### Katalog` einen neuen Abschnitt ein:

```markdown
### Format 3 (Zusätze)

Seit P0b liest der Parser neben `zehos-package 2` auch `zehos-package 3`. Format 3 ist Format 2 mit vier Zusätzen: Kernelpaket (`runtime=zehos-kernel-v1`), Dienstkennzeichen (`start=boot|login`), die Fähigkeiten `userfiles`, `system`, `compositor` und komprimierte Dateien (`packed=zstd …`). Ein Manifest im Format 3 muss `min-kernel` tragen; ein Paket ohne Zusatz bleibt Format 2. Die vollständige Festlegung steht in [specs/2026-12-09-paketformat-3.md](superpowers/specs/2026-12-09-paketformat-3.md).

Stand der Umsetzung: Der Parser liest alle Zusätze. Der Bestand lehnt Kernelpakete ab („Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.“) und lädt noch keine komprimierten Pakete („Komprimierte Pakete kann dieser Kernel noch nicht laden.“). `start` und die neuen Fähigkeiten haben noch keine Wirkung.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageManifest3Tests|FullyQualifiedName~PackageManifest2Tests|FullyQualifiedName~PackageStore2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Alle vorhandenen Tests in `PackageManifest2Tests` müssen grün bleiben; dort ist nichts zu ändern (Schritt 6a: kein Test erwartet den alten Meldungstext).

Gastlauf (beim Clerk bestellen): `pkg update`, `pkg install rechner`, Start des Pakets wie vorher (Regressionsprobe).

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die erlaubten Dateien zeigt (dazu höchstens eine Testdatei, falls der Befehl aus Schritt 6a doch einen Treffer liefert),
- der PR gegen `feature/paketmanager` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Regeln 1 und 4 aus Abschnitt 8 der Festlegung (Schutz beim Rückfall) fehlen noch; bis dahin darf **kein** Format-3-Paket veröffentlicht werden.
- Die Werkzeuge schreiben noch kein Format 3.
- `start` und die neuen Fähigkeiten werden gelesen, aber nicht ausgewertet; ein Programm mit `userfiles`, `system` oder `compositor` startet
  wie ohne (die Startsperre aus Abschnitt 5 der Festlegung kommt mit dem ersten Block, der eine der Fähigkeiten umsetzt).
