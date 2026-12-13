# Arbeitspaket K1b: Kernelupdate schreibt in den inaktiven Startplatz

| | |
| --- | --- |
| Phase | [K Kernel als Paket](2026-12-09-pakete-stufen-phase-k-kernelupdate.md) |
| Modellstufe | mittel |
| Braucht | K1a im Story-Branch gemergt |
| Wird gebraucht von | K2, K3 |
| Story-Branch | `feature/kernel-ab` |
| Paket-Branch | `task/k1b-update-startplatz` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **nicht gebaut, nicht probeweise umgesetzt**; nur aus dem Code abgeleitet |

## Ziel

Ein Kernelupdate schreibt den neuen Kernel in den Platz, aus dem der Kernel **nicht** läuft, und macht ihn danach zum Standardeintrag. Der
laufende Kernel bleibt unberührt. Bestehende Installationen (`boot/ProjektZeh.elf` und `.elf.bak`) werden beim ersten Update auf zwei Plätze
umgestellt.

Der automatische Rückfall kommt erst mit K2. Bis dahin gilt: Startet der neue Kernel nicht, wählt man im Menü den anderen Platz; das nächste
Update erkennt das und ersetzt den defekten Platz.

## Entwurf in einem Satz

Die ganze Logik sitzt in `FileUpdateTarget`. Die Schnittstelle `IUpdateTarget`, `UpdateService`, `UpdateController` und ihre Tests bleiben
**unverändert**; `UpdateService` erkennt einen Rückfallstart schon heute daran, dass die „installierte Version“ nicht die laufende ist, und
bekommt dafür künftig die Version des aktiven Platzes.

## Vertrag aus K1a (muss im Story-Branch so vorhanden sein)

`BootSlots` (`StatePath`, `KernelPath`, `Other`, `VersionOf`, `WithVersion`, `Format`, `Parse`), `BootSlotConfig` (`ConfigPath`, `Text`),
`BootOptions.Slot`. Zustandsdatei `boot/zehos-slots.txt`, Kernel `boot/kernel-a.elf` und `boot/kernel-b.elf`.

## Vertrag dieses Pakets

```csharp
// ProjektZeh/Update/FileUpdateTarget.cs
internal sealed class FileUpdateTarget(string root = "/data", Func<string, int?>? directoryEntryLimit = null,
    Func<IDisposable?>? tryBeginWrite = null, Func<ResultErr>? persist = null, Func<string, bool, ResultErr>? pathGuard = null,
    Func<bool>? isMounted = null, bool slots = false, char? runningSlot = null, string? runningVersion = null) : IUpdateTarget
```

| Parameter | Bedeutung |
| --- | --- |
| `slots == false` | Verhalten genau wie bisher (eine Datei plus `.bak`, Marker `zehos-version.txt`). So bauen alle vorhandenen Tests das Ziel. |
| `slots == true` | zwei Startplätze; der Kernel schaltet das ein |
| `runningSlot` | Platz, aus dem der Kernel gestartet wurde (`BootOptions.Slot`); `null` heißt: altes Layout oder unterbrochene Umstellung |
| `runningVersion` | Version des laufenden Kernels als Text (`Major.Minor.Patch`) |

Verhalten mit `slots == true`:

| Methode | Verhalten |
| --- | --- |
| `ReadVersion()` | gültige Zustandsdatei: Version des **aktiven** Platzes. Keine Zustandsdatei: Inhalt von `boot/zehos-version.txt` wie bisher. Ungültige Zustandsdatei: Fehler (Update gesperrt). |
| `WriteVersion(v)` | merkt `v` nur im Speicher; schreibt keine Datei |
| `ReplaceKernel(kernel, rotateBackup)` mit `runningSlot != null` | Ablauf „Platzwechsel“ unten |
| `ReplaceKernel(kernel, rotateBackup)` mit `runningSlot == null` | Ablauf „Umstellung“ unten; `rotateBackup == true` heißt, der Kernel läuft aus `ProjektZeh.elf`, sonst aus `ProjektZeh.elf.bak` |

Ablauf **Platzwechsel** (`laufend` = `runningSlot`, `ziel` = der andere Platz), jede Zeile ein Schreibvorgang, bei einem Fehler sofort Ende mit
diesem Fehler:

| Schritt | Schreibt | Danach gilt bei Abbruch |
| --- | --- | --- |
| 1 | Zustand: `active=laufend`, Version von `laufend` = `runningVersion`, `ziel=empty`, `trial=none`, `tries=0` | alter Kernel startet, Ziel gilt als leer |
| 2 | nur wenn vorher `active != laufend`: `limine.conf` mit `Text(laufend)` | wie 1 |
| 3 | `boot/kernel-<ziel>.elf` mit dem neuen Kernel | wie 1 |
| 4 | Zustand: Version von `ziel` = gemerkte Version | alter Kernel startet, Ziel ist vollständig |
| 5 | `limine.conf` mit `Text(ziel)` | neuer Kernel startet; Zustand nennt noch den alten als aktiv (wird beim nächsten Update in Schritt 1 berichtigt) |
| 6 | Zustand: `active=ziel` | fertig |

Ablauf **Umstellung** (kein `zehos.slot` in der Kommandozeile):

| Schritt | Schreibt |
| --- | --- |
| 1 | liest den laufenden Kernel (`boot/ProjektZeh.elf` oder `.elf.bak`, höchstens 64 MiB) |
| 2 | `boot/kernel-a.elf` mit dem laufenden Kernel |
| 3 | `boot/kernel-b.elf` mit dem neuen Kernel |
| 4 | Zustand: `active=a`, `a=runningVersion`, `b=` gemerkte Version |
| 5 | `limine.conf` mit `Text('b')` |
| 6 | Zustand: `active=b` |
| 7 | löscht `boot/ProjektZeh.elf`, `boot/ProjektZeh.elf.bak`, `boot/zehos-version.txt`; Fehler dabei werden ignoriert |

Bis einschließlich Schritt 4 startet nach einem Abbruch das alte Layout unverändert, und das nächste Update wiederholt die Umstellung von vorn.

Fehlermeldungen (wörtlich):

| Fall | Text |
| --- | --- |
| `runningVersion` oder gemerkte Version fehlt | `Version fuer den Startplatz fehlt; Update abgebrochen.` |
| `runningSlot != null`, aber keine Zustandsdatei | `Zustandsdatei der Startplaetze fehlt, obwohl der Kernel aus einem Startplatz laeuft; Update gesperrt.` |
| Umstellung, laufender Kernel vorhanden, aber nicht lesbar | `Laufender Kernel <pfad> nicht lesbar; Update gesperrt: <ursache>` |

Kein installiertes System: Läuft der Kernel ohne `zehos.slot` **und** liegt unter der Updatewurzel weder eine Zustandsdatei noch der alte
Kernel (`boot/ProjektZeh.elf` beziehungsweise `.elf.bak`), dann ist das kein installiertes System (Start vom ISO mit Datenplatte, wie in
Gastproben). In diesem Fall verhält sich das Ziel genau wie bisher: Marker schreiben, `boot/ProjektZeh.elf` schreiben. Keine Umstellung.

## Dateien

Erlaubt:

- `ProjektZeh/Update/FileUpdateTarget.cs` (wird ganz ersetzt)
- `ProjektZeh/Kernel.cs` (ein Aufruf, Schritt 2)
- `ProjektZeh.Tests/UpdateIoTests.cs` (neue Tests)
- `docs/handbuch/INSTALLATION.md`, `docs/INSTALLER_UPDATES_TESTS.md`

Nicht anfassen: `UpdateService.cs`, `UpdateController.cs`, `UpdateServiceTests.cs`, `Installer/*` (das ist K1c).

## Vorprüfung

```bash
grep -c 'internal sealed record BootSlots(' ProjektZeh/Update/BootSlots.cs                                  # 1
grep -c 'public static byte\[\] Text(char active)' ProjektZeh/Update/BootSlotConfig.cs                      # 1
grep -c 'public char? Slot { get; init; }' ProjektZeh/Runtime/BootOptions.cs                                # 1
wc -l < ProjektZeh/Update/FileUpdateTarget.cs                                                                # 26
grep -c 'Func<bool>? isMounted = null) : IUpdateTarget' ProjektZeh/Update/FileUpdateTarget.cs               # 1
grep -c 'rootProfile ? () => StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.UpdateRoot, out _)) : null),' ProjektZeh/Kernel.cs   # 1
grep -n 'CosmosBootOptions.Apply();' ProjektZeh/Kernel.cs                                                   # genau eine Zeile, Nummer A
grep -n 'InitializeServices(' ProjektZeh/Kernel.cs                                                          # eine Definition und ein Aufruf
grep -c 'public void Endpoint_RejectsRequestsAndInvalidPorts()' ProjektZeh.Tests/UpdateIoTests.cs           # 1
```

Der **Aufruf** von `InitializeServices(` (nicht die Zeile mit `private void`) muss in der Datei **nach** Zeile A stehen: Die Kommandozeile muss
gelesen sein, bevor das Updateziel gebaut wird. Steht er davor, oder weicht die Zeilenzahl 26 ab: anhalten und melden.

## Schritte

### 1. `ProjektZeh/Update/FileUpdateTarget.cs` ersetzen

Ersetze den ganzen Dateiinhalt durch:

```csharp
using System;
using System.IO;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Update;

/// <summary>Bootpfade sind relativ zur EFI-Partition (Legacy: /data, Root-Profil: /boot/efi).</summary>
/// <param name="persist">Root-Profil: Sync der ESP nach dem Austausch (Spec 7b §0.3); Legacy braucht keinen.</param>
/// <param name="pathGuard">Root-Profil: Waechter fuer /boot/efi (Spec 7b §1), sperrt Symlinks und fremde Mounts.</param>
/// <param name="isMounted">Root-Profil: ohne eingehaengte ESP landeten Marker und Kernel im Verzeichnis /boot/efi des Root.</param>
/// <param name="slots">K1b: zwei Startplaetze (kernel-a, kernel-b) statt einer Datei mit .bak; false laesst alles wie bisher.</param>
/// <param name="runningSlot">K1b: Platz, aus dem der Kernel laeuft (zehos.slot); null = altes Layout, dann stellt das Update um.</param>
/// <param name="runningVersion">K1b: Version des laufenden Kernels fuer die Zustandsdatei.</param>
internal sealed class FileUpdateTarget(string root = "/data", Func<string, int?>? directoryEntryLimit = null,
    Func<IDisposable?>? tryBeginWrite = null, Func<ResultErr>? persist = null, Func<string, bool, ResultErr>? pathGuard = null,
    Func<bool>? isMounted = null, bool slots = false, char? runningSlot = null, string? runningVersion = null) : IUpdateTarget
{
    private const string LegacyKernel = "boot/ProjektZeh.elf";
    private const string LegacyVersion = "boot/zehos-version.txt";
    private readonly FileService files = new(root, pathGuard: pathGuard, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
    // K1b: WriteVersion merkt die neue Version nur; sie kommt zusammen mit dem Kernel in die Zustandsdatei.
    private string? pendingVersion;

    public ResultErr Persist() => persist?.Invoke() ?? ResultErr.CreateSuccess();

    public ResultErr ReplaceKernel(byte[] kernel, bool rotateBackup) =>
        Missing() ?? (slots ? ReplaceSlot(kernel, rotateBackup) : files.WriteBytes(Full(LegacyKernel), kernel, rotateBackup));

    public ResultErr WriteVersion(string version)
    {
        var missing = Missing();
        if (missing != null) return missing;
        if (!slots) return files.WriteText(Full(LegacyVersion), version + "\n");
        pendingVersion = version;
        return ResultErr.CreateSuccess();
    }

    public ResultObject<string> ReadVersion()
    {
        if (!slots) return files.ReadText(Full(LegacyVersion), allowMissing: true);
        var state = ReadState();
        if (!state.IsOK()) return ResultObjectFactory.CreateFailure<string>(state.Status);
        // Ohne Zustandsdatei liegt noch das alte Layout vor: Der Marker sagt wie bisher, ob der Kernel aus der Sicherung laeuft.
        return state.Value == null ? files.ReadText(Full(LegacyVersion), allowMissing: true)
            : ResultObjectFactory.CreateSuccess(state.Value.VersionOf(state.Value.Active));
    }

    private string Full(string relative) => Path.Combine(root, relative);

    private ResultErr Write(string relative, byte[] data) => files.WriteBytes(Full(relative), data);

    private ResultErr WriteState(BootSlots state) => Write(BootSlots.StatePath, state.Format());

    // Erfolg ohne Wert: Die Zustandsdatei fehlt (altes Layout). Eine ungueltige Datei ist ein Fehler und sperrt das Update.
    private ResultObject<BootSlots> ReadState()
    {
        var text = files.ReadText(Full(BootSlots.StatePath), allowMissing: true, maximumLength: BootSlots.MaximumBytes, allowMissingDirectory: true);
        if (!text.IsOK()) return ResultObjectFactory.CreateFailure<BootSlots>(text.Status);
        return text.Value == null ? ResultObjectFactory.CreateSuccess<BootSlots>(null) : BootSlots.Parse(Encoding.ASCII.GetBytes(text.Value));
    }

    private ResultErr ReplaceSlot(byte[] kernel, bool runningFromMain)
    {
        if (pendingVersion == null || runningVersion == null)
            return ResultErr.CreateFailure(ResultCode.Failure, "Version fuer den Startplatz fehlt; Update abgebrochen.");
        var read = ReadState();
        if (!read.IsOK()) return read.Status;
        if (runningSlot is not { } running) return Migrate(kernel, runningFromMain);
        if (read.Value is not { } state)
            return ResultErr.CreateFailure(ResultCode.Failure, "Zustandsdatei der Startplaetze fehlt, obwohl der Kernel aus einem Startplatz laeuft; Update gesperrt.");
        char target = BootSlots.Other(running);
        // Reihenfolge wie im Arbeitspaket K1b: Nach jedem Schritt startet entweder der laufende oder der vollstaendige neue Kernel.
        var step = (state with { Active = running, Trial = null, Tries = 0 }).WithVersion(running, runningVersion).WithVersion(target, null);
        var result = WriteState(step);
        if (result.IsOK() && state.Active != running) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text(running));
        if (result.IsOK()) result = Write(BootSlots.KernelPath(target), kernel);
        if (result.IsOK()) result = WriteState(step = step.WithVersion(target, pendingVersion));
        if (result.IsOK()) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text(target));
        if (result.IsOK()) result = WriteState(step with { Active = target });
        return result;
    }

    // Altes Layout (ProjektZeh.elf, .bak, Marker) auf zwei Plaetze umstellen. Bis zum Schreiben der neuen limine.conf startet nach
    // einem Abbruch das alte Layout unveraendert, und das naechste Update beginnt von vorn.
    private ResultErr Migrate(byte[] kernel, bool runningFromMain)
    {
        string source = runningFromMain ? LegacyKernel : LegacyKernel + ".bak";
        // Kein installiertes System (Start vom ISO mit Datenplatte): wie vor K1b eine Datei samt Marker schreiben, nichts umstellen.
        if (!files.GetFileSize(Full(source)).IsOK())
        {
            var marked = files.WriteText(Full(LegacyVersion), pendingVersion + "\n");
            return marked.IsOK() ? files.WriteBytes(Full(LegacyKernel), kernel, runningFromMain) : marked;
        }
        var old = files.ReadBytes(Full(source), UpdateManifest.MaximumKernelBytes);
        if (!old.IsOK())
            return ResultErr.CreateFailure(ResultCode.Failure, "Laufender Kernel " + source + " nicht lesbar; Update gesperrt: " + old.Status.Message);
        var state = new BootSlots('a', runningVersion, pendingVersion, null, 0, null);
        var result = Write(BootSlots.KernelPath('a'), old.Value!);
        if (result.IsOK()) result = Write(BootSlots.KernelPath('b'), kernel);
        if (result.IsOK()) result = WriteState(state);
        if (result.IsOK()) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text('b'));
        if (result.IsOK()) result = WriteState(state with { Active = 'b' });
        if (!result.IsOK()) return result;
        // Reste des alten Layouts; scheitert das Loeschen, stoeren sie nicht (limine.conf nennt sie nicht mehr).
        files.DeleteFile(Full(LegacyKernel));
        files.DeleteFile(Full(LegacyKernel + ".bak"));
        files.DeleteFile(Full(LegacyVersion));
        return result;
    }

    private ResultErr? Missing() => isMounted == null || isMounted() ? null
        : ResultErr.CreateFailure(ResultCode.Failure, $"cause='UpdateRootMissing' message='{root} ist nicht eingehaengt; Updates gesperrt.'");
}
```

Mögliche Compilerhinweise und was du tust:

| Meldung | Abhilfe |
| --- | --- |
| Rückgabewert von `files.DeleteFile(…)` wird nicht benutzt (Analyzer) | je Zeile `_ = files.DeleteFile(…);` schreiben |
| `ReadText` kennt den Parameter `allowMissingDirectory` oder `maximumLength` nicht | Signatur in `ProjektZeh/Storage/FileService.cs` nachsehen (`public ResultObject<string> ReadText(`); stimmt sie nicht mit `(string? path, bool allowMissing = false, int maximumLength = …, bool allowMissingDirectory = false)` überein: anhalten und melden |
| `CreateSuccess<BootSlots>(null)` wird wegen Nullbarkeit bemängelt | `ResultObjectFactory.CreateSuccess<BootSlots>(null!)` |
| anderes | anhalten und melden |

### 2. Im Kernel einschalten (`ProjektZeh/Kernel.cs`)

Ersetze die Zeile

```csharp
                rootProfile ? () => StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.UpdateRoot, out _)) : null),
```

durch

```csharp
                rootProfile ? () => StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.UpdateRoot, out _)) : null,
                slots: true, runningSlot: CosmosBootOptions.Current.Slot, runningVersion: CurrentVersion.ToString()),
```

### 3. Tests (`ProjektZeh.Tests/UpdateIoTests.cs`)

Füge direkt **vor** der Zeile mit `[TestMethod]`, die über `public void Endpoint_RejectsRequestsAndInvalidPorts()` steht, ein. Fehlt
`using System.Text;` oder `using ProjektZeh.Update;` bei den `using`-Zeilen, ergänze es.

```csharp
    // K1b: Arbeitsordner mit boot/ und boot/limine/; liefert die Wurzel. Der Aufrufer loescht sie.
    private static string SlotRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "boot", "limine"));
        return root;
    }

    private static string StateText(string root) => File.ReadAllText(Path.Combine(root, "boot", "zehos-slots.txt"));
    private static string ConfigText(string root) => File.ReadAllText(Path.Combine(root, "boot", "limine", "limine.conf"));
    private static byte[] Slot(string root, char slot) => File.ReadAllBytes(Path.Combine(root, "boot", "kernel-" + slot + ".elf"));

    [TestMethod]
    public void SlotUpdate_WritesInactiveSlotAndMakesItTheDefault()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.0.9", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('a'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.AreEqual("0.1.0", target.ReadVersion().Value);
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-version.txt")), "Mit Startplaetzen gibt es keinen Marker mehr.");
            var replaced = target.ReplaceKernel([2], true);
            Assert.IsTrue(replaced.IsOK(), replaced.Message);
            CollectionAssert.AreEqual(new byte[] { 1 }, Slot(root, 'a'), "Der laufende Platz bleibt unberuehrt.");
            CollectionAssert.AreEqual(new byte[] { 2 }, Slot(root, 'b'));
            Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.0\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
            Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
            Assert.AreEqual("0.2.0", target.ReadVersion().Value);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_AfterManualFallbackReplacesTheBrokenSlot()
    {
        string root = SlotRoot();
        try
        {
            // Aktiv ist B (0.2.0, startet nicht); der Benutzer hat im Menue Platz A gewaehlt.
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [9]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('b', "0.1.0", "0.2.0", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('b'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.AreEqual("0.2.0", target.ReadVersion().Value, "Der Updatedienst erkennt daran den Rueckfallstart.");
            Assert.IsTrue(target.WriteVersion("0.2.1").IsOK());
            Assert.IsTrue(target.ReplaceKernel([3], false).IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, Slot(root, 'a'));
            CollectionAssert.AreEqual(new byte[] { 3 }, Slot(root, 'b'));
            Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.1\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
            Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_MigratesTheOldLayout()
    {
        foreach (bool fromMain in new[] { true, false })
        {
            string root = SlotRoot();
            try
            {
                string boot = Path.Combine(root, "boot");
                File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf"), [1]);
                File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf.bak"), [7]);
                File.WriteAllText(Path.Combine(boot, "zehos-version.txt"), "0.1.0\n");
                File.WriteAllText(Path.Combine(boot, "limine", "limine.conf"), "alt\n");
                var target = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
                Assert.AreEqual("0.1.0\n", target.ReadVersion().Value, "Altes Layout: der Marker gilt weiter.");
                Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
                Assert.AreEqual("0.1.0\n", File.ReadAllText(Path.Combine(boot, "zehos-version.txt")), "WriteVersion schreibt keinen Marker mehr.");
                var replaced = target.ReplaceKernel([2], fromMain);
                Assert.IsTrue(replaced.IsOK(), replaced.Message);
                CollectionAssert.AreEqual(new byte[] { fromMain ? (byte)1 : (byte)7 }, Slot(root, 'a'), "Platz A bekommt den laufenden Kernel.");
                CollectionAssert.AreEqual(new byte[] { 2 }, Slot(root, 'b'));
                Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.0\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
                Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "ProjektZeh.elf")));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "ProjektZeh.elf.bak")));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "zehos-version.txt")));
            }
            finally { Directory.Delete(root, true); }
        }
    }

    [TestMethod]
    public void SlotUpdate_RefusesWithoutUsableState()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            var missing = target.ReplaceKernel([2], true);
            Assert.IsFalse(missing.IsOK());
            StringAssert.Contains(missing.Message, "Zustandsdatei der Startplaetze fehlt");

            File.WriteAllText(Path.Combine(root, "boot", "zehos-slots.txt"), "kaputt\n");
            Assert.IsFalse(target.ReadVersion().IsOK());
            var invalid = target.ReplaceKernel([2], true);
            Assert.IsFalse(invalid.IsOK());
            StringAssert.Contains(invalid.Message, "Zustandsdatei der Startplaetze ist ungueltig");
            CollectionAssert.AreEqual(new byte[] { 0 }, Slot(root, 'b'), "Nichts geschrieben.");

            var noVersion = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            StringAssert.Contains(noVersion.ReplaceKernel([2], true).Message, "Version fuer den Startplatz fehlt");

            // Kein installiertes System (kein alter Kernel, keine Zustandsdatei): Verhalten wie vor K1b.
            File.Delete(Path.Combine(root, "boot", "zehos-slots.txt"));
            var live = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
            Assert.IsTrue(live.WriteVersion("0.2.0").IsOK());
            Assert.IsTrue(live.ReplaceKernel([5], true).IsOK());
            CollectionAssert.AreEqual(new byte[] { 5 }, File.ReadAllBytes(Path.Combine(root, "boot", "ProjektZeh.elf")));
            Assert.AreEqual("0.2.0\n", File.ReadAllText(Path.Combine(root, "boot", "zehos-version.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-slots.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_WorksThroughTheUpdateServiceUnchanged()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.0.9", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('a'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            // Fester Inhalt wie in UpdateServiceTests: Manifest fuer 0.2.0 mit 42 Bytes 'x'.
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            Assert.IsTrue(target.ReplaceKernel(Encoding.ASCII.GetBytes(new string('x', 42)), rotateBackup: true).IsOK());
            Assert.IsTrue(target.Persist().IsOK());
            Assert.AreEqual(42, Slot(root, 'b').Length);
            Assert.AreEqual("0.2.0", target.ReadVersion().Value);
        }
        finally { Directory.Delete(root, true); }
    }

```

Schlägt ein neuer Test fehl, weil eine Annahme über `FileService` nicht stimmt (etwa: `WriteBytes` legt keine neue Datei an, `ReadText` liefert
bei fehlender Datei nicht „Erfolg ohne Wert“): **anhalten und melden**, mit Testname und Meldung. Nicht den Test abschwächen.

### 4. Doku

a) `docs/handbuch/INSTALLATION.md`: Suche den Absatz, der den Menüeintrag „vorherige Version“ beziehungsweise `.elf.bak` beschreibt
(`grep -n 'vorherige Version\|elf.bak' docs/handbuch/INSTALLATION.md`). Füge **nach** dem letzten dieser Absätze einen neuen Absatz ein:

```markdown
Ab dem ersten Kernelupdate mit zwei Startplätzen liegen auf der Bootpartition `boot/kernel-a.elf` und `boot/kernel-b.elf`; das Menü zeigt „ZehOS (Platz A)“ und „ZehOS (Platz B)“. Ein Update schreibt immer in den Platz, aus dem der Kernel gerade **nicht** läuft, und macht ihn zum Standardeintrag. Startet der neue Kernel nicht, wählt man im Menü den anderen Platz; das nächste Update ersetzt dann den defekten. Der Zustand steht in `boot/zehos-slots.txt`. Eine ältere Installation (`ProjektZeh.elf` und `ProjektZeh.elf.bak`) wird beim ersten Update von selbst umgestellt.
```

b) `docs/INSTALLER_UPDATES_TESTS.md`: Füge am Ende der Datei einen Abschnitt an:

```markdown
## Zwei Startplätze (K1b, noch nicht im Gast geprüft)

Offene Gastprüfungen, jeweils auf Kopien der Images, QEMU (OVMF) und VMware:

| Fall | Erwartung |
| --- | --- |
| Update auf einer Installation im alten Layout | danach `kernel-a.elf`, `kernel-b.elf`, `zehos-slots.txt`; Neustart lädt Platz B; alte Dateien sind weg |
| zweites Update | schreibt nach Platz A; Neustart lädt Platz A |
| nach einem Update im Menü den anderen Platz wählen, dann Update | ersetzt den nicht gewählten Platz; `update check` verlangt eine Version, die nicht älter ist als die im aktiven Platz |
| Stromausfall während des Updates (QEMU beenden) an drei Stellen | System startet immer; nächstes Update gelingt |
```

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~UpdateIoTests|FullyQualifiedName~UpdateServiceTests|FullyQualifiedName~MigrationSourceWriterTests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true
```

Die vorhandenen Tests in `UpdateServiceTests`, `UpdateIoTests` und `MigrationSourceWriterTests` bauen das Ziel ohne `slots` und müssen
unverändert grün bleiben.

Gastlauf (beim Clerk bestellen, Ergebnis im PR): die vier Fälle aus Schritt 4b. Der PR darf geöffnet werden, bevor sie gelaufen sind; gemergt
wird der Story-Branch erst danach.

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen,
- `git diff --stat` nur die fünf erlaubten Dateien zeigt,
- der PR gegen `feature/kernel-ab` offen ist, das unabhängige Review keine offenen Befunde hat und der Gastlauf bestellt ist.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Kein automatischer Rückfall (K2). Nach einem Fehlstart bleibt der defekte Platz der Standardeintrag, bis ein Update ihn ersetzt.
- Das Feld `rejected` der Zustandsdatei wird noch nicht benutzt.
- Während der Umstellung liegen kurz bis zu vier Kernel auf der Bootpartition (alt, Sicherung, Kopie, neu). Bei 64 MiB je Kernel sind das
  höchstens 256 MiB; die ESP im GPT-Layout hat 512 MiB.
- Der Installer legt weiter das alte Layout an (K1c).
- Die Meldungen des Updatedienstes sprechen noch vom „Rückfalleintrag“.
- Gastproben, die `update install` beim Start vom ISO mit Datenplatte fahren, sehen das alte Verhalten (kein installiertes System). Geprüft
  wurde per Suche in `ProjektZeh/`, `scripts/` und `.github/`: Außer Installer, Updateziel und den zwei Gastskripten aus K1c nennt nur der
  Hostbau der Installer-Payload die Datei `ProjektZeh.elf`; das bleibt.

## Nachträge aus der K1b-Umsetzung

- `BootSlots.Parse` weist `trial == active` zurück. Ein vorhandener `trial`-Platz mit `tries=0` bleibt gültig, solange er nicht `active` ist.
- Der ISO-Fallback gilt nur, wenn der gewählte alte Kernel und der jeweils andere Legacy-Kernel `NotFound` liefern und keine Zustandsdatei vorliegt. Pfadschutz-, Zugriffs- und andere I/O-Fehler sowie ein fehlender Kernel bei vorhandenem Slotzustand sperren das Update.
- Nach jedem erfolgreichen Datei-Schreibschritt im Slotpfad ruft das Ziel den vorhandenen ESP-`persist`-Callback auf und bricht bei dessen Fehler ab. Legacy- und ISO-Direktpfade bleiben unverändert. Hosttests prüfen die Abbruchreihenfolge, nicht das Verhalten bei Stromausfall im Gast.
- Vor jedem Slottausch setzt das Ziel Limine erneut auf den laufenden Platz, auch wenn `active` im Zustand bereits mit ihm übereinstimmt. So wird eine beim vorherigen Update vor dem abschließenden Zustandschreiben abgebrochene Umschaltung repariert; auch diese Konfigurationsänderung wird vor dem Kernelziel synchronisiert.
- Wenn bei einem Wiederholungsversuch der Legacy-Migration kein `zehos.slot` übergeben wurde, bleibt ein vorhandener Legacy-Versionsmarker maßgeblich, auch wenn bereits ein gültiger Slotzustand geschrieben wurde. Das Lesen des Markers gibt echte Fehler weiter; nur bei fehlendem Marker gilt die aktive Slotversion.
- K1b ändert beim Update weiter `trial=none` und den Limine-Standardeintrag; ein Probeversuch und automatischer Rückfall gehören zu K2.
