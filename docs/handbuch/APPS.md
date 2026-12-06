# Apps als Pakete

Teil des Handbuchs zu ZehOS; Überblick und Schnellstart in der [README](../../README.md).

## Apps als Pakete installieren (Doom)

Der normale Kernelbuild enthält standardmäßig den WebAssembly-AOT-Lader (WAMR) und den Paketmanager `pkg`. Apps werden nicht mehr in den Kernel gebaut, sondern als signierte Pakete installiert. Sie erscheinen danach im Startmenü. Doom ist das erste Paket: doomgeneric als Wasm plus Freedoom.

Für QEMU-Start- und Testskripte setzt `ZEHOS_QEMU_SMP` optional die CPU-Topologie, z. B. `4,cores=2,threads=2`; leer bleibt die QEMU-Vorgabe. `start-qemu.ps1 -Smp` überschreibt die Umgebungsvariable. Für VMware setzt `start-vmware.ps1 -Cpus 2` die Anzahl virtueller CPUs (Standard 1).

Nach `cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release` startet `scripts/start-qemu.ps1` das normale ISO einschließlich Paketmanager. Alternativ mit `dotnet build` bauen und dessen ISO ausdrücklich auswählen:

```powershell
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release
powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/start-qemu.ps1 -IsoPath ProjektZeh/bin/Release/net10.0/linux-x64/cosmos/ProjektZeh.iso
```

Installieren braucht ein eingebundenes Datenlaufwerk, eine Anmeldung als Administrator und Netzwerkzugang. Doom belegt dort rund 30 MB. Danach in der Textshell oder einem Terminal:

```text
pkg install doom
```

Ändernde `pkg`-Befehle sind Administratoren vorbehalten und laufen im Hintergrund; das Ergebnis erscheint automatisch im aufrufenden Terminal. `pkg list` und `pkg remove doom` zeigen beziehungsweise entfernen Pakete. Ein laufendes Paket lässt sich weder entfernen noch aktualisieren. Beim ersten Start nach jedem Neustart werden alle Paketdateien erneut gegen das signierte Manifest geprüft.

Native Pakete (Format 2) verwalten dieselben Befehle; ein eigenes `pkg native` gibt es nicht mehr. `pkg install <id>` wählt das Format selbst: nativ, wenn der Kernel native Pakete startet und der native Katalog die id führt, sonst die Wasm-Version. `pkg list` nennt das Format in jeder Zeile, `pkg upgrade` wechselt es nie, `pkg remove <id>` entfernt die id aus jedem Bestand. Dazu kommen `pkg remove --unused` (automatisch nachgezogene native Pakete ohne Nutzer) und `pkg resolve <pfad>` (Diagnose). Starten lassen sie sich nur in einem Kernel, der mit `-p:ZehOSLinuxRun=true` gebaut ist (Beispiel: [Ladybird](#ladybird-native-pakete-testbau)); der Standardbau startet sie nicht. Befehle und Regeln: [Paketformat](../PACKAGE_FORMAT.md#befehle).

Standardquelle ist `https://packages.pjoter.de/`; eine mit `pkg source <https-URL>` gespeicherte eigene Quelle bleibt erhalten. `pkg install` und `pkg upgrade` laden die signierte Paketliste automatisch vor dem Auftrag. `pkg update` bleibt als freiwilliger Katalogabruf verfügbar. Installierte Apps werden nur mit `pkg upgrade` aktualisiert.

Während des Auftrags zeigt dieselbe Shell eine laufend ersetzte Statuszeile: Katalog-/Signaturphase, Paket und Datei, Downloadbalken, Prozent und übertragene/Gesamtbytes. Eine abgeschlossene Übertragung ist noch keine abgeschlossene Installation: Erst nach Hashprüfung und Veröffentlichung folgt das Ergebnis. `pkg cancel` bricht ab. Der Fortschritt bleibt an die Sitzung gebunden; andere Terminals erhalten ihn nicht.

Ein Build vertraut nur dem eingebetteten öffentlichen Herausgeberschlüssel `ProjektZeh/Packages/package-key.pub`; `-p:ZehOSPackageKeyPath=<Datei>` ersetzt ihn, etwa für Tests. Den privaten Schlüssel hält der Herausgeber außerhalb des Repositorys. Das Repository wird aus dem Branch `packages` gespeist und von `deploy/package-repo` ausgeliefert (Docker-Compose mit automatischer Aktualisierung). Format, Speicherort und Werkzeug `scripts/build-package.py` beschreibt [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md). QEMU-Abläufe prüft `scripts/test-wasm-doom-desktop.py` mit lokalem Testrepository und Snapshot (Aufruf und Szenarien in [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md)), das Szenario `full` auch mit `--source https://packages.pjoter.de/`.

NetSurf 3.11 ist als separates Offline-Paket baubar: lokale HTML-/CSS-Seiten, Links, Zurück, Scrollen und
Formulareingabe. Der Kernel enthält nur die allgemeinen Hostdienste; NetSurf und seine Bibliotheken bleiben im
Paket. NetSurf ist noch nicht im öffentlichen Paketkatalog veröffentlicht. Build, lokale Testinstallation und
geprüfte Grenzen stehen in [docs/NETSURF.md](../../docs/NETSURF.md). JavaScript ist standardmäßig aus;
Strg+J schaltet es für die laufende Sitzung ein (Statusleiste „JS an“), siehe dort.

ClassiCube 1.1.0 (`pkg install classicube`) braucht deutlich mehr Arbeitsspeicher als die übrigen Pakete. Gemessen
unter QEMU/KVM mit einem Kernel ohne Speichersammlung vor dem App-Start (`master` a4a598c), acht Läufe zu je drei
Minuten in einer Zufallswelt: Belegt waren rund 425 MB vor dem Start und rund 455 MB nach dem Spiel, unabhängig vom
Arbeitsspeicher der VM. Frei blieben danach bei 512 MiB rund 50 MB, bei 768 MiB rund 318 MB, bei 1 GiB rund 586 MB
und bei 2 GiB rund 1660 MB. Empfohlen ist 1 GiB, mindestens 768 MiB. Mit 512 MiB kann ClassiCube mit
„Out of VRAM?“ abbrechen (unter WHPX beobachtet, unter KVM in diesen Läufen nicht). Seit 0.5.86 sammelt der Kernel
vor jedem App-Start Speicher ein; das mildert diesen Fall, garantiert aber keinen sicheren Betrieb mit 512 MiB.
Längere Spielzeit, größere Welten und VMware sind nicht gemessen.

Eigene Apps baut man als wasm32-WASIp1-Modul, etwa mit wasi-sdk für C/C++. Was eine App darf, erklärt [docs/PAKETE_ERSTELLEN.md](../../docs/PAKETE_ERSTELLEN.md), ebenso den Weg bis zur Veröffentlichung. Die wichtigsten Grenzen:
- Nur grafische Fensterapps; eine App zur Zeit.
- Dateien nur lesend und nur aus dem eigenen Paket.
- Kein Netzwerk, keine Threads, keine Speicherstände.
- Höchstens 256 MiB Speicher; die App muss `should_exit` abfragen.
- Der Interpreter ist unter QEMU deutlich langsamer als nativer Code.

**Native Ausführung (AOT):** Der normale Kernel enthält WAMR 2.4.5 als reinen AOT-Lader ([AOT-Plan](../../docs/superpowers/plans/2026-11-17-aot-kernel.md)). Seit N5-K Stufe 1 ist das die einzige Wasm-Laufzeit (wasm3 ist entfernt): Enthält ein Paket ein `.aot` mit der Kennung des Kernels, startet die App nativ; sonst lehnt der Start ab mit „<id>: Paket ohne voruebersetzte AOT-Datei (.aot) fuer diesen Kernel; ohne Wasm-Interpreter startet die App nicht. Eine Paketversion mit .aot installiert pkg upgrade <id>, sobald sie veroeffentlicht ist.“, das Paket bleibt installiert. Den Weg `pkg install <id>` (wählt dort die native Version) nennt die Meldung nur in einem Kernel mit `-p:ZehOSLinuxRun=true`, weil nur er native Pakete startet. Scheitert das `.aot`, beendet das nur diesen Start. Im Branch `packages` enthält bisher nur Doom 1.1.1 (Katalog Generation 8, #861) ein `.aot`; ClassiCube 1.1.0, NetSurf 1.2.0 und Rechner 1.0.0 haben keins und starten auf diesem Kernel nicht. Weitere `.aot`-Pakete brauchen eine eigene Freigabe und den Schutz des Herausgeberschlüssels ([Sicherheitsbewertung](../../docs/superpowers/specs/2026-11-17-aot-sicherheit.md), Abschnitt 5). VMware ist nicht geprüft (#610). Recovery, Sicherheits-Recovery und Installer bauen ohne Wasm. Namensregel und Hashprüfung: [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md#aot-datei-optional-aot-plan-etappe-e). Probe und Fixtures: [ProjektZeh/Native/AotProbe/fixture/README.md](../../ProjektZeh/Native/AotProbe/fixture/README.md).

`help` zeigt `pkg` mit seinen Unterbefehlen. Mit `-p:ZehOSWasm=false` gebaute Kernel, also auch Recovery, Sicherheits-Recovery und Installer, bieten keinen `pkg`-Befehl.

## Ladybird (native Pakete, Testbau)

Die Integration (Story #807, PR #862) ist auf `master`. Ladybird (Upstream-Commit `6fba5b78`, ohne Qt) läuft als natives Linux-Programm im entsprechend gebauten Kernel und zeichnet in ein ZehOS-Fenster. Seit dem 5. Dezember 2026 liegt `ladybird 0.0.0-r2` mit seinen neun Abhängigkeiten im öffentlichen Katalog `catalog2` (Generation 1, Branch `packages`, PR #885), signiert mit dem Herausgeberschlüssel. Starten lässt es sich nur in einem Kernel mit LinuxRun; der Release-Bau setzt das nicht. Die Aussagen unten sind mit einem lokalen, mit Testschlüssel signierten Testrepo desselben Paketstands belegt ([Abnahme](../../pkgs/ladybird/ABNAHME.md), [Bau und Proben](../../pkgs/ladybird/README.md)). Was geplant oder offen ist, steht am Ende.

### Voraussetzungen und Installation

- Kernel mit `-p:ZehOSWasm=true -p:ZehOSLinuxRun=true`; Anmeldung als Administrator. Nur in diesem Bau erscheinen native Pakete mit `entry` im Startmenü ([Linux-ABI, Startmenü](../LINUX_ABI.md)). Für ein eigenes Testrepo zusätzlich `-p:ZehOSPackageKeyPath=<Ordner>/public.b64` (öffentlicher Schlüssel des Testrepos).
- Aus dem öffentlichen Katalog: `pkg install ladybird` (Quelle wie bei Version 1, `pkg source`; die Paketlisten lädt `install` selbst). Der Satz umfasst rund 300 MiB Download. Belegt am 5. Dezember 2026 unter KVM mit einer vCPU (Kernel von `master` mit LinuxRun, Herausgeberschlüssel ab Werk, QEMU-Usernetz, damals noch mit `pkg native`): `pkg native update` in 4 Sekunden, `pkg native install ladybird` mit allen zehn Paketen in 549 Sekunden, danach `js` mit Exit 0 und das Fenster aus dem Startmenü (erstes Bild nach 8 Sekunden). TCG, mehrere vCPUs und VMware sind für diesen Weg nicht geprüft.
- Aus einem eigenen Testrepo, gebaut mit `scripts/build-ladybird-test-repo.py --with-frontend` (zehn Pakete, davon `ladybird` und `libzehos`; Rezept in der [Ladybird-README](../../pkgs/ladybird/README.md)), im Gast unter `/data/testrepo`: `pkg install --from /data/testrepo ladybird`. Die Kette (musl, libcxx, openssl, libcurl, ca-certificates, Ressourcen, ICU-Daten, Schriften, Bibliotheken, `libzehos`) wird mitinstalliert; `pkg remove ladybird` und `pkg remove --unused` entfernen sie wieder. Gemessen: Installation des Neun-Pakete-Satzes unter KVM in 85 bis 94 Sekunden, unter WHPX mit einer vCPU in 263 bis 269 Sekunden; der Zehn-Pakete-Satz mit Frontend brauchte unter WHPX 192 bis 556 Sekunden.
- Danach erscheint der Eintrag **Ladybird** im Startmenü; er startet `/usr/lib/ladybird/bin/ladybird-zehos` (`/usr/bin/ladybird` verweist darauf).
- Der erste Start braucht rund 42 Sekunden bis zum ersten Bild (KVM, vier vCPUs, Median 41,9 s; eine vCPU Median 44,7 s). Der Start ist kein Hänger.

### Das Ladybird-Fenster

Das Fenster ist anfangs 798 × 519 Pixel groß. Von oben nach unten: Tableiste (40 Pixel), Werkzeugleiste (44 Pixel), Lesezeichenleiste, darunter die Seite (im Standardfenster 798 × 403 Pixel). Die Startseite ist `about:newtab` („Neuer Tab“).

**Adressleiste und Navigation**

| Bedienung | Wirkung |
| --- | --- |
| Strg+L oder Klick ins Adressfeld | Adresszeile öffnen, aktuelle URL ist ausgewählt; Eingabe ersetzt die Auswahl |
| Pfeiltasten, Pos1, Ende, Rücktaste, Entf, Strg+A | Adresse bearbeiten |
| Enter | Adresse laden |
| Esc, Klick in die Seite, Fokusverlust | Eingabe abbrechen beziehungsweise Zeile schließen |
| Zurück, Vor, Neu laden (beim Laden Stopp) per Klick; Alt+Links, Alt+Rechts, F5 | Verlauf und Neuladen |
| Tab, Umschalt+Tab, Enter oder Leertaste | Fokus über die Knöpfe führen und den fokussierten Knopf auslösen |

Kann Ladybird die Eingabe nicht als Adresse aufbereiten, wird das Feld rot, und eine Sprechblase nennt den Grund. Eingaben mit Leerzeichen oder ohne Punkt und ohne Schema gehen als Suche an die Suchmaschine (Vorlage Google, `https://www.google.com/search?q={}`); belegt ist das nur gegen einen lokalen Testserver, nicht gegen eine echte Suchmaschine. Beim Laden läuft ein Fortschrittsbalken in der Werkzeugleiste. Fehlerseiten sind deutsch: „Server nicht erreichbar“ (mit „Erneut versuchen“), „Verbindung nicht sicher“ (nicht vertrauenswürdiges Zertifikat; der HTTPS-Request unterbleibt) und „Adresse ungültig“.

**Tabs**

| Bedienung | Wirkung |
| --- | --- |
| Plus in der Tableiste oder Strg+T | neuer Tab |
| Kreuz am Tab oder Strg+W | Tab schließen; der letzte schließt das Fenster |
| Klick auf einen Tab, Strg+Bild↑ / Strg+Bild↓ | Tab wechseln |
| Überlaufliste | Pfeiltasten und Enter wählen; zum Schließen Pfeil erneut anklicken oder daneben klicken |

Höchstens **acht Tabs**; ein neunter wird abgewiesen (belegt unter KVM mit 2 GiB und mit 6 GiB Gast-RAM). Links mit `target=_blank` öffnen einen Tab; `window.close()` schließt ihn und kehrt zum Opener zurück. Jeder Tab zählt mit: Der Prozessverbund brauchte im Gast rund 167 bis 170 MiB (PSS) mit einem Tab und rund 272 bis 278 MiB mit drei Tabs (lokale Testseiten, hängt vom Inhalt ab).

Jeder Tab braucht außerdem rund 35 Kernelthreads (Seitenprozess, Netz- und Bilddienst, IPC). Mit dem Threadregister von Cosmos `smp.21` (256 Einträge) ist ab etwa fünf bis sechs Tabs mit echten Webseiten kein Thread mehr frei: Ein Seitenprozess bricht ab, und sein Tab bleibt weiß, bis er eine Adresse neu lädt (#945). Acht Tabs liefen im Gast erst mit einem Register von 512 Einträgen; dieser Cosmos-Patch ist noch nicht eingebunden.

**Lesezeichen**

- Strg+D oder der Stern in der Adresse setzen beziehungsweise entfernen das Lesezeichen der geöffneten Seite. Ein Klick auf einen Eintrag der Lesezeichenleiste öffnet ihn; bei Platzmangel zeigt „»“ die Liste (mit dem Mausrad scrollbar).
- Dauerhaft sind Lesezeichen nur, wenn das Paket `capability=files` trägt (das Ladybird-Testpaket tut das), ein Konto angemeldet und ein Datenlaufwerk eingebunden ist. Sie liegen dann in `/data/home/<Konto>/.ladybird/lesezeichen.tsv` (Legacy-Profil mit FAT32-Datenplatte) und überstehen Browser- und ZehOS-Neustart. Sonst bleibt die Leiste nur lesbar; Strg+D meldet „Lesezeichen sind in diesem Profil nur lesbar“. Eine beschädigte Datei bleibt unverändert, die Leiste leer; der Lesefehler steht im seriellen Protokoll.

**Eingabe, Größe, Schließen**

- Tastatur (ZehOS-Layout, Textzeichen), Maus (Tasten, Koordinaten) und Mausrad wirken in der Seite; getestet sind einfache Klicks und Text, nicht AltGr und Doppelklick.
- Am Fensterrand ziehen ändert die Größe; der Inhalt wird neu gezeichnet. Das Zurückstellen auf die Anfangsgröße ist pixelgenau belegt, der vergrößerte Inhalt ohne pixelweisen Vergleich.
- Schließen über das X beendet Ladybird geordnet (Exit 0, im Gast 0,4 bis 4,6 Sekunden). **Esc und F4 bleiben der ZehOS-Recovery vorbehalten:** Ein Esc bei offener Adresszeile bricht nur die Eingabe ab, ein weiteres führt wie gewohnt zur Textshell.
- Stürzt ein Dienst ab (WebContent, RequestServer, Compositor), startet der Hub ihn neu; F5 stellt die Seite wieder her. Text, der vor dem Absturz in Formularen stand, geht verloren. Desktop und Shell bleiben bedienbar (unter KVM, vier vCPUs).

### Grenzen

| Grenze | Stand und Beleg |
| --- | --- |
| JIT ab Werk an | Das veröffentlichte Paket `0.0.0-r2` ist der JIT-Bau (`ZEHOS_JS_JIT=1`, mit Fenster); der JIT von LibJS ist ab Werk an. `LIBJS_JIT=off` in der Programmumgebung schaltet ihn ab, etwa `run --pkg LIBJS_JIT=off /usr/lib/ladybird/bin/js`. Das weicht von der Vorgabe „JIT aus“ aus Tor N6-Z ab, weil Format 2 keine Umgebungsvorgabe kennt; Peter hat die Veröffentlichung so freigegeben (#885). Belegt unter KVM mit einer und vier vCPUs: Fensterprobe pixelgleich, `js` 12/12, im Gast meldet `LIBJS_JIT=help` die Vorgabe `on`, und eine Schleifenprobe lief mit JIT in 0,69 bis 0,76 der Laufzeit ohne JIT. Der ältere Messvergleich steht in [N7-A4](../superpowers/specs/2026-12-04-ladybird-n7a4-messung.md): Schleife 0,56 bis 0,67, kurzes Sortieren (15 bis 20 ms) in 1,1 bis 1,5facher Zeit. Das Rezept baut weiterhin standardmäßig ohne JIT (`ZEHOS_JS_JIT=0`). |
| Arbeitsspeicher | Alle Abnahmeläufe der Fenster-, Tab- und Lesezeichenproben liefen mit **2 GiB Gast-RAM**; das ist der geprüfte Wert. Die Startseite erschien mit 512 MiB (3/3), 768 MiB und 1 GiB bestanden ebenfalls; mit 450 MiB 3/3, mit 384 MiB nicht (0/3). Das Paket nennt `memory-mib=450`; der Kernel wertet den Wert bei nativen Paketen noch nicht aus. Mehrere Tabs brauchen mehr. |
| Dateien | Schreiben geht nur in zwei Plattenordner des Kontos: das Profil `~/.ladybird` und `~/Downloads`, je **höchstens 64 MiB Nettowachstum je Start** (`LinuxHome.DownloadsQuotaBytes`, `ProfileQuotaBytes`; [Linux-ABI](../LINUX_ABI.md)). Der Rest von `/home/<Konto>` liegt im Arbeitsspeicher und ist nach dem Lauf weg. Ladybirds HTTP-Cache und Profil können die 64 MiB erreichen; ein Wachstum darüber hinaus scheitert mit `ENOSPC`. Jede neu angelegte Datei, jeder Ordner und jeder Symlink zählt dabei pauschal 4096 Byte. |
| Netz | Das Paket trägt `capability=net`. Belegt sind HTTPS mit Test-CA, HTTP, der Zertifikatsfehler bei nicht vertrauter CA und 40 gleichzeitige Abrufe, jeweils gegen einen Server auf dem Host. Bilder (`<img>`) laden in der Netzprobe nicht, `fetch` läuft. Kein Test gegen das offene Internet. |
| Ein Programm zur Zeit | Der Kernel führt nur einen Linux-Lauf gleichzeitig aus (Entwurf [N7-home](../superpowers/specs/2026-12-04-ladybird-n7-home.md), Befund zur Sperre `busy`); Mehrfenster ist nicht geprüft. |
| Größe | `WebContent` ist ungestrippt 158,8 MiB groß; die gestrippten Messbauten lagen knapp unter 100 MiB (103.702.704 B und 104.665.648 B in den Abnahmen). Das Paket `ladybird` hat rund 450 MiB Nutzdaten, der Satz etwa 600 MB (Integrationsplan). Installation braucht entsprechend freien Platz. |

### Geplant und offen (nicht belegt)

- **Downloads (N7-B6):** Das Download-Panel mit Zielordner `~/Downloads` ist auf `master` (`pkgs/ladybird/patches/ui-zehos-9-downloads.patch`). Belegt sind drei KVM-Gastläufe (4, 1, 4 vCPUs) mit lokalem Testserver und SHA-256-Prüfung der Dateien auf der FAT32-Kopie ([Plan N7-B](../superpowers/plans/2026-12-02-ladybird-n7b-oberflaeche.md)). Nicht belegt: TCG, VMware, F4/Esc-Recovery, Bedienung mit zweitem Fenster. Wegen des 64-MiB-Kontingents je Start sind im Kopierpfad praktisch etwa 32 MiB je Download möglich. Dateien, die das Programm in `~/Downloads` anlegt, ordnet der Kernel nach dem Ende des Programms dem angemeldeten Konto zu (höchstens 256 je Durchgang, der Rest beim nächsten Start oder Ende); erst danach zeigen Dateimanager und `ls` sie. Solange Ladybird läuft, bleibt ein frischer Download dort unsichtbar. Das Profil `~/.ladybird` bleibt ohne Zuordnung, weil seine vielen Cache-Dateien die gemeinsame Rechtedatei füllen würden. Die Zuordnung prüft `scripts/test-linux-home.py`.
- **Veröffentlichung:** Die zehn nativen Pakete liegen seit #885 im Branch `packages` (`catalog2` Generation 1), samt Quellsatz `sources/ladybird-0.0.0-r2/` für die statisch eingebundenen LGPL-Bibliotheken und GCC. Die Installation über den Paketserver ist im Gast belegt (KVM, eine vCPU, siehe oben). Noch offen: ein Release-Bau mit LinuxRun; ohne LinuxRun lässt sich Ladybird installieren, aber nicht starten.
- **Plattformen:** Geprüft ist QEMU mit KVM (eine und vier vCPUs); TCG nur einzelne Läufe (Tabs: 1/1 mit einer vCPU, Fenster: zwei Läufe). WHPX ist nur für die älteren Stufen (Paket, Fenster, Eingabe, Navigation, Größe) belegt, nicht für Tabs und Lesezeichen. **VMware, echte Hardware und die Plattformmatrix (`scripts/guest-suites/e7e-matrix.json`) sind offen.**
- **Stand auf dem aktuellen Kopf:** Die Gast-Pflichtmatrix vor dem Merge nach `master` ist nicht vollständig gelaufen: Fenster, Netz und Absturz bestanden, die Paketprobe brach wegen eines falschen Testrepos ab (nicht wiederholt), Tabs liefen auf einem anderen Stand ([Integrationsplan](../superpowers/plans/2026-12-03-ladybird-master-integration.md)).
- Einzelrenderer-Absturz bei mehreren Tabs (nur ein Prozess beenden), Wurzelprofil (ext2) und der reguläre Menüstart mit Neustart auf VMware sind ungeprüft. Die TCG-Zeiten und das Zeitlimit von fünf Sekunden beim Schließen streuen.
