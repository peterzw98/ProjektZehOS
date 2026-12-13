# Paketentwurf P2b: Wiederaufnahme abgebrochener Downloads

| | |
| --- | --- |
| Phase | [P Paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| Modellstufe | mittel (Sonnet 5.5 oder gleichwertig); **nicht** für ein kleines Modell |
| Braucht | P2a, P4a und P2d im Story-Branch gemergt (P2d vor P2b; beide ändern `PackageStore2`, `PackageService2` und `PACKAGE_FORMAT.md`; `DropPrevious` aus P2d wird hier um den Parkordner erweitert) |
| Wird gebraucht von | P3 |
| Story-Branch | `feature/paketmanager` |
| Paket-Branch | `task/p2b-wiederaufnahme` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf.** Vertrag, Verhalten und Tests sind festgelegt; der Code für `StageBegun` und `WriteVersion` ist nicht Zeile für Zeile vorgegeben, weil er ohne Probelauf nur geraten wäre |

## Ziel

Bricht das Laden eines Pakets ab (Netz weg, Abbruch, Neustart), bleibt das schon Geladene liegen. Der nächste Versuch für **dieselbe** Version
mit **demselben** Manifest lädt nur, was fehlt: fertige Dateien werden nur geprüft, die angefangene Datei wird ab ihrer Länge fortgesetzt.

## Warum das heikel ist

`PackageStore2` hält heute eine harte Regel: „Bei Fehler oder Abbruch bleibt kein Ordner liegen“ (`StageBegun` ruft `TryDeleteTree(target)`,
`WriteVersion` löscht Reste und legt Dateien mit `FileMode.CreateNew` an). Mehrere Tests prüfen genau das (`StageRejectsBeforeOrWhileWritingAndLeavesNoDirectory`,
`CrashAfterEveryStep`, `WriteErrorAtEveryStepKeepsOldSetAndRetrySucceeds`, `FullDiskIsDetectedBeforeStagingAndDuringStaging`). Die
Wiederaufnahme darf diese Regel für den normalen Versionsordner **nicht** aufweichen. Deshalb liegt das Angefangene in einem eigenen
Parkordner, den das Aufräumen nicht als Version ansieht, und die Funktion ist wie `keepPrevious` einzeln einschaltbar.

## Vertrag

```csharp
// ProjektZeh/Packages/PackageStore2.cs: weiterer Konstruktorparameter am Ende
bool resumeDownloads = false
```

| Regel | Wert |
| --- | --- |
| Parkordner | `<root>/v2/.partial/` enthält höchstens **einen** Eintrag: den Ordner `<id>_<version>-r<release>/` mit `files/…` und der Datei `resume` |
| `resume` | genau eine Zeile: der SHA-256 des Manifests (klein, 64 Zeichen) und `\n` |
| Parken | scheitert `WriteVersion` oder wird es abgebrochen, **nachdem** der Ordner `files` angelegt wurde: vorhandenen Parkordner löschen, `resume` schreiben, den Versionsordner nach `.partial/<name>` **verschieben** (ein `Directory.Move`). Scheitert das Parken, wird wie bisher gelöscht |
| nicht parken | Fehler vor dem Schreiben (Signatur, Parsen, `min-kernel`, Kernelpaket, `packed`) und der Fehler `Pruefsumme falsch`: wie bisher löschen |
| Wiederaufnehmen | `StageBegun` für eine Version, deren Parkordner existiert und deren `resume` den erwarteten Manifest-Hash nennt: Parkordner an den Platz des Versionsordners zurückschieben, dann `WriteVersion` im Modus „fortsetzen“. Passt der Hash nicht oder ist es eine andere Version: Parkordner löschen, normal laden |
| fortsetzen je Datei | Datei fehlt: normal laden. Länge gleich Manifestgröße: Hash prüfen (`VerifyFile`); stimmt er, überspringen, sonst löschen und neu laden. Länge kleiner: die vorhandenen Bytes in den Hash einlesen, Datei zum Anhängen öffnen, `source.Copy(…, offset: Länge)`. Länge größer: löschen und neu laden |
| Server ohne Teilabrufe | meldet `Copy` mit `offset > 0` einen Fehler, dessen Text `keine Teilabrufe` enthält: Datei löschen, **einmal** von vorn laden |
| Aufräumen | `Reconcile` fasst `.partial` nicht an (der Name ist keine gültige Paketkennung; das gilt schon heute für fremde Ordner). `DropPrevious` aus P2d löscht zusätzlich den Parkordner, wenn Platz fehlt |
| ausgeschaltet | mit `resumeDownloads == false` ändert sich nichts; ein vorhandener `.partial`-Ordner bleibt unberührt |

Schrittnamen für `FileStep` (Testnaht): `parken <id>`, `fortsetzen <id>`, `Datei pruefen <pfad>`, `Datei fortsetzen <pfad>`; die vorhandenen
Namen bleiben.

Fortschritt: `PackageProgress` meldet beim Fortsetzen `Paket fortsetzen` statt `Paket laden` (Stelle in `PackageService2.RunBegun`).

## Dateien

- `ProjektZeh/Packages/PackageStore2.cs` (`StageBegun`, `WriteVersion`, neue Hilfsmethoden)
- `ProjektZeh/Packages/PackageService2.cs` (nur die Fortschrittsmeldung)
- `ProjektZeh/Kernel.cs` (`resumeDownloads: true` an der Stelle, an der P4a `keepPrevious: true` gesetzt hat)
- `ProjektZeh.Tests/PackageStore2Tests.cs`
- `docs/PACKAGE_FORMAT.md`

## Reihenfolge der Arbeit

1. Tests zuerst (unten), mit `Store(…, resume: true)`: Die Hilfsmethode `Store` bekommt einen weiteren optionalen Parameter wie in P4a `keep`.
2. Eine Testquelle `FlakySource(IPackageSource inner, long failAfterBytes)`, die `Copy` nach einer festen Zahl geschriebener Bytes mit
   `IOException` beendet und Aufrufe mit `offset` mitzählt.
3. Parken und Zurückschieben in `StageBegun`.
4. Modus „fortsetzen“ in `WriteVersion` (eigener Zweig; der bisherige Weg bleibt Zeile für Zeile, wie er ist).
5. Fortschrittsmeldung, Kernel, Doku.

## Tests (Namen und Erwartungen sind verbindlich)

| Name | Ablauf | Erwartung |
| --- | --- | --- |
| `InterruptedStageIsParkedAndResumed` | Paket mit drei Dateien (je 100 000 Bytes); Quelle bricht nach 150 000 Bytes ab; zweiter `Stage` mit heiler Quelle | erster `Stage` scheitert; `v2/.partial/<name>/files` enthält Datei 1 ganz und Datei 2 teilweise; `VersionDirectories` leer (der Testhelfer in `PackageStore2Tests.cs` und `PackageService2Tests.cs` listet `v2/*/*` und muss dafür den Ordner `.partial` ausfiltern; das gehört mit in dieses Paket); zweiter `Stage` ok; die heile Quelle wurde für Datei 1 **nicht**, für Datei 2 mit `offset = vorhandene Länge` und für Datei 3 mit `offset = 0` gerufen; danach kein `.partial`-Ordner; `Activate` und `VerifyFiles` ok |
| `ResumeRejectsOtherManifestAndStartsOver` | wie oben, vor dem zweiten Versuch die Version mit anderem Inhalt neu veröffentlichen (anderer Manifest-Hash) | Parkordner wird gelöscht, alle Dateien von `offset 0` |
| `ResumeRechecksCompleteFiles` | nach dem Abbruch ein Byte in Datei 1 im Parkordner ändern | zweiter `Stage` lädt Datei 1 neu und gelingt |
| `ResumeFallsBackWhenServerHasNoRanges` | Quelle antwortet auf `offset > 0` mit Fehlertext `Server liefert keine Teilabrufe (Status 200 statt 206).` | Datei 2 wird einmal von vorn geladen; `Stage` ok |
| `OnlyOnePartialIsKept` | Paket A abbrechen, dann Paket B abbrechen | `.partial` enthält nur B |
| `ChecksumFailureIsNotParked` | Quelle liefert falschen Inhalt | wie heute: kein Versionsordner, kein Parkordner |
| `WithoutResumeNothingIsParked` | `Store()` ohne `resume`, Abbruch | wie heute |
| `CrashDuringResumeKeepsOldOrNewSet` | `CrashAfterEveryStep` mit `resume: true`, `prepare`: Paket installiert und ein abgebrochener Versuch geparkt; `operation`: Upgrade | alte oder neue Menge, nie eine Mischung |

Alle vorhandenen Tests der Klasse bleiben unverändert grün; sie bauen den Bestand ohne `resume`.

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageStore2Tests|FullyQualifiedName~PackageService2Tests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
```

Gastlauf (Clerk): ein Paket über 100 MB laden, die Verbindung nach der Hälfte trennen (Netzkarte in QEMU per Monitor abziehen), `pkg install`
wiederholen. Erwartet: zweiter Versuch meldet `Paket fortsetzen`, lädt messbar weniger (Zeit und Fortschrittszahlen im PR) und das Paket
startet. Dazu ein Neustart zwischen Abbruch und Wiederholung.

## Offene Punkte, die der Umsetzer klärt und im PR begründet

- ob `Directory.Move` auf dem Cosmos-FAT- und ext2-Treiber für einen Ordner mit Inhalt zuverlässig ist (`docs/COSMOS_SUPPORT.md` enthält dazu nichts: Gastprobe; sonst Dateien einzeln verschieben)
- ob das Anhängen an eine vorhandene Datei (`FileMode.Append`) im Kernel unterstützt ist; sonst Datei mit `FileMode.Open` öffnen und ans Ende
  setzen
- Obergrenze für den Parkordner (Vorschlag: keine eigene; `DropPrevious` gibt ihn bei Platzmangel frei)

## Bekannte Grenzen

- Höchstens ein angefangenes Paket bleibt liegen.
- Manifest, Signatur und Katalog werden immer ganz geladen.
- FAT32 garantiert keine atomaren Schritte; ein Stromausfall beim Parken kann den Parkordner beschädigen, der dann beim nächsten Versuch
  verworfen wird.
