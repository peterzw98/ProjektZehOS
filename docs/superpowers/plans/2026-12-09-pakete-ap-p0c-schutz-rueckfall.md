# Arbeitspaket P0c: Schutz beim Rückfall auf einen älteren Kernel, Werkzeuge für Format 3

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel (Teil A, C) bis groß (Teil B: Bestandslogik an zwei Stellen); Teil B nach der Entscheidung in „Offene Entscheidung“ |
| Braucht | **P0b gemergt** (Parser, `Format`, `IsKernel`, `PackagePacked`); Festlegung [Paketformat 3](../specs/2026-12-09-paketformat-3.md), Abschnitte 8 und 9 |
| Wird gebraucht von | K3 (Werkzeugteil), K1b (verdrahtet die Abfrage), P3, L2c, L3a, L4d, S2 (jedes Format-3-Paket); **vor** dem ersten veröffentlichten Format-3-Paket |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p0c-schutz-rueckfall` (je Teil ein PR: `…-a`, `…-b`, `…-c`, alle von `feature/paketmanager`; B und C nach A nicht nötig, siehe Reihenfolge) |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **nicht gebaut, nicht umgesetzt**; aus dem Code von `origin/feature/paketmanager` @ `9ff809147` abgeleitet. P0b ist dort **noch nicht** enthalten: Alle Namen aus P0b (`Format`, `IsKernel`, `Packed`, `RequireKernel`-Umbau) stammen aus dem P0b-Plan und sind vor dem Start gegen den gemergten Stand zu prüfen |

## Ziel

Nach P0b ist Format 3 lesbar, aber ungeschützt: Ein Kernel vor P0b sperrt den **ganzen** Paketbestand, sobald ein aktives Manifest eine unbekannte
Kopfzeile hat (`ReadActive` → `Damaged`). Dieses Paket baut die vier Schutzregeln der Festlegung (Abschnitt 8) und die Werkzeuge (Abschnitt 9):

| Teil | Inhalt | Dateien |
| --- | --- | --- |
| A | Regeln 1 und 2: `Activate` und `Rollback` lehnen Format 3 ab, solange ein Startplatz einen Kernel vor P0b trägt | `PackageStore2.cs`, `PackageManifest2.cs` (eine Konstante) |
| B | Regel 4: ein aktives Manifest mit unbekannter Kopfzeile (`zehos-package 4` …) sperrt nicht mehr den Bestand | `PackageStore2.cs`, `PackageManifest2.cs`, `PackageService2.cs`, `PackageShellCommands.cs` |
| C | Werkzeuge schreiben und prüfen Format 3 | `scripts/package2.py`, `scripts/build-native-package.py`, `scripts/tests/` |

Regel 3 (Betrieb) ist reine Doku und gehört in Teil A: Hinweis in `docs/PAKETE_ERSTELLEN.md`.

**Nicht in diesem Paket:** die Verdrahtung der Abfrage mit den Startplätzen (K1b; bis dahin `null` = Regel erfüllt, Regel 2), ein Unterbefehl für Kernelpakete und
`update.sig` (K3), das Erzeugen der `.zst`-Dateien und die `packed`-Eingabe der Werkzeuge (P3), Auswertung von `start` und der neuen Fähigkeiten.

## Offene Entscheidung (vor Teil B beim Lead klären, `[FRAGE]`)

Teil B lässt ein nicht lesbares Paket aus `ReadActive` weg. Der Dienst (`PackageService2`) berechnet jede neue Menge aus `ReadActive`; ein weggelassenes
Paket würde beim nächsten `install` aus `active2` verschwinden und bei `Reconcile` von der Platte. Empfehlung: **Mitnehmen.** `PackageStore2.Activate`
übernimmt jede aktive Zeile, deren Paket nicht lesbar ist und deren Kennung nicht in der übergebenen Menge steht, unverändert in die neue `active2`
(Hash und Signatur unverändert); entfernen lässt sich ein solches Paket nur mit `pkg remove <id>` (der Dienst nennt die Kennung ausdrücklich). Ohne
Entscheidung nur Teil A und C starten.

## Vertrag

Neu in `PackageManifest2` (P0b-Typ):

```csharp
/// ZehOS-Version, in der P0b erscheint (erste Kernelversion, die Format 3 liest). Beim Mergen von P0b die naechste unveroeffentlichte Version setzen.
internal static readonly UpdateVersion FirstFormat3Kernel = new(0, 9, 3);   // Wert vor dem Start pruefen (siehe Schritt A1)
/// true, wenn die erste Zeile "zehos-package <n>" mit n > 3 lautet (Zahl ohne fuehrende Null); nur fuer Regel 4.
internal static bool IsNewerFormat(ReadOnlySpan<byte> manifest);
```

Neu in `PackageStore2` (Konstruktor, hinter `keepPrevious`; alle Aufrufer ohne den Parameter bleiben gültig):

```csharp
Func<UpdateVersion?>? oldestBootableKernel = null
```

Meldungen:

| Fall | Text |
| --- | --- |
| Teil A, `Activate` oder `Rollback` | `<id> <version> braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS <kernel>, das dieses Format nicht lesen kann. Nach dem naechsten Kernelupdate erneut versuchen.` (`<id> <version>` = erstes Format-3-Paket der Menge in Kennungsreihenfolge) |
| Teil B, `pkg list` | `<id> <version> installiert (nicht lesbar, neueres Format)` |
| Teil B, `RequireKernel`/Start | das Paket startet nicht und steht in keinem Index; `run` meldet wie bei einem nicht installierten Paket |

## Vorprüfung

```bash
git fetch origin && git log --oneline origin/feature/paketmanager | grep -i -E 'p0b|format 3'   # P0b gemergt? Sonst anhalten und [BLOCKER] melden
grep -c 'internal sealed class PackageStore2(string root, PackageTrust? trust, UpdateVersion kernel, Func<IDisposable?>? tryBeginWrite = null,' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'private ResultErr ActivateBegun(' ProjektZeh/Packages/PackageStore2.cs                 # 1
grep -c 'private ResultErr RollbackBegun(CancellationToken cancellation)' ProjektZeh/Packages/PackageStore2.cs   # 1
grep -c 'var parsed = PackageManifest2.Parse(bytes);' ProjektZeh/Packages/PackageStore2.cs      # 1 (in Load)
grep -c 'packageStore2 = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites, keepPrevious: true);' ProjektZeh/Kernel.cs   # 1
grep -c 'IsKernel' ProjektZeh/Packages/PackageStore2.cs                                          # 2 (aus P0b, Schritt 8)
grep -c 'lines\[0\] != "zehos-package 2"' scripts/package2.py                                    # 1
grep -c 'CAPABILITIES = ("net", "storage", "files")' scripts/package2.py                         # 1
ls docs/PAKETE_ERSTELLEN.md scripts/tests/test_package2.py                                       # beide da
```

Stimmt eine Zahl nicht, ist der Stand ein anderer als der Plan: nicht raten, `[FRAGE]` mit Zeile und Befund an den Lead.

## Schritte

### Teil A: Schutz in `Activate` und `Rollback`

**A1. Konstante.** In `PackageManifest2.cs` `FirstFormat3Kernel` nach dem Vertrag anlegen. Wert: die Version, die ein Release mit P0b trägt; nachsehen,
woher `CurrentVersion` in `Kernel.cs` kommt (`grep -n CurrentVersion ProjektZeh/Kernel.cs`) und die **nächste** Patchversion über dem Wert auf `master` nehmen.
Ist das unklar, `[FRAGE]` an den Lead (Release-Nummern vergibt er).

**A2. Parameter.** `PackageStore2` bekommt `Func<UpdateVersion?>? oldestBootableKernel = null` als letzten Konstruktorparameter. `Kernel.cs` bleibt unverändert
(Regel 2: `null` heißt erfüllt; K1b verdrahtet).

**A3. Prüfung als Hilfsmethode** (private, in `PackageStore2`):

```csharp
/// Regel 1 der Festlegung (Abschnitt 8): Format 3 nur, wenn kein Startplatz einen Kernel vor P0b traegt.
private ResultErr? RequireReadableByOtherSlot(PackageManifest2[] set)
{
    var oldest = oldestBootableKernel?.Invoke();
    if (oldest == null || oldest.Value.CompareTo(PackageManifest2.FirstFormat3Kernel) >= 0) return null;
    foreach (var manifest in set)   // set ist nach Kennung sortiert (ActivateBegun sortiert; Rollback: ReadPreviousLines-Reihenfolge)
        if (manifest.Format >= 3)
            return ResultErr.CreateFailure(ResultCode.Failure,
                $"{manifest.Id} {manifest.Version} braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS {oldest}, das dieses Format nicht lesen kann. Nach dem naechsten Kernelupdate erneut versuchen.");
    return null;
}
```

Aufruf: in `ActivateBegun` direkt nach der Zeile `string? conflict = CheckSet(manifests);` samt ihrer Auswertung (vor dem Schreiben von `active2`); in `RollbackBegun`
an der gleichen Stelle nach `CheckSet`. Ist `UpdateVersion` ein Referenztyp oder `Nullable` anders gebaut (`grep -n "struct\|class" ProjektZeh/Update/UpdateVersion.cs`),
Vergleich angleichen. Die Abfrage läuft **innerhalb** der Schreibsperre, damit ein gleichzeitiges Kernelupdate das Ergebnis nicht unterläuft; sie darf nicht blockieren.

**A4. Tests** (`ProjektZeh.Tests/PackageStore2Tests.cs`, neue Tests am Ende; die Hilfsmethoden bauen Format 2, ein Format-3-Hilfsbau kommt mit dazu, siehe P0b-Manifesttexte):

| Test | Erwartung |
| --- | --- |
| Format 3, Abfrage liefert `null` | `Activate` ok |
| Format 3, Abfrage liefert `FirstFormat3Kernel` | `Activate` ok |
| Format 3, Abfrage liefert eine Version davor | Fehler mit dem Text oben; `active2` unverändert (Bytes vor/nach gleich) |
| Format 2, Abfrage liefert eine Version davor | `Activate` ok |
| Rollback auf einen Stand mit Format 3, Abfrage davor | Fehler; `active2` und `previous2` unverändert |
| Abfrage wirft | Ausnahme wird nicht verschluckt (Test nur, wenn `Activate` sie sonst als `FileErrors` fängt; sonst weglassen und im PR als nicht geprüft nennen) |

**A5. Doku.** `docs/PAKETE_ERSTELLEN.md`: Abschnitt „Format 3 veröffentlichen“ mit Regel 3 (frühestens nach dem zweiten Kernelrelease ab P0b) und Hinweis auf die Meldung
oben. `docs/PACKAGE_FORMAT.md`: im Abschnitt „Format 3 (Zusätze)“ aus P0b den Absatz „Schutz beim Rückfall“ ergänzen.

### Teil B: unbekannte Kopfzeile sperrt nicht den Bestand (Regel 4)

Nur nach der Entscheidung oben.

**B1.** `PackageManifest2.IsNewerFormat` (Vertrag): liest nur die erste Zeile, kein Parsen sonst; `zehos-package 2` und `3` → `false`, `zehos-package 4`, `zehos-package 10` → `true`,
alles andere (kein Präfix, führende Null, Nicht-Zahl, Länge über 20 Zeichen) → `false` (dann scheitert wie bisher `Parse`).

**B2.** In `PackageStore2.Load` (hinter Signatur- und Hash-Prüfung, **vor** `PackageManifest2.Parse`): bei `IsNewerFormat(bytes)` ein neues Ergebnis „nicht lesbar“ liefern, nicht `Failure`.
Dafür `ReadActive` zweiteilen: `ReadActiveAll()` liefert `(ActivePackage2[] Readable, ActiveLine[] Unreadable)`, `ReadActive()` ruft es auf und gibt `Readable` zurück (alle bisherigen Aufrufer
unverändert). Kennung und Version eines nicht lesbaren Pakets stammen aus `active2` (`ActiveLine`), nicht aus dem Manifest. `CheckSet` und der Index sehen nur `Readable`.

**B3.** `Activate`: Mitnahme laut Entscheidung (`ActiveLine`s nicht lesbarer Pakete, deren Kennung nicht in `set` steht, unverändert an `lines` anhängen, Sortierung nach Kennung bleibt).
`Reconcile` darf die Ordner nicht lesbarer Pakete nicht löschen (sie stehen in `active2`; prüfen, dass `Reconcile` über `active2`/`ReadLines` entscheidet, nicht über `ReadActive`).

**B4.** `PackageService2`: eine Methode, die `Unreadable` für die Anzeige liefert (`ReadUnreadable()`); `PackageShellCommands.cs` Zeile der `pkg list`-Ausgabe (`… installiert (nativ, …)`)
ergänzt je nicht lesbarem Paket `<id> <version> installiert (nicht lesbar, neueres Format)`.

**B5. Tests** (`PackageStore2Tests.cs`, `PackageService2Tests.cs`): aktives Paket mit Kopf `zehos-package 4` (korrekt signiert, Hash passt) → `ReadActive` ok mit den übrigen Paketen, `pkg list` zeigt die Zeile;
Signatur kaputt oder Hash falsch → weiter `Damaged` (Bestand gesperrt); neues Paket installieren → das Kopf-4-Paket steht danach unverändert in `active2` und auf der Platte; `pkg remove` des Pakets entfernt es.

### Teil C: Werkzeuge (`scripts/package2.py`, `scripts/build-native-package.py`)

**C1. Konstanten.** `CAPABILITIES = ("net", "storage", "files", "userfiles", "system", "compositor")`; `SPEC_KEYS` um `"start"` (nach `"entry"`) und `"packed"` ergänzen; `KERNEL_RUNTIME = "zehos-kernel-v1"`, `KERNEL_PATH = "boot/kernel.elf"`,
`MAX_KERNEL = 64 * 1024 * 1024`.

**C2. `Manifest`.** Neue Felder `start`, `format`, `kernel` (`runtime == KERNEL_RUNTIME`), `packed: list[tuple[path, size, sha256]]` (Standard leer). Ein Wert `format` wird **berechnet**, nie vom Aufrufer gesetzt:
`3`, wenn Kernel-Laufzeit, `start`, eine der drei neuen Fähigkeiten oder `packed` vorkommt, sonst `2`. `validate()` bekommt dieselben Regeln wie der Parser (Festlegung 3 bis 6, Texte wie in P0b):
`min-kernel` Pflicht bei Format 3; `start` nur `boot|login` und nur mit `entry`; `files` und `userfiles` zusammen verboten; Kernelpaket nach der Regeltabelle (Kennung, genau eine `file` `boot/kernel.elf`, keine Fähigkeiten/Name/Entry/Start/memory-mib/depends/provides/link/packed, höchstens 64 MiB);
`packed`: nur Algorithmus `zstd`, Pfad einer `exec`/`file`-Zeile, sortiert, ohne Doppelte, Größe `1..entpackte Größe`, höchstens 4096.

**C3. `render()`.** Kopfzeile `zehos-package 3` genau dann, wenn `format == 3`; Reihenfolge: `start` nach `entry`, `packed=zstd <sha256> <bytes> <pfad>` nach den `link`-Zeilen. **Ein Paket ohne Zusatz wird Byte für Byte wie bisher geschrieben.**
`runtime=` schreibt `self.runtime` statt der Konstanten `RUNTIME`.

**C4. `parse_manifest`.** Akzeptiert beide Kopfzeilen; Zusätze in Kopf 2 sind Fehler `Nur in Format 3 erlaubt.`; die kanonische Rückprobe (`render() == data`) bleibt.

**C5. `load_spec`.** `runtime` darf `linux-x64-v1` oder `zehos-kernel-v1` sein; `start` ist eine Zeichenkette; `capability` prüft gegen das neue `CAPABILITIES`. `packed` aus der Spec **nicht** annehmen
(Fehler `packed kommt mit P3.`), `build_manifest`-Aufrufer reichen `packed` leer durch; das Rendern von `packed` wird nur über Manifest-Tests geprüft.

**C6. `build-native-package.py`.** Zeile `if spec['runtime'] != 'linux-x64-v1'` bleibt (Kernelpakete baut es nicht). Prüfen, dass `collect_files` und `build-info.json` bei `start` und den neuen Fähigkeiten nichts
Eigenes verwerfen (`grep -n "capability\|entry" scripts/build-native-package.py`); nur wenn dort etwas Format-2-spezifisch ist, anpassen und im PR nennen.

**C7. Tests** (`scripts/tests/test_package2.py`, neue Methoden; `test_build_native_package.py` nur, wenn C6 etwas ändert):

| Test | Erwartung |
| --- | --- |
| bestehende Fixtures (`test_regenerates_fixture_bytewise`, `test_fixture_manifests_are_canonical`) | unverändert grün: **Format 2 Byte für Byte gleich** |
| Spec mit `start`, ohne `entry` / ohne `min-kernel` / mit Wert `immer` | je Fehler wie im Parser |
| Spec mit `capability = ["files", "userfiles"]` | Fehler `Faehigkeit files ist in userfiles enthalten.` |
| Spec mit `userfiles, system, compositor` und `min-kernel` | Kopf `zehos-package 3`, Fähigkeiten in fester Reihenfolge |
| Kernel-Manifest (`runtime=zehos-kernel-v1`, eine `file` `boot/kernel.elf`) | Kopf 3, kanonisch; mit `capability` oder `exec` oder 64 MiB + 1 → Fehler |
| `parse_manifest` von C#-Beispieltexten aus `PackageManifest3Tests.cs` (P0b) | `render()` ergibt dieselben Bytes; gleiche Fehlerfälle |
| Kopf 2 mit Zusatz | `Nur in Format 3 erlaubt.` |

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageStore2Tests|FullyQualifiedName~PackageService2Tests|FullyQualifiedName~PackageManifest"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release     # Teile A und B ändern ProjektZeh/ (nativer Bau)
python3 -I -m unittest discover -s scripts/tests -p 'test_package2*.py'              # Teil C
python3 -I -m unittest scripts.tests.test_build_native_package
```

Gastlauf (Teil A und B, beim Clerk): `scripts/test-package2-guest.py` einmal wie vorher (Regression, Format 2); die Schutzmeldung selbst ist mit Hosttests belegt, ein Gast-Nachweis entfällt, solange K1b die Abfrage nicht verdrahtet.

## Fertig, wenn

- die Prüfbefehle ohne Fehler laufen und die Fixtures aus Teil C unverändert grün sind,
- `git diff --stat` nur die erlaubten Dateien zeigt,
- je Teil ein PR gegen `feature/paketmanager` offen ist, das unabhängige Review keine P1/P2 offen hat,
- Teil B (Bestandsänderung, sicherheitsnah) hat ein Review von jemandem, der P4a kennt.

## Reihenfolge und Dateien

A und C sind unabhängig voneinander (C berührt keine C#-Datei) und können parallel laufen; B nach A (gleiche Datei `PackageStore2.cs`; Reihenfolge der Datei: P4a → P2d → P0b → **P0c-A → P0c-B** → P2b).
`PackageManifest2.cs` ändert nach P0b nur P0c (A: Konstante, B: `IsNewerFormat`).

## Bekannte Grenzen (in die PR-Texte übernehmen)

- Solange K1b die Abfrage nicht verdrahtet, ist Regel 1 wirkungslos (`null`); Betrieb schützt dann allein Regel 3. K1b nennt die Verdrahtung in seiner Änderungsliste (Nachzug im Plan von K1b nötig).
- Regel 4 wirkt erst für Kernel ab P0c; ältere Kernel sperren bei `zehos-package 4` weiter den Bestand, Regel 3 bleibt Pflicht.
- Die Werkzeuge schreiben noch keine `packed`-Zeilen aus einer Spec (P3) und bauen noch kein Kernelpaket (K3).
