# Paketentwurf K3: Kernel als Paket aus dem Katalog

| | |
| --- | --- |
| Phase | [K Kernel als Paket](2026-12-09-pakete-stufen-phase-k-kernelupdate.md) |
| Modellstufe | mittel (Sonnet 5.5 oder gleichwertig); **nicht** für ein kleines Modell |
| Braucht | K1b und P0b gemergt (beide Story-Branches müssen dafür in `master` oder ineinander gemergt sein; der Lead legt die Basis fest) |
| Wird gebraucht von | – |
| Story-Branch | `feature/kernel-ab` |
| Paket-Branch | `task/k3-kernelpaket` |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |
| Prüfstand | **Entwurf.** Vertrag, Ablauf und Tests sind festgelegt; der Code ist nicht Zeile für Zeile vorgegeben |

## Ziel

`update check` und `update install` beziehen den Kernel aus dem Paketkatalog (HTTPS, Paketquelle `pkg source`) statt vom bisherigen
Updateserver (Klartext-HTTP, `zehos-update 1`). Geprüft wird weiter mit dem **Kernelupdate-Schlüssel** (Entscheidung E2). Geschrieben wird
über das unveränderte `FileUpdateTarget` aus K1b in den inaktiven Startplatz.

## Entwurf in einem Satz

Eine neue Updatequelle `PackageUpdateSource : IUpdateSource` übersetzt die drei Leseaufträge des unveränderten `UpdateService`
(`update-manifest.txt`, `update-manifest.sig`, Kerneldatei) in Zugriffe auf Katalog und Kernelpaket. `UpdateService` selbst bleibt, wie er ist.

## Vertrag

Kernelpaket im Repository (Format 3, siehe [Paketformat 3](../specs/2026-12-09-paketformat-3.md), Abschnitt 3):

```text
zehos-kernel/<version>-r<release>/manifest          Manifest, runtime=zehos-kernel-v1, eine Zeile file=… boot/kernel.elf
zehos-kernel/<version>-r<release>/manifest.sig      Signatur mit dem Paketschluessel (wie jedes Paket; der Katalog verweist per Hash darauf)
zehos-kernel/<version>-r<release>/update.sig        Signatur ueber die Bytes von manifest mit dem Kernelupdate-Schluessel
zehos-kernel/<version>-r<release>/files/boot/kernel.elf
```

```csharp
// ProjektZeh/Update/PackageUpdateSource.cs (neu, plattformunabhaengig)
internal sealed class PackageUpdateSource(IPackageSource packages, PackageTrust trust, Func<byte[], byte[], bool> verifyKernelSignature) : IUpdateSource
```

| Leseauftrag von `UpdateService` | Was `PackageUpdateSource` tut |
| --- | --- |
| `Read("update-manifest.txt", …)` | lädt `catalog2` und `catalog2.sig`, prüft die Katalogsignatur mit `trust`, parst (`PackageCatalog2.Parse`), sucht den Eintrag `zehos-kernel`; lädt dessen `manifest`, vergleicht den Hash mit dem Katalog, lädt `update.sig`, prüft sie mit `verifyKernelSignature` über die Manifestbytes, parst das Manifest und verlangt `IsKernel`. Liefert dann einen **erzeugten** Text im alten Format: `zehos-update 1\nversion=<v>\nkernel=<id>/<v>-r<r>/files/boot/kernel.elf\nsize=<n>\nsha256=<hash>\n` |
| `Read("update-manifest.sig", …)` | liefert eine feste Marke (64 Nullbytes) |
| `Read(<kernel-Pfad>, size)` | lädt die Datei über `packages.Read` beziehungsweise in Blöcken über `Copy` in einen Puffer |

Weil `UpdateService.Check` die Signatur von `update-manifest.txt` mit `ManifestSignature.Verify` prüft, bekommt er für diese Quelle einen
Schalter: `UpdateService(source, target, currentVersion, bool manifestPreverified = false)`; mit `true` entfällt genau diese eine Prüfung
(sie hat in `PackageUpdateSource` schon mit demselben Schlüssel über das echte Manifest stattgefunden). Das ist die **einzige** Änderung an
`UpdateService`.

Zusätzliche Regeln:

| Regel | Text bei Verstoß |
| --- | --- |
| Katalog hat keinen Eintrag `zehos-kernel` | `Der Paketkatalog nennt keinen Kernel.` |
| `update.sig` fehlt oder ist ungültig | `Ungueltige Kernelsignatur.` |
| Manifest ist kein Kernelpaket | `Der Katalogeintrag zehos-kernel ist kein Kernelpaket.` |
| `min-kernel` des Kernelpakets ist größer als die laufende Version | `Dieses Update braucht mindestens ZehOS <v>; zuerst auf eine Zwischenversion aktualisieren.` |

Umschalten: `UpdateController` bekommt neben `createSource` eine zweite Fabrik für die Paketquelle. Welche gilt, bestimmt die gespeicherte
Updatequelle: beginnt sie mit `https://`, ist es ein Paketrepository; sonst der bisherige Server `host[:port]`. Der Standard bleibt in diesem
Paket der bisherige Server (`UpdateEndpoint.DefaultSource`); das Umstellen des Standards ist eine eigene Entscheidung nach dem ersten
veröffentlichten Kernelpaket.

## Dateien

- `ProjektZeh/Update/PackageUpdateSource.cs` (neu)
- `ProjektZeh/Update/UpdateService.cs` (nur der Schalter)
- `ProjektZeh/Update/UpdateController.cs`, `UpdateEndpoint.cs` (Quelle als URL zulassen)
- `ProjektZeh/Kernel.cs` (Fabrik: `CosmosHttpsPackageSource`, `PackageTrust.FromBuild()`, `ManifestSignature.Verify`)
- `ProjektZeh/Shell/UpdateShellCommands.cs` (Hilfetext für `update source https://…`)
- `scripts/package2.py` (Unterbefehl oder Option, die ein Kernelpaket baut; setzt P0c-Werkzeugteil voraus) und der Release-Weg
  (`scripts/build-release.sh`, `scripts/sign-update.py`): `update.sig` erzeugen
- Tests: `ProjektZeh.Tests/PackageUpdateSourceTests.cs` (neu), `UpdateServiceTests.cs` (ein Test für den Schalter)
- Doku: `docs/PACKAGE_FORMAT.md`, `docs/handbuch/INSTALLATION.md`, `docs/INSTALLER_UPDATES_TESTS.md`

## Tests (Namen und Erwartungen sind verbindlich)

Testschlüssel: Der Updateschlüssel für Tests kommt wie bisher über `-p:ZehOSUpdateTestKeyPath`; in Hosttests wird `verifyKernelSignature` als
Delegat mit einem Testschlüssel übergeben, damit kein Produktionsschlüssel nötig ist.

| Name | Erwartung |
| --- | --- |
| `KernelPackageBecomesAnUpdateManifest` | ein Testrepo mit Katalog und Kernelpaket ergibt genau den erzeugten Manifesttext (Version, Pfad, Größe, Hash) |
| `CheckAndInstallThroughUnchangedService` | `UpdateService` mit `manifestPreverified: true` und einem `FileUpdateTarget(slots: true, …)`: `Check` ok, `Install` schreibt den Kernel in den inaktiven Platz |
| `MissingOrWrongUpdateSignatureIsRejected` | ohne `update.sig`, mit Signatur des Paketschlüssels statt des Updateschlüssels, mit einem geänderten Byte: je `Ungueltige Kernelsignatur.` |
| `CatalogWithoutKernelIsReported` | `Der Paketkatalog nennt keinen Kernel.` |
| `ManifestHashMustMatchCatalog` | Manifest nach dem Katalogbau ändern: Fehler, nichts geladen |
| `OrdinaryPackageNamedZehosKernelIsRejected` | Katalogeintrag `zehos-kernel` mit `runtime=linux-x64-v1`: `…ist kein Kernelpaket.` |
| `MinKernelBlocksTooOldSystems` | `min-kernel` größer als die laufende Version: Meldung mit der Version |
| `KernelFileSizeAndHashAreChecked` | Kerneldatei gekürzt oder verändert: die vorhandenen Meldungen des `UpdateService` |
| `PlainServerStillWorks` | Quelle `host:port`: Verhalten wie vor diesem Paket (`manifestPreverified: false`) |

## Prüfen

```bash
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror --filter "FullyQualifiedName~PackageUpdateSourceTests|FullyQualifiedName~UpdateServiceTests|FullyQualifiedName~UpdateCommandTests"
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSRecovery=true
```

Gastlauf (Clerk), mit Testschlüsseln und lokalem HTTPS-Testrepo (`-p:ZehOSPackageKeyPath`, `-p:ZehOSPackageTestCaPath`,
`-p:ZehOSUpdateTestKeyPath`): `update source https://<testrepo>/`, `update check`, `update install`, Neustart in den anderen Platz; gefälschte
`update.sig` wird abgelehnt; der Recovery-Bau kann ebenso aktualisieren.

## Freigabepunkte

- Das erste echte Kernelpaket im Branch `packages` veröffentlicht sofort: nur auf ausdrücklichen Auftrag eines Projektbenutzers.
- Format-3-Pakete dürfen erst veröffentlicht werden, wenn P0c (Schutz beim Rückfall) gemergt ist.
- Der private Kernelupdate-Schlüssel bleibt, wo er ist (Release-Workflow, Secret `ZEHOS_UPDATE_SIGNING_KEY`).

## Offene Punkte, die der Umsetzer klärt und im PR begründet

- Der Kernel ist bis zu 64 MiB groß; `UpdateService.Install` hält ihn schon heute ganz im Speicher. Ob `IPackageSource.Read` mit dieser Größe
  umgeht oder `Copy` in einen `MemoryStream` nötig ist.
- Wie `pkg list` den Eintrag `zehos-kernel` zeigt (Festlegung, Abschnitt 7: `verfuegbar (Kernel; update install)`); das ist eine Zeile in
  `PackageShellCommands.List`.
- Ob der alte Weg nach einer Übergangszeit entfällt (Entscheidung Peter, nicht Teil dieses Pakets).

## Bekannte Grenzen

- Der Kernel geht nicht durch den Paketbestand; `pkg rollback` betrifft ihn nicht. Den Rückweg liefert der zweite Startplatz.
- Ohne K2 gibt es keinen automatischen Rückfall.
