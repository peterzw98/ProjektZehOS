# Phase K: Kernel als Paket mit automatischem Rückfall (Stufe 3)

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** Ein neuer Kernel wird als signiertes Paket in einen zweiten Startplatz gelegt. Kommt er nicht bis zur Markierung „gut gestartet“, startet
ohne Bedienung wieder der vorherige. Die Phase ist von L, D und S unabhängig.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Start | Limine 10.8.5, nur UEFI (`/EFI/BOOT/BOOTX64.EFI`); lädt `boot():/boot/ProjektZeh.elf` | `scripts/build-cosmos.sh:51`, `docs/handbuch/INSTALLATION.md:23` |
| Menü | `timeout: 3`, Einträge „ZehOS“ und „ZehOS (vorherige Version)“ mit `.elf.bak`; Rückfall nur von Hand | `Installer/InstallJob.cs:27` |
| Update | `zehos-update 1` (Version, Kernel, Größe, SHA-256), Ed25519, Kernel höchstens 64 MiB; Klartext-HTTP, Integrität über Signatur | `Update/UpdateManifest.cs`, `ManifestSignature.cs:10` |
| Ablauf | Marker `/boot/zehos-version.txt`, dann Kernel ersetzen (alt wird `.elf.bak`), dann ESP sichern; erkennt den Start aus der Sicherung am Marker | `Update/UpdateService.cs:52`, `FileUpdateTarget.cs:18` |
| Schreiben auf die ESP | geht zur Laufzeit über `FileService` (`/data` bzw. `/boot/efi`) | `FileUpdateTarget.cs` |
| Installer | MBR mit einer FAT32-ESP; GPT mit ESP 512 MiB und ext2-Root | `Installer/InstallJob.cs`, `GptInstallJob.cs` |
| UEFI-Variablen | der Kernel nutzt keine Runtime Services | kein Treffer für `SetVariable`, `BootNext` |
| Limine | kein Zähler, schreibt nichts, keine bedingte Konfiguration | Limine `CONFIG.md` |
| `update` in Recovery | Befehle sind nicht hinter `ZEHOS_PACKAGES` | `Kernel.cs:587` (nicht im Detail geprüft) |

## Blöcke

### K1: Startplätze A und B

- **Ziel:** Zwei gleichwertige Kernelplätze auf der ESP und eine Zustandsdatei (aktiver Platz, Platz im Versuch, Versuche übrig, Version je Platz,
  **zuletzt verworfene Version**, damit der alte Kernel sie nach einem Rückfall nicht sofort wieder anbietet).
  Der Installer legt beide an; bestehende Installationen (`.elf` und `.elf.bak`) werden beim ersten Update überführt.
- **Bereiche:** `Installer/InstallJob.cs`, `GptInstallJob.cs` (`BootConfig`), `Update/FileUpdateTarget.cs`, `Update/UpdateService.cs`, Tests
  (`InstallJobTests`, `GptInstallTests`, `UpdateServiceTests`), `docs/handbuch/INSTALLATION.md`.
- **Braucht:** nichts. Die Zustandsdatei muss so einfach sein, dass sie jede Variante aus N4 lesen kann (festes Binär- oder Textformat, atomar durch
  Umbenennen).
- **Zu klären im Block:** Passt die ESP bestehender MBR-Installationen für zwei Kernel (je bis 64 MiB)? Entfällt `.elf.bak`?
- **Abnahmeskizze:** frische Installation (MBR und GPT) startet von Platz A; Update schreibt nach B, ohne A anzufassen; Hosttests brechen nach jedem
  Dateischritt ab und finden immer einen startbaren Platz.

### K2: Rückfallmechanik

- **Ziel:** die in Tor GK gewählte Variante produktreif: Versuchszähler, Rückfall nach N Fehlversuchen, Markierung „gut gestartet“ durch den Kernel.
- **Bereiche:** je nach E1 ein neues Verzeichnis für das Vorschalt-Programm samt Bau in `scripts/build-cosmos.sh` und Installer, oder Runtime-Zugriff
  im Kernel; dazu `Kernel.cs` bzw. `SystemServices/BootService.cs` für die Markierung.
- **Braucht:** N4 mit Tor GK und E1, K1. Freigabepunkte: Cosmos-Patch bei `BootNext`; neue Abhängigkeit, falls das Vorschalt-Programm selbst
  Signaturen prüft (Monocypher, CC0 oder BSD-2).
- **Zu klären im Block:** Wann gilt ein Start als gut (Textshell bereit, Anmeldebildschirm sichtbar oder Anmeldung erfolgt)? Zu früh übersieht
  Fehler, zu spät rollt nach einem Stromausfall zurück. Muss das Vorschalt-Programm den Kernel prüfen, oder genügt die Prüfung beim Schreiben?
- **Abnahmeskizze:** siehe K4.

### K3: Kernel als Paket

- **Ziel:** Der Kernel erscheint im Paketkatalog als Paket vom Typ `kernel`; `update` bezieht ihn über die Paketquelle (HTTPS statt Klartext),
  prüft ihn und schreibt ihn über `FileUpdateTarget` in den inaktiven Platz.
- **Bereiche:** `Update/UpdateController.cs`, `UpdateService.cs`, `CosmosHttpUpdateSource.cs`,
  `Shell/`-Befehle für Update, Einstellungsseite Updates, `scripts/package2.py`, Release-Workflow, `docs/PACKAGE_FORMAT.md`.
- **Braucht:** P0b (Typ und erlaubter Pfad im Manifest), K1, E2; damit der Recovery-Bau aus dem Katalog aktualisieren kann, auch P5.
  Freigabepunkt: erster Merge eines Kernelpakets nach `packages`.
- **Empfehlung:** Das Kernelpaket geht **nicht** durch `PackageStore2` (der Bestand ist die schreibgeschützte Wurzel für Programme), sondern nur
  Katalog, Abruf und Prüfung werden geteilt. P4a dient als Muster für die Absturzfestigkeit, nicht als Code.
- **Kante zu P:** Ein Rückfall auf einen Kernel ohne Format 3 sperrt den ganzen Paketbestand, sobald ein Format-3-Paket aktiv ist (Regel in P0).
  K3 muss vor dem Schreiben prüfen, ob der Bestand zum Kernel im anderen Platz passt, und darf sonst das Aktivieren solcher Pakete nicht zulassen.
- **Zu klären im Block:** Bleibt der alte Weg (`zehos-update 1`) für eine Übergangszeit? `min-kernel` in Paketen und Kernelversion müssen
  zusammenpassen, wenn ein Rückfall auf einen älteren Kernel fällt: Pakete, die den neuen Kernel verlangen, dürfen dann nicht aktiv bleiben
  (Bezug zu P4a).
- **Abnahmeskizze:** Update aus dem Katalog im Gast; gefälschte Signatur, falsche Größe und kleinere Version werden abgelehnt; Recovery-Bau kann
  weiterhin aktualisieren.

### K4: Prüfung mit kaputtem Kernel

- **Ziel:** wiederholbarer Gasttest für den Rückfall.
- **Bereiche:** `scripts/` (nach dem Muster von `test-power-commands.ps1`), `docs/INSTALLER_UPDATES_TESTS.md`.
- **Braucht:** K2.
- **Abnahmeskizze:** drei Fälle auf QEMU (OVMF) und VMware, je mit Kopien der Images: Kernel hält sofort an; Kernel hängt nach dem Bildaufbau;
  Stromausfall während des Schreibens. In allen Fällen startet danach ein funktionierender Kernel, und `update` zeigt, welcher Platz verworfen wurde.

## Reihenfolge und Parallelität

```
N4 ──► GK ──┐
K1 ─────────┼──► K2 ──► K4
            └──► K3   (zusätzlich P0b, E2, für Recovery P5)
```

K1 kann sofort beginnen und läuft parallel zu N4. K2 und K3 berühren verschiedene Dateien (Loader und Markierung gegenüber Paketquelle) und können
nebeneinander laufen; gemeinsam ist nur `Update/UpdateService.cs`, das K1 vorher umbaut. Ohne Tor GK bleiben K1 und K3 sinnvoll: zwei Plätze und
Kernel aus dem Katalog, Rückfall dann weiter über das Menü.
