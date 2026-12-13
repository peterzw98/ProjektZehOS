# Apps als Pakete

Teil des Handbuchs zu ZehOS; Überblick und Schnellstart in der [README](../../README.md).

## Apps als Pakete installieren (Doom)

Der normale Kernelbuild enthält den Paketmanager `pkg`. Apps werden nicht in den Kernel gebaut, sondern als signierte native Pakete (Format 2) installiert und laufen als Linux-Programme im Ring 3; sie erscheinen danach im Startmenü. Starten lassen sie sich nur in einem Kernel mit `-p:ZehOSLinuxRun=true`. Eine Wasm-Laufzeit gibt es seit N5-K Stufe 2 (#867) nicht mehr.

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

`pkg rollback` nimmt den letzten Paketwechsel zurück: Nach einer Installation, einem Upgrade oder einem Entfernen gilt wieder der Stand davor. Es gibt genau einen Schritt zurück; ein zweites `pkg rollback` meldet „Kein frueherer Paketstand vorhanden.“ Gesperrt wird dabei nichts: `pkg upgrade` installiert die zurückgenommenen Versionen wieder, wenn man es aufruft. Programme, die gerade laufen, behalten ihren Stand bis zum Beenden. Im Recovery-System steht `pkg rollback` ebenfalls bereit, dort zusammen mit `pkg list` als einzige Paketbefehle.

`pkg` installiert nur native Pakete (Format 2); ein Kernel ohne LinuxRun installiert keine und zeigt verfügbare mit „startet in diesem Kernel nicht“. Früher installierte Wasm-Pakete (Format 1) zeigt `pkg list` als „startet nicht mehr“; `pkg remove <id>` entfernt sie (und eine native Version derselben id). `pkg upgrade` erneuert nur native Pakete. Dazu kommen `pkg remove --unused` (automatisch nachgezogene native Pakete ohne Nutzer) und `pkg resolve <pfad>` (Diagnose). Starten lassen sie sich im Standardkernel (seit #932), nicht in einem Bau mit `-p:ZehOSLinuxRun=false` (Beispiel: [Ladybird](#ladybird-native-pakete)). Befehle und Regeln: [Paketformat](../PACKAGE_FORMAT.md#befehle).

Im Desktop zeigt das Programm **Apps** (Startmenü) die installierten Pakete beider Formate. Administratoren wählen ein Paket und entfernen es mit „Entfernen“ nach einer Rückfrage, wie `pkg remove <id>`; braucht ein anderes Paket es noch, steht der Grund in der Statuszeile. Andere Benutzer sehen nur die Liste. In Recovery und Installer fehlt das Programm.

Standardquelle ist `https://packages.pjoter.de/`; eine mit `pkg source <https-URL>` gespeicherte eigene Quelle bleibt erhalten. `pkg install` und `pkg upgrade` laden die signierte Paketliste automatisch vor dem Auftrag. `pkg update` bleibt als freiwilliger Katalogabruf verfügbar. Installierte Apps werden nur mit `pkg upgrade` aktualisiert.

Während des Auftrags zeigt dieselbe Shell eine laufend ersetzte Statuszeile: Katalog-/Signaturphase, Paket und Datei, Downloadbalken, Prozent und übertragene/Gesamtbytes. Eine abgeschlossene Übertragung ist noch keine abgeschlossene Installation: Erst nach Hashprüfung und Veröffentlichung folgt das Ergebnis. `pkg cancel` bricht ab. Der Fortschritt bleibt an die Sitzung gebunden; andere Terminals erhalten ihn nicht.

Ein Build vertraut nur dem eingebetteten öffentlichen Herausgeberschlüssel `ProjektZeh/Packages/package-key.pub`; `-p:ZehOSPackageKeyPath=<Datei>` ersetzt ihn, etwa für Tests. Den privaten Schlüssel hält der Herausgeber außerhalb des Repositorys. Das Repository wird aus dem Branch `packages` gespeist und von `deploy/package-repo` ausgeliefert (Docker-Compose mit automatischer Aktualisierung). Format, Speicherort und Werkzeug `scripts/build-package.py` beschreibt [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md). QEMU-Abläufe der Paketverwaltung prüft `scripts/test-package2-all.py` mit lokalem Testrepository.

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

Eigene Apps sind native Pakete: Format und Werkzeug `scripts/package2.py` beschreibt [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md), die unterstützten Systemaufrufe [docs/LINUX_ABI.md](../../docs/LINUX_ABI.md); Beispiele liegen unter `pkgs/`.

`help` zeigt `pkg` mit seinen Unterbefehlen. Recovery, Sicherheits-Recovery und Installer bieten keinen `pkg`-Befehl (`ZehOSPackages` ist dort aus).

## Ladybird (native Pakete)

Die Integration (Story #807, PR #862) ist auf `master`. Ladybird (Upstream-Commit `6fba5b78`, ohne Qt) läuft als natives Linux-Programm im entsprechend gebauten Kernel und zeichnet in ein ZehOS-Fenster. Seit dem 5. Dezember 2026 liegt `ladybird 0.0.0-r2` mit seinen neun Abhängigkeiten im öffentlichen Katalog `catalog2` (Generation 1, Branch `packages`, PR #885), signiert mit dem Herausgeberschlüssel. Starten lässt es sich nur in einem Kernel mit LinuxRun; seit #932 ist das der Standardbau (auch das Release-Image), nicht aber Recovery und Installer. Die Aussagen unten sind mit einem lokalen, mit Testschlüssel signierten Testrepo desselben Paketstands belegt ([Abnahme](../../pkgs/ladybird/ABNAHME.md), [Bau und Proben](../../pkgs/ladybird/README.md)). Was geplant oder offen ist, steht am Ende.

### Voraussetzungen und Installation

- Standardkernel (seit #932 mit Linux-Lauf; ohne ihn baut `-p:ZehOSLinuxRun=false`); Anmeldung als Administrator. Nur mit Linux-Lauf erscheinen native Pakete mit `entry` im Startmenü ([Linux-ABI, Startmenü](../LINUX_ABI.md)). Für ein eigenes Testrepo zusätzlich `-p:ZehOSPackageKeyPath=<Ordner>/public.b64` (öffentlicher Schlüssel des Testrepos).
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

Jeder Tab braucht außerdem rund 35 Kernelthreads (Seitenprozess, Netz- und Bilddienst, IPC). Ein Programm mit allen seinen Prozessen darf höchstens 416 Kernelthreads belegen. Geprüft (KVM): sechs Tabs mit echten Webseiten über zehn Runden mit einer und vier vCPUs, acht Tabs über zwei Runden mit vier vCPUs, jeweils ohne abgewiesenen Thread; dass acht Tabs mit beliebigen Seiten immer passen, ist hochgerechnet, nicht gemessen. Wird die Grenze erreicht, bricht ein Seitenprozess ab, und sein Tab bleibt weiß, bis er eine Adresse neu lädt (#945).

**Lesezeichen**

- Strg+D oder der Stern in der Adresse setzen beziehungsweise entfernen das Lesezeichen der geöffneten Seite. Ein Klick auf einen Eintrag der Lesezeichenleiste öffnet ihn; bei Platzmangel zeigt „»“ die Liste (mit dem Mausrad scrollbar).
- Dauerhaft sind Lesezeichen nur, wenn das Paket `capability=files` trägt (das Ladybird-Testpaket tut das), ein Konto angemeldet und ein Datenlaufwerk eingebunden ist. Sie liegen dann auf dem Datenlaufwerk in `home/<Konto>/.ladybird/lesezeichen.tsv` (Legacy-Profil mit FAT32-Datenplatte) und überstehen Browser- und ZehOS-Neustart. Sonst bleibt die Leiste nur lesbar; Strg+D meldet „Lesezeichen sind in diesem Profil nur lesbar“. Eine beschädigte Datei bleibt unverändert, die Leiste leer; der Lesefehler steht im seriellen Protokoll.

**Verlauf** (Paket 4; noch nicht gebaut und nicht im Gast geprüft)

- Strg+H öffnet den Verlauf (`about:history`): Suche, Gruppen nach Tag, „Eintrag entfernen“, „Website vergessen“. Aufgezeichnet werden http-, https- und file-Seiten.
- Dauerhaft wie die Lesezeichen in `~/.ladybird/History.db`. Beim Start entfernt der Browser Einträge älter als 90 Tage und alles über die neuesten 10 000. Ist die Datei größer als 16 MiB oder nicht nutzbar, gilt der Verlauf nur für die Sitzung; die Seite sagt das.
- Einstellungen (Strg+Komma) → Datenschutz → „Verlauf löschen“, dann „Wirklich löschen?“ löscht den ganzen Verlauf.

**Eingabe, Größe, Schließen**

- Tastatur (ZehOS-Layout, Textzeichen), Maus (Tasten, Koordinaten) und Mausrad wirken in der Seite; getestet sind einfache Klicks und Text, nicht AltGr und Doppelklick.
- Am Fensterrand ziehen ändert die Größe; der Inhalt wird neu gezeichnet. Das Zurückstellen auf die Anfangsgröße ist pixelgenau belegt, der vergrößerte Inhalt ohne pixelweisen Vergleich.
- Schließen über das X beendet Ladybird geordnet (Exit 0, im Gast 0,4 bis 4,6 Sekunden). **Esc und F4 bleiben der ZehOS-Recovery vorbehalten:** Ein Esc bei offener Adresszeile bricht nur die Eingabe ab, ein weiteres führt wie gewohnt zur Textshell.
- Stürzt ein Dienst ab (WebContent, RequestServer, Compositor), startet der Hub ihn neu; F5 stellt die Seite wieder her. Text, der vor dem Absturz in Formularen stand, geht verloren. Desktop und Shell bleiben bedienbar (unter KVM, vier vCPUs).

### Grenzen

| Grenze | Stand und Beleg |
| --- | --- |
| JIT ab Werk an | Das veröffentlichte Paket `0.0.0-r2` ist der JIT-Bau (`ZEHOS_JS_JIT=1`, mit Fenster); der JIT von LibJS ist ab Werk an. `LIBJS_JIT=off` in der Programmumgebung schaltet ihn ab, etwa `run --pkg LIBJS_JIT=off /usr/lib/ladybird/bin/js`. Das weicht von der Vorgabe „JIT aus“ aus Tor N6-Z ab, weil Format 2 keine Umgebungsvorgabe kennt; Peter hat die Veröffentlichung so freigegeben (#885). Belegt unter KVM mit einer und vier vCPUs: Fensterprobe pixelgleich, `js` 12/12, im Gast meldet `LIBJS_JIT=help` die Vorgabe `on`, und eine Schleifenprobe lief mit JIT in 0,69 bis 0,76 der Laufzeit ohne JIT. Der ältere Messvergleich steht in [N7-A4](../superpowers/specs/2026-12-04-ladybird-n7a4-messung.md): Schleife 0,56 bis 0,67, kurzes Sortieren (15 bis 20 ms) in 1,1 bis 1,5facher Zeit. Das Rezept baut weiterhin standardmäßig ohne JIT (`ZEHOS_JS_JIT=0`). |
| Arbeitsspeicher | Alle Abnahmeläufe der Fenster-, Tab- und Lesezeichenproben liefen mit **2 GiB Gast-RAM**; das ist der geprüfte Wert. Die Startseite erschien mit 512 MiB (3/3), 768 MiB und 1 GiB bestanden ebenfalls; mit 450 MiB 3/3, mit 384 MiB nicht (0/3). Das Paket nennt `memory-mib=1536`; liegen ohne die Kernel-Reserve weniger als 1536 MiB frei, warnt ZehOS vor dem Start (Warnung, keine Sperre), begrenzt aber nichts. Mehrere Tabs brauchen mehr. Reicht der Speicher nicht, beendet der Kernel den größten Prozess unter den Tabs und Diensten, in der Regel einen Tab, statt des ganzen Browsers (#967). Mit 1 GiB traf das bei fünf Seiten (Google, test.de, Wikipedia, heise, example.com) nacheinander drei bis vier Tabs, auch den gerade sichtbaren; mit 2,5 GiB keinen. **Für YouTube braucht die VM mindestens 2 GiB, empfohlen sind 4 GiB:** Mit 1 GiB endete der Tab beim ersten Video, mit 1,5 GiB in einem von zwei Läufen beim zweiten; mit 2 GiB liefen drei Videos nacheinander (#1156, [Messung](../superpowers/plans/2026-12-10-ladybird-video-befund.md#absturz-des-tabs-zu-wenig-arbeitsspeicher)). Beendet der Kernel etwas wegen Speichermangels, meldet der Desktop „Zu wenig Arbeitsspeicher“. Unabhängig davon endet ein Tab, der allein zu viel Speicher braucht: mehr als die Hälfte des Speichers ohne Kernel-Reserve, ab etwa 1,6 GiB RAM bis zu drei Viertel, solange 768 MiB für alles andere bleiben (mindestens 512 MiB, #973, #1156). Es zählt der nutzbare Speicher: Eine VM mit 6144 MiB hat in QEMU (q35, 4 CPUs) davon 6103 nutzbar, die Grenze liegt dann bei 4481 MiB (gerechnet); eine VM mit 4096 MiB hat 4055 nutzbar, Grenze 2945 MiB (gemessen; nutzbar seit #995; vorher nutzte Cosmos nur den größten Speicherblock). Ein beendeter Tab behält Titel und Adresse, bleibt aber leer und lädt nicht von selbst neu. Sind andere Tabs geschlossen, holen ihn F5, der Knopf „Neu laden“ oder eine neue Adresse zurück (im Gast geprüft; Strg+R ist nicht belegt); Eingaben auf der Seite sind verloren. Mit 512 MiB bleiben bei mehreren Tabs alle leer. Eine Zusage, dass der Browser offen bleibt, ist das nicht: Er kann enden, wenn nur leere Tabs offen sind und der Compositor der größte Prozess ist, wenn der Speicher nicht binnen einiger Sekunden frei wird oder wenn er mitten in einem Systemaufruf ausgeht (Einzelheiten in der [Linux-ABI](../LINUX_ABI.md)). |
| Dateien | Schreiben geht nur in zwei Plattenordner des Kontos: das Profil `~/.ladybird` und `~/Downloads`, je **höchstens 64 MiB Nettowachstum je Start** (`LinuxHome.DownloadsQuotaBytes`, `ProfileQuotaBytes`; [Linux-ABI](../LINUX_ABI.md)). Der Rest des Heimverzeichnisses `~` liegt im Arbeitsspeicher und ist nach dem Lauf weg. Ladybirds HTTP-Cache und Profil können die 64 MiB erreichen; ein Wachstum darüber hinaus scheitert mit `ENOSPC`. Jede neu angelegte Datei, jeder Ordner und jeder Symlink zählt dabei pauschal 4096 Byte. |
| Netz | Das Paket trägt `capability=net`. Belegt sind HTTPS mit Test-CA, HTTP, der Zertifikatsfehler bei nicht vertrauter CA und 40 gleichzeitige Abrufe, jeweils gegen einen Server auf dem Host. Bilder (`<img>`) laden in der Netzprobe nicht, `fetch` läuft. Kein Test gegen das offene Internet. |
| Video und Ton | WebM mit VP9 oder AV1 spielt (VP8 ist im Paket, aber nicht gemessen), YouTube wählt AV1. H.264 und AAC (viele MP4-Dateien) fehlen wegen der Patente. Ton gibt es erst mit einem Paket, das `ui-zehos-21-ton.patch` enthält; `0.0.0-r5` spielt stumm. Belegt unter KVM, Grenzen im [Befund](../superpowers/plans/2026-12-10-ladybird-video-befund.md). |
| Auswahlfelder | Auswahlfelder (`<select>`) auf Webseiten klappen nicht auf: Das ZehOS-Frontend zeichnet ihr Popup nicht, die Auswahl lässt sich mit der Maus nicht ändern (Gastbefund in `about:einstellungen`). Die Einstellungsseite nutzt deshalb Radioknöpfe; Einzelheiten im [Ladybird-README](../../pkgs/ladybird/README.md#einstellungen-n7-b-paket-3-831). |
| Ein Programm zur Zeit | Der Kernel führt nur einen Linux-Lauf gleichzeitig aus (Entwurf [N7-home](../superpowers/specs/2026-12-04-ladybird-n7-home.md), Befund zur Sperre `busy`); Mehrfenster ist nicht geprüft. |
| Größe | `WebContent` ist ungestrippt 158,8 MiB groß; die gestrippten Messbauten lagen knapp unter 100 MiB (103.702.704 B und 104.665.648 B in den Abnahmen). Das Paket `ladybird` hat rund 450 MiB Nutzdaten, der Satz etwa 600 MB (Integrationsplan). Installation braucht entsprechend freien Platz. |

### Geplant und offen (nicht belegt)

- **Downloads (N7-B6):** Das Download-Panel mit Zielordner `~/Downloads` ist auf `master` (`pkgs/ladybird/patches/ui-zehos-9-downloads.patch`). Belegt sind drei KVM-Gastläufe (4, 1, 4 vCPUs) mit lokalem Testserver und SHA-256-Prüfung der Dateien auf der FAT32-Kopie ([Plan N7-B](../superpowers/plans/2026-12-02-ladybird-n7b-oberflaeche.md)). Nicht belegt: TCG, VMware, F4/Esc-Recovery, Bedienung mit zweitem Fenster. Wegen des 64-MiB-Kontingents je Start sind im Kopierpfad praktisch etwa 32 MiB je Download möglich. Dateien, die das Programm in `~/Downloads` anlegt, ordnet der Kernel nach dem Ende des Programms dem angemeldeten Konto zu (höchstens 256 je Durchgang, der Rest beim nächsten Start oder Ende); erst danach zeigen Dateimanager und `ls` sie. Solange Ladybird läuft, bleibt ein frischer Download dort unsichtbar. Das Profil `~/.ladybird` bleibt ohne Zuordnung, weil seine vielen Cache-Dateien die gemeinsame Rechtedatei füllen würden. Die Zuordnung prüft `scripts/test-linux-home.py`.
- **Veröffentlichung:** Die zehn nativen Pakete liegen seit #885 im Branch `packages` (`catalog2` Generation 1), samt Quellsatz `sources/ladybird-0.0.0-r2/` für die statisch eingebundenen LGPL-Bibliotheken und GCC. Die Installation über den Paketserver ist im Gast belegt (KVM, eine vCPU, siehe oben). Noch offen: ein Release-Bau mit LinuxRun; ohne LinuxRun lässt sich Ladybird installieren, aber nicht starten.
- **Plattformen:** Geprüft ist QEMU mit KVM (eine und vier vCPUs); TCG nur einzelne Läufe (Tabs: 1/1 mit einer vCPU, Fenster: zwei Läufe). WHPX ist nur für die älteren Stufen (Paket, Fenster, Eingabe, Navigation, Größe) belegt, nicht für Tabs und Lesezeichen. Unter VMware (Linux, 7. Dezember 2026, #925) laufen Katalog-Installation, Fenster und Tabs; die Namensauflösung fällt dort wiederholt aus ([Befund](../COSMOS_SUPPORT.md#plattformmatrix-nachprüfung-vmware-925-7-dezember-2026)). **Echte Hardware und die Plattformmatrix (`scripts/guest-suites/e7e-matrix.json`) sind offen.**
- **Stand auf dem aktuellen Kopf:** Die Gast-Pflichtmatrix vor dem Merge nach `master` ist nicht vollständig gelaufen: Fenster, Netz und Absturz bestanden, die Paketprobe brach wegen eines falschen Testrepos ab (nicht wiederholt), Tabs liefen auf einem anderen Stand ([Integrationsplan](../superpowers/plans/2026-12-03-ladybird-master-integration.md)).
- Einzelrenderer-Absturz bei mehreren Tabs (nur ein Prozess beenden), Wurzelprofil (ext2) und der reguläre Menüstart mit Neustart auf VMware sind ungeprüft. Die TCG-Zeiten und das Zeitlimit von fünf Sekunden beim Schließen streuen.
