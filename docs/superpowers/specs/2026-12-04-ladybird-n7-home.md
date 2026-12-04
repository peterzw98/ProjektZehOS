# Ladybird N7: schreibbares, dauerhaftes `/home/<benutzer>/` im Gast (Befund und Entwurf)

Auftrag: `agent-nweh-lead1`, #first 4.12. 11:36 („schreibbares persistentes /home/<benutzer>/ im Gast für N7-B5/B6“). Plan:
`docs/superpowers/plans/2026-12-02-ladybird-n7b-oberflaeche.md`, „Entschieden und offen“ Punkt 3. Gelesen auf `story/ladybird` `c0a041b5b`.
Nur Entwurf, kein Code.

## Befund

1. **Die Wurzel eines Paketstarts ist flüchtig.** Menüstart (`LoadAndRun`, `ProjektZeh/Runtime/CosmosLinuxRun.cs:631`) und `run --pkg` (`:354`) bauen
   `new PackageRootStore(lease.Index, new MemoryFileStore())`. Paketpfade (`usr`, `lib`, `etc` …) sind `-EROFS`, alles andere liegt im Arbeitsspeicher
   und endet mit dem Lauf (`ProjektZeh/Processes/Vfs/PackageRootStore.cs:10-14`). Ein `/home/…` gibt es dort nur im Speicher.
2. **`HOME=/`.** `LinuxRunEnvironment.cs:47` setzt `HOME=/`, `XDG_CACHE_HOME=/.cache`; `XDG_DATA_HOME` und `XDG_CONFIG_HOME` fehlen. Ladybird legt daher
   `$HOME/.local/share/Ladybird` (sqlite `Ladybird.db`) und `$HOME/.config` heute im Speicher an
   (`Libraries/LibCore/StandardPaths.cpp:230-271` in 6fba5b78). Downloads gingen nach `$XDG_DOWNLOAD_DIR` oder `$HOME/Downloads` (`:148-156`).
3. **Einziger dauerhafter Ort heute: `/save`** (N5-B, `SaveMountStore`, `ProjektZeh/Processes/Vfs/SaveFileStore.cs:252`; Einhängen `CosmosLinuxRun.cs:1210`).
   Er gilt nur mit `capability=storage`, liegt im App-Zustand (`SystemPaths.AppState`, nicht im Home) und puffert jede Datei ganz (16 MiB je Datei,
   64 MiB gesamt, zwei offene Handles sehen einander erst nach dem Schließen). Für Downloads und für den Ort „wie Firefox“ (Entscheidung Peter, Frage 3)
   passt das nicht: Downloads sollen im Dateimanager im Home erscheinen und können größer als 16 MiB sein.
4. **Was es schon gibt:** `DirectoryFileStore.Open(root, links, comparison, maxFileBytes, quota)` (`DirectoryFileStore.cs:292`) gibt einen Plattenordner
   als Linux-Speicher, unter `StorageLock` je Zugriff, mit Kontingent je Start (64 MiB Nettowachstum), Rename-Ersetzen und `mkdir` (das braucht B5 für
   `lesezeichen.lock`). Im Gast belegt (V7b, KVM smp1/smp4). Das Home des Desktopkontos kennt `UserSession.HomeDirectory`
   (Legacy `/data/home/<name>`, Root `/home/<name>`, `SystemPaths.cs:16-19`); Namen sind `[A-Za-z0-9_-]{1,32}` (`AccountService.cs:513`).
   Die Rechteprüfung für eine Plattenwurzel gibt es als `FileService.AuthorizeProcessRoot` (`FileService.cs:930`, höchstens 4096 Einträge).
5. **B5 erwartet** laut Patch auf `task/lb-n7-b5-lesezeichen` (`630f7787b`): `HOME` beginnt mit `/home/`, darunter `.ladybird/lesezeichen.tsv`, Ersetzen über
   Temp und `rename`, Sperre über `mkdir .ladybird/lesezeichen.lock`. Bei `HOME=/` bleibt die Leiste nur lesbar. Der Kernel muss also nur `HOME` setzen und
   den Ort dauerhaft machen; am Frontend ändert sich nichts.
6. Kein anderer `task/lb-n7-*`-Branch ändert `CosmosLinuxRun.cs`, `LinuxRunEnvironment.cs`, `Kernel.cs` oder `Processes/Vfs/` (geprüft per
   `git diff story/ladybird...<branch>`).

## Entwurf

**Grundsatz:** nicht das ganze Home einhängen, sondern nur die zwei Ordner, die B5 und B6 brauchen. Der Rest von `/home/<name>` bleibt im Speicher.

- Prozessansicht: `/home/<name>/` im Speicher (wird vor dem Start angelegt wie `/tmp`), darin zwei Einhängepunkte:
  - `/home/<name>/.ladybird` → Plattenordner `<HomeDirectory>/.ladybird`
  - `/home/<name>/Downloads` → Plattenordner `<HomeDirectory>/Downloads`
  Beide sind je ein `DirectoryFileStore`, nur angelegt, wenn sie fehlen.
- Umgebung: mit Einhängung `HOME=/home/<name>` und zusätzlich `XDG_DATA_HOME=/.local/share` und `XDG_CONFIG_HOME=/.config`. So bleiben Ladybirds sqlite-Profil
  und Konfiguration wie heute im Speicher, und es landet nichts anderes ungewollt auf der Platte. Ohne Einhängung bleibt `HOME=/`, und B5 bleibt nur lesbar
  wie vorgesehen.
- Bedingungen für die Einhängung (alle, sonst keine): Desktop- bzw. Shellsitzung angemeldet, `/data` eingebunden (wie `SaveRootPathFor`, `Kernel.cs:277`),
  Kontoname gültig, Paket der Programmdatei mit **`capability=files`**. Die Fähigkeit wird heute geparst (`PackageManifest2.cs:263`), aber nirgends benutzt;
  `docs/PACKAGE_FORMAT.md` beschreibt sie nicht. Vorschlag: sie bedeutet „Zugriff auf die Benutzerordner `~/.<paket>` und `~/Downloads`“. Das
  Ladybird-Paket trägt dann `capability=net` und `capability=files` (`scripts/build-ladybird-test-repo.py:154`).
- Vor dem Einhängen jeden der zwei Ordner mit `AuthorizeProcessRoot` prüfen (Eigentümer, keine fremden Rechteeinträge; klein, also billig). Scheitert das,
  wird nicht eingehängt, es gibt eine `LINUXRUN HOME`-Zeile mit dem Grund, und Ladybird startet mit `HOME=/`.

**Code (Vorschlag, je eine Datei, keine fremden):**

1. `Processes/Vfs/MountFileStore.cs` (neu, plattformunabhängig): `SaveMountStore` verallgemeinert auf mehrere Einhängepunkte mit mehrteiligem Pfad
   (`home/<name>/.ladybird`). Gleiches Verhalten: Elternordner listen den Namen mit, ein gleichnamiger Eintrag darunter ist verdeckt, `rename` über die
   Grenze `-EXDEV`, der Einhängepunkt selbst `-EBUSY`. `SaveMountStore` wird ein dünner Fall davon oder bleibt; das entscheide ich beim Umsetzen nach Diff-Größe.
2. `Runtime/CosmosLinuxRun.cs`: `MountHome(run)` neben `MountSave` (`:1335`); Umgebung für Paketstarts mit Einhängung ergänzen.
3. `Processes/LinuxRunEnvironment.cs`: `WithHome(environment, name)` ersetzt `HOME` und ergänzt die zwei XDG-Werte; `DirectoriesFor` legt `/home/<name>` an.
4. `Kernel.cs`: Haken `LinuxHomeEnvironment.HomeFor` (wie `AppSaveEnvironment.RootFor`, `Kernel.cs:165`) liefert Name und Plattenpfad des Kontos oder null.
5. `Packages/PackageManifest2.cs`: keine Änderung; nur `AllowsFiles` benutzen. `docs/PACKAGE_FORMAT.md` und `docs/LINUX_ABI.md` (V7, V28b/V37 HOME) nachziehen.
6. Hosttests: `MountFileStoreTests` (Auflösung, Listen, EXDEV, EBUSY, Verdeckung, Rename im Mount), `LinuxRunEnvironmentTests` (HOME und XDG).

**Nebenläufigkeit und Sperren:** keine neue Sperre. `DirectoryFileStore` nimmt pro Zugriff `StorageLock`, wie bei `run` von der Platte. Der Desktop-Dateimanager
kann gleichzeitig im selben Ordner arbeiten; das ist derselbe Fall wie bei einer Plattenwurzel heute (V7, Grenze „zweiter Akteur“). Es läuft nur ein Linux-Lauf
gleichzeitig (`busy`), also gibt es kein zweites Ladybird auf demselben Profil.

**Grenzen:**
- Kontingent 64 MiB Nettowachstum je Start und Einhängepunkt (`DirectoryFileStore.DefaultQuotaBytes`). Für die Abnahme von B6 (1 MiB) reicht das; größere
  Downloads brauchen eine eigene Zahl für `Downloads` (Vorschlag: 1 GiB = Dateigrenze), dafür eine Entscheidung.
- FAT: keine Symlinks, `chmod` ohne Wirkung, Namen mit `:` usw. werden abgelehnt. Ein Download mit solchem Namen scheitert mit `-EINVAL`; Ladybird muss den Namen
  bereinigen (B6).
- Eine durch `rename` ersetzte, noch offene Datei hält den Namen bis zum Schließen (`-EEXIST`, V7). Für B5 (Temp, schreiben, schließen, `rename`) unkritisch.
- Root-Profil (ext2) ungeprüft; die Gastläufe nutzen die FAT-Datenplatte (Legacy, `/data/home/<name>`).

## Prüfung (geplant)

- Hosttests neu und gesamt mit `-warnaserror`; nativer Bau `-warnaserror` (Testbau `ZehOSLinuxRun=true`), Plug-Prüfung entfällt (kein Plug).
- Gast KVM smp1 und smp4 auf einer isolierten Kopie des Datenimages: Konto anmelden, Ladybird aus dem Menü, `LINUXRUN HOME`-Zeile, B5-Patch setzt ein
  Lesezeichen, Neustart des Browsers, Lesezeichen da, Datei auf der Kopie per `mtools` sichtbar. Gegenproben: ohne Anmeldung `HOME=/` und Leiste nur lesbar;
  ein Paket ohne `capability=files` sieht kein `/home/<name>/.ladybird` auf der Platte; ein Schreiben nach `/home/<name>/x` bleibt nach dem Lauf nicht erhalten.
- Offen bleiben: TCG, VMware, Root-Profil.

## Entscheidungen für den Lead

1. Nur `.ladybird` und `Downloads` einhängen (Vorschlag) oder das ganze Home? Das ganze Home gibt Ladybird Schreibzugriff auf alle Dateien des Kontos,
   und `AuthorizeProcessRoot` scheitert ab 4096 Einträgen.
2. Freischaltung über `capability=files` (Vorschlag) oder für jedes Paket? Dazu: Ist die Bedeutung der Fähigkeit Planfrage oder Paketformat (Projektbenutzer)?
3. Kontingent für `Downloads` (64 MiB wie heute oder größer).
