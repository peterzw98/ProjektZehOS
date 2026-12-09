# Pakete, Stufen 0 bis 3 und Paketmanager: Überblick für die Planung

Stand 9. Dezember 2026. Grundlage ist eine lesende Analyse (Opus-Agent) auf `origin/feature/bedienbarkeit` @`315d08395`. Der Agent hat nichts gebaut und nichts im Gast ausgeführt. Das Dokument ist ein **Überblick für einen Planer**, kein Umsetzungsplan, und nichts davon ist beauftragt oder freigegeben.

Kennzeichnung: **[Code]** steht für etwas, das im Code oder in der Doku gesehen wurde. **[Schätzung]** steht für eine Annahme. Alle Personentage (PT) bedeuten ein erfahrener Entwickler. Die Kalenderzeit gilt für unser Team aus 5 KI-Agenten (parallel, mit unabhängigem Review und Gastläufen). Alle Zahlen haben hohe Unsicherheit.

## 1. Ziel und Rahmen

Peter möchte so viel wie möglich als signierte Pakete ausliefern, nach Möglichkeit auch den Kernel. **Cosmos bleibt der Kernel** (Entscheidung vom 9.12.). Der Planer soll die Stufen 0 bis 3 und den kompletten Paketmanager genauer betrachten und bei Bedarf ausarbeiten. Stufe 4 (Mikrokern-artig) ist ausdrücklich nicht gewünscht.

## 2. Ausgangslage (im Code gesehen)

### 2.1 Native Pakete und Linux-ABI

- Native Pakete (Format 2, Laufzeit `linux-x64-v1`) laufen im Ring 3 mit eigener Seitentabelle, `fork` kopiert den Adressraum. Dafür braucht es den Cosmos-Patch `user-cr3` aus dem Fork `story/ladybird-cosmos` (`docs/LINUX_ABI.md`, ca. Z. 197-200, 720). **[Code]**
- Die Linux-ABI ist umfangreich: `ProjektZeh/Processes` hat 78 Dateien mit rund 30.800 Zeilen, `Runtime/CosmosLinuxRun.cs` weitere 3.058 Zeilen. **[Code]**
- **Es läuft immer nur ein Linux-Lauf gleichzeitig** (`LinuxRunGate.TryEnter`, `CosmosLinuxRun.cs:806/813`, Meldung „Es laeuft schon ein Programm“). Das gilt auch für Starts aus dem Startmenü. **[Code]**
- Alle Prozesse eines Laufs haben dieselbe UID, Rechte zwischen Prozessen werden nicht geprüft (`LINUX_ABI.md`, `kill`, Z. 361 und 481). **[Code]**
- Dateizugriff für Prozesse gibt es nur auf die Paketwurzel, `/save` und mit `capability=files` auf `~/.<id>` und `~/Downloads` (`FileService.AuthorizeProcessRoot`, Z. 837-843). Ein Dateimanager als Paket sähe damit nicht die Daten der Benutzer. **[Code]**
- Alle vorhandenen Pakete in `pkgs/` sind C, C++ oder Rust (rechner, doom, ladybird, sdl3, toybox …). Der Native-Builder kennt nur C/C++ und Rust (`deploy/native-builder/README.md`). **C# als NativeAOT `linux-musl-x64` wurde nie auf der ZehOS-ABI gestartet.** **[Code]**

### 2.2 Fensterprotokoll `/dev/zehos`

- Gerät mit Fenster-ioctls (CREATE, PRESENT, Zwischenablage, Vollbild) und Ereignissen per `read`/`poll` (`LinuxZehosDevice.cs` 823 Zeilen, `ZehosDeviceProtocol.cs`, `NativeWindowApp.cs` 395 Zeilen). **[Code]**
- Es ist ein Protokoll für **Anwendungsfenster, nicht für einen Compositor**: Das Bild wird bei jedem PRESENT kopiert, es gibt keinen geteilten Puffer. Höchstens 4 Fenster je Prozess, Fenster mindestens 800×560. Ohne Desktop im Kernel liefert das Gerät `-ENODEV`. **[Code]**
- Rohe Eingabegeräte, Abbildung des Bildpuffers und globale Tastenkürzel gibt es für Prozesse nicht. **[Code]**

### 2.3 Kopplung des Desktops an Kernelobjekte

Desktop und Apps rufen Kerneldienste direkt als C#-Objekte auf (`Graphics/Desktop.cs` ab Z. 37, `Apps/Settings/SettingsServices.cs`): `AccountService` (ca. 15 Methoden), `UserSession`, `Authorize`, `PasswordJobs`, `FileService` (ca. 13), `BackgroundTaskService`, `INetworkService`, `IStorageService`, `PackageOperations`, `UpdateController`, `AudioService`, `ShellService`, Energieaktionen und Abmelden. **[Code]**

| Kontaktstelle | Dateien (per `git grep`) |
| --- | --- |
| `InputEvent` | 39 |
| `Messag` | 25 |
| `Account` | 12 |
| `FileService` | 11 |
| `Authorize` | 7 |

| Bereich | Dateien | Zeilen |
| --- | --- | --- |
| Graphics | 32 | 4.673 |
| Apps | 42 | 7.172 |
| UI | 13 | 1.743 |
| Input | 14 | 1.306 |
| Runtime | 24 | 7.731 |
| Shell | 23 | 2.825 |
| Storage | 63 | 10.395 |
| Security | 12 | 2.273 |
| UI- und Desktoptests | 64 | ca. 16.200 |
| Tests gesamt | 272 | ca. 70.300 |

Dazu 44 Golden-PNGs in `ProjektZeh.Tests/Golden`. **[Code]**

### 2.4 Kernelupdate heute

- Limine lädt `boot():/boot/ProjektZeh.elf` (`Bootloader/limine.conf`). `update install` prüft das Manifest mit Ed25519 und verlangt eine echt höhere Version. Der alte Kernel bleibt als `.elf.bak` (`FileUpdateTarget.cs:19`). **[Code]**
- Der Installer legt zwei Limine-Einträge an, einer davon „vorherige Version“ (`docs/handbuch/INSTALLATION.md`, Z. 23, 39, 45). **[Code]**
- **Es gibt keinen automatischen Rückfall (keine Startzähler) und keine A/B-Slots.** **[Code]**

### 2.5 Paketmanager heute

- **Server:** Das öffentliche Repository liegt unter `https://packages.pjoter.de/`, ausgeliefert von `deploy/package-repo` (nginx). Der `updater.sh` packt den Branch `packages` per `git archive` aus und schaltet atomar über `releases/<commit>` und den Symlink `current` um. Die README nennt `deploy/package-repo/publish.sh`, **die Datei fehlt im Branch**. **[Code]**
- **Client:** Paketinhalte werden schon gestreamt (`IPackageSource.Copy(path, size, Stream target)`, 64-KiB-Puffer, `CosmosHttpsPackageSource.cs:33`, Hash beim Schreiben, Längenprüfung). Nur Manifest (höchstens 1 MiB) und Katalog (höchstens 4 MiB, beim Parsen rund 60 MiB Speicher) liegen als `byte[]` im RAM. Fortschritt gibt es (`PackageProgress`). **Wiederaufnahme (HTTP Range) und Prüfung des freien Platzes fehlen.** **[Code]**
- **Größengrenzen:** Die Grenze von 128 MiB (`PackageManifest.MaximumContentBytes`) gilt nur für Format 1. Format 2 erlaubt 1 GiB je Paket. FAT begrenzt eine Datei auf 4 GiB. **[Code]**
- **Komprimierung:** Im Kernel gibt es keinen Code für deflate, zstd oder xz. Das Protokoll verbietet ausdrücklich Content-Encoding (`docs/PACKAGE_FORMAT.md`). **[Code]**
- **Installation:** `PackageStore2` mit Stage, Activate und Reconcile, Austausch über `.wip`/`.new`/`.old`, Hosttests, die nach jedem Dateischritt abbrechen. Struktur `/data/.zehos-packages/v2/active2`. **Es fehlt ein Rollback:** Rückstufen ist verboten, alte Versionen werden direkt nach Activate gelöscht, ein Marker „v2 eingerichtet“ fehlt (`PACKAGE_FORMAT.md` Z. 155-200). **[Code]**
- Die Pakete verwenden einen eigenen Ed25519-Schlüssel, getrennt vom Kernelupdate-Schlüssel (`docs/PACKAGE_FORMAT.md`). Veröffentlichte Versionen sind unveränderlich (`AGENTS.md`). **[Code]**

## 3. Was bei Cosmos grundsätzlich nicht geht

Der Kernel ist ein einziges statisch gelinktes NativeAOT-Abbild. Es gibt keine Kernelmodule, kein `Assembly.Load` und kein JIT. Speicherverwaltung, Scheduler, GC, Interrupts und die Cosmos-Treiber-Plugs (`CosmosKeyboardPlug` und andere) sind fest eingebaut. **[Code]**

„Als Paket“ kann deshalb nur zweierlei bedeuten:

- **(a)** ein Ring-3-Prozess über die Linux-ABI, oder
- **(b)** der Austausch des ganzen Kernelabbilds.

Treiber im Ring 3 bräuchten IO-Port- und MMIO-Abbildung, Weiterleitung von IRQs und DMA-Speicher mit physischen Adressen. Davon existiert nichts, und ohne IOMMU brächte es keinen Sicherheitsgewinn. **[Code/Schätzung]**

**Mindestkern (nicht auslagerbar):** Speicher und Seitentabellen, Scheduler und SMP, Interrupts, ELF-Lader und Linux-ABI, VFS mit Rechteprüfung je Prozess, Konten und Authentifizierung als Vertrauensanker, Paketprüfung, Bildpuffer- und Eingabezugriff (zumindest vermittelt), Textshell und Recovery.

**Realistisch als Paket:** Desktop und alle Apps, Einstellungsoberfläche, Teile der Shell (Befehle als Programme, toybox gibt es schon), Audio-Mischer (`/dev/dsp` existiert), Netz-Hilfsprogramme.

## 4. Stufen 0 bis 3

### Stufe 0: Prototyp (3-8 PT, Team 2-5 Tage) **[Schätzung]**

- **Ziel:** Belegen, dass ein C#-Programm als NativeAOT `linux-musl-x64` auf der ZehOS-ABI läuft und Fenster zeichnen kann.
- **Inhalt:** C#-Programm, das `UI/UiButton` und `PixelSurface` als Quelle einbindet, über `/dev/zehos` ein Fenster öffnet, 60 Bilder per PRESENT zeichnet und endet, **während ein zweites C-Paket gleichzeitig läuft**.
- **Belegt drei Dinge:** die NativeAOT-Laufzeit auf der ABI (GC, Thread-Suspend über Signale, `membarrier` bzw. `FlushProcessWriteBuffers`, `/proc/self/maps`), die Aufhebbarkeit der Ein-Lauf-Sperre, Paketgröße und Startzeit.
- **Entscheidung danach:** Trägt die C#-Laufzeit nicht, müsste der Desktop in C oder Rust neu geschrieben werden (grob +100-200 PT).
- **Getrennt davon prototypisieren:** Rückfallpfad von Stufe 3 mit Limine und absichtlich kaputtem Kernel.

### Stufe 1: Desktop und Apps als Pakete (125-235 PT, Team 5-10 Wochen) **[Schätzung]**

| Teilaufgabe | PT |
| --- | --- |
| Mehrere Linux-Läufe zugleich (heute ein Lauf systemweit) | 10-20 |
| UID und Rechte je Prozess, voller Dateizugriff nach `FileAccessControl` | 15-30 |
| Systemdienst-Schnittstelle für Konten, Login, Einstellungen, Pakete, Update, Energie, Netz, Audio, Jobs: rund 50-70 Operationen über Unix-Socket oder Gerät mit Rechteprüfung | 25-45 |
| Compositor-Rolle: Bildpuffer abbilden, Eingabegerät, Protokoll zwischen Prozessen per memfd und `SCM_RIGHTS` | 30-60 |
| Desktop und Apps auf Client-Stubs umstellen (rund 13.600 Zeilen UI plus Tests) | 30-50 |
| init, Rückfall, Recovery ohne Desktop | 5-10 |
| Gast- und Golden-Infrastruktur, Fakes für Hosttests | 10-20 |

- **Empfehlung des Agenten:** ein Desktop-Prozess, der die eingebauten Apps wie heute bündelt, statt einem Prozess je App. Eine gemeinsame NativeAOT-Laufzeit ist nicht möglich.
- **Paketgröße [Schätzung, nicht gemessen]:** NativeAOT linux-musl grob 2-4 MB (Hallo Welt) bis 10-20 MB (UI-App).
- **Reihenfolge innerhalb der Stufe:** zuerst mehrere Läufe und Rechte je Prozess, dann Systemdienst-Schnittstelle, dann Umzug des Desktops.
- **Vorbedingungen:** Stufe 0 bestanden, Paketmanager (4) Rollback und Platzprüfung aus (2) stehen, sonst kann ein kaputtes Desktop-Paket nicht zurückgerollt werden.

### Stufe 2: Dienste und Treiber als Prozesse (215-480 PT, Team 3-6 Monate, Treiberteil unsicher) **[Schätzung]**

| Teilaufgabe | PT |
| --- | --- |
| Audio und Hilfsdienste als Prozesse | 15-30 |
| Netzwerkstack und TLS im Ring 3 | 60-120 |
| Dateisysteme im Ring 3 nach Art von FUSE | 40-80 |
| Treiber im Ring 3 (IRQ, MMIO, DMA, je Treiber neu) | 100-250 |

**Empfehlung des Agenten:** von Stufe 2 nur Audio und einfache Dienste angehen. Netz, Dateisysteme und Treiber bleiben im Kernel, solange es Cosmos und keine IOMMU gibt. Schätzungsfehler hier etwa Faktor 2.

### Stufe 3: Kernel als Update-Paket mit kleinem Loader (30-60 PT, Team 2-4 Wochen) **[Schätzung]**

- **Inhalt:** eigener UEFI-Stub (C, z. B. Ed25519 mit Monocypher) **oder** Limine plus Startzähler, A/B-Slots auf der ESP, „gut gestartet“-Markierung, automatischer Rückfall (15-30 PT). Kernel als Paket vom Typ `kernel` mit Ablage unter `boot/` und Anbindung an `UpdateController` und Installer (10-20 PT). Tests mit absichtlich kaputtem Kernel (5-10 PT).
- **Unabhängig** von Stufe 1 und 2, parallel möglich. **Bestes Verhältnis von Nutzen zu Risiko.** Braucht den Rollback aus Paketmanager (4) als Muster und einen eigenen Pakettyp.
- **Offen (vom Agenten nicht geprüft):** Eignung von Limine für Startzähler.

## 5. Paketmanager komplett (alle vier Punkte)

| Punkt | PT | Team | Hinweis |
| --- | --- | --- | --- |
| (1) Direkter Upload und Auslieferung statt Git-Branch: `publish.sh` per rsync in `releases/<n>` plus Umschalten auf `current` wie in `updater.sh`, Prüfung der Unveränderlichkeit auf dem Server, GPL-Quellen ablegen | 3-6 | 1-2 Tage | wird nötig, sobald einzelne Dateien 100 MB überschreiten (Ladybird ist Kandidat); Hosting und Upload-Zugang sind eine Entscheidung des Projekts |
| (2) Große Pakete: freien Platz vor dem Stufen prüfen, Wiederaufnahme per Range plus Teildatei, Katalog streamend parsen oder aufteilen | 5-12 | 2-4 Tage | FAT unter 1 GiB kein Problem, darüber nur mit ext2-Root |
| (3) Komprimierung je Datei, Hash über den entpackten Inhalt, neues optionales Manifestfeld mit Formatversion bzw. `min-kernel`, Grenzen gegen Entpackbomben | 8-15 | 3-5 Tage | `System.IO.Compression` braucht nativen zlib, im Kernel unwahrscheinlich; Kandidaten ZstdSharp, SharpZipLib (beide MIT), Kompatibilität mit .NET 10, Cosmos und NativeAOT ungeprüft; Protokoll verbietet heute Content-Encoding |
| (4) Rollback: vorheriges `active2` plus Versionen behalten (`pkg rollback`, aus Textshell und Recovery erreichbar), Aufräumregel „N Stände behalten“, Marker „v2 eingerichtet“ | 5-10 | 2-4 Tage | Rückstufen ist heute verboten; `PackageStore2` und Hosttests sind die Basis |

**Abhängigkeiten:** Vor Stufe 1 müssen (4) und der Platzcheck aus (2) stehen. (1) wird mit der ersten Datei über 100 MB nötig. (3) ist optional. Stufe 3 braucht (4) als Muster.

## 6. Größte Risiken

1. **NativeAOT-.NET auf der ZehOS-Linux-ABI:** GC, Thread-Suspend über Signale, `membarrier`, `/proc/self/maps`. Hält das nicht, wird der Desktop in C oder Rust neu geschrieben (+100-200 PT).
2. **Mehrere gleichzeitige Läufe und Rechte je Prozess** greifen tief in `CosmosLinuxRun` ein (Daten-Halten, Paketbindung, Energieaktionen).
3. **Leistung:** 1920×1080×4 sind rund 8 MB Kopie je Bild über PRESENT. Ein Compositor im Ring 3 braucht den Bildpuffer abgebildet und mit den Prozessen geteilte Puffer.
4. **Rückfall:** Bei defektem Desktop-Paket bleibt nur die Textshell. F4/Esc und Recovery müssen ohne Desktop im Kernel tragen.
5. **Tests:** Die Hosttests binden Kernquellen direkt ein. Nach der Trennung braucht es Fakes für die Client-Stubs. Die Goldens bleiben nutzbar, solange gleich gerendert wird.
6. **Cosmos-Fork:** Jede neue Kernelschnittstelle erhöht den Wartungsaufwand der Patches.

## 7. Vorgeschlagene Reihenfolge (Vorschlag des Agenten)

1. Stufe 0 (Prototyp).
2. Paketmanager (4) und (2), parallel dazu (1).
3. Stufe 3 (Loader, A/B, automatischer Rückfall), parallel zu Stufe 1 möglich.
4. Stufe 1.
5. Paketmanager (3) Komprimierung nach Bedarf.
6. Von Stufe 2 nur Audio und einfache Dienste.

## 8. Nicht geprüft und offene Fragen für den Planer

- NativeAOT-Laufzeitanforderungen im Detail (Stufe 0 klärt das).
- Eignung von Limine für Startzähler gegenüber einem eigenen UEFI-Stub.
- Stand von ZstdSharp oder SharpZipLib unter NativeAOT und Cosmos.
- Genaue Zahl der Aufrufstellen je Dienst (die Dateizählungen oben sind grob).
- Wie die Systemdienst-Schnittstelle zugeschnitten wird (Syscalls, Gerät oder Unix-Socket) und wie sich die Rechteprüfung aus `FileAccessControl` je Prozess abbilden lässt.
- Welche Apps in einen Desktop-Prozess gebündelt werden und welche eigene Pakete werden.
- Entscheidung über Hosting und Upload-Zugang für den Paketserver (Punkt 1) und über den Umgang mit dem Herausgeberschlüssel (bleibt außerhalb des Repositorys).
- Ob der Kernel-Pakettyp denselben Schlüssel wie die Kernelupdates oder einen eigenen verwendet.

## 9. Regeln, die jede Umsetzung beachten muss

- Neue Apps sind Pakete, keine Kernelbestandteile. Neue Hostfunktionen und Limits stehen in `docs/PAKETE_ERSTELLEN.md` und `docs/PACKAGE_FORMAT.md`.
- Der private Herausgeberschlüssel kommt nie ins Repository. Im Branch `packages` veröffentlichte Versionen sind unveränderlich. Der Merge in `packages` veröffentlicht sofort und erfolgt nur auf ausdrücklichen Auftrag eines Projektbenutzers.
- Änderungen an Cosmos-Patches oder am Cosmos-Pin nur mit Freigabe. Keine Issues oder PRs in Cosmos oder anderen Upstream-Repositories.
- Kernel- und Bootänderungen brauchen nativen Bau, Recovery-Bau und Gastlauf (QEMU und VMware), Schreibtests nur auf Kopien des Datenimages.
- Pro Paket ein unabhängiges Review vor dem PR (siehe `AGENTS.md`).
