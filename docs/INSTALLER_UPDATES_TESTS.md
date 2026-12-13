# Installer und Updates: Prüfungen vom 13. bis 15. November 2026

Die Abschnitte sind chronologisch. Frühere Abschnitte beschreiben jeweils den damaligen Stand (zunächst Text-Einrichtung und 1024×768-Bootmenü); maßgeblich für QEMU ist der Abschnitt „Abschluss nach Rebase auf master und Desktop-Stil“ mit seinem letzten Review; VMware ist gesondert aufgeführt.

**Nachtrag vom 15. November 2026:** Die anschließend umgesetzte Korrektur für VMware-Zeitkalibrierung und LAI-Ausschalten ist mit erneuter Installer-/Plattenprüfung unter Workstation 26.0.1 in [VMWARE_STABILITY_TESTS.md](VMWARE_STABILITY_TESTS.md) dokumentiert. Der dort beschriebene seltene PS/2-ACK-Fehler bleibt offen; die ursprünglichen Fehlerbefunde unten bleiben als Verlauf erhalten.

## Umfang und Umgebung

Cosmos Gen3 **3.0.94**, BouncyCastle **2.7.0**, SDK **10.0.112**, Linux x64, QEMU **10.2.2**, OVMF aus `/home/laser/Projects/.cosmos-tools/usr/share/edk2/x64/`. Keine Paket-, SDK- oder Werkzeugversion wurde geändert. Alle Images, Firmware-VARS-Kopien, Payloads und Gastprotokolle liegen unter dem ignorierten `.tools/e2e/`. Es wurden ausschließlich frisch angelegte beziehungsweise für diesen Ablauf angelegte Testimages beschrieben.

Die neue Installation arbeitet über `IInstallService` und `IInstallJob`; der vorgegebene Vertrag ist unverändert. `InstallService` übernimmt Zielschutz und `InstallJob` die Zustände und 64-KiB-Kopierschritte. `CosmosInstallService`/`CosmosInstallTarget` binden Ressourcen, MBR, FAT und Geräte-Puffer an. Erfolgsabschluss und Fehlerbereinigung geben den eigenen Mount wieder frei. Der spätere grafische Assistent ist nicht Bestandteil dieser Backendänderung; der Installer startet vorerst zur Textshell.

Der Updatedienst trennt Quelle, Prüfung und Dateiaustausch. `FileUpdateTarget` verwendet die erweiterte bestehende `FileService`-Ersetzungslogik mit Wiederherstellung und fester `.bak`. Die Laufwerkswurzel ist im Gast `/data`; physische Bootpfade `/boot/...` entsprechen daher `/data/boot/...`. Die administrativen Shellbefehle prüfen ihre Berechtigung vor jedem Dienstzugriff. Das Live-Installer-ISO stellt eine lokale Einrichtungssitzung ohne persistente Benutzerkonten bereit.

## Builds und Hosttests

Die folgenden Befehle wurden vom Repository-Stamm mit den vorhandenen Werkzeugen ausgeführt:

```bash
export PATH=$PATH:$HOME/.dotnet/tools:$HOME/.cosmos/tools/qemu:$HOME/.cosmos/tools/xorriso
dotnet --version
cosmos check
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
dotnet build ProjektZeh/ProjektZeh.csproj -c Release -p:Version=0.1.0
dotnet build ProjektZeh/ProjektZeh.csproj -c Release -p:Version=0.1.0 -p:ZehOSRecovery=true
dotnet build ProjektZeh/ProjektZeh.csproj -c Release -p:Version=0.1.0 \
  -p:ZehOSInstaller=true -p:ZehOSPayloadDir="$PWD/.tools/e2e/payload"
dotnet build ProjektZeh/ProjektZeh.csproj -c Release -p:Version=0.2.0
```

Ergebnis: **260 Hosttests bestanden**, alle vier nativen Varianten **0 Warnungen, 0 Fehler**. `cosmos check` bestätigt die benötigten Werkzeuge; `dotnet --version` liefert `10.0.112`. Zusätzlich wurde der Installer mit `-p:ZehOSRecovery=true` gebaut und im Gast zur erfolgreichen Installation verwendet.

Vor jedem weiteren Kernelbuild wurden die Ausgaben aus `ProjektZeh/bin/Release/net10.0/linux-x64/` getrennt nach `.tools/e2e/verified-normal`, `verified-recovery`, `verified-installer` und `verified-update` kopiert. Die Installer-Payload enthält den normalen 0.1.0-ELF und das unveränderte `BOOTX64.EFI` aus `cosmos.build.common/3.0.94/tools/Limine`. Die Standardversion ohne `-p:Version` wurde mit `dotnet msbuild ProjektZeh/ProjektZeh.csproj -getProperty:Version` als `0.1.0` geprüft.

Hosttests prüfen insbesondere strikt geparste Versionen und Manifestbytes, gültige und manipulierte Signaturen, gleiche/ältere Versionen, falsche Größe und SHA-256, lokale Offlinepakete ohne Netzwerk, gesperrte Nichtadministratoren, HTTP-Fehler und begrenzte Antworten, Austausch mit bestehender Sicherung und Wiederherstellung nach Umbenennungsfehlern. Installationsprüfungen erfassen Kopiergrenzen, Zustandsfortschritt, Abbruch nach Fehlern, Mindestgröße, Startmedium und explizite Löschbestätigung. Nach Beginn des Austauschs bleibt ein weiterer Updateversuch bis zum Neustart gesperrt, auch wenn Austausch oder Versionsmarker einen Fehler melden.

## QEMU-Ablauf

Die erweiterten Gastprüfungen liefen mit **TCG**, da `/dev/kvm` in dieser Sitzung nicht verfügbar war. Der direkte QEMU-Aufruf umgeht die Ablehnung zusätzlicher Argumente durch `cosmos run`. Dies ist die tatsächlich verwendete Konfiguration des abschließenden Installationslaufs:

```bash
truncate -s 256M .tools/e2e/verified-install256.img
cp /home/laser/Projects/.cosmos-tools/usr/share/edk2/x64/OVMF_VARS.4m.fd .tools/e2e/verified-install-vars.fd
$HOME/.cosmos/tools/qemu/qemu-system-x86_64 \
  -machine q35 -accel tcg -cpu max -m 512 \
  -drive if=pflash,format=raw,readonly=on,file=/home/laser/Projects/.cosmos-tools/usr/share/edk2/x64/OVMF_CODE.4m.fd \
  -drive if=pflash,format=raw,file=.tools/e2e/verified-install-vars.fd \
  -drive if=none,id=osdisk,format=raw,file=.tools/e2e/verified-install256.img \
  -device ide-hd,drive=osdisk,bus=ide.0 \
  -drive if=none,id=setup,media=cdrom,format=raw,file=.tools/e2e/verified-installer/ProjektZeh.iso \
  -device ide-cd,drive=setup,bus=ide.1 -boot order=d \
  -display none -serial file:.tools/e2e/verified-install-serial.log \
  -qmp unix:.tools/e2e/verified-install.qmp,server=on,wait=off \
  -netdev user,id=net0 -device e1000e,netdev=net0 \
  -action shutdown=poweroff,reboot=reset
```

`truncate` wurde jeweils nur nach Prüfung verwendet, dass der neue Imagename noch nicht existiert. QMP sendete echte Tastaturereignisse; Bildschirmaufnahmen und serielle Diagnosen dienten der Kontrolle. Der Plattenstart verwendet dieselben Firmware-/Plattenargumente, entfernt beide `setup`-Argumente und startet mit `-boot order=c`.

Der geprüfte Ablauf:

1. `setup list` bietet `sata0` mit 268435456 Bytes und null Partitionen an. `setup install sata0` führt Partitionierung, Formatierung, Kopieren, Bootkonfiguration und Aushängen erfolgreich aus; anschließend `shutdown`.
2. `sfdisk --json` bestätigt einen MBR und genau eine Partition vom Typ `ef`, Start 2048, Länge 522240 Sektoren. Ohne ISO startet ZehOS 0.1.0 und bindet die Partition über das unveränderte `Mount("sata0")` unter `/data` ein. Die lokale Administratoranlage gelingt.
3. Der 0.2.0-Kernel wird mit einem Manifest und einer 64-Byte-Signatur auf dem Host bereitgestellt. Signiert wurde mit `openssl pkeyutl -sign -rawin -inkey "$HOME/.config/zehos/update-signing.pem" -in .tools/e2e/update020/update-manifest.txt -out .tools/e2e/update020/update-manifest.sig`. Der private Schlüssel wurde nicht in das Repository kopiert.
4. `python3 -m http.server 8000 --bind 0.0.0.0 --directory .tools/e2e/update020` bedient `update source 10.0.2.2:8000`, `update check` und `update install`. Der Gast erhält per DHCP `10.0.2.15`; der Server protokolliert erfolgreiche HTTP/1.0-GETs für Manifest, Signatur und Kernel. Der Gast bestätigt Signatur/Version und erfolgreiche Installation.
5. `reboot` startet den installierten 0.2.0-Kernel; `/data` bleibt eingebunden und das Konto ladbar. Nach sauberem Shutdown sind aktiver ELF und `.bak` SHA-256-identisch zu den gebauten 0.2.0- und 0.1.0-Payloads. Der Versionsmarker enthält `0.2.0`.
6. Im tatsächlichen Limine-Menü wird **ZehOS (vorherige Version)** ausgewählt. Der Gast startet 0.1.0 und mountet `/data` erneut. Die Menüdatei enthält beide verlangten Namen, drei Sekunden Timeout und 1024×768×32.

Weitere Gastprüfungen: Installer plus Recovery auf einer zweiten frischen Platte; ein zusätzlich als SATA-Platte angeschlossenes ISO erscheint nicht in `setup list` und wird auch bei ausdrücklichem Namen und `--erase` als Startmedium abgewiesen. Sein SHA-256 bleibt unverändert. Eine erneute Installation auf die eingerichtete Zielplatte ohne `--erase` wird verweigert. Normal- und Recovery-ISO ohne Datenplatte starten; `version`, `echo`, `uptime`, F4/Esc im normalen Build und geordnetes `shutdown` funktionieren. Ein Rückfallstart ersetzt keine Dateien und behält die beiden Kernel bei.

## Grenzen und fehlgeschlagene Vorprüfungen

Die Sandbox blockierte zunächst den lokalen VSTest-Socket und den MSBuild-Taskhost. Die autorisierten Prüfungen wurden anschließend mit dem erforderlichen lokalen Socketzugriff erfolgreich ausgeführt. Ein anfangs zu streng formulierter HTTP-Test erwartete exakt `IOException` statt der zutreffenden Unterklasse `EndOfStreamException`; die Assertion wurde korrigiert. Ein weiterer Test hatte versehentlich schon die Konstruktion einer Quelle als Netzwerkzugriff behandelt; nun prüft er den tatsächlichen Lesezugriff. Beide Tests bestehen im genannten Gesamtstand.

`pwsh` ist nicht installiert. Die PowerShell-Helfer wurden daher nicht ausgeführt; direkte QEMU-Läufe prüften geordnetes Shutdown und Reboot mit `-action shutdown=poweroff,reboot=reset`. Kein zusätzlicher GDB-/Energie-Helfertest wurde behauptet.

VMware und echte Hardware bleiben offen. Im Gast wurden numerische IPv4-Quellen und `e1000e` verwendet; die DNS-API und die vorhandenen `E1000EDriver`-/`VirtioNetDriver`-Typen wurden am installierten Paket geprüft, aber DNS-Namensauflösung und virtio-net nicht im Gast nachgewiesen. Das vollständig lokale Update ist hostgetestet; eine gesonderte Offline-Gastprüfung steht aus. Der Installer unterstützt als Startmedium das ausgelieferte ISO, einschließlich roh auf einen Datenträger geschriebener ISO-Kopien; eine auf FAT entpackte Installation des Live-Mediums ist nicht unterstützt. Stromausfallsicherheit, BIOS-Start installierter Systeme und Datenmigration gehören nicht zum Entwurf.

## Grafischer Assistent nach der Zusammenführung

Nach Zusammenführung von Backend, Release-Werkzeugen und `SetupWizard` wurde der vollständige Ablauf erneut mit den Release-Artefakten aus `scripts/build-release.sh 0.1.0` und `0.2.0` geprüft (QEMU 10.2.2, KVM, `q35`, OVMF, 512 MiB, `e1000e`). 275 Hosttests und die Python-Helfertests bestehen.

1. `ZehOS-Setup-0.1.0.iso` startet direkt in den Assistenten. Ziel war eine frische 256-MiB-Platte mit vorhandener Linux-Partition (`sfdisk`, Typ `83`). Das ISO-Laufwerk erscheint nicht in der Liste; die vorhandene Partition löst Warnung und die Pflichtbestätigung „Alle Daten auf sata0 löschen“ aus. Hinweise, Bestätigung, Fortschritt und Abschlussseite wurden per QMP-Tastatureingaben bedient; „Neu starten“ löst den Neustart aus.
2. Danach enthält die Platte genau eine Partition Typ `ef` ab 2048. Ohne ISO startet ZehOS 0.1.0, bindet `/data` ein und verlangt die Administratoranlage.
3. `scripts/sign-update.py` signiert das 0.2.0-Manifest, `scripts/update-mirror.py --dir` stellt es bereit. `update check` gegen einen fremden Dienst auf Port 8080 meldet sauber `404 Not Found`; nach `update source 10.0.2.2:8090` folgen geprüfte Version, `update install` und nach `reboot` ZehOS 0.2.0.
4. Im Limine-Menü startet **ZehOS (vorherige Version)** wieder 0.1.0.
5. `ZehOS-0.2.0.iso` startet ohne Datenplatte bis Textshell und Desktop.

Nicht erneut geprüft: Recovery-Build nach der Zusammenführung (die Verdrahtung betrifft nur `ZEHOS_INSTALLER`), VMware, echte Hardware, Mausbedienung des Assistenten im Gast und der GitHub-Release-Workflow selbst.

## Korrekturen nach dem unabhängigen Review

Das Review fand keine Blocker. Behoben und erneut geprüft (278 Hosttests, 11 Python-Tests, native Releases 0.1.0/0.2.0 mit 0 Warnungen, QEMU/KVM/OVMF):

- **Rückfallstart verdrängt den funktionierenden Kernel:** `update check` vergleicht zusätzlich mit `/boot/zehos-version.txt`. Nach einem Rückfallstart muss das Update neuer als die installierte Version sein und ersetzt nur den Hauptkernel; `.bak` bleibt. Im Gast nach Start von **ZehOS (vorherige Version)** (0.1.0 bei installierter 0.2.0) geprüft: Das erneute Angebot von 0.2.0 wurde damals verweigert; seit dem letzten Review ist dieselbe Version erlaubt (siehe unten). Das Einspielen einer neueren Version im Rückfallstart ist im Gast geprüft.
- **Daten ohne erkannte Partition:** Leer gilt nur eine vollständig als leer gelesene Platte bis 1 GiB (zweites Review durch Codex: Randprüfung genügte nicht); sonst verlangen Assistent, `setup install` und `InstallService` die Löschbestätigung. Im Gast: frische leere Platte ohne Bestätigung, eine ganze FAT32-Platte ohne Partitionstabelle wird von Cosmos als eine Partition erkannt und ebenfalls bestätigungspflichtig. Der Fall „Daten ohne Partition“ ist hostgetestet, nicht im Gast nachgestellt.
- **Versionsmarker:** Er wird vor dem Kernel geschrieben und nach einem Austauschfehler zurückgesetzt, damit ein Rückfallstart nie als normaler Start erscheint (hostgetestet).
- **Download-Grenze:** Der Kernel wird höchstens in der signierten Manifestgröße gelesen; das Manifest begrenzt die Größe auf 64 MiB.
- **Rückfalleintrag nach Neuinstallation:** Der Installer schreibt auch `ProjektZeh.elf.bak`; der Eintrag startet im Gast direkt nach der Installation.
- **Workflow:** Kein `workflow_dispatch` mehr; Releases entstehen nur aus `v*.*.*`-Tags.
- **Doppelter Fehler beim Ersetzen:** Die ältere Sicherung bleibt unter ihrem Ausweichnamen, solange das Original noch unter `.bak` liegt.
- **Installer-Build:** registriert `update` nicht mehr.
- **Neu gefunden:** Nach einem Warmstart hing die erste Updateverbindung; Ursache und Abhilfe siehe `docs/COSMOS_SUPPORT.md`. Danach geprüft: Installation, Updateprüfung, `reboot`, erneute Prüfung, Installation und Start von 0.2.0.

Offen: Zeitlimit bei einem Spiegel, der nach Verbindungsaufbau nicht antwortet; Schutz des Signaturgeheimnisses über eine GitHub-Umgebung mit Tag-Regel (Repository-Einstellung).

## Abschluss nach Rebase auf master und Desktop-Stil (14. November 2026)

Der Branch wurde auf master `aa35e79` (Benutzerverwaltung #27, Desktop-Einstellungen #28) umgesetzt. Der Assistent verwendet jetzt Theme, Hintergrund, Fensterrahmen und `UiButton` des Desktops und skaliert für 1920×1080; das installierte Bootmenü folgt dem ISO (Full HD, 1024×768, vorherige Version). Ein weiteres Codex-Review fand zwei Punkte, beide behoben: Der Versionsmarker wird vor dem Kernel geschrieben und nach einem Austauschfehler zurückgesetzt; leer gilt nur eine vollständig gelesene Platte bis 1 GiB.

Nachweise: 312 Hosttests und 11 Python-Tests; native Builds 0.1.0/0.2.0/0.3.0 (normal und Installer) sowie Recovery jeweils 0 Warnungen/0 Fehler. Recovery startet in die Textshell. Vollständiger Gastablauf in einem Skript (QEMU/KVM, OVMF, 1024 MiB, `e1000e`, frische 256-MiB-Platte):

1. Assistent in Full HD: Hinweise, Zielplatte, Installation, Abschluss; danach genau eine Partition Typ `ef`.
2. Plattenstart 0.1.0, Administratoranlage, `update check`/`update install` über `scripts/update-mirror.py`, `reboot` (Warmstart) → 0.2.0.
3. Rückfalleintrag → 0.1.0; `update check` lehnte 0.2.0 ab (damalige Regel „neuer als installiert“); Spiegel mit 0.3.0: Prüfung und Installation im Rückfallstart.
4. `reboot` → 0.3.0; Rückfalleintrag startet weiterhin 0.1.0, `.bak` blieb also unverändert.

Weiterhin offen: VMware, echte Hardware, PowerShell-Helfer (`pwsh` nicht installiert), Zeitlimit bei einem nach Verbindungsaufbau schweigenden Spiegel, ein tatsächlicher Lauf des Release-Workflows auf GitHub sowie die Mausbedienung des Assistenten im Gast.

### Letztes Review (14. November 2026)

Keine Blocker. Umgesetzt: Die Leerprüfung läuft pro Platte nur einmal (bis zum Beschreiben) und höchstens über 256 MiB, damit der Assistent nicht wiederholt stillsteht. Im Rückfallstart ist dieselbe Version erlaubt, damit ein unvollständiger Austausch wiederholt werden kann; `.bak` bleibt geschützt (hostgetestet). Die Netzwerkmeldung erscheint nicht mehr im Installer-Build. Nicht umgesetzt: Scheitert nach erfolgreichem Austausch nur das Löschen der älteren Sicherung, meldet `update install` einen Fehler und setzt den Marker zurück. Der nächste Start gilt dann als Rückfallstart; dieselbe Version lässt sich erneut einspielen, eine `.zehos-*.bak` kann liegen bleiben. Eine stille Behandlung hätte ein verdecktes Fehlerfeld erfordert.

**Neu gefunden beim Gasttest nach dem Review:** Ein frisch gebautes Setup-ISO blieb in Limine mit `PANIC: Conflict detected for request ID` stehen. Ursache: Der eingebettete normale Kernel enthält dieselben Limine-Requests; Limine durchsucht das Installer-ELF an 8-Byte-Grenzen. Im älteren Build lagen nur 3 der 18 Kopien ausgerichtet, im neuen 12. Der Start hing also vom Zufall der Ausrichtung ab. Der Kernel wird jetzt beim Build bitinvertiert eingebettet und beim Installieren zurückgewandelt (Codex). Danach enthält das Installer-ELF die Kennung so oft wie der normale Kernel (9×). Geprüft im Gast mit zwei Platten: 512 MiB als „unklar“ mit Löschwarnung, 200 MiB als leer; Zurück/Weiter ohne erneute Prüfung, Installation nur auf `sata1` (`sata0` blieb unberührt), anschließend Start von 0.3.0 allein von dieser Platte.

Screenshots: [Willkommen](images/installer/01-welcome.png), [Hinweise](images/installer/02-license.png), [Zielplatte](images/installer/03-disk.png), [Bestätigung](images/installer/04-confirm.png) und [Fortschritt](images/installer/05-installing.png) (beide Hostrendering derselben Oberfläche), [Abschluss](images/installer/06-done.png), [Update](images/installer/07-update.png), [Update im Rückfallstart](images/installer/08-fallback-update.png), [Bootmenü](images/installer/09-bootmenu.png).

## VMware Workstation (15. November 2026)

Host: Manjaro Linux, Kernel 7.2.9, Intel Core Ultra 9 185H. VMware Workstation **26.0.1** (Build 25688693) aus dem AUR-Paket `vmware-workstation` (Bundle-SHA-256 laut PKGBUILD geprüft), Module `vmmon`/`vmnet` über DKMS. Die VMs lagen unter dem ignorierten `.tools/`, jeweils mit **neu angelegter** 256-MiB-Platte (`vmware-vdiskmanager -t 0`) an `sata0:0`; vorhandene Images wurden nicht verwendet. Bedient wurde über den VMware-eigenen VNC-Server (`RemoteDisplay.vnc.*`, nur `127.0.0.1`) mit Tastaturereignissen und Bildschirmfotos, Diagnose über `serial0` in eine Datei.

Wesentliche VMX-Einstellungen: `firmware = "efi"`, Secure Boot aus, 1024 MiB, 1 vCPU, `guestOS = "other-64"`, Setup-ISO an `ide1:0`, `ethernet0.virtualDev = "e1000e"`. E1000e ist ein PCIe-Gerät: Ohne PCIe-Brücke (`virtualDev = "pcieRootPort"`) meldet VMware `msg.pci.noslotavail` und `vmware-vmx` bricht mit SIGSEGV ab. Dieser Lauf nutzte `pciBridge4`–`7` und `ethernet0.pciSlotNumber = "160"`. Seit dem 7. Dezember 2026 ist belegt (Workstation 26.0.1 unter Linux, #925): `pciBridge0` und `pciBridge4` mit `functions = "8"` wie in `scripts/start-vmware.ps1` genügen, den Steckplatz 160 vergibt VMware dann selbst. Eine einmal von VMware eingetragene ungültige Slotnummer muss dafür wieder aus der VMX entfernt werden.

Geprüft wurden zwei Läufe: zuerst mit einem vorliegenden Setup-ISO (Stand vor `cf1b143`), dann auf Wunsch im Kanal mit frisch aus `origin/master` `cf1b143` gebautem `scripts/build-release.sh 0.1.0` (Build erfolgreich, 0 Warnungen, 0 Fehler). Beide Läufe ergaben bei Installation und Plattenstart dasselbe Bild; Abweichungen in Lauf 1 sind angegeben:

1. `ZehOS-Setup-0.1.0.iso` startet unter UEFI. `VmwareSvgaDriver` übernimmt die Anzeige mit 1920×1080×32, der Assistent erscheint in Full HD. `AhciDriver` meldet `1 sata ports of 30 implemented`; die übrigen Ports werden nacheinander ohne Gerät gemeldet, was den Start sichtbar verlängert.
2. Der Assistent wurde vollständig per Tastatur bedient (Enter, Leertaste, Tab). Die Zielliste zeigt nur `sata0` (256 MB, keine Partitionen), nicht das ISO-Laufwerk. Die Bestätigungsseite meldet „Die Platte ist leer“; die Installation endet mit „ZehOS 0.1.0 wurde auf sata0 installiert“.
3. Nach Trennen des ISO und „Neu starten“ startet ZehOS von der Platte, bindet `/data` ein und verlangt die Administratoranlage. In Lauf 1 fiel nach diesem Warmstart die Tastatur aus (siehe unten). Die Anlage gelang dort erst nach einem harten Ausschalten: Der erste kalte Start lud noch das ISO, weil es in der VMX weiter `startConnected` war; der zweite kalte Start lief ohne ISO von der Platte. Danach erscheint der Desktop; in der Textshell (F4) liefern `version` `ZehOS 0.1.0.0; Cosmos 3.0.94.0`, `whoami` das Administratorkonto mit Home unter `/data/home/` und `df` 263224320 Bytes gesamt.
4. Lauf 1: Nach `reboot` startet das installierte System erneut, bindet `/data` ein und die Anmeldung mit dem angelegten Konto gelingt.
5. Die Platte wurde nach dem Ausschalten auf dem Host geprüft (`qemu-img convert`, `sfdisk`, `fsck.fat -n`, schreibgeschützter Loop-Mount einer Kopie): MBR mit genau einer Partition Typ `ef`, Start 2048, 522240 Sektoren; FAT32 ohne Fehler (nur die nicht gepflegte FSInfo-Freizählung wird erwähnt). Vorhanden sind `/EFI/BOOT/BOOTX64.EFI`, `/boot/ProjektZeh.elf`, `/boot/ProjektZeh.elf.bak`, `/boot/limine/limine.conf` und `/boot/zehos-version.txt` mit `0.1.0`. In Lauf 2 sind Kernel und `.bak` SHA-256-identisch zum gebauten `ProjektZeh-0.1.0.elf`.

### Fehler unter VMware

- **Zeitkalibrierung:** Die PIT-basierte Kalibrierung in Cosmos (`[LocalAPIC] Timer calibrated`, `[X64HAL] TSC frequency`) lieferte in 5 von 7 Starts falsche TSC-Werte: 43,0 GHz, 53,2 MHz, 85,5 GHz, 13,9 GHz und 31,6 GHz statt etwa 3,07 GHz. Kalte und warme Starts waren betroffen. Die Uhr läuft entsprechend falsch: `uptime` stieg bei 85,5 GHz in 31 s Hostzeit um 1,1 s, bei 31,6 GHz um 3,0 s; bei 53,2 MHz lief sie dagegen etwa 58-fach zu schnell (Bootprotokoll bei rund 246 s statt einiger Sekunden). In dem Start mit 53,2 MHz (Warmstart über „Neu starten“ des Assistenten) war zusätzlich der LAPIC-Timer mit 68 statt 4123 Ticks/ms kalibriert und `Ps2KeyboardDriver` meldete `the keyboard did not pass its self test`; ohne Tastatur ließ sich das installierte System nur noch durch Ausschalten verlassen. Ein kalter Neustart behob dies.
- **Ausschalten:** `shutdown` erreicht `lai_enter_sleep(S5)`, bricht aber in `_PTS(5)` der VMware-DSDT mit `LAI PANIC: lai_perform_read: The laihost_pci_read{b,w,d} functions need to be implemented` ab. Der Gast hält die CPU an (`msg.monitorevent.halt`), die VM bleibt eingeschaltet und musste hart beendet werden. Das Dateisystem war danach in beiden Läufen konsistent.
- Die fehlenden LAI-Hostfunktionen liegen in Cosmos 3.0.94 (`lai_host.c` stellt nur `laihost_pci_read`/`laihost_pci_write` bereit). Der Kalibrierungsfehler tritt in der Cosmos-Kalibrierung auf; ob die Ursache in Cosmos oder in der PIT-Emulation von VMware liegt, ist nicht eingegrenzt. Der Installer selbst ist nicht beteiligt. In QEMU wurde beides bisher nicht beobachtet; das Ausschalten ist dort mit `-action shutdown=poweroff,reboot=reset` geprüft, die Kalibrierung nicht systematisch über viele Starts.

### Nicht geprüft oder nicht aussagekräftig

- Mausbedienung: VMware-VNC liefert absolute Zeigerpositionen; der Zeiger im Gast bewegte sich nicht. Ob die Maus im VMware-Fenster mit echter Eingabe funktioniert, ist damit offen.
- VMware-VNC verwendet die Tastaturtabelle `us`, der Gast das deutsche Layout; Sonderzeichen wurden daher übersetzt eingegeben. Das ist eine Eigenschaft des Prüfaufbaus.
- `/data/boot` ist auch für Administratoren gesperrt (`Zugriff verweigert`), weil der Installer keine Rechteeinträge dafür anlegt; die Dateien wurden deshalb auf dem Host geprüft. Das Verhalten ist plattformunabhängig.
- Updates, Rückfalleintrag, Recovery-Build, Netzwerk in VMware, VMware unter Windows sowie echte Hardware wurden an diesem Tag nicht geprüft; für VMware unter Linux siehe den nächsten Abschnitt.

## VMware Workstation: Installation, Update und Rückfallstart (7. Dezember 2026)

Block #925, `master` `5f8312cc8` (Cosmos `3.0.97-zehos.6-smp.22`), VMware Workstation 26.0.1 unter Linux, Intel Core Ultra 9 185H, 4096 MiB, UEFI, `e1000e` an der NAT. Aufbau und übrige Zellen stehen in der [Plattformmatrix](COSMOS_SUPPORT.md#plattformmatrix-nachprüfung-vmware-925-7-dezember-2026). Kernel A trägt `-p:Version=0.8.901`, Kernel B `0.8.902`, beide mit einem frisch erzeugten Update-Testschlüssel (`ZehOSUpdateTestKeyPath`); der Produktionsschlüssel wurde nicht benutzt. Alle Platten waren neu angelegt. Die Skripte liefen unverändert, nur der QEMU-Aufruf startete eine VMware-VM; nach dem Ausschalten im Gast wurde die Platte für die Offlineprüfungen zurückgewandelt.

| Fall | vCPUs | Ergebnis |
| --- | --- | --- |
| Grafischer Assistent (Setup-ISO, Root-Profil): Hinweise, 32-GiB-Platte, Löschbestätigung und GPT mit ext2 per Maus und Tastatur, Installation | 2 | bestanden, 1 Lauf |
| ISO getrennt, „Neu starten“ (Warmstart): Start von der Platte, Profil `Root`, Konto anlegen, `version`, `df`, `shutdown` schaltet die VM aus | 2 | bestanden, 1 Lauf |
| Update über HTTP vom Host (`update source`, `check`, `install`, `reboot`): danach läuft 0.8.902 | 4 | bestanden, 1 Lauf |
| P5 (`test-power-guest.py`): Offline-Update im Profil `Root`, Neustart in B, `.bak` = A (SHA-256), Root sauber, Eintrag „vorherige Version“ im Limine-Menü startet A mit 1024×768, sauberes Ausschalten | 1 und 2 | PASS, je 1 Lauf |
| `test-installer-gpt-guest.py --run-cases` (Payload ohne Root-Profil): 32 GiB installiert und offline geprüft, Konto auf der ESP, G2 (Rückfall ohne Hauptkernel), G3, G4, G5, G7 | 2 | alle genannten PASS, 1 Lauf |
| G6-Ziele, G8 und G9 (Abbruch mitten im Kopieren) | | nicht geprüft: das Ersatzprogramm übernimmt die Platte nach hartem Beenden nicht |
| 64 und 128 GiB, 4 vCPUs für P5, Migration, VMware unter Windows, echte Hardware | | nicht geprüft |

Ein erster P5-Lauf mit 2 vCPUs scheiterte erst an der Menüauswahl: Das Skript drückt 16-mal „Pfeil runter“; unter VMware nimmt Limine jeden Druck an und springt am Ende um, sodass wieder der erste Eintrag gewählt war. Mit genau einem Druck bestand P5. Die Fehler vom 15. November (falsche Zeitkalibrierung, hängendes `shutdown`) traten in diesen Läufen nicht auf.

## Zwei Startplätze (K1b, QEMU/KVM geprüft, VMware offen)

Gastprüfung am 13. Dezember 2026 (QEMU/KVM, OVMF, Root-Platte GPT/ext2, Kernel mit Update-Testschlüssel, Stand `d63781531`, isolierte Image-Kopien; offline mit `mtype`/`mdir`, `fsck.fat`, `e2fsck`). VMware ist nicht geprüft. Die Fälle:

| Fall | Erwartung |
| --- | --- |
| Update aus alter Installation | beide Kerneldateien und `zehos-slots.txt` liegen vor; Neustart lädt Platz B; alte Dateien sind weg |
| Zweites Update | Platz A wird geschrieben und startet danach |
| Anderen Platz manuell starten, dann aktualisieren | das Update ersetzt den nicht gestarteten Platz; `update check` verlangt keine Version unter der des aktiven Platzes |
| QEMU an drei Schreibgrenzen beenden | prüfen, ob das System startet und ein weiteres Update möglich ist; dies ist eine Prüferwartung, keine Garantie |

Ergebnisse: Fall 1 bestanden (`kernel-a` = alter Kernel, `kernel-b` = neu, `active=b`, Standardeintrag 2; `ProjektZeh.elf`, `.bak` und `zehos-version.txt` weg; Neustart 0.9.902). Fall 2 bestanden (`a` = 0.9.903, `active=a`, Standardeintrag 1, Neustart 0.9.903). Fall 3 bestanden (Platz A im Limine-Menü gewählt, das Update schreibt B, A bleibt unverändert, `active=b`, Neustart 0.9.903). Fall 4: Beenden mit SIGKILL 2, 3, 4, 5 und 8 s nach `update install` traf drei Zustände: Platz A als leer markiert und alte Datei noch da (2 bis 4 s), neue Datei geschrieben aber Zustand noch `a=empty` (5 s), fertig (8 s). In allen fünf Läufen startete danach Platz B unverändert, und das folgende Update gelang (Neustart 0.9.903). Grenzen: SIGKILL verliert keine vom Gast schon abgesetzten Schreibzugriffe, anders als ein echter Stromausfall. Die ext2-Root war nach dem Abbruch unsauber und wurde vor dem Neustart mit `e2fsck -fy` repariert. `fsck.fat` meldet nach dem Abbruch verwaiste Cluster (bis 25 MB aus der abgebrochenen Datei), keine beschädigte Struktur; sie werden nicht freigegeben.
