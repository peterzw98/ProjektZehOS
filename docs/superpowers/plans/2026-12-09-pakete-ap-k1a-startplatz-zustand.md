# Arbeitspaket K1a: Zustand der Startplätze, Slot-Option, Bootkonfiguration (reine Logik)

| | |
| --- | --- |
| Phase | [K Kernel als Paket](2026-12-09-pakete-stufen-phase-k-kernelupdate.md) |
| Modellstufe | klein |
| Braucht | nichts |
| Wird gebraucht von | K1b (Update schreibt in den inaktiven Platz), K1c (Installer), K2, K3 |
| Story-Branch | `feature/kernel-ab` |
| Paket-Branch | `task/k1a-startplatz-zustand` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Ziel

Drei kleine, plattformunabhängige Bausteine mit Hosttests. Sie ändern noch kein Verhalten des Systems; K1b und K1c benutzen sie.

1. `BootSlots`: liest und schreibt die Zustandsdatei der zwei Startplätze.
2. `BootOptions.Slot`: liest aus der Kernel-Kommandozeile, von welchem Platz der Kernel gestartet wurde.
3. `BootSlotConfig`: erzeugt den Text von `limine.conf` für zwei Plätze.

Entschieden (Peter, 9.12.2026): Die Plätze heißen `kernel-a` und `kernel-b`, im Menü „ZehOS (Platz A)“ und „ZehOS (Platz B)“.

## Vertrag Startplätze (gilt wörtlich für K1b, K1c, K2, K3)

Alle Pfade sind relativ zur Wurzel der Bootpartition (Legacy: `/data`, Root-Profil: `/boot/efi`).

| Datei | Inhalt |
| --- | --- |
| `boot/kernel-a.elf` | Kernel in Platz A |
| `boot/kernel-b.elf` | Kernel in Platz B |
| `boot/zehos-slots.txt` | Zustandsdatei, Format unten |
| `boot/limine/limine.conf` | Text aus `BootSlotConfig.Text(active)` |

Zustandsdatei: ASCII, Zeilenende `\n`, genau diese acht Zeilen in dieser Reihenfolge, höchstens 512 Bytes:

```text
zehos-slots 1
active=<a|b>
a=<Version|empty>
b=<Version|empty>
trial=<a|b|none>
tries=<0..9>
rejected=<Version|none>
end
```

| Feld | Bedeutung |
| --- | --- |
| `active` | Platz, den der Bootloader ohne Eingriff startet |
| `a`, `b` | ZehOS-Version (`Major.Minor.Patch`) des Kernels in diesem Platz, `empty` wenn dort kein Kernel liegt |
| `trial` | Platz, der gerade zur Probe gestartet wird (nach einem Update), sonst `none` |
| `tries` | verbleibende Startversuche für `trial`; kann nach dem letzten Abzug `0` sein; `0` bei `trial=none` |
| `rejected` | Version, die zuletzt verworfen wurde (Rückfall), sonst `none`; ein Update auf genau diese Version wird abgelehnt |

Gültigkeitsregeln (jede Verletzung macht die Datei ungültig):

- der Platz in `active` hat eine Version (nicht `empty`)
- steht in `trial` ein Platz, unterscheidet er sich von `active`, hat er eine Version und `tries` ist 0 bis 9; bei `trial=none` ist `tries=0`
- Versionen müssen `UpdateVersion.TryParse` bestehen

**Abweichung nach Lead1-Entscheidung (9.12.2026):** `trial` mit `tries=0` ist gültig. Der Loader zieht den Versuch vor dem Kernelstart ab; nach dem letzten Abzug muss der gestartete Kernel noch `good` markieren können. Bei `trial=none` bleibt `tries=0` vorgeschrieben.

Kernel-Kommandozeile: Jeder Menüeintrag übergibt `zehos.slot=a` beziehungsweise `zehos.slot=b`. Fehlt das Wort (ISO, alte Installation), ist
der Platz unbekannt.

`limine.conf` für `active = 'a'` (für `'b'` steht `default_entry: 2`), wörtlich, Zeilenende `\n`:

```text
timeout: 3
default_entry: 1

/ZehOS (Platz A)
    protocol: limine
    path: boot():/boot/kernel-a.elf
    cmdline: zehos.slot=a
    resolution: 1920x1080x32

/ZehOS (Platz B)
    protocol: limine
    path: boot():/boot/kernel-b.elf
    cmdline: zehos.slot=b
    resolution: 1920x1080x32
```

Signaturen:

```csharp
// ProjektZeh/Update/BootSlots.cs
internal sealed record BootSlots(char Active, string? VersionA, string? VersionB, char? Trial, int Tries, string? Rejected)
{
    internal const string StatePath = "boot/zehos-slots.txt";
    internal const int MaximumBytes = 512;
    internal const int MaximumTries = 9;
    public static string KernelPath(char slot);          // 'a' -> "boot/kernel-a.elf", 'b' -> "boot/kernel-b.elf"
    public static char Other(char slot);                 // 'a' -> 'b', 'b' -> 'a'
    public string? VersionOf(char slot);
    public BootSlots WithVersion(char slot, string? version);
    public byte[] Format();
    public static ResultObject<BootSlots> Parse(byte[] bytes);
}

// ProjektZeh/Update/BootSlotConfig.cs
internal static class BootSlotConfig
{
    internal const string ConfigPath = "boot/limine/limine.conf";
    public static byte[] Text(char active);
}

// ProjektZeh/Runtime/BootOptions.cs
public char? Slot { get; init; }                         // 'a', 'b' oder null
```

## Dateien

Erlaubt:

- `ProjektZeh/Update/BootSlots.cs` (neu)
- `ProjektZeh/Update/BootSlotConfig.cs` (neu)
- `ProjektZeh/Runtime/BootOptions.cs`
- `ProjektZeh.Tests/BootSlotsTests.cs` (neu)
- `ProjektZeh.Tests/BootOptionsTests.cs`
- `docs/handbuch/ENTWICKLUNG.md`

Das Testprojekt bindet `ProjektZeh/Update/*.cs` schon ein (außer `Cosmos*.cs`); neue Testdateien nimmt es automatisch auf. Keine Projektdatei ändern.

## Vorprüfung

```bash
ls ProjektZeh/Update/BootSlots.cs ProjektZeh/Update/BootSlotConfig.cs ProjektZeh.Tests/BootSlotsTests.cs 2>/dev/null | wc -l   # 0
grep -c 'internal readonly record struct BootOptions(int? Cpus, bool SmtOff)' ProjektZeh/Runtime/BootOptions.cs   # 1
grep -c 'private const string TlbTimeoutPrefix = "zehos.tlbtimeout=";' ProjektZeh/Runtime/BootOptions.cs          # 1
grep -c 'int? tlbTimeout = null;' ProjektZeh/Runtime/BootOptions.cs                                               # 1
grep -c 'return new BootOptions(cpus, smtOff) { LinuxSmpOff = linuxSmpOff, TlbTimeoutMs = tlbTimeout };' ProjektZeh/Runtime/BootOptions.cs   # 1
grep -c 'public int? TlbTimeoutMs { get; init; }' ProjektZeh/Runtime/BootOptions.cs                               # 1
grep -c 'Slot' ProjektZeh/Runtime/BootOptions.cs                                                                  # 0
grep -c 'Der Kernel liest die Limine-Kommandozeile' docs/handbuch/ENTWICKLUNG.md                                  # 1
```

## Schritte

### 1. `ProjektZeh/Update/BootSlots.cs` anlegen

Genau dieser Inhalt:

```csharp
using System;
using System.Globalization;
using System.Text;
using ProjektZeh.Shared;

namespace ProjektZeh.Update;

/// <summary>
/// K1: Zustand der zwei Kernel-Startplaetze (boot/zehos-slots.txt auf der Bootpartition). Reine Daten und strenges Lesen;
/// wer wann schreibt, regeln Update (K1b) und Installer (K1c).
/// </summary>
/// <param name="Active">Platz, den der Bootloader ohne Eingriff startet ('a' oder 'b').</param>
/// <param name="VersionA">ZehOS-Version in Platz A; null, wenn dort kein Kernel liegt.</param>
/// <param name="VersionB">ZehOS-Version in Platz B; null, wenn dort kein Kernel liegt.</param>
/// <param name="Trial">Platz, der nach einem Update zur Probe startet; null ohne Probe.</param>
/// <param name="Tries">Verbleibende Startversuche fuer <paramref name="Trial"/>; 0 ohne Probe oder nach dem letzten Abzug.</param>
/// <param name="Rejected">Zuletzt verworfene Version; null, wenn keine.</param>
internal sealed record BootSlots(char Active, string? VersionA, string? VersionB, char? Trial, int Tries, string? Rejected)
{
    internal const string StatePath = "boot/zehos-slots.txt";
    internal const int MaximumBytes = 512;
    internal const int MaximumTries = 9;
    private const string Header = "zehos-slots 1";

    public static string KernelPath(char slot) => slot == 'a' ? "boot/kernel-a.elf" : "boot/kernel-b.elf";

    public static char Other(char slot) => slot == 'a' ? 'b' : 'a';

    public string? VersionOf(char slot) => slot == 'a' ? VersionA : VersionB;

    public BootSlots WithVersion(char slot, string? version) => slot == 'a' ? this with { VersionA = version } : this with { VersionB = version };

    public byte[] Format() => Encoding.ASCII.GetBytes(
        Header + "\n" +
        "active=" + Active + "\n" +
        "a=" + (VersionA ?? "empty") + "\n" +
        "b=" + (VersionB ?? "empty") + "\n" +
        "trial=" + (Trial is { } trial ? trial.ToString() : "none") + "\n" +
        "tries=" + Tries.ToString(CultureInfo.InvariantCulture) + "\n" +
        "rejected=" + (Rejected ?? "none") + "\n" +
        "end\n");

    /// <summary>Liest die Datei streng: jede Abweichung vom Format oder von den Regeln ist ein Fehler, nie ein Standardwert.</summary>
    public static ResultObject<BootSlots> Parse(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaximumBytes) return Invalid("Groesse");
        foreach (byte value in bytes)
            if (value != '\n' && value is < 0x20 or > 0x7e) return Invalid("Zeichen");
        string[] lines = Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines.Length != 9 || lines[8].Length != 0 || lines[0] != Header || lines[7] != "end") return Invalid("Aufbau");
        if (!Field(lines[1], "active=", out string active) || !Field(lines[2], "a=", out string a) || !Field(lines[3], "b=", out string b) ||
            !Field(lines[4], "trial=", out string trial) || !Field(lines[5], "tries=", out string tries) ||
            !Field(lines[6], "rejected=", out string rejected)) return Invalid("Felder");
        if (active is not ("a" or "b")) return Invalid("active");
        if (!Version(a, "empty", out string? versionA) || !Version(b, "empty", out string? versionB)) return Invalid("Version");
        if (!Version(rejected, "none", out string? versionRejected)) return Invalid("rejected");
        if (trial is not ("a" or "b" or "none")) return Invalid("trial");
        if (tries.Length != 1 || tries[0] < '0' || tries[0] > '9') return Invalid("tries");
        int left = tries[0] - '0';
        char? trialSlot = trial == "none" ? null : trial[0];
        var slots = new BootSlots(active[0], versionA, versionB, trialSlot, left, versionRejected);
        if (slots.VersionOf(slots.Active) == null) return Invalid("aktiver Platz ist leer");
        if (trialSlot == slots.Active) return Invalid("trial darf nicht active sein");
        if (trialSlot is { } probe ? slots.VersionOf(probe) == null : left != 0) return Invalid("trial und tries passen nicht");
        return ResultObjectFactory.CreateSuccess(slots);
    }

    private static bool Field(string line, string prefix, out string value)
    {
        value = line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : "";
        return value.Length != 0;
    }

    private static bool Version(string text, string none, out string? version)
    {
        version = text == none ? null : text;
        return version == null || UpdateVersion.TryParse(text, out _);
    }

    private static ResultObject<BootSlots> Invalid(string detail) =>
        ResultObjectFactory.CreateFailure<BootSlots>(ResultCode.Failure, "Zustandsdatei der Startplaetze ist ungueltig: " + detail + ".");
}
```

### 2. `ProjektZeh/Update/BootSlotConfig.cs` anlegen

Genau dieser Inhalt:

```csharp
using System.Text;

namespace ProjektZeh.Update;

/// <summary>K1: Text der limine.conf fuer zwei gleichwertige Startplaetze; der aktive Platz ist der Standardeintrag.</summary>
internal static class BootSlotConfig
{
    internal const string ConfigPath = "boot/limine/limine.conf";

    // Die Auswahlpause bleibt, damit sich der andere Platz von Hand waehlen laesst. Jeder Eintrag nennt dem Kernel seinen Platz.
    public static byte[] Text(char active) => Encoding.UTF8.GetBytes(
        "timeout: 3\n" +
        "default_entry: " + (active == 'a' ? "1" : "2") + "\n\n" +
        Entry('a', "A") + "\n" + Entry('b', "B"));

    private static string Entry(char slot, string label) =>
        "/ZehOS (Platz " + label + ")\n" +
        "    protocol: limine\n" +
        "    path: boot():/" + BootSlots.KernelPath(slot) + "\n" +
        "    cmdline: zehos.slot=" + slot + "\n" +
        "    resolution: 1920x1080x32\n";
}
```

### 3. `ProjektZeh/Runtime/BootOptions.cs` erweitern

a) Direkt nach der Zeile `private const string TlbTimeoutPrefix = "zehos.tlbtimeout=";` einfügen:

```csharp
    private const string SlotPrefix = "zehos.slot=";
```

b) Direkt nach der Zeile `public int? TlbTimeoutMs { get; init; }` einfügen (mit einer Leerzeile davor):

```csharp

    /// <summary>K1: "zehos.slot=a" oder "zehos.slot=b" nennt den Startplatz, aus dem der Kernel geladen wurde; null, wenn das Wort fehlt.</summary>
    public char? Slot { get; init; }
```

c) Direkt nach der Zeile `int? tlbTimeout = null;` einfügen:

```csharp
        char? slot = null;
```

d) Der `foreach`-Rumpf in `Parse` ist eine Kette aus `if … else if …`. Hänge an ihr Ende (nach dem Block für `TlbTimeoutPrefix`, vor der
schließenden Klammer der `foreach`-Schleife) an:

```csharp
            else if (word.StartsWith(SlotPrefix, StringComparison.Ordinal))
            {
                // Nur "a" und "b" zaehlen; die letzte gueltige Angabe gilt.
                if (string.Equals(word, SlotPrefix + "a", StringComparison.Ordinal)) slot = 'a';
                else if (string.Equals(word, SlotPrefix + "b", StringComparison.Ordinal)) slot = 'b';
            }
```

e) Ersetze die Zeile `return new BootOptions(cpus, smtOff) { LinuxSmpOff = linuxSmpOff, TlbTimeoutMs = tlbTimeout };` durch

```csharp
        return new BootOptions(cpus, smtOff) { LinuxSmpOff = linuxSmpOff, TlbTimeoutMs = tlbTimeout, Slot = slot };
```

### 4. `ProjektZeh.Tests/BootSlotsTests.cs` anlegen

Genau dieser Inhalt:

```csharp
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class BootSlotsTests
{
    private const string Valid = "zehos-slots 1\nactive=a\na=0.9.3\nb=0.9.2\ntrial=none\ntries=0\nrejected=none\nend\n";

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    [TestMethod]
    public void ParseAndFormatRoundTrip()
    {
        var parsed = BootSlots.Parse(Bytes(Valid));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.9.2", null, 0, null), parsed.Value);
        Assert.AreEqual(Valid, Encoding.ASCII.GetString(parsed.Value!.Format()));

        var trial = new BootSlots('a', "0.9.3", "0.10.0", 'b', 3, "0.9.4");
        string text = Encoding.ASCII.GetString(trial.Format());
        Assert.AreEqual("zehos-slots 1\nactive=a\na=0.9.3\nb=0.10.0\ntrial=b\ntries=3\nrejected=0.9.4\nend\n", text);
        Assert.AreEqual(trial, BootSlots.Parse(Bytes(text)).Value);

        var single = new BootSlots('a', "1.0.0", null, null, 0, null);
        Assert.AreEqual("zehos-slots 1\nactive=a\na=1.0.0\nb=empty\ntrial=none\ntries=0\nrejected=none\nend\n", Encoding.ASCII.GetString(single.Format()));
        Assert.AreEqual(single, BootSlots.Parse(single.Format()).Value);
    }

    [TestMethod]
    public void ParseAcceptsTrialAfterLastAttemptWasCharged()
    {
        const string text = "zehos-slots 1\nactive=a\na=0.9.3\nb=0.10.0\ntrial=b\ntries=0\nrejected=none\nend\n";
        var parsed = BootSlots.Parse(Bytes(text));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.10.0", 'b', 0, null), parsed.Value);
    }

    [TestMethod]
    public void HelpersNameSlotsAndPaths()
    {
        Assert.AreEqual("boot/kernel-a.elf", BootSlots.KernelPath('a'));
        Assert.AreEqual("boot/kernel-b.elf", BootSlots.KernelPath('b'));
        Assert.AreEqual('b', BootSlots.Other('a'));
        Assert.AreEqual('a', BootSlots.Other('b'));
        var slots = new BootSlots('a', "0.9.3", null, null, 0, null);
        Assert.AreEqual("0.9.3", slots.VersionOf('a'));
        Assert.IsNull(slots.VersionOf('b'));
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.9.4", null, 0, null), slots.WithVersion('b', "0.9.4"));
        Assert.AreEqual("boot/zehos-slots.txt", BootSlots.StatePath);
    }

    [TestMethod]
    public void ParseRejectsEveryDeviation()
    {
        foreach (string broken in new[]
        {
            "",
            Valid[..^1],                                             // ohne letztes Zeilenende
            Valid + "\n",                                            // Leerzeile am Ende
            Valid.Replace("zehos-slots 1", "zehos-slots 2"),
            Valid.Replace("active=a", "active=c"),
            Valid.Replace("active=a", "active=b").Replace("b=0.9.2", "b=empty"),   // aktiver Platz leer
            Valid.Replace("a=0.9.3", "a=0.9"),
            Valid.Replace("a=0.9.3", "a=01.9.3"),
            Valid.Replace("a=0.9.3", "a="),
            Valid.Replace("trial=none", "trial=c"),
            Valid.Replace("trial=none", "trial=a"),                      // Probe darf nicht zugleich Standardplatz sein
            Valid.Replace("tries=0", "tries=1"),                     // Versuche ohne Probe
            Valid.Replace("trial=none", "trial=b").Replace("tries=0", "tries=3").Replace("b=0.9.2", "b=empty"),   // Probe auf leerem Platz
            Valid.Replace("tries=0", "tries=10"),
            Valid.Replace("tries=0", "tries=x"),
            Valid.Replace("rejected=none", "rejected=neu"),
            Valid.Replace("end\n", "ende\n"),
            Valid.Replace("a=0.9.3\nb=0.9.2", "b=0.9.2\na=0.9.3"),   // Reihenfolge
            Valid.Replace("\n", "\r\n"),
            Valid.Replace("active=a", "active=a "),
            Valid + new string('x', 600),
        })
        {
            var parsed = BootSlots.Parse(Bytes(broken));
            Assert.IsFalse(parsed.IsOK(), broken);
            StringAssert.StartsWith(parsed.Status.Message, "Zustandsdatei der Startplaetze ist ungueltig: ");
        }
        Assert.IsFalse(BootSlots.Parse([0x7a, 0xff, 0x0a]).IsOK(), "Nicht-ASCII");
    }

    [TestMethod]
    public void ConfigNamesBothSlotsAndTheDefault()
    {
        const string a =
            "timeout: 3\ndefault_entry: 1\n\n" +
            "/ZehOS (Platz A)\n    protocol: limine\n    path: boot():/boot/kernel-a.elf\n    cmdline: zehos.slot=a\n    resolution: 1920x1080x32\n\n" +
            "/ZehOS (Platz B)\n    protocol: limine\n    path: boot():/boot/kernel-b.elf\n    cmdline: zehos.slot=b\n    resolution: 1920x1080x32\n";
        Assert.AreEqual(a, Encoding.UTF8.GetString(BootSlotConfig.Text('a')));
        Assert.AreEqual(a.Replace("default_entry: 1", "default_entry: 2"), Encoding.UTF8.GetString(BootSlotConfig.Text('b')));
        Assert.AreEqual("boot/limine/limine.conf", BootSlotConfig.ConfigPath);
    }
}
```

### 5. Test der Slot-Option (`ProjektZeh.Tests/BootOptionsTests.cs`)

Füge am Ende der Testklasse, vor ihrer letzten schließenden Klammer, ein:

```csharp
    [TestMethod]
    public void Parse_ReadsSlotAndIgnoresInvalidValues()
    {
        Assert.IsNull(BootOptions.Parse(null).Slot);
        Assert.IsNull(BootOptions.Parse("zehos.cpus=2").Slot);
        Assert.AreEqual('a', BootOptions.Parse("zehos.slot=a").Slot);
        Assert.AreEqual('b', BootOptions.Parse("zehos.cpus=2 zehos.slot=b zehos.smt=off").Slot);
        Assert.AreEqual('b', BootOptions.Parse("zehos.slot=a zehos.slot=b").Slot, "Die letzte gueltige Angabe gilt.");
        Assert.AreEqual('a', BootOptions.Parse("zehos.slot=a zehos.slot=c").Slot, "Ungueltiges aendert nichts.");
        Assert.IsNull(BootOptions.Parse("zehos.slot=A").Slot);
        Assert.IsNull(BootOptions.Parse("zehos.slot=").Slot);
        Assert.IsNull(BootOptions.Parse("xzehos.slot=a").Slot);
        Assert.AreEqual(2, BootOptions.Parse("zehos.cpus=2 zehos.slot=b").Cpus, "Andere Schalter bleiben.");
    }
```

### 6. Doku (`docs/handbuch/ENTWICKLUNG.md`)

Füge direkt **nach** dem Absatz, der mit `Der Kernel liest die Limine-Kommandozeile` beginnt, einen neuen Absatz ein (davor und danach eine
Leerzeile):

```markdown
`zehos.slot=a` oder `zehos.slot=b` nennt dem Kernel den Startplatz, aus dem er geladen wurde (Vorbereitung für zwei Kernelplätze; installierte Systeme setzen das Wort künftig je Menüeintrag selbst). Fehlt es, ist der Platz unbekannt.
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~BootSlotsTests|FullyQualifiedName~BootOptionsTests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Erwartet: alle Tests grün, darunter die fünf neuen; keine Warnung. Kein Gastlauf: Das Paket ändert kein Verhalten.

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die sechs erlaubten Dateien zeigt,
- der PR gegen `feature/kernel-ab` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Noch kein Aufrufer: Update und Installer benutzen die Bausteine erst mit K1b und K1c.
- Beide Menüeinträge starten mit 1920×1080; der bisherige Rückfalleintrag mit 1024×768 entfällt mit K1c.
