# Arbeitspaket K1c: Installer legt beide Startplätze an

| | |
| --- | --- |
| Phase | [K Kernel als Paket](2026-12-09-pakete-stufen-phase-k-kernelupdate.md) |
| Modellstufe | mittel (Teil A klein; Teil B ändert zwei Gastskripte und braucht einen Rechner mit KVM) |
| Braucht | K1a und K1b im Story-Branch gemergt |
| Wird gebraucht von | K2, K4 |
| Story-Branch | `feature/kernel-ab` |
| Paket-Branch | `task/k1c-installer-startplaetze` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **nicht gebaut, nicht probeweise umgesetzt**; nur aus dem Code abgeleitet |

## Ziel

Eine frische Installation (MBR und GPT) hat von Anfang an das Layout mit zwei Startplätzen: beide Plätze tragen denselben Kernel, die
Zustandsdatei nennt Platz A als aktiv, `limine.conf` kommt aus `BootSlotConfig`. Das alte Layout (`ProjektZeh.elf`, `.elf.bak`,
`zehos-version.txt`) legt der Installer nicht mehr an.

## Vertrag aus K1a und K1b (muss im Story-Branch so vorhanden sein)

- `BootSlots` mit `StatePath = "boot/zehos-slots.txt"`, `KernelPath(char)`, `Format()`
- `BootSlotConfig.Text(char)` und `ConfigPath = "boot/limine/limine.conf"`
- `FileUpdateTarget` mit dem Parameter `slots`

## Vertrag dieses Pakets

Der Installer schreibt auf die Bootpartition, in dieser Reihenfolge:

| Pfad | Inhalt |
| --- | --- |
| `/EFI/BOOT/BOOTX64.EFI` | Limine, wie bisher |
| `/boot/kernel-a.elf` | der Kernel |
| `/boot/kernel-b.elf` | derselbe Kernel (damit der zweite Menüeintrag sofort startet) |
| `/boot/zehos-slots.txt` | `new BootSlots('a', version, version, null, 0, null).Format()` |
| `/boot/limine/limine.conf` | `BootSlotConfig.Text('a')` |

`version` ist die ZehOS-Version als `Major.Minor.Patch` (so bekommt der Installer sie schon heute).

## Teil A: Installer und Hosttests

### Dateien

Erlaubt:

- `ProjektZeh/Installer/InstallJob.cs`
- `ProjektZeh.Tests/InstallJobTests.cs`
- `ProjektZeh.Tests/GptInstallTests.cs`
- `docs/handbuch/INSTALLATION.md`

Nicht anfassen: `GptInstallJob.cs` (er benutzt `InstallJob.Paths`, `InstallJob.Files` und `InstallJob.BootConfig` und folgt damit von selbst),
`SetupWizard.cs`.

### Vorprüfung

```bash
grep -c 'internal static readonly string\[\] Paths = \["/EFI/BOOT/BOOTX64.EFI", "/boot/ProjektZeh.elf", "/boot/ProjektZeh.elf.bak", "/boot/zehos-version.txt"\];' ProjektZeh/Installer/InstallJob.cs   # 1
grep -c 'internal static readonly byte\[\] BootConfig = Encoding.UTF8.GetBytes(' ProjektZeh/Installer/InstallJob.cs   # 1
grep -c 'internal static byte\[\]\[\] Files(byte\[\] efi, byte\[\] kernel, string version) => \[efi, kernel, kernel, Encoding.UTF8.GetBytes(version + "\\n")\];' ProjektZeh/Installer/InstallJob.cs   # 1
grep -c 'InstallJob.Paths\|InstallJob.Files\|InstallJob.BootConfig' ProjektZeh/Installer/GptInstallJob.cs   # 5
grep -c 'if (path == "/boot/ProjektZeh.elf") KernelChunks++;' ProjektZeh.Tests/InstallJobTests.cs              # 1
grep -c '\[DataRow("file /boot/ProjektZeh.elf", "CopyingFiles", "Bootdateien unvollstaendig")\]' ProjektZeh.Tests/GptInstallTests.cs   # 1
grep -c 'internal sealed record BootSlots(' ProjektZeh/Update/BootSlots.cs                                     # 1
```

### Schritte

#### A1. `ProjektZeh/Installer/InstallJob.cs`

a) Füge bei den `using`-Zeilen `using ProjektZeh.Update;` ein (alphabetisch nach `using ProjektZeh.Shared;`).

b) Ersetze die zwei Zeilen (Kommentar und `Paths`)

```csharp
    // Die .bak-Kopie macht den Rueckfalleintrag schon vor dem ersten Update startfaehig.
    internal static readonly string[] Paths = ["/EFI/BOOT/BOOTX64.EFI", "/boot/ProjektZeh.elf", "/boot/ProjektZeh.elf.bak", "/boot/zehos-version.txt"];
```

durch

```csharp
    // K1c: Beide Startplaetze bekommen denselben Kernel, damit der zweite Menueeintrag schon vor dem ersten Update startet.
    internal static readonly string[] Paths =
        ["/EFI/BOOT/BOOTX64.EFI", "/" + BootSlots.KernelPath('a'), "/" + BootSlots.KernelPath('b'), "/" + BootSlots.StatePath];
```

c) Ersetze die vier Zeilen der Deklaration von `BootConfig` (von `internal static readonly byte[] BootConfig = Encoding.UTF8.GetBytes(` bis
einschließlich der Zeile, die mit `resolution: 1024x768x32\n");` endet) durch

```csharp
    // K1c: zwei gleichwertige Eintraege, Platz A ist der Standard; die Auswahlpause bleibt fuer die Wahl von Hand.
    internal static readonly byte[] BootConfig = BootSlotConfig.Text('a');
```

d) Ersetze die Zeile mit `internal static byte[][] Files(` durch

```csharp
    internal static byte[][] Files(byte[] efi, byte[] kernel, string version) =>
        [efi, kernel, kernel, new BootSlots('a', version, version, null, 0, null).Format()];
```

Der Dokumentationskommentar darüber bleibt. Wird `System.Text` danach in der Datei nicht mehr gebraucht und meldet der Bau das als Fehler,
entferne die Zeile `using System.Text;`.

#### A2. `ProjektZeh.Tests/InstallJobTests.cs`

a) Im Test `CopiesInChunksAndWritesBootConfigurationLast` ersetze die fünf Zeilen von
`StringAssert.Contains(target.Config!, "/ZehOS (vorherige Version)");` bis einschließlich
`StringAssert.Contains(target.Config!, "ProjektZeh.elf.bak");` durch

```csharp
        Assert.AreEqual(Encoding.UTF8.GetString(Update.BootSlotConfig.Text('a')), target.Config);
        StringAssert.StartsWith(target.Config!, "timeout: 3\ndefault_entry: 1\n");
        CollectionAssert.AreEqual(new[] { "/ZehOS (Platz A)", "/ZehOS (Platz B)" },
            Array.FindAll(target.Config!.Split('\n'), line => line.StartsWith('/')));
        CollectionAssert.AreEqual(new[] { "/EFI/BOOT/BOOTX64.EFI", "/boot/kernel-a.elf", "/boot/kernel-b.elf", "/boot/zehos-slots.txt" },
            target.Paths.Distinct().Take(4).ToArray());
        Assert.AreEqual("zehos-slots 1\nactive=a\na=0.1.0\nb=0.1.0\ntrial=none\ntries=0\nrejected=none\nend\n", target.State);
```

Fehlt `using System.Linq;` in der Datei, ergänze es.

b) In der Hilfsklasse `Target`: füge nach `public string? Config { get; private set; }` die Zeile
`public string? State { get; private set; }` ein; ersetze `if (path == "/boot/ProjektZeh.elf") KernelChunks++;` durch

```csharp
            if (path == "/boot/kernel-a.elf") KernelChunks++;
            if (path == "/boot/zehos-slots.txt") State = Encoding.UTF8.GetString(data, offset, count);
```

#### A3. `ProjektZeh.Tests/GptInstallTests.cs`

Ersetze `[DataRow("file /boot/ProjektZeh.elf", "CopyingFiles", "Bootdateien unvollstaendig")]` durch
`[DataRow("file /boot/kernel-a.elf", "CopyingFiles", "Bootdateien unvollstaendig")]`.

Schlagen danach andere Tests in `GptInstallTests` oder `SetupWizardTests` fehl, weil sie einen alten Pfad oder Text erwarten: Ersetze **nur**
wörtliche Vorkommen von `/boot/ProjektZeh.elf` durch `/boot/kernel-a.elf`, von `/boot/ProjektZeh.elf.bak` durch `/boot/kernel-b.elf` und von
`/boot/zehos-version.txt` durch `/boot/zehos-slots.txt`, und nenne jede Stelle im PR. Alles andere: anhalten und melden.

#### A4. Doku (`docs/handbuch/INSTALLATION.md`)

In den Absätzen, die die installierten Dateien und das Menü beschreiben
(`grep -n 'ProjektZeh.elf\|vorherige Version\|zehos-version' docs/handbuch/INSTALLATION.md`), ersetze die Beschreibung des alten Layouts durch:

```markdown
Der Installer schreibt auf die Bootpartition `/EFI/BOOT/BOOTX64.EFI`, den Kernel zweimal als `boot/kernel-a.elf` und `boot/kernel-b.elf`, die Zustandsdatei `boot/zehos-slots.txt` und `boot/limine/limine.conf`. Das Menü zeigt „ZehOS (Platz A)“ (Standard) und „ZehOS (Platz B)“; nach der Installation sind beide gleich.
```

Den Absatz zur Umstellung älterer Installationen aus K1b lässt du stehen.

### Prüfen Teil A

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~InstallJobTests|FullyQualifiedName~GptInstallTests|FullyQualifiedName~SetupWizardTests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
bash scripts/build-release.sh    # baut auch den Installer; nur ausfuehren, wenn das Skript ohne Signierschluessel laeuft, sonst den Installer-Bau aus dem Skript einzeln
```

## Teil B: Gastskripte

Zwei Gastskripte prüfen das alte Layout wörtlich. Sie müssen im selben PR angepasst werden, sonst schlagen die Gastläufe fehl. Teil B braucht
einen Rechner mit KVM und `mtools`; hat dein Rechner das nicht, öffne den PR mit Teil A und übergib Teil B per `[UEBERGABE]` an den Lead.

### Dateien

- `scripts/test-installer-gpt-guest.py`
- `scripts/test-power-guest.py`

### Änderungen

| Datei | Stelle (Suchtext) | Änderung |
| --- | --- | --- |
| `test-installer-gpt-guest.py` | Wörterbuch `expected = {` mit `"/boot/ProjektZeh.elf"`, `"/boot/ProjektZeh.elf.bak"`, `"/boot/zehos-version.txt"` | Schlüssel ersetzen durch `"/boot/kernel-a.elf"`, `"/boot/kernel-b.elf"` (Inhalt je der Kernel) und `"/boot/zehos-slots.txt"` mit dem Inhalt `f"zehos-slots 1\nactive=a\na={version}\nb={version}\ntrial=none\ntries=0\nrejected=none\nend\n".encode()` |
| `test-installer-gpt-guest.py` | Funktion `run_g2`: prüft `default_entry` nicht vorhanden, sucht den Eintrag mit `ProjektZeh.elf.bak`, setzt `default_entry`, löscht `::/boot/ProjektZeh.elf` | neue Logik: `limine.conf` **enthält** jetzt `default_entry: 1`; ersetze diese Zeile durch `default_entry: 2`, lösche `::/boot/kernel-a.elf`, starte, erwarte Desktop. Die Meldung am Ende heißt `PASS G2 Teil: Platz B startet ohne Platz A bis zum Desktop, Identitaet Healthy` |
| `test-power-guest.py` | Schleife `for name, expected, label in (("/boot/ProjektZeh.elf", hash_b, "B"), ("/boot/ProjektZeh.elf.bak", hash_a, "A")):` | nach einem Update aus Platz A liegt der neue Kernel in Platz B: `(("/boot/kernel-b.elf", hash_b, "B"), ("/boot/kernel-a.elf", hash_a, "A"))` |
| `test-power-guest.py` | Rückfallprüfung: erwartet nach der Menüwahl `1024x768` | beide Einträge starten mit 1920×1080; die Auflösung taugt nicht mehr als Merkmal. Ersetze die Auflösungsprüfung durch den vorhandenen Versionsvergleich (`fallback != version_a`) allein und passe den Kommentar an. Die Menüwahl selbst (Pfeil nach unten, Enter) bleibt; nach einem Update ist der Standardeintrag Platz B, also muss die Auswahl auf den **ersten** Eintrag gehen: statt 16-mal `down` einmal `up` senden, dann Enter |

Die letzte Zeile ist eine Verhaltensänderung des Skripts, die sich nur im Gast prüfen lässt. Läuft der Rückfalltest nach deiner Änderung nicht,
halte an und melde die Ausgabe; ändere nicht weiter auf Verdacht.

### Prüfen Teil B

Die Aufrufe der beiden Skripte stehen in ihren Dateiköpfen und in `docs/INSTALLER_UPDATES_TESTS.md`. Führe die dort genannten Läufe für
Installation (GPT und MBR), Update und Rückfall aus, auf Kopien der Images. Erwartet: alle bestehen. Ergebnis mit Befehl und letzter Zeile in
den PR.

## Fertig, wenn

- Teil A: die Prüfbefehle laufen ohne Fehler, `git diff --stat` zeigt nur die erlaubten Dateien,
- Teil B: die Gastläufe bestehen oder Teil B ist übergeben,
- der PR gegen `feature/kernel-ab` offen ist und das unabhängige Review keine offenen Befunde hat.

## Bekannte Grenzen (in den PR-Text übernehmen)

- Der bisherige Rückfalleintrag mit 1024×768 entfällt; beide Einträge starten mit 1920×1080.
- VMware: Installation und Start von der Platte sind mit dem neuen Layout erneut zu prüfen (`docs/INSTALLER_UPDATES_TESTS.md`, Abschnitt
  VMware).
- Die ISO selbst (`ProjektZeh/Bootloader/limine.conf`) bleibt unverändert; sie startet ohne `zehos.slot`.
