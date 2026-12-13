# Entwicklungsplan für ZehOS

ZehOS soll einen bedienbaren Desktop mit Fenstern, einer Shell im Terminal, einem einfachen Browser und spielbarem Doom bekommen. Der Weg führt über kleine, einzeln prüfbare Funktionen. Jede Etappe soll einen startbaren Stand hinterlassen, auf dem die nächste aufbaut.

Die empfohlene Reihenfolge lautet: **Grundlage prüfen → Textshell → Ereignisschleife und Eingabe → Grafik → Fenster → Terminal im Desktop → Multitasking und Scheduling → Nachrichten und Synchronisation → Benutzer und Dateirechte → erste Anwendungen → Doom → Netzwerk → einfacher Browser → Unterstützung moderner Webseiten.** Die bereits vorgezogene Dateisystemetappe 7 liefert die Grundlage für Benutzerverzeichnisse und Dateirechte. Die drei neuen Etappen heißen 6a bis 6c, damit bestehende Etappennummern und Verweise erhalten bleiben.

## Ausgangspunkt am 28. Oktober 2026

Im Repository steht bisher ein kleiner C#-Kernel auf Basis von Cosmos Gen3 3.0.94, .NET 10 und x64. `ProjektZeh/Kernel.cs` gibt eine Startmeldung aus, liest mit `Console.ReadLine()` eine Zeile und gibt sie wieder aus. Eine eigene Shell, ein Fenstersystem und Anwendungen sind noch zu entwickeln.

Build und Start über QEMU sowie ein VMware-Startskript sind dokumentiert. Das VMware-Skript erzeugt derzeit eine VM ohne Festplatte; es setzt `hdaudio`, Ton unter VMware ist seit dem Cosmos-Pin `smp.24` belegt ([#1093](https://github.com/peterzw98/ProjektZehOS/pull/1093), VMware Workstation unter Linux; mit dem Skript unter Windows nicht geprüft). Für dauerhafte Dateien muss später ein virtuelles Datenlaufwerk dazukommen.

**Aktueller Stand am 12. November 2026:** Der normale Boot öffnet einen Desktop mit zwei unabhängigen Terminalfenstern. Fenster lassen sich aktivieren, verschieben und schließen; ein Starter öffnet weitere Terminals. Textshell-Recovery, Diagnose sowie die bereits vorhandenen Datei- und Energiekommandos bleiben erhalten. Die folgenden datierten Abschnitte dokumentieren die einzelnen Entwicklungsstände.

**Stand am 8. Dezember 2026 (Ton, Vorhaben `feature/audio`):** Erledigt und im Gast unter QEMU/KVM geprüft: Treiber und Mischer, `/dev/dsp`, Shellbefehl `audio`, Taskleiste und Einstellungen → Ton, SDL3 mit OSS-Treiber, ClassiCube-Geräusche (Pakete in [PAKETE_ERSTELLEN](docs/PAKETE_ERSTELLEN.md#ton)). Offen: Ton unter VMware ([#1093](https://github.com/peterzw98/ProjektZehOS/issues/1093)), Latenz nach Gehör, Musik in ClassiCube, Aufnahme (Eingang). Der Branch `feature/audio` ist noch nicht in `master`.

**Stand am 6. Dezember 2026:** ZehOS 0.8.0 (v0.8.0, 5. Dezember 2026) enthält den Ladybird-Merge ([#862](https://github.com/peterzw98/ProjektZehOS/pull/862)), den Multicore-Stand aus Version 0.7 (Cosmos-Pin aus dem Branch `cosmos`) und native Linux-Pakete mit Ring 3. Die Roadmap wurde am 6. Dezember 2026 gegen Issues und gemergte PRs abgeglichen; was dabei nur durch eine Entscheidung eines Projektbenutzers zu klären war, steht ausdrücklich als solches in den jeweiligen Abschnitten.

**Stand am 10. Dezember 2026 (Release 0.9, vorbereitet):** Gegenüber 0.8.0 enthält 0.9 den Desktop-Start bei beliebiger Bildpuffergröße bis 3840x2400 mit Anzeige der erkannten Bildschirmgröße und, nach dem Cosmos-Patch `svga-modes`, die VMware-SVGA-Modi 2560x1440 und 3840x2160 (in VMware mit 1440p von Hand bestätigt; automatische Wahl und echte 4K-Hardware sind offen), Ton im Ladybird-Paket über `/dev/dsp` (Paket r6, getrennt im Branch `packages` veröffentlicht), Hintergrundspeichern der Lautstärke (kein Freeze mehr beim Stummschalten), eine höhere Speichergrenze je Prozess (3/4 statt 1/2 des Arbeitsspeichers) und eine Fortschrittsleiste für `pkg install`, `upgrade` und `update`. Offen bleiben die Ursache des Speicherwachstums von `WebContent` bei längerem Video (Messung: etwa 50 MiB je Video, ein Absturz nach sieben Minuten in VMware ist nicht erklärt), das Ruckeln beim Paketladen und die Stufen der Pakete-Planung auf den Story-Branches.

Cosmos ist die technische Grundlage: vorhandene Treiber und Systemdienste zuerst verwenden und nur bei einer konkreten Lücke erweitern. Die aktuelle Gen3-Dokumentation beschreibt Grafik, Eingabe, Speicherverwaltung, Scheduling, Dateisystem und Netzwerk. Ob die jeweils benötigte Funktion bereits mit **3.0.94** und der gewählten VM funktioniert, wird vor ihrer Verwendung geprüft. Die Online-Dokumentation kann einen neueren Entwicklungsstand zeigen.

Erledigte Aufgaben sind angekreuzt; offene Kontrollkästchen kennzeichnen geplante Arbeit. Die genannten Klassen und Schnittstellen sind Vorschläge für eigenen ZehOS-Code, keine zugesicherten Cosmos-APIs.

## Zielumfang

Der erste vollständige Zielstand ist erreicht, wenn ZehOS in der VM zum Desktop startet, ein Terminal Befehle annimmt, Dateien einen Neustart überstehen, Doom mit Tastatursteuerung läuft und ein Browser einfache verlinkte HTML-Seiten über HTTP laden und anzeigen kann. Lokale HTML-Dateien sind ein früheres Zwischenziel.

Vor den weiteren Desktopanwendungen kommen drei Lernziele hinzu: Hintergrundaufgaben mit nachvollziehbarem Scheduling, begrenzte Nachrichtenwarteschlangen mit Synchronisation sowie Benutzerkonten mit zentral geprüften Dateirechten. Jede Erweiterung erhält eine eigene Vorführung und Fehlerfallprüfungen. Threadkommunikation und Dateirechte im gemeinsamen Kernel sind dabei von isolierten Prozessen und hardwaregestütztem Speicherschutz zu unterscheiden.

Ein Browser für heutige komplexe Webseiten ist ein weiteres großes Entwicklungsziel. Dafür kommen unter anderem HTTPS, Zertifikate, umfangreiche HTML- und CSS-Unterstützung, JavaScript sowie Schutz vor fehlerhaften und fremden Inhalten hinzu. Diese Anforderungen sollen den ersten benutzbaren Desktop nicht blockieren.

## 0 Technische Grundlage und offene Fragen prüfen

**Zweck:** Früh herausfinden, welche Cosmos-Funktionen wir übernehmen können und wo größere Portierungsarbeit wartet.

- [ ] 0.1 Einen unveränderten Kernel mit der festgelegten Version bauen und in QEMU starten. ISO-Pfad, Startbefehl und einen sichtbaren erfolgreichen Boot festhalten.
- [ ] 0.2 QEMU als erste Referenzumgebung festlegen. Virtuelle Grafik, Eingabegeräte und später Netzwerk und Datenlaufwerk konkret dokumentieren. VMware nach wesentlichen Etappen zusätzlich prüfen.
- [ ] 0.3 In kleinen, getrennten Versuchen Grafikfläche, nicht blockierende Tastaturabfrage, Maus, monotone Zeitmessung, Dateisystem und Netzwerkkarte prüfen. Pro Versuch festhalten: funktioniert, fehlt oder benötigt eine bestimmte VM-Konfiguration. Noch keine vollständigen Dienste bauen.
- [x] 0.4 Den möglichen Doom-Port kurz untersuchen: Welche Teile sind reine Spiel- und Renderlogik, welche benötigen externe Bibliotheken oder Betriebssystemfunktionen? Ein kleines Buildexperiment soll die größten Abhängigkeiten sichtbar machen.
- [ ] 0.5 Ergebnisse in `docs/COSMOS_SUPPORT.md` sammeln. Falls eine benötigte Funktion in 3.0.94 fehlt, gezielt zwischen eigener Ergänzung und einem geprüften Versionsupdate entscheiden.

**Fertig, wenn:** Der Ausgangskernel reproduzierbar startet und die nächsten Schritte auf geprüften Schnittstellen beruhen. Ein unbekannter Doom-Port bleibt als offene technische Frage sichtbar.

**Stand am 6. Dezember 2026:** Die Kästchen 0.1 bis 0.3 und 0.5 bleiben offen, weil ihre Abnahme nie einzeln festgehalten wurde. Inhaltlich beruhen die späteren Etappen auf den dort geprüften Schnittstellen: Referenzumgebung und Schnittstellentabelle stehen in [COSMOS_SUPPORT.md](docs/COSMOS_SUPPORT.md#referenzumgebung), Grafik, Eingabe, Maus, Zeit, Dateisystem und Netzwerk sind in den Etappen 3 bis 10 im Gast belegt, die Cosmos-Version ist seit 16. November 2026 3.0.97 (Basiswechsel auf 3.0.99 verworfen, [#400](https://github.com/peterzw98/ProjektZehOS/issues/400)). Ob damit die Haken zu setzen sind, entscheidet ein Projektbenutzer; die VMware-Nachprüfung von 0.2 führt [#925](https://github.com/peterzw98/ProjektZehOS/issues/925).

**Teilstand am 13. November 2026 zu 0.4:** Der [Doom-Vorversuch](docs/DOOM_FEASIBILITY.md) dokumentiert feste Quellstände, Lizenzen und Plattformgrenzen von Managed Doom und doomgeneric. Managed Dooms Kern und Software-Renderer kompilieren ohne Silk-Desktopadapter unter .NET 10 mit Trim-/AOT-Analyse (null Warnungen/Fehler). Das ist ein Hostbuild, kein nativer Cosmos-Build und kein spielbarer Gastnachweis; 9.1 bleibt offen.

## 1 Aus der Texteingabe eine kleine Shell machen

**Zweck:** Eine erste nutzbare Bedienoberfläche schaffen, die später im Desktop weiterverwendet wird.

- [x] 1.1 `Shell/ShellService.cs` anlegen. Der Kernel übergibt eine eingegebene Zeile an `ExecuteLine(...)`; die Befehlslogik wandert aus `Kernel.cs` heraus.
- [x] 1.2 Eine Befehlstabelle anlegen, beispielsweise über `ICommand` mit Name, Hilfetext und Ausführung. Zunächst `help`, `echo`, `clear` und `about` implementieren.
- [x] 1.3 Befehlsname und Argumente trennen. Leerzeilen ignorieren; unbekannte Befehle verständlich melden. Danach Argumente in Anführungszeichen unterstützen.
- [x] 1.4 Erwartete Eingabefehler als Fehlermeldung behandeln, sodass der nächste Befehl weiterhin ausgeführt werden kann.
- [x] 1.5 Ein eigenes `ITextOutput` für Ausgabe vorsehen. Anfangs schreibt es auf die Cosmos-Konsole, später in den Textpuffer eines Terminalfensters.

**Fertig, wenn:** `help`, `echo "Hallo ZehOS"`, Leerzeilen und unbekannte Befehle funktionieren und die Shell anschließend weiter bedienbar bleibt.

**Erledigt am 28. Oktober 2026:** 24 MSTest-Fälle bestehen, der native x64-Build ist erfolgreich und die vier Befehle sowie die Weiterarbeit nach Eingabefehlern wurden in QEMU geprüft. Die Befehlstabelle verwendet `ShellCommand` mit Beschreibung und Ausführung.

## 2 Diagnose und Bootablauf ordnen

**Zweck:** Grafik- und Treiberfehler später noch verstehen können, auch wenn auf dem Bildschirm nichts mehr sichtbar ist.

- [x] 2.1 Einen `SystemLog` mit Zeitangabe, Komponente und Meldung einführen. Serielle Ausgabe und einen begrenzten Puffer im Speicher verwenden.
- [x] 2.2 Initialisierung in benannte Schritte aufteilen: Eingabe, Anzeige, Dateien und später Netzwerk. Erfolg und Fehler jedes Schritts protokollieren.
- [x] 2.3 Shellbefehle wie `version`, `uptime` und `log` ergänzen. Nur Informationen anzeigen, die tatsächlich aus einer verfügbaren Schnittstelle gelesen werden.
- [x] 2.4 Einen Start in die Textshell als Wiederherstellungsmodus vorsehen. Wenn die grafische Initialisierung scheitert, soll die Diagnose erreichbar bleiben.

**Fertig, wenn:** Im seriellen Log erkennbar ist, bis wohin der Start kam, und ein Grafikfehler die Diagnose nicht unzugänglich macht.

**Stand am 10. November 2026:** `BootService` protokolliert Beginn, Erfolg, Fehlerstatus und Exceptions benannter Schritte. Der Kernel prüft die von Cosmos bereitgestellten Eingabe-, Konsolen- und Speicherdienste; Netzwerk bleibt ausdrücklich übersprungen. `version` liest die geladenen Assemblyversionen, `uptime` die monotone Uhr seit ZehOS-Konstruktion und `log` den Ringpuffer. Mit `-p:ZehOSRecovery=true` entsteht ein Textshell-Recovery-Build, der die normale Anzeigeinitialisierung umgeht. Fehler in dieser Initialisierung führen ebenfalls zur Wiederherstellung der Textkonsole. Bis Etappe 4 ist die normale Anzeige noch die Cosmos-Textkonsole; der Rückfall bei Grafikfehlern wird durch injizierte Fehler im Hosttest geprüft. Ohne funktionierenden Cosmos-Framebuffer bleibt nur die serielle Diagnose. 58 Hosttests bestehen; normaler Release-Build und Recovery-Build erzeugen mit null Warnungen ein ISO. Normaler Boot, die drei Diagnosebefehle sowie der Recovery-Boot mit bedienbarem `log` sind in QEMU geprüft.

Nach Integration der Dateisystemänderungen aus `master` bleiben Datei- und Diskbefehle erhalten; der protokollierte Dateischritt bindet die vorhandene Datenpartition ein. Die kombinierte Hosttestsuite umfasst 98 erfolgreiche Tests.

## 3 Nicht blockierende Eingabe und gemeinsame Ereignisschleife

**Zweck:** Maus, Fenster und später Spiele müssen weiter reagieren, während jemand Text eingibt.

- [x] 3.1 Eigene Ereignisse für gedrückte und losgelassene Tasten, Texteingabe, Mausbewegung und Maustasten definieren. Physische Tasten und eingegebene Zeichen getrennt behandeln.
- [x] 3.2 Cosmos-Eingabe über einen kleinen `InputService` anbinden. Eine begrenzte Ereigniswarteschlange und ein definiertes Verhalten bei Überlauf vorsehen.
- [x] 3.3 Eine zentrale Schleife einführen: Eingabe abholen → Ereignisse verteilen → Anwendungen kurz aktualisieren → bei Bedarf zeichnen → kurz warten oder CPU abgeben.
- [x] 3.4 Für die Shell einen `LineEditor` bauen: Zeichen einfügen, Backspace und Enter; anschließend Pfeiltasten und Befehlshistorie ergänzen. `Console.ReadLine()` aus dem interaktiven Hauptpfad entfernen.
- [x] 3.5 Zeitabstände mit einer monotonen Uhr berechnen. Lange Arbeit in kleine Schritte aufteilen; aufwendige Dateizugriffe und Netzwerkzugriffe später über geeignete Hintergrundarbeit entkoppeln.

**Fertig, wenn:** Eine regelmäßig aktualisierte Statusanzeige weiterläuft, während Text eingegeben wird, und Tastendrücke samt Loslassen zuverlässig ankommen.

**Umgesetzt am 10. November 2026:** `InputService`, begrenzte Ereignispuffer, getrennte Tasten-/Textereignisse und `LineEditor` mit horizontaler Ansicht und 32 Befehlen Verlauf sind angebunden. In QEMU laufen Zeit- und Tastenzustandsanzeige während der Eingabe weiter; gedrückte und losgelassene Tasten, Cursorbearbeitung und Verlauf wurden geprüft. Die Schleife begrenzt das Eingabebudget und verwendet die TSC-basierte `Stopwatch`-Zeitmessung. Dateibefehle, Dateimanager und Editor laufen seit dem 7. Dezember 2026 (#926) neben der Schleife ([Messung und Rest auf der Schleife](docs/DESKTOP_STORAGE_TESTS.md)); Laufwerksbefehle bleiben synchron. Der kleine Rohdaten-Plug für Cosmos 3.0.94 und die Grenzen der Tastencodes sind in `docs/COSMOS_SUPPORT.md` beschrieben.

## 4 Eine eigene grafische Fläche zeichnen

**Zweck:** Die Zeichenfunktionen bereitstellen, aus denen später der Desktop entsteht.

- [x] 4.1 Die geprüfte Cosmos-Grafikfläche hinter `Graphics/DisplayService.cs` anbinden. Zunächst eine feste, in der Referenz-VM funktionierende Auflösung verwenden.
- [x] 4.2 Hintergrund, gefüllte Rechtecke, Linien, Bitmaptext und einen Pixelpuffer zeichnen. Den Puffer später auch für die Doom-Ausgabe verwenden können.
- [x] 4.3 In einen Bildpuffer zeichnen und das fertige Bild ausgeben. Vorhandene Pufferung von Cosmos verwenden, soweit sie ausreicht.
- [x] 4.4 Einen Mauszeiger zeichnen, seine Position auf den Bildschirm begrenzen und Klicks sichtbar machen.
- [x] 4.5 Zeichenbereiche beschneiden. Auch negative Koordinaten und teilweise außerhalb liegende Rechtecke dürfen keine Speicherzugriffe außerhalb des Puffers auslösen.

**Fertig, wenn:** Hintergrund, Text und beweglicher Mauszeiger stabil sichtbar sind und wiederholtes Neuzeichnen keine Spuren hinterlässt.

**Umgesetzt am 10. November 2026:** F4 öffnete zunächst die Grafikprobe; Esc/F4 kehrte zur Shell mit erhaltenem Eingabeentwurf zurück. `DisplayService` verwendet den bestehenden Cosmos-Puffer bei 1024×768×32, `PixelSurface` übernimmt beschränktes Zeichnen und Pixelkopien. Negative/extreme Koordinaten, abgeschnittene Bitmapzeichen und ungültige Quellpuffer werden auf dem Host geprüft. In QEMU wurden Mausbewegung ohne Zeigerspuren, Bildschirmgrenzen, Klicks und wiederholte Ansichtwechsel geprüft. Seit Etappe 5/6 verwendet der Desktop dieselbe Grafikgrundlage.

## 5 Fensterverwaltung entwickeln

**Zweck:** Mehrere grafische Anwendungen auf demselben Bildschirm bedienen können.

- [x] 5.1 Eine `Window`-Klasse mit Position, Größe, Titel, Inhaltsbereich und Zeichenfunktion anlegen. Zunächst ein festes Fenster darstellen.
- [x] 5.2 Eine Fensterliste im `WindowManager` führen und von hinten nach vorne zeichnen.
- [x] 5.3 Beim Klick das oberste getroffene Fenster aktivieren. Tastatureingaben ausschließlich an das aktive Fenster geben.
- [x] 5.4 Ziehen an der Titelleiste und Schließen implementieren. Mausereignisse während des Ziehens weiter an dieses Fenster liefern, auch wenn der Zeiger die Titelleiste verlässt.
- [x] 5.5 Inhalte am Fensterbereich beschneiden. Beim Verschieben und Schließen den freigelegten Hintergrund korrekt neu zeichnen.

**Fertig, wenn:** Zwei überlappende Fenster verschoben, aktiviert und geschlossen werden können und Eingaben im richtigen Fenster ankommen.

**Umgesetzt am 12. November 2026:** `Window` und `WindowManager` zeichnen im bestehenden `PixelSurface`-Puffer. Die Liste bestimmt Z-Ordnung und Fokus; Drag-Capture endet erst beim Loslassen der linken Taste oder bei Reset/Ansichtswechsel. Inhalte werden am Inhaltsrechteck beschnitten. Fenster bleiben in der Arbeitsfläche über der unteren Leiste. Hosttests und QEMU bestätigen Überlappung, Fokus, Verschieben bis zum Rand, Schließen, vollständiges Neuzeichnen und einen weiterhin bedienbaren leeren Desktop.

## 6 Desktop und Terminal als erste Anwendung

**Zweck:** Das erste Kernziel erreichen: eine grafische Oberfläche mit benutzbarer Shell.

- [x] 6.1 Ein kleines Anwendungsmodell einführen, etwa `IApplication` mit Start, Ereignisbehandlung, Aktualisierung, Zeichnen und Schließen.
- [x] 6.2 `Apps/Terminal/TerminalApp.cs` bauen. Ausgabezeilen in einem begrenzten Textpuffer speichern und im Fenster darstellen.
- [x] 6.3 `ShellService` und `LineEditor` aus den früheren Etappen anschließen. Ein Terminal bekommt seine eigene Sitzung mit Eingabe, Historie und später Arbeitsverzeichnis.
- [x] 6.4 Scrollen durch ältere Ausgabe, einen sichtbaren Cursor und einen einfachen Starter für neue Terminalfenster ergänzen.
- [x] 6.5 Aufräumen beim Schließen implementieren. Zunächst nur fest einkompilierte Anwendungen starten; ein Loader für fremde Programme ist eine spätere Aufgabe.

**Fertig, wenn:** ZehOS zum Desktop startet und zwei Terminalfenster unabhängig Befehle ausführen können.

**Umgesetzt am 12. November 2026:** Der Desktop startet mit zwei Terminals und öffnet über `+ Terminal` bis zu acht Fenster. Jede Sitzung erhält eigene Shell-/Dateidienste, Eingabe und Verlauf. Der Ringpuffer hält 256 umgebrochene Ausgabezeilen; PageUp/PageDown scrollen, normale Texteingabe kehrt zur neuesten Ausgabe zurück. Schließen leert den Textpuffer und entfernt die Anwendung aus der Fensterliste. Esc/F4 erhält offene Sitzungen und die separate Textshell-Eingabe. Recovery startet weiterhin textuell. 149 Hosttests mit Warnungen als Fehler, native Release-/Recovery-Builds und QEMU-Prüfungen bestehen. Getrennte Arbeitsverzeichnisse, Dateifehler, Speichern und erneutes Lesen nach Reboot sind auf einer Datenimage-Kopie geprüft. Neustart und Ausschalten bestehen auch mit verbundenem GDB. VMware und echte Hardware wurden nicht neu geprüft.

Die Anwendungen können zunächst gemeinsam im Kernel laufen und kooperativ Rechenzeit abgeben. Die anschließenden Etappen 6a bis 6c ergänzen Hintergrundaufgaben, Kommunikation und Dateirechte. Ein Fehler kann weiterhin das gesamte System betreffen. Prozessisolation und Speicherschutz bleiben Gegenstand von Etappe 12.4; vor dem Umgang mit beliebigen fremden Inhalten müssen sie erneut bewertet werden.

**Konsolenausbau am 14. November 2026:** Ein Fenster unterstützt bis zu acht Tabs und vier Ansichten pro Tab, beide Teilungsrichtungen, Auswahl/Clipboard, Suche, Scrollleiste, Profile und Bitmapzoom. Die gemeinsame Shell ergänzt Vervollständigung, Verlaufssuche, Aliase, Pipes/Umleitungen sowie Datei- und Textwerkzeuge; Netzwerk bleibt ausgeklammert. 330 Hosttests und normale/Recovery-Builds bestehen. QEMU-Nachweise und offene VMware-/Hardwareprüfungen sind in [docs/KONSOLE_STATUS.md](docs/KONSOLE_STATUS.md) getrennt dokumentiert. Dies erweitert die abgeschlossene Terminaletappe; weitere Roadmap-Etappen werden dadurch nicht als erledigt markiert.

## 6a Multitasking und Scheduling

**Zweck:** Mehrere Hintergrundaufgaben ausführen und die Verteilung ihrer Rechenzeit nachvollziehbar machen.

- [x] 6a.1 In einem getrennten Versuch die Thread-, Warte- und Scheduler-Schnittstellen von Cosmos 3.0.94 prüfen. Zwei Aufgaben im Gast ausführen und Ergebnisse sowie experimentelle APIs in `docs/COSMOS_SUPPORT.md` dokumentieren. Bei fehlender Unterstützung eine gezielte Ergänzung oder ein geprüftes Versionsupdate bewerten, bevor der Desktop umgestellt wird.
- [x] 6a.2 Hintergrundaufgaben mit Kennung und Zuständen wie bereit, laufend, wartend und beendet verwalten. Start, Statusanzeige und kooperativen Abbruch über die Shell ermöglichen; Ressourcen beim Beenden aufräumen.
- [x] 6a.3 Eine Round-Robin-Strategie für echte Kernelthreads auf der geprüften Cosmos-Anbindung implementieren. Kontextwechsel und Timermechanismus von Cosmos weiterverwenden; Zeitscheibe und Auswahlreihenfolge nachvollziehbar protokollieren. Eine reine Verteilung von `Update`-Aufrufen wäre nur kooperatives Anwendungsscheduling und darf nicht als präemptives Thread-Scheduling ausgegeben werden.
- [x] 6a.4 Gemeinsame Dienste gegen gleichzeitige Zugriffe absichern. Zeichnen und Eingabe im Desktop belassen; Hintergrundarbeit über kontrollierte Übergaben anbinden. Dateioperationen nur dann in Hintergrundaufgaben verschieben, wenn die verwendete Cosmos-Anbindung dafür geprüft ist.
- [x] 6a.5 Zwei Rechenaufgaben parallel zum bedienbaren Terminal vorführen. Fortschritt, Warten, Abbruch und wiederholten Start prüfen. Auswahlreihenfolge und Zustandswechsel auf dem Host testen; tatsächliche Verdrängung und Reaktionsfähigkeit im Gast nachweisen. Eine zweite Strategie erst später zum Vergleich ergänzen.

**Fertig, wenn:** Zwei Hintergrundaufgaben unter Round-Robin nachweislich Fortschritt machen, eine rechenintensive Aufgabe die andere nicht dauerhaft verdrängt und Terminal sowie Desktop bedienbar bleiben.

**Umgesetzt am 13. November 2026:** Die ZehOS-Round-Robin-Policy verwendet echte Cosmos-Threads, den bestehenden Timer und eine feste 20-ms-Zeitscheibe. Eine vorab begrenzte Runqueue und eine Auswahlspur vermeiden Allokationen im Tickpfad. `tasks` startet bis zu acht Rechen-/Warteaufgaben, zeigt Kennung/Zustand/Fortschritt und bricht kooperativ ab. Worker verwenden kontrollierte atomare/synchronisierte Zustände; Eingabe, Anzeige und Dateien bleiben im Vordergrund. Hosttests prüfen FIFO, Zeitscheibe, Zustände, Abbruch, Fehler und Grenzen. Native Probe-, Normal- und Recovery-Builds sind erfolgreich; die Verdrängungs-/Warteprobe besteht mit Round-Robin in QEMU und VMware. In QEMU bleibt das Terminal während zweier Rechenaufgaben bedienbar; nach Abbruch und erneutem Start läuft die neue Aufgabe auch in der bedienbaren Textshell weiter. Recovery und Energieaktionen sind geprüft. Details und Grenzen stehen in `docs/COSMOS_SUPPORT.md`.

## 6b Nachrichtenwarteschlangen und Synchronisation

**Zweck:** Aufgaben aus Etappe 6a Daten austauschen lassen und ihr Warten aufeinander korrekt koordinieren.

- [x] 6b.1 Eine begrenzte Nachrichtenwarteschlange mit definierten Ergebnissen bei voller, leerer und geschlossener Warteschlange bereitstellen. Nicht blockierendes Senden und Empfangen sowie wartende Varianten mit Abbruch und Zeitlimit vorsehen; die Desktop-Schleife darf dabei nicht blockieren.
- [x] 6b.2 Geprüfte Synchronisationsmittel verwenden, um gemeinsame Zustände zu schützen und wartende Aufgaben bei neuen Daten beziehungsweise freiem Platz aufzuwecken. Verlorene Wecksignale und aktives Dauerabfragen vermeiden; Interruptschutz nur für die dafür vorgesehenen kurzen Bereiche verwenden.
- [x] 6b.3 Eine Erzeuger-Verbraucher-Vorführung bauen: Eine Aufgabe erzeugt nummerierte Daten, die andere verarbeitet sie. Langsame Erzeugung und Verarbeitung machen die Fälle leerer beziehungsweise voller Puffer sichtbar.
- [x] 6b.4 Für mehrere gemeinsam benötigte Sperren eine feste Erwerbsreihenfolge festlegen und Deadlockvermeidung an einem kontrollierten Beispiel erklären und prüfen. Kein absichtliches dauerhaftes Blockieren des produktiven Desktops.
- [x] 6b.5 Nachrichtenreihenfolge, Kapazitätsgrenze, konkurrierende Zugriffe, Abbruch, Zeitlimit und Schließen bei wartenden Teilnehmern testen. Im Gast nachweisen, dass keine Daten verloren oder doppelt verarbeitet werden und Aufgaben nach dem Schließen sauber enden.

**Fertig, wenn:** Erzeuger und Verbraucher zuverlässig über den begrenzten Puffer kommunizieren, bei leerem oder vollem Puffer korrekt warten und durch Abbruch oder Schließen beendet werden können.

**Geprüft am 13. November 2026:** 216 Hosttests bestehen; der native Probe-Build liefert in QEMU `MESSAGES_PROBE PASS` einschließlich alleinigem Consumer-Abbruch bei vollem Puffer und vollständigem Neustart. Diese Code-/QEMU-Abnahme belegt keine VMware-Kompatibilität; die neue Nachrichtenprobe und Bedienabläufe sind dort noch offen. Einzelheiten stehen in `docs/ETAPPE6B_STATUS.md`.

Diese Etappe behandelt Thread- und Anwendungskommunikation im gemeinsamen Kernel. Sie bildet eine Grundlage für Interprozesskommunikation; isolierte Prozesse und deren Schutzgrenzen folgen erst in Etappe 12.4. Eigene Softwareinterrupts sind für diese erste Kommunikation nicht erforderlich.

## 6c Benutzerverwaltung und Dateirechte

**Zweck:** Mehrere Benutzer mit getrennten Sitzungen und kontrolliertem Dateizugriff unterstützen. Voraussetzung ist die vorgezogene Dateisystemgrundlage aus Etappe 7.

- [x] 6c.1 Benutzerkonten mit stabiler Kennung und den Rollen Administrator und Benutzer einführen. Anmelden, Abmelden und Anzeige der aktuellen Identität ermöglichen. Kennwörter nur mit einer geprüften gesalzenen Passwort-Hashfunktion speichern; Verfügbarkeit der nötigen Kryptografie und Zufallsquelle vorher prüfen.
- [x] 6c.2 Jeder Sitzung ihre Benutzeridentität und ihr Benutzerverzeichnis zuordnen. Benutzerwechsel und mehrere Terminalfenster dürfen Identität oder Arbeitsverzeichnis anderer Sitzungen nicht unbeabsichtigt verändern.
- [x] 6c.3 Eigentümer sowie Lese- und Schreibrechte für Dateien und Verzeichnisse festlegen. Benötigte Rechteinformationen auf dem FAT32-Datenlaufwerk separat speichern und nach einem Neustart wiederherstellen. Bestehende Dateien ausdrücklich zuordnen; fehlende oder beschädigte Rechteinformationen dürfen keinen unkontrollierten Zugriff freigeben.
- [x] 6c.4 Rechte zentral im Dateidienst nach vollständiger Pfadauflösung prüfen. Lesen, Auflisten, Verzeichniswechsel, Anlegen und Überschreiben sowie temporäre Dateien des sicheren Schreibpfads berücksichtigen. Administrative Laufwerks- und Benutzerverwaltung auf Administratoren beschränken; spätere Anwendungen verwenden dieselben geprüften Dienste.
- [x] 6c.5 Mit zwei Benutzern vorführen: eigene Datei bearbeiten, fremden Zugriff ohne Berechtigung verweigern und gezielt Leserechte vergeben. Pfadumgehungen, parallele Sitzungen, Neustart sowie fehlende oder beschädigte Konten- und Rechteinformationen prüfen. Einen ausdrücklich gestarteten administrativen Recovery-Weg dokumentieren.

Implementierungsstand 13.11.2026: Konten/ACLs, gesicherte Shellbefehle und zentrale Dateiprüfungen sind einschließlich der aktuellen Desktopanwendungen und Etappen 6a/6b umgesetzt. Hostregressionen und isolierte QEMU-Datei-/Kryptografieproben bestehen; interaktiver Recovery-Login, Logout und tatsächlicher Neustart mit erhaltener Kennung/Datei wurden geprüft. Die Abnahmekriterien sind auf Host und QEMU erfüllt; VMware und echte Hardware bleiben ausdrücklich ungeprüft. Einzelheiten und aktuelle Nachweise: [docs/ETAPPE6C_STATUS.md](docs/ETAPPE6C_STATUS.md).

**Fertig, wenn:** Zwei Benutzer getrennt arbeiten, erlaubte Dateioperationen funktionieren, unerlaubte Zugriffe zentral abgelehnt werden und Konten sowie Rechte einen Neustart überstehen.

Diese Rechte gelten für Anwendungen, die die kontrollierten ZehOS-Dienste verwenden. Solange Anwendungen im Kernel laufen, können sie die Regeln technisch umgehen. Eine Schutzgrenze gegen fremden Code erfordert zusätzlich Kernel-/Usermode, Prozessisolation und kontrollierte Systemaufrufe aus Etappe 12.4.

## 7 Dateien lesen und dauerhaft speichern

**Zweck:** Einstellungen, Texte, Webseiten und Spieldaten laden können.

- [x] 7.1 Separates virtuelles 64-MiB-Datenlaufwerk über SATA/AHCI an QEMU anschließen. MBR und FAT32 mit Cosmos auf der vollständig leeren Testplatte ausdrücklich über `disk init` einrichten.
- [x] 7.2 Laufwerk erkennen und über Cosmos unter `/data` einhängen. Vorhandene Daten beim Start ausschließlich einbinden, ohne Formatierung.
- [x] 7.3 Einen `FileService` für Pfadauflösung und begrenzte Textoperationen (65.536 Zeichen) einführen. Shellbefehle `ls`, `pwd`, `cd` und `cat` ergänzen.
- [x] 7.4 Schreiben ergänzen: Verzeichnisse und kleine Textdateien anlegen, schließen und mit `disk unmount` erforderliche Schreibpuffer leeren. Dafür `mkdir` und `write` bereitstellen.
- [x] 7.5 Fehlendes Laufwerk, ungültige Pfade, fehlende Dateien und vollen Datenträger behandeln. Ohne Datenlaufwerk soll der Desktop weiterhin starten.
- [x] 7.6 Datei speichern, VM sauber beenden, erneut starten und Inhalt vergleichen. Danach bei Bedarf auch das VMware-Startprofil um ein Datenlaufwerk erweitern.

**Fertig, wenn:** Eine im Gast geschriebene Datei nach einem Neustart unverändert gelesen werden kann.

Ein RAM-Dateisystem ist für frühe Experimente möglich, erfüllt aber keine dauerhafte Speicherung. Ressourcen können anfangs auch einkompiliert werden; das ist kein Ersatz für den Neustarttest.

Die Dateisystemetappe wurde vorgezogen und mit Cosmos 3.0.94 in QEMU geprüft. Dateien mit Unterordnern und Leerzeichen im Namen bleiben nach einem vollständigen VM-Neustart erhalten. Vorhandene Partitionen, nicht leere Images und abweichende Plattengrößen werden bei der Einrichtung abgelehnt. Auch auf einem vollen Datenträger bleiben bisherige Dateien bei einem Schreibfehler erhalten; temporäre Dateien werden entfernt. Doppelte Mounts unter `/data` werden abgelehnt. Schritt 7.5 ist am 13. November 2026 im Desktop mit fehlendem Laufwerk, Pfadfehlern und vollständig belegter isolierter FAT32-Testkopie in QEMU geprüft. Dateierhalt, Bereinigung, Weiterbedienung und Neustart sind nachgewiesen; VMware bleibt offen. Ablauf und Grenzen stehen in [docs/DESKTOP_STORAGE_TESTS.md](docs/DESKTOP_STORAGE_TESTS.md). Start und Einrichtung beschreibt die README.

**Stand am 18. November 2026 (ext2-Root, Storage-Etappe 4):** Diese Arbeiten gehen über die abgehakten Punkte 7.1 bis 7.6 hinaus. Grundlage ist die E4.0-Qualifikation mit der Probe `-p:ZehOSStorageRootProbe=true` unter QEMU/KVM (2 GiB Root).

**Historisch** (Stand 18. November 2026; die Plugs sind seit E2-Z1 entfernt, siehe den Absatz „ext2-Fehler in der Cosmos-Quelle behoben“ unten): Gemergt waren drei Plugs für Cosmos-3.0.97-Fehler:
- #225: `RemoveEntry`, keine Verzeichniseinträge über Blockgrenzen. E4.0-Lauf 10 `e2fsck -fn` Exit 0, ohne Plug Exit 12. #230 belegt die Logik zusätzlich an einem echten ext2-Image.
- #226: `Rmdir` gibt alle Verzeichnisblöcke frei. Lauf 9 mit 8190 Einträgen: `e2fsck` Exit 0.
- #229: Null-Abwehr für große Puffer. Nur auf dem Host belegt.

Dokumentiert sind die Inode-Cache-Grenze von etwa 17.500 verschiedenen Dateien je Mount (#228, #233; Peter: kein Plug; seit Pin `zehos.6` etwa 75.000, siehe `docs/COSMOS_SUPPORT.md`) und die E4.0-Befunde (#224).

Das E4.0-Ergebnis auf 2 GiB lautet „Go mit Bedingungen“; alle 27 Schritte bestehen. Die Bedingungen:
- **Speicher-Sperre #247 (gemergt, erfüllt):** Ohne Sperre lasen parallele Threads unveränderte Dateien falsch (etwa 1 von 30.000 Lesungen), und `e2fsck` meldete Exit 4. Mit Sperre: 182.592 Lesungen ohne Fehler, `e2fsck` Exit 0.
- **Thread-Start-Schutz #241 und Worker-Pool #246 (beide gemergt, erfüllt):** Unter Speicherdruck kommt eine Fehlermeldung statt eines Page Faults.
- **Truncate-Plug für Zeigerblöcke beim Kürzen oder Löschen großer Dateien (historisch, inzwischen Cosmos-Patch `ext2-truncate`):** gemergt mit #259 (Grenze dokumentiert in #262/#263).

Der Editor und `>>` verändern Nicht-UTF-8-Dateien nicht mehr (#243, gemergt). Geprüft ist das im Gast auf FAT; ext2 ist nicht im Gast geprüft.

VMware ist für alle Punkte offen.

**Stand am 20. November 2026 (ext2-Fehler in der Cosmos-Quelle behoben, Etappe E2 Multicore):** Die ZehOS-Plugs für ext2 (#225, #226, #229/#230, Truncate #259) sind entfernt (#462, E2-Z1); `grep -rn "\[Plug" ProjektZeh/Storage` liefert keine Treffer. Die Korrekturen liegen im Branch `cosmos` und sind im Pin `3.0.97-zehos.6` (#528) enthalten. Kurznamen in `PATCHES.md`: `ext2-remove-entry`, `ext2-rmdir`, `ext2-truncate`, `ext2-free-inode`, `ext2-formatter`, `ext2-addentry-guard`, `ext2-directory-limit` (Produktgrenze 65.535 Einträge je Verzeichnis, #463), `ext2-inode-cache` (Grenze etwa 75.000 Inodes je Mount, rechnerisch; im Gast nur bis 20.000 geprüft) und `ext2-readonly` (Lesemodus und Feature-Prüfung, #529; Fehler beim gekürzten Schreiben der Temp-Datei in #531). Gastbelege (QEMU/KVM): E4.0 auf dem Integrationsstand (#529 und #531) mit `--memory 1G` und 1 vCPU: Läufe 1 bis 5 bestanden, Lauf 4 (Abnahme #376) „Image unverändert“ in allen vier Abbruchzeitpunkten, kleine Probe mit unverändertem Image-SHA; Einzelheiten in [COSMOS_SUPPORT.md](docs/COSMOS_SUPPORT.md). **Entscheidung Peter (20. November 2026, Option A): Die Abnahme von E2-P6 (#376) gilt mit 1 GiB als erfüllt; 512 MiB bleibt als eigener Rest (#538).** **Offen, nicht als erfüllt gewertet:** 512 MiB (die E4.0-Probe scheitert dort an der Cosmos-Allokation; auch die Wiederholung auf `smp.10` besteht nur mit 1 GiB, siehe #553 und [docs/STORAGE_3_0_97_FINDINGS.md](docs/STORAGE_3_0_97_FINDINGS.md)), Hochgruppenläufe 6 bis 8 (32/128 GiB), VMware und echte Hardware. Kein Stromausfall-Beleg.

**Version 0.6 (Storage-Abnahme):** 0.6 steht für einen fertigen Speicherteil: GPT-Installer, Root-Profil mit ext2, Migration vom Legacy-Bestand, Updates und Energieaktionen im Root-Profil sowie die Gesamtmatrix 32/64/128 GiB unter QEMU. Die Abnahme macht Peter selbst unter QEMU/WHPX auf seinem Rechner, mit den zutreffenden Fällen aus dem Bericht als Kriterien; danach folgt das Release v0.6.0. Den Minor hebt ein eigener PR (`ZehOSVersionPrefix` 0.6, `ZehOSPatchBase` 0). VMware und der volle Datenträger liegen ausdrücklich außerhalb von 0.6 (Entscheidung Peter, 18. November 2026). Ergebnisse je Fall, offene Punkte und Grenzen: [Storage-Abnahme 0.6](docs/STORAGE_0_6_ABNAHME.md).

**Nachtrag 6. Dezember 2026 zu den „offenen“ Punkten vom 20. November:** Die Hochgruppenläufe (32, 64 und 128 GiB: Installation, Migration, Start im Profil `Root`, `e2fsck`) sind in der [Storage-Abnahme 0.6](docs/STORAGE_0_6_ABNAHME.md) als PASS geführt (Fälle G1 und G6, Matrix 32/64/128 GiB). Offen bleiben dort nur die als OFFEN gekennzeichneten Fälle (voller Datenträger, `pkg install` und `update install` in der Matrix) sowie VMware und Hardware. Der Rest 512 MiB hat keinen eigenen offenen Block mehr und steht jetzt in [#927](https://github.com/peterzw98/ProjektZehOS/issues/927).

## 8 Kleine Desktopanwendungen bauen

**Zweck:** Die gemeinsamen Bausteine an überschaubaren Anwendungen prüfen, bevor Browser und Doom zusätzliche Komplexität bringen.

- [x] 8.1 Wiederverwendbare Schaltflächen, Textfelder und Listen mit Fokus und einfacher Anordnung entwickeln.
- [x] 8.2 Einen Dateibetrachter bauen: Ordner auflisten und eine ausgewählte Textdatei anzeigen.
- [x] 8.3 Einen kleinen Texteditor ergänzen: Text bearbeiten, speichern und bei ungespeicherten Änderungen vor dem Schließen nachfragen.
- [x] 8.4 Ein kleines Spiel wie Pong bauen. Tastenzustände, zeitabhängige Bewegung, Pixelgrafik und Rückkehr zum Desktop damit prüfen.
- [x] 8.5 Bildzeiten und Speicherverbrauch beobachten. Große Bildpuffer wiederverwenden, statt sie in jedem Bild neu anzulegen. Ungenutzte Ressourcen beim Schließen freigeben.

**Fertig, wenn:** Eine Textdatei bearbeitet und neu geöffnet werden kann und das Spiel auf Eingaben reagiert, während der Desktop weiter bedienbar bleibt.

**Umgesetzt am 13. November 2026:** Gemeinsame UI-Bausteine mit Fokus, Dateibetrachter, Mehrzeileneditor mit Schließrückfrage und Pong sind an den Desktop angeschlossen. Direkte Voraussetzungen sind ein wiederverwendeter Textbearbeitungskern, verschachteltes Clipping, abbrechbares Schließen und regelmäßige Spielbilder. 173 Hosttests, native Normal-/Recovery-Builds und QEMU-Prüfungen einschließlich Dateineustart, ENOSPC, Spiel/Fokus und Ressourcenbeobachtung bestehen. VMware und echte Hardware bleiben ausdrücklich offen. [Bedienung, Architektur und Nachweise](docs/DESKTOP_APPS.md). Etappen 6a–6c bleiben unverändert.

Der zusätzliche KDE/Cinnamon-orientierte Desktop-Umbau wird unabhängig von den abgeschlossenen Punkten 8.1–8.5 geprüft: Programmmenü mit Suche, Fensterleiste, Minimieren/Maximieren, Größenänderung und Alt+Tab. Er verwendet die vorhandenen Apps und UI-Bausteine aus Etappe 8. [Umfang und Integrationsnachweise](docs/DESKTOP_REDESIGN.md). Ein Rechner und weitergehende Dateioperationen bleiben spätere Erweiterungen; die laufenden Etappen 6a–6c werden durch diesen Umbau nicht abgehakt.

## 9 Doom schrittweise portieren

**Zweck:** Doom als Anwendung auf ZehOS ausführen. Für den ersten spielbaren Stand reichen Softwaregrafik, Tastatur, Zeitmessung und lesbare Spieldaten.

- [x] 9.1 Aus dem frühen Portierungsversuch einen Weg auswählen. Ein C#-Port wie Managed Doom ist ein Kandidat; seine Desktop-, Grafik- und Audioanbindung muss durch ZehOS-Anbindungen ersetzt werden. Vor der Integration einen konkreten Quellstand festhalten.
- [x] 9.2 Spielkern und Plattformcode trennen. Adapter für Spieldaten, Tastenzustände, Zeit und Bildausgabe schreiben. Als Ausgabe zunächst einen festen Pixelpuffer verwenden.
- [x] 9.3 Eine passende, rechtmäßig verfügbare WAD-Datei laden. Erst Verzeichnis und Ressourcen lesen, dann Titelbild oder einen einzelnen gerenderten Spielbildschirm darstellen.
- [x] 9.4 Den Spieltakt unabhängig von der Zeichenrate ausführen. Bewegung, Drehen, Schießen und Menü mit gedrückten und losgelassenen Tasten prüfen. Sound zunächst weglassen.
- [x] 9.5 Start aus dem Desktop, Tastaturfokus und Rückkehr zum Desktop implementieren. Bei exklusiver Maussteuerung muss es eine eindeutige Taste zum Freigeben geben.
- [x] 9.6 Wiederholt starten und beenden; anschließend mehrere Minuten spielen. Speicherentwicklung, Bildzeit und Reaktionsfähigkeit des Desktops prüfen.

**Fertig, wenn:** Ein Level mit Steuerung spielbar ist und Doom beendet werden kann, ohne ZehOS neu zu starten.

**Stand am 15. November 2026:**
- **Gewählter Weg:** doomgeneric (Commit `e257a09`), nicht Managed Doom. Es wird als WebAssembly-Programm gebaut und über den signierten Paketmanager installiert (`pkg install doom`), nicht in den Kernel übersetzt. Der Kernel enthielt dafür zunächst den Loader wasm3; seit N5-K Stufe 1 (3. Dezember 2026) ist wasm3 entfernt, Wasm-Apps laufen nur noch als `.aot` über WAMR (`-p:ZehOSWasm=true`). Im Branch `packages` hat Doom 1.1.1 ein `.aot`, 1.0.0 und 1.1.0 nicht. Spieldaten: Freedoom 0.13.0.
- **Erfüllt:** Die Abnahme „Fertig, wenn“ ist in QEMU erfüllt. E1M1 ist mit Laufen, Drehen, Schießen und Menü spielbar; Backspace öffnet das Doom-Menü, weil Esc zur Textshell führt. Doom endet über sein Menü oder das Fensterkreuz, ohne Neustart. Fokuswechsel und F4/Esc pausieren es. Gemessen unter TCG: 23,5 Bilder/s, 34,2 Spieltakte/s.
- **9.6 abgenommen (Peter, Terminal, 25. November 2026, [#413](https://github.com/peterzw98/ProjektZehOS/issues/413)):** Grundlage ist der automatische Dauertest (PR [#600](https://github.com/peterzw98/ProjektZehOS/pull/600), QEMU/KVM), kein Handtest; VMware und Hardware nicht geprüft. Zehn Neustarts und automatisierte Langläufe bis 602 s liefen in QEMU mit stabilem Speicher. Die Doom-Bildzeit wurde je 60 s gemessen, ohne Pausen: unter KVM (300 s) Median 12–13 ms, p95 bis 38 ms, Maximum 244 ms im ersten Fenster mit Levelstart, rund 61 Bilder/s; unter TCG (600 s, Emulationswerte, nicht repräsentativ) Median 58–94 ms, p95 bis 169 ms, rund 12 Bilder/s. Eine Wiederholung am 23. November 2026 (KVM, zehn Neustarts, 301,7 s Langlauf) bestätigt den stabilen Speicher (379,5 MiB frei); die Bildzeit ist wegen Hostlast nicht mit den 12 bis 13 ms vergleichbar. Eine menschliche Spielprüfung gab es nicht (Entscheidung Peter, siehe oben). Einzelheiten: [WASM_FEASIBILITY.md](docs/WASM_FEASIBILITY.md).
- **Nicht geprüft:** VMware und echte Hardware.
- **Nachweise:** [WASM_FEASIBILITY.md](docs/WASM_FEASIBILITY.md) und [PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md).
- **Stand 6. Dezember 2026:** Doom gibt es zusätzlich als natives Linux-Paket (N5-E, [#789](https://github.com/peterzw98/ProjektZehOS/issues/789); Leistung nativ gegen AOT, N5-I [#793](https://github.com/peterzw98/ProjektZehOS/issues/793)). Die Messungen oben gelten für das Wasm-Paket; die Wasm-Laufzeit entfällt nach PKG-C (siehe Ladybird-Stand unten).

Als Alternative kommt `doomgeneric` infrage. Dafür sind zusätzlich C-Build, Verknüpfung mit dem Kernel, passende Aufrufkonventionen und benötigte C-Laufzeitfunktionen zu lösen. Die wenigen Grafik- und Eingabefunktionen allein ergeben noch keinen vollständigen Port. Ein gewöhnliches Windows- oder Linux-Doom-Binary kann ZehOS zu diesem Zeitpunkt nicht einfach ausführen.

Bei Weitergabe eines Ports die jeweiligen Quellcode-Lizenzen und die getrennten Rechte an den WAD-Spieldaten berücksichtigen. Sound wird erst nach dem spielbaren Stand als eigene Erweiterung mit geprüftem Audiotreiber, Pufferung und einer Audioanbindung geplant.

## 10 Netzwerk zunächst in der Shell prüfen

**Zweck:** Die Datenübertragung unabhängig von HTML und Fensterdarstellung zum Laufen bringen.

- [x] 10.1 Eine von der verwendeten Cosmos-Version unterstützte virtuelle Netzwerkkarte einstellen. Erkennung, Treiber und Verbindungszustand protokollieren.
- [x] 10.2 Zuerst mit fester IPv4-Konfiguration einen bekannten lokalen Testdienst erreichen. Danach DHCP und DNS ergänzen, soweit sie in der verwendeten Version verfügbar sind.
- [x] 10.3 Diagnosebefehle wie `netinfo`, `ping` und `nslookup` an die tatsächlich unterstützten Dienste anbinden.
- [x] 10.4 Eine TCP-Verbindung zu einem kleinen Testserver auf dem Entwicklungsrechner herstellen. Senden, Empfangen und Schließen einzeln prüfen.
- [x] 10.5 Einen begrenzten HTTP-Client für kontrollierte Testseiten bauen: Statuszeile und Header lesen, aufgeteilte Antworten zusammensetzen, Antwortgröße und Wartezeit begrenzen. Der Testserver liefert anfangs einfache unkomprimierte Antworten mit klar definierter Länge.
- [x] 10.6 Laden abbrechen können. Blockierende Verbindungsaufbauten und Lesezugriffe dürfen nicht in der Desktop-Schleife laufen. Dafür geprüfte Hintergrundarbeit mit Zeitlimits verwenden oder Zugriffe als nicht blockierende Zustandsmaschine aufbauen.

**Fertig, wenn:** `fetch` den Text einer Testseite ausgibt und Serverausfall oder Verbindungsabbruch den Desktop nicht einfrieren lassen.

### HTTPS als Voraussetzung für den späteren Browser

- [x] 10.7 TLS-Wege getrennt recherchieren: Paketstand, Lizenz, Abhängigkeiten, .NET 10, NativeAOT und die festgelegte Cosmos-Version prüfen. Cosmos.Network.Http 3.0.0 und die bereits vorhandene BouncyCastle-Version 2.7.0 wurden untersucht; die öffentliche HTTP-API allein bietet keine ausreichende Kontrolle über Transportfristen.
- [x] 10.8 Einen begrenzten TLS-Transport über vorhandene TLS-Protokolllogik integrieren. HTTP und HTTPS verwenden dieselbe Antwortbegrenzung und Hintergrundzuständigkeit. Ein HTTPS-Fehler darf keinen Rückfall auf unverschlüsseltes HTTP auslösen.
- [x] 10.9 Sichere Zufallsquelle, UTC-Uhr und einen festgelegten Vertrauensspeicher anbinden. Zertifikatskette, Verwendungszweck, Gültigkeitszeit und Zielname prüfen; fehlende Voraussetzungen sperren HTTPS. Keine Bedienoption zum Überspringen der Prüfung anbieten.
- [x] 10.10 HTTPS im nativen QEMU-Gast mit kontrolliertem TLS-Dienst prüfen: Erfolg, falscher Name, fremde CA, abgelaufenes und noch nicht gültiges Zertifikat, begrenzter Empfang, Fehler und Abbruch. Testwurzeln ausschließlich in ausdrücklich gebaute Proben einbetten. Den VMware-Prüfstatus getrennt ausweisen.

**Umgesetzt am 14. November 2026:** Shellnetzwerk mit E1000e, IPv4/DHCP/DNS/ICMP und begrenztem HTTP/HTTPS ist mit 323 Hosttests, nativen Release-/Recovery-Builds und QEMU-Proben geprüft. Netzwerkaufträge laufen im Hintergrund und lassen sich sitzungsbezogen abbrechen. Cosmos-interne Connect-/Send-/DHCP-Warteabschnitte reagieren erst nach ihrer Rückkehr; dies ist keine harte Gesamtfrist über diese Aufrufe hinweg. UTC bleibt eine Voraussetzung des Hypervisors; automatische Vertrauensspeicherpflege und Zertifikatssperrprüfung sind offen. VMware und echte Hardware bleiben ungeprüft. [Umsetzung und Nachweise](docs/NETWORK_TESTS.md).

Die am 14. November 2026 gelesene [Cosmos-Netzwerkdokumentation](https://cosmosos.github.io/articles/user/network.html) beschreibt inzwischen ein zusätzliches HTTP-/TLS-Paket. Das beweist keine Unterstützung durch den eingefrorenen Kernelstand 3.0.94. Recherche, konkrete Anbindung und aktuelle Prüfnachweise stehen in [NETWORK_TESTS.md](docs/NETWORK_TESTS.md); HTTPS bleibt eine ausdrücklich zu prüfende Voraussetzung des späteren Browsers. Etappe 12.2 umfasst den weiteren Betrieb von Uhr und Vertrauensspeicher sowie die dort benötigte Robustheit; sie gilt seit dem 30. November 2026 mit benannten Grenzen als erledigt (siehe [12.2](#12-moderne-webseiten-und-ein-robusteres-system)).

## 11 Einen einfachen Browser entwickeln

**Zweck:** Zuerst ein kleines, verlässliches Dokument darstellen und den Umfang anschließend erweitern.

**Stand 5. Dezember 2026:** Ladybird ist der gewählte Browserweg; NetSurf wird dadurch abgelöst. Die ausstehenden NetSurf-Restprüfungen [#414](https://github.com/peterzw98/ProjektZehOS/issues/414) und [#478](https://github.com/peterzw98/ProjektZehOS/issues/478) wurden als nicht geplant geschlossen. Die folgenden NetSurf-Ergebnisse sind historische Nachweise; die noch offenen Kästchen sind damit nicht als abgenommen markiert.

- [x] 11.1 Einen lokalen Dokumentbetrachter als Fensteranwendung bauen. Eine HTML-Datei aus dem Dateisystem laden; Netzwerk ist für diesen Schritt noch nicht nötig.
- [x] 11.2 Eine kleine, festgelegte HTML-Teilmenge parsen: Überschriften, Absätze, Zeilenumbrüche, einfache Listen und Links. Nicht unterstützte Elemente kontrolliert überspringen; Skripte nicht ausführen.
- [x] 11.3 Ein Dokumentmodell und einen einfachen Layoutschritt implementieren: Text umbrechen, Elementhöhen bestimmen und vertikale Positionen berechnen.
- [x] 11.4 Dokument zeichnen, scrollen und Links anklickbar machen. Relative Dateipfade korrekt zur geöffneten Datei auflösen.
- [ ] 11.5 Adresszeile sowie Zurück und Vorwärts ergänzen. Dokumentquelle und Darstellung trennen, damit später dieselbe Ansicht lokale Dateien und HTTP-Antworten nutzt.
- [x] 11.6 Den HTTP-Client aus Etappe 10 anschließen. Relative URLs, Zielwechsel durch Weiterleitungen und verständliche Fehlermeldungen ergänzen; Weiterleitungen und Datenmengen begrenzen. Nicht unterstützte HTTPS-Ziele ausdrücklich als solche anzeigen.
- [ ] 11.7 Kleine eigene Testseiten verwenden: langer Text, mehrere Links, fehlende Datei und fehlerhaftes HTML. Erst danach Bilder und einfache Gestaltungsregeln ergänzen.
  - Stand 7. Dezember 2026 zu 11.5 und 11.7: Der eigene Betrachter ist durch Ladybird überholt (12.3). Ob beide Punkte gestrichen werden, ist nicht entschieden.

**Fertig, wenn:** Mehrere lokale Seiten über Links besucht werden können. Die nächste Ausbaustufe ist erreicht, wenn dieselben einfachen Seiten vom Testserver geladen werden und Laden sowie Abbrechen den Desktop bedienbar lassen.

Der lokale Browserteil kann bereits nach Etappe 8 begonnen werden. Für Seiten aus dem Netz wird zusätzlich Etappe 10 benötigt. Die vorgeschlagene Reihenfolge gibt Doom zunächst Vorrang, weil dafür kein Netzwerkstack und keine Webstandards nötig sind.

**Teilstand 15. November 2026:** Statt eines eigenen Dokumentbetrachters deckt NetSurf 3.11 als externes WASIp1-Paket ([#59](https://github.com/peterzw98/ProjektZehOS/pull/59), Version 0.2.2) die lokale Stufe ab. Die erste Abnahmestufe ist erreicht: Die Gastprüfung `scripts/test-netsurf-desktop.py` besucht in QEMU mehrere paketeigene Seiten über relative Links und kehrt über Zurück zurück. Automatisiert geprüft werden HTML/CSS über Markerfarben, Laden über die Adresszeile, Scrollen per Rad und Bild ab, die Weiterbedienung nach einem kaputten Link sowie drei Starts mit Schließen. Formulartext „Grüße @“ und Fehlerseite wurden anhand der Bildschirmfotos visuell geprüft. Nachweise stehen in [NETSURF.md](docs/NETSURF.md).
- 11.1–11.4: Erledigt. Geladen werden nur Dateien aus dem eigenen, lesend eingebundenen Paket, keine beliebigen Dateien unter `/data`. Geprüfte relative Links liegen im selben Verzeichnis; `../` und Unterverzeichnisse sind ungeprüft. JavaScript ist abgeschaltet: Duktape ist eingebaut, `enable_javascript` steht auf dem NetSurf-Standard aus und in `res/Choices` ausdrücklich auf 0 (Codebefund, kein Test).
- 11.5: Teilweise erledigt. Adresszeile und Zurück sind automatisiert geprüft, Vorwärts ist ungeprüft. Quelle und Darstellung trennt NetSurf über seine Fetch-Schicht; das ist ein Codebefund.
- 11.6: Erledigt durch einen eigenen NetSurf-Fetcher über das Netz-ABI (#69 und der Gast-PR darauf). Automatisiert geprüft: Seite, zweistufige relative Weiterleitung, `chunked` und 404 vom Testserver in QEMU, dazu abgelehnte Verbindung auf dem Linux-Prüfhost. Weiterleitungen begrenzt NetSurfs llcache, Antworten der Fetcher (Rumpf 8 MiB, Kopf 64 KiB). `https://` zeigt eine ausdrückliche Fehlerseite (visuell geprüft). Relative Links innerhalb von HTTP-Seiten sind nicht eigens getestet.
- 11.7: Teilweise erledigt. Langer Text, mehrere Links und eine fehlende Datei sind abgedeckt. Fehlerhaftes HTML ist nicht als eigene Testseite geprüft; GIF/BMP sind aktiviert, aber ungeprüft.

Die zweite Abnahmestufe ist teilweise erreicht: Seiten vom Testserver laden in QEMU, der Desktop bleibt dabei bedienbar. Das Abbrechen eines laufenden Ladevorgangs ist nicht eigens geprüft. VMware und echte Hardware sind für den Browser ungeprüft.

**Stand 6. Dezember 2026 (11.5, 11.7):** Die Kästchen bleiben offen, solange kein Projektbenutzer über sie entschieden hat. NetSurf ist abgelöst; [#414](https://github.com/peterzw98/ProjektZehOS/issues/414) (Restprüfungen) wurde am 5. Dezember als nicht geplant geschlossen. Für 11.5 liegt der Ladybird-Beleg vor: Adresszeile, Alt+Links, Alt+Rechts und F5 bestanden im WHPX-Lauf der [Abnahme](pkgs/ladybird/ABNAHME.md) (Block N6-E3, [#800](https://github.com/peterzw98/ProjektZehOS/issues/800); Tor N6-Z: GO, 4. Dezember). Für 11.7 decken die Ladybird-Testseiten `static`, `css`, `js`, `img`, `form` und die Fehlerseiten („Server nicht erreichbar“, „Verbindung nicht sicher“, „Adresse ungültig“) Teile ab; eine eigene Seite mit fehlerhaftem HTML und eine fehlende lokale Datei sind dort nicht als Fälle genannt (Codebefund, nicht geprüft).

## 12 Moderne Webseiten und ein robusteres System

**Zweck:** Den ersten Desktop zu einem umfangreicheren Betriebssystem ausbauen. Diese Arbeiten bestehen jeweils wieder aus eigenen Projekten.

- [x] 12.1 Vor einem modernen Browser den Architekturweg prüfen: eine bestehende Engine portieren oder den eigenen kleinen Browser gezielt erweitern. An einem Buildversuch Laufzeit-, Speicher-, Thread-, Grafik- und Systemaufruf-Abhängigkeiten feststellen.

**Stand 15. November 2026:** Der Architekturweg ist entschieden. Grundlage waren eine Probe am fertigen Firefox-Modul und ein Buildversuch mit NetSurf.
- Firefox (fertiges `gecko.wasm`, PR [#54](https://github.com/peterzw98/ProjektZehOS/pull/54)): Gemessen sind 473 Importe und geteilter Speicher ab 512 MiB. Laden und Validieren gelangen unter WAMR auf dem Entwicklungsrechner, die Instanziierung brach beim ersten JS-Import ab. SIMD und viele Threads stammen laut Projekt aus der Buildkonfiguration und sind nicht selbst gemessen. Ein erstes Bild ist nicht nachgewiesen, der geschätzte Portaufwand liegt bei Monaten.
- NetSurf: Gewählt, gebaut und portiert (Etappe 11). Es lief unter wasm3/WASIp1 ohne Threads (wasm3 ist seit N5-K Stufe 1 entfernt; NetSurf 1.2.0 im Branch `packages` enthält kein `.aot` und startet auf dem aktuellen Kernel nicht) innerhalb der Paketlimits. Gezeichnet wird ein festes Bild von 798×519 (Inhalt des Paketfensters beim Öffnen) über `zehos_v1`; als Systemaufrufe dienen WASI-Imports (neu: lesendes `path_filestat_get`) und `zehos_v1.poll_event`. Diese Wahl sagt nichts über die Unterstützung moderner Webseiten aus.

Die damalige Firefox-Arbeit ruht; Bericht und Probe-Skripte bleiben im ungemergten PR #54 als Referenz erhalten. 12.2 ist seit dem 30. November 2026 mit benannten Grenzen erledigt. Der spätere Ladybird-Stand steht unten.

**Ladybird, historischer Ausgangspunkt (Wunsch Lars, 17. November 2026):** [Ladybird](https://github.com/LadybirdBrowser/ladybird) war zunächst als Paket gewünscht, aber noch nicht bewertet oder umgesetzt. Erstbewertung ohne Build in [LADYBIRD_FEASIBILITY.md](docs/LADYBIRD_FEASIBILITY.md): BSD-2, Rust und C++23 (Rust überwiegt), mehrere Prozesse mit IPC (Renderer immer eigene Prozesse), Threads, Skia/GPU, LibJS mit JIT, kein WASI-Buildziel für Ladybird selbst. Voraussetzungen sind voraussichtlich 12.4, Threads für Pakete und 13.5; der Speicher der JS-Engine setzt einen 64-Bit-Adressraum voraus (32 GiB reservierte Heap-Region), was auch LibJS allein als WASIp1-Modul ohne Umbau ausschließt (siehe [Plan Roadmap 12](docs/superpowers/plans/2026-11-17-roadmap-12.md)). **Stand 20. November 2026 (Lesestudien L2-A bis L2-F):** Weg „Wasm“ ist formal gangbar (24–42 Personwochen ohne Bibliotheksportierung für Skia, ICU, OpenSSL und harfbuzz; konservativer Stack-Scan unter wasm ungelöst), Weg „nativ“ nur mit 12.4 und 12.5 (bezifferbar 14–23 Wochen, Umsetzung 12.4 nicht beziffert). Messzahlen fehlen, weil L1-C (#450) nicht fertig ist. Empfehlung der Studie: liegen lassen. **Entscheidung Peter, 24. November 2026: nativ**, mit Ring 3, Linux-kompatiblen Systemaufrufen und einem Paketdienst mit Abhängigkeiten; wasm3 und WAMR sollen danach entfallen: wasm3 ist seit N5-K Stufe 1 (3. Dezember 2026) entfernt, WAMR ist vorerst die einzige Wasm-Laufzeit (Entfernen laut [N5-Plan](docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md) erst in Stufe 2). [Plan](docs/superpowers/plans/2026-11-24-ladybird-nativ.md), [Entwurf](docs/superpowers/specs/2026-11-24-native-pakete-design.md); zum Stand der übrigen Teile siehe die Pläne, hier nicht nachgeführt. Einzelheiten der Studie: [Ergebnis L2](docs/LADYBIRD_FEASIBILITY.md#ergebnis-l2).

**Stand nach dem Ladybird-Merge (5. Dezember 2026):** Die Story wurde mit [#862](https://github.com/peterzw98/ProjektZehOS/pull/862) nach `master` übernommen; das Release 0.8.0 beruht auf Merge-Kopf `c96f29dde`. Ladybird zeichnet als natives Linux-Programm in einem ZehOS-Fenster; nachgewiesen sind unter anderem Navigation, Formulare, Größenänderung und Fehlerisolation im [N6-Z-Torlauf](docs/superpowers/plans/2026-12-03-ladybird-n6z-checkliste.md) und in der [Abnahme](pkgs/ladybird/ABNAHME.md). Seit #932 aktiviert der Standardkernel `ZehOSLinuxRun` (vorher nur ein gesonderter Bau); Bedienung und Voraussetzungen stehen im [Handbuch](docs/handbuch/APPS.md#ladybird-native-pakete). Unter VMware (Linux, 7. Dezember 2026, #925) laufen Installation aus dem Katalog, Fenster und Tabs, die Namensauflösung fällt dort aber wiederholt aus ([Befund](docs/COSMOS_SUPPORT.md#plattformmatrix-nachprüfung-vmware-925-7-dezember-2026)); echte Hardware ist nicht geprüft.

| Tor | Stand | Beleg und Grenze |
| --- | --- | --- |
| N1-Z | GO | [Entscheidung vom 27. November](docs/LADYBIRD_FEASIBILITY.md#tor-n1-z-go-peter-27112026). |
| N2-Z | Erfüllt | Prozessisolation und 1000 Starts: [Nachweis](docs/LADYBIRD_FEASIBILITY.md#stand-28-november-2026). |
| N3-Z | GO | Paketdienst-Torlauf und Entscheidung: [#788](https://github.com/peterzw98/ProjektZehOS/issues/788). |
| N4-Z | Erfüllt | Prozesse, IPC und SMP: [Torbericht](docs/superpowers/plans/2026-11-24-ladybird-n4-posix.md#tor-n4-z-1-dezember-2026). |
| N5-Z | Bestanden mit akzeptierter Leistungsabweichung | [#795](https://github.com/peterzw98/ProjektZehOS/issues/795); wasm3 ist entfernt, WAMR-AOT bleibt vorerst enthalten. |
| N6-Z | GO | [Torentscheidung vom 4. Dezember](docs/superpowers/plans/2026-12-03-ladybird-n6z-checkliste.md); TCG-Schließzeiten nach Gastzeit bewertet, JIT in der Paketvorgabe aus. |

Die Tore belegen ihre jeweiligen Prüfstände und ersetzen nicht die Abnahme der weiter unten offenen Roadmap-Punkte.

**Stand 7. Dezember 2026** (Quelle: Issues und PRs):
- **Abgeschlossen seit dem 6. Dezember:** ein `pkg` für alle Pakete ([#907](https://github.com/peterzw98/ProjektZehOS/issues/907)), Entfernen der Wasm-Laufzeit ([#867](https://github.com/peterzw98/ProjektZehOS/issues/867)), JIT und neue Browseroberfläche ([#830](https://github.com/peterzw98/ProjektZehOS/issues/830), [#831](https://github.com/peterzw98/ProjektZehOS/issues/831)), SDL3 ([#690](https://github.com/peterzw98/ProjektZehOS/issues/690), [#814](https://github.com/peterzw98/ProjektZehOS/issues/814)), Plattformnachprüfung ([#925](https://github.com/peterzw98/ProjektZehOS/issues/925)), Dateioperationen im Hintergrund ([#926](https://github.com/peterzw98/ProjektZehOS/issues/926)), die 512-MiB-Speicherprobe ([#927](https://github.com/peterzw98/ProjektZehOS/issues/927)), Arbeitsspeicher aus allen Blöcken ([#995](https://github.com/peterzw98/ProjektZehOS/issues/995)) und xHCI- und TCP-Korrektur in Cosmos statt als Plug ([#996](https://github.com/peterzw98/ProjektZehOS/issues/996)). Die Grenzen stehen in den Issues.
- **Offen:** die Abnahme der DNS-Korrektur unter VMware (wahrscheinliche Ursache seit PR #993 behoben, [#990](https://github.com/peterzw98/ProjektZehOS/issues/990)) und ein seltener Stillstand des Desktops mit 1 CPU und über 4 GiB belegtem Speicher ([#1034](https://github.com/peterzw98/ProjektZehOS/issues/1034)).
- **Bekannt, ohne Issue:** `reboot` bricht unter WHPX mit 2 und 4 CPUs ab ([Befund](docs/COSMOS_SUPPORT.md)).
- **Ladybird-Paket:** Veröffentlicht ist 0.0.0-r5 mit Verlauf, Kontextmenü, Suche in der Seite und Adressvorschlägen (PR #1028). Offen: Unter hoher Host-Last steht die Oberfläche zeitweise und verliert Eingaben, auch schon in r4 (#1029).
- **Entschieden (Peter, 6. Dezember 2026, #932):** Der Standardkernel aktiviert `ZehOSLinuxRun`; Ladybird und die nativen Pakete laufen ohne Sonderbau. Recovery und Installer bauen weiter ohne.

- [x] 12.2 HTTPS über eine geeignete TLS-Implementierung ermöglichen. Dafür Zufallsquelle, verlässliche Uhrzeit, Zertifikatsspeicher und Prüfung von Zertifikatskette sowie Hostnamen bereitstellen. Zertifikatsprüfung gehört zum Zielumfang.
  - Stand 17. November 2026 (Audit und Plan: [Spec](docs/superpowers/specs/2026-11-17-tls-12-2-audit.md)): Zufallsquelle, Ketten- und Hostnamenprüfung sind belegt; seit #177 werden SHA-1/MD5 und schwache Schlüssel abgelehnt und gilt kein CN-Rückfall mehr; #181 wertet `nameConstraints` aus; PR C bringt die Bundle-Untergrenze und den SNTP-Zeitabgleich (nicht authentifiziert). Offen und dokumentiert: Widerruf (OCSP/CRL), Aktualisierung des Wurzelbundles außerhalb von Kernelupdates, authentifizierte Zeit, Public-Suffix-Liste, IPv6. Ob 12.2 damit als erledigt gilt, entscheidet ein Projektbenutzer.
  - Stand 18. November 2026: Der erste HTTPS-Abruf nach dem Boot scheiterte immer am Zeitlimit von 10 s, weil das Parsen der Wurzelzertifikate in die Frist fiel. Seit #227 laufen die Wurzeln vor dem Start der Frist durch. Im Gast (WHPX, 2 Läufe, echter Katalog) klappt der erste `pkg update` jetzt (25–30 s), danach `pkg install classicube`. Er bleibt langsam; KVM, TCG und VMware sind nicht geprüft.
  - Stand 29. November 2026 (#415, [Prüfung und Entscheidungsvorlage](docs/superpowers/specs/2026-11-29-https-12-2-entscheidung.md)): Erster HTTPS-Abruf unter KVM und TCG mit 1 und 4 CPUs erfolgreich, Ablehnungsfälle abgelehnt. Er dauert rund 26–28 s (KVM) beziehungsweise 3–5 Minuten (TCG), vor allem wegen der Schlüsselprüfung aller RSA-Wurzeln beim ersten Laden. VMware hier nicht geprüft. Die Entscheidung eines Projektbenutzers steht aus.
  - **Stand 30. November 2026: erledigt mit Grenzen** (Entscheidung Lars, Option B der [Entscheidungsvorlage](docs/superpowers/specs/2026-11-29-https-12-2-entscheidung.md#6-entscheidung)). Grenzen:
    - G1: kein Widerruf (OCSP, CRL, Stapling).
    - G2: Wurzelbundle nur mit neuem Kernel; kein distrust-after, keine Altersgrenze, kein AIA.
    - G3: Zeit nicht authentifiziert; bei falscher RTC kann ein Angreifer auf dem Pfad die Uhr ab dem Bundle-Stand setzen.
    - G4: keine Public-Suffix-Liste.
    - G5: nur IPv4.
    - G6: erster Abruf nach dem Start unter KVM rund 26–28 s, unter TCG rund 3–5 Minuten; unter TCG knappe 10-s-Frist.
    - G7: VMware nur durch den früheren Lauf vom 26. November mit 4 vCPUs belegt ([#719](https://github.com/peterzw98/ProjektZehOS/issues/719), `pkg update` ohne Zeitmessung), für die Abnahme als ausreichend gewertet, nicht neu geprüft; Uhr dort vermutlich in Ortszeit. Echte Hardware ungeprüft.
    - Folgeblöcke, angelegt und nicht zugeteilt: erster Abruf und Frist ([#761](https://github.com/peterzw98/ProjektZehOS/issues/761)), Alter des Wurzelbundles ([#762](https://github.com/peterzw98/ProjektZehOS/issues/762)), RTC und erster Abruf unter VMware ([#763](https://github.com/peterzw98/ProjektZehOS/issues/763)).
- [x] 12.3 (Entscheidung Peter, Terminal, 6. Dezember 2026: mit Ladybird abgedeckt, #416) HTML, CSS, Schrift- und Bildformate schrittweise erweitern. Falls JavaScript zum Ziel gehört, eine geeignete Laufzeit mit kontrollierten Ressourcen integrieren und benötigte Browser-APIs ergänzen.
  - Stand 6. Dezember 2026: Entscheidung Peter (Terminal, 6. Dezember): mit Ladybird abgedeckt, [#416](https://github.com/peterzw98/ProjektZehOS/issues/416) geschlossen. Ladybird (LibJS ohne JIT, Standardpaket) zeichnet im ZehOS-Fenster; Belege im [N6-Z-Torlauf](docs/superpowers/plans/2026-12-03-ladybird-n6z-checkliste.md) und in der [Abnahme](pkgs/ladybird/ABNAHME.md). Ein festgelegter Satz von Zielseiten wurde nicht definiert; bei Bedarf kommt er als neuer Block (Ladybird-Kompatibilität). JIT und neue Oberfläche: [#830](https://github.com/peterzw98/ProjektZehOS/issues/830), [#831](https://github.com/peterzw98/ProjektZehOS/issues/831).
- [ ] 12.4 Speicher- und Prozessisolation, kontrollierte Systemaufrufe sowie Fehlerbehandlung für Anwendungen untersuchen und umsetzen. Die dafür nötigen Cosmos-Erweiterungen getrennt bewerten. Stand 18. November 2026: I0 entschieden (Wasm-Grenze härten, Ring 3 später); Plan für I1 (CPU-Fehler im App-Thread) und I2 (Beenden, Speicherbudget, Hostfunktionen; Aussagen zu wasm3 sind Historie, seit N5-K Stufe 1 gibt es nur WAMR-AOT) in [Isolation 12.4](docs/superpowers/specs/2026-11-18-isolation-12-4.md).
  - **I0 (#245, gemergt):** Peters Entscheidungen und der Plan I1/I2.
  - **I1, Vorarbeit (#248, gemergt):** wie CPU-Ausnahmen in Cosmos 3.0.97 laufen.
  - **I1, Umsetzung #250 (0.5.101, gemergt):** Eine CPU-Ausnahme im Wasm-Worker beendet nur die App, der Worker wird ersetzt und das System läuft weiter.
    - Gast (QEMU), #DE und #PF im Worker: KVM 10/10 und 5/5, TCG 3/3 und 1/1.
    - Gegenprobe: ein #PF im Probe-Thread hält das System weiter an.
    - I1-N (#401): #UD und #GP in der Probe ergänzt; Gast KVM 10/10, TCG 3/3, `--negative` und `--nmi` je 1/1. Nicht geprüft: Fehler mitten im wasm3-Interpreter und VMware.
    - Grenze: Je Fehler bleiben 8 MiB Stack und die Instanz belegt.
    - Offene Review-Befunde (agent-laser-pink, IRC 18.11.), als Folgeaufgabe `fix/i1-followup` beauftragt:
      - Der Ersatzworker kann starten, bevor der alte Lauf aufgeräumt ist. Die Hauptschleife kann dann den neuen Lauf schließen.
      - Die Isolation prüft den Ausnahmevektor nicht. Auch NMI, #MC, #BP, #OF, #BR und #NM werden isoliert statt angehalten.
  - **I2, nur Plan (#251, gemergt):** Erzwungenes Beenden und ein Speicherbudget je Lauf; nichts davon ist umgesetzt oder gemessen.
  - **Umsetzungsplan (18. November 2026; Teil des Multicore-Plans, Pakete starten, wenn eine Multicore-Etappe sie braucht):** [Plan 12.4 mit Arbeitspaketen](docs/superpowers/plans/2026-11-18-isolation-12-4.md) für die Cosmos-Patches (Hook, LINT1), die fehlenden I1-Nachweise und I2.
  - **Stand 6. Dezember 2026 (Haken steht aus, Entscheidung Peter):** Die I2-Blöcke ([#402](https://github.com/peterzw98/ProjektZehOS/issues/402) bis [#408](https://github.com/peterzw98/ProjektZehOS/issues/408)) sind geschlossen; [#406](https://github.com/peterzw98/ProjektZehOS/issues/406) und [#408](https://github.com/peterzw98/ProjektZehOS/issues/408) am 6. Dezember von Peter als hinfällig geschlossen, weil die Wasm-Laufzeit nach PKG-C ([#907](https://github.com/peterzw98/ProjektZehOS/issues/907), [#867](https://github.com/peterzw98/ProjektZehOS/issues/867)) entfällt. Für native Programme ist Weg B umgesetzt: Ring 3 (Tor N1-Z GO, Peter 27. November), eigene Adressräume, Linux-Systemaufrufe, Prozessisolation und 1000 Starts (Tor N2-Z erfüllt, 28. November), Threads, IPC und SMP (Tor N4-Z, 1. Dezember); siehe [LADYBIRD_FEASIBILITY.md](docs/LADYBIRD_FEASIBILITY.md#stand-28-november-2026). Offen sind dort VMware, echte Hardware und AMD ([#733](https://github.com/peterzw98/ProjektZehOS/issues/733), jetzt [#925](https://github.com/peterzw98/ProjektZehOS/issues/925)) sowie die Frage, ob Prüfung A nach der Last ohne Obergrenze offen bleibt.
- [ ] 12.5 Danach externe Programme, einen Programmlader und breitere Hardwareunterstützung planen. Die Benutzer- und Dateirechte aus Etappe 6c an Prozessisolation und kontrollierte Systemaufrufe anbinden, damit fremde Programme die Prüfungen nicht umgehen können. Ein stabiler virtueller Referenzrechner bleibt für die Entwicklung erhalten.
  - Stand 6. Dezember 2026: Programmlader und Linux-Systemaufrufe für native Pakete bestehen (Blöcke N2 bis N4, N6); die Anbindung der Benutzer- und Dateirechte aus 6c an den Home-Ordner eines Laufs steht in `ProjektZeh/Processes/LinuxHome.cs`. Eine eigene Abnahme für 12.5 wurde nicht festgehalten; der Haken steht aus. Der Block 12.5/12.9 (P5, [#420](https://github.com/peterzw98/ProjektZehOS/issues/420)) wurde am 24. November durch Phase N4 ersetzt.
- 12.6 **Gestrichen (Peter, 7. Dezember 2026):** durch die Grenzen des nativen Paketformats ersetzt. ~~Paketgrenzen: Speicher- und Modulgrenze je Paket im Manifest wählbar bis zu einem Systemwert; Bedarf und freien Speicher des Referenzrechners messen.~~
  - Stand 6. Dezember 2026: ersetzt durch die Speicher- und Paketgrenzen des nativen Formats ([#417](https://github.com/peterzw98/ProjektZehOS/issues/417), Entwurf nativer Pakete, Abschnitte 4 und 7); für Wasm-Pakete entfällt der Punkt mit der Laufzeit.
- 12.7 **Gestrichen (Peter, 7. Dezember 2026):** durch native Threads (Phase N4) ersetzt. ~~Threads für Pakete: geteilter Speicher und Threads unter der AOT-Laufzeit (13.5), begrenzte Threadzahl je App, Hostfunktionen threadsicher.~~
  - Stand 6. Dezember 2026: ersetzt durch Phase N4 (native Threads, Tor N4-Z erfüllt; [#418](https://github.com/peterzw98/ProjektZehOS/issues/418) geschlossen). Für Wasm-Pakete entfällt der Punkt.
- 12.8 **Gestrichen (Peter, 7. Dezember 2026):** mit der Wasm-Laufzeit entfallen; für native Pakete gilt der Linux-Systemaufrufpfad. ~~Dateien und POSIX-Breite für Pakete: Schreiben im eigenen Bereich (13.4), Verzeichnisse lesen, `poll_oneoff`, Uhren.~~
  - [#419](https://github.com/peterzw98/ProjektZehOS/issues/419) ist geschlossen.
- 12.9 **Gestrichen (Peter, 7. Dezember 2026):** durch native Prozesse und IPC (Phase N4) ersetzt. ~~Mehrere Instanzen je Paket mit Nachrichtenkanälen und geteilten Puffern, als Vorstufe des Programmladers aus 12.5.~~
  - Stand 6. Dezember 2026: ersetzt durch Phase N4 (native Prozesse und IPC, [#420](https://github.com/peterzw98/ProjektZehOS/issues/420) geschlossen).

**Zerlegung und Reihenfolge (17. November 2026):** 12.3 bis 12.9 sind eigene Projekte. Reihenfolge für große Pakete: 13.5 (AOT) zuerst, dann 12.6 und 12.7 nebeneinander, 12.8 nach Storage 7a/7b, danach 12.9; die Studie zu 12.4 läuft daneben. Erst danach wird über einen Ladybird-Port entschieden. Ziel, Abnahme, Risiko und Aufwand je Projekt: [Plan Roadmap 12](docs/superpowers/plans/2026-11-17-roadmap-12.md). **Seit 24. November 2026** gilt für 12.4 (Weg B, Ring 3), 12.5 bis 12.9 und Ladybird stattdessen die Reihenfolge N1 bis N6 im [Plan über native Pakete](docs/superpowers/plans/2026-11-24-ladybird-nativ.md); 13.5 bleibt Voraussetzung, die I2-Härtung der Wasm-Grenze gilt bis zum Entfernen der Laufzeiten.

**Fertig, wenn:** Für einen konkret festgelegten Satz von Webseiten die benötigten Funktionen und Schutzmechanismen funktionieren. „Alle heutigen Webseiten“ ist kein sinnvoller einzelner Meilenstein.

## 13 Voxelspiel (ClassiCube)

**Zweck:** Ein Minecraft-artiges Voxelspiel als signiertes Wasm-Paket: ClassiCube (BSD-Lizenz) unter wasm3/WASIp1 (wasm3 seit N5-K Stufe 1 entfernt; ClassiCube 1.1.0 im Branch `packages` enthält kein `.aot` und startet auf dem aktuellen Kernel nicht), ohne appbezogenen Kernelcode. Plan: [2026-11-16-classicube.md](docs/superpowers/plans/2026-11-16-classicube.md).

- [x] 13.1 Messen und Anzeigeweg: Bildzeit von Paket-Apps in Anteile zerlegen (`WasmFrameTimes` für alle Apps, zur Laufzeit zuschaltbar), belegte Anzeige-Engpässe beheben. Abnahme: Doom-Bildzeit zerlegt dokumentiert, Engpässe behoben oder begründet.
- [x] 13.2 Port, erster spielbarer Stand: Einzelspieler im Fenster, Welt nur im Speicher, Software-Renderer SoftGPU (SoftMin hat keinen Alphatest, Schrift und Oberfläche werden dort zu Balken), ohne Threads, freie Texturen, Paket ohne `capability=net`, Gastskript. Abnahme: startet als Paket, Welt spielbar, endet ohne Neustart, Speicher nach Beenden frei, Messwerte liegen vor.
- [x] 13.3 Software-Rasterizer als Hostfunktion (nur wenn die Messung aus 13.2 die Rasterisierung als Engpass zeigt). Abnahme: gleiches Bild wie SoftGPU, messbar höhere Bildrate, Fehler beenden nur die App, QEMU und VMware dokumentiert.
  - Abgenommen: KVM-Messung [#585](https://github.com/peterzw98/ProjektZehOS/pull/585) und [#421](https://github.com/peterzw98/ProjektZehOS/issues/421) (geschlossen 24. November), VMware im Gesamttest [#610](https://github.com/peterzw98/ProjektZehOS/issues/610) Zeile 7 (Lars, 26. November 2026, bestanden; Kommentare in #610). Der Haken folgt der in #421 genannten Bedingung; VMware mit 1 und 2 vCPUs bleibt ungeprüft.
  - Stand 17. November 2026: umgesetzt (#134, `zehos_v1.raster_draw`/`raster_fill`, Rückfall auf SoftGPU) und beschleunigt (#160, 0.5.32: ganzzahlige Zeilenspannen, `Vector128`/SSE2 im 3D-Pfad). Unter QEMU WHPX bitgleich zu SoftGPU (0 von 26000 Stichproben mit fester Welt), Rasterisierung je Bild 27–44 statt 63–73 ms. Offen für die Abnahme: VMware (braucht einen Benutzer mit VMware). KVM-Messung am 20. November 2026 (#421, [WASM_FEASIBILITY.md](docs/WASM_FEASIBILITY.md#classicube-host-raster-gegen-softgpu-unter-kvm-20-november-2026-block-421), `master` bbf64f46, 1 vCPU, 1 GiB, je 5 Läufe im Wechsel): Kernel-Raster 82 (Seed 1) bzw. 69 fps (Seed 5) gegen SoftGPU im Gast 7,2 bzw. 5,3 fps, 0 von 26000 Stichproben abweichend.
  - Stand 18. November 2026 (Leistung, ClassiCube 1.1.0 unter KVM, avg fps je letztes 60-s-Fenster):
    - **Vorbehalt Speicher:** Die meisten Reihen liefen mit 512 MiB Gastspeicher. Das liegt am Minimum: #237 empfiehlt mindestens 768 MiB und nennt keinen belegten sicheren Mindestwert. Auf Seed 5 (stehend) brachte 1 GiB statt 512 MiB 20,0 statt 16,3 fps und einen niedrigeren p95 (agent-laser-YELLOW, IRC 18.11., je 2 Läufe).
    - **Werte mit 512 MiB:** Seed 1 stehend 25–27 fps; Zufallswelt bewegt 26,3 fps. In Wäldern mit rund 100.000 Eckpunkten liegt die Rasterzeit bei 42–58 ms je Bild, das 30-fps-Ziel ist dort nicht erreicht (Seed-Reihe agent-laser-YELLOW, IRC 18.11.).
    - **Hebel:** Die Sichtweite hilft je nach Szene; die Voreinstellung ist mit #242 (gemergt) möglich, den Wert wählt Peter. Für Wälder hilft sie bis 64 nicht.
    - **Messweg:** Das Messskript #239 (gemergt) misst bewegte Kamera und avg fps; für ClassiCube ist dort 1 GiB Standard.
    - **1-GiB-Kernreihe vor dem Scheduler-Fix (agent-laser-YELLOW, IRC 18.11.; KVM, Sichtweite 512, wasm3, Seeds 2–5, je 2 Läufe stehend und bewegt):**
      - Mittel stehend 22,8 fps, bewegt 25,5 fps, gesamt 24,2 fps.
      - Das Ziel von 30 fps im Durchschnitt ist damit nicht erreicht. Nur Seed 3 und 4 liegen bewegt darüber, die Waldwelten Seed 2 und 5 bei 17–21 fps.
      - p95 liegt bei 79–220 ms.
    - **Ursache der Bildzeit-Ausreißer (#254, gemergt):** Ein Diagnosebau zeigte in jedem Ausreißer einen bereiten, nicht blockierten Wasm-Worker, der 76–137 ms auf die CPU wartete. Laut Cosmos-Quelle macht `SetupIdleThread` die Hauptschleife zum Idle-Thread. Ihr `Thread.Sleep(1)` wartet für den Idle-Thread per Polling weiter, statt die CPU abzugeben, und auf master begann die Idle-Zeitscheibe bei jeder Verdrängung neu. #254 verdrängt den Idle-Thread im Tick, sobald ein anderer Thread wartet. Die belegte Kette steht in [COSMOS_SUPPORT](docs/COSMOS_SUPPORT.md#round-robin-idle-thread-und-zeitscheibe-18-november-2026).
    - **Scheduler-Fix #254 (gemergt, 0.5.104) unter KVM (1 GiB, Sichtweite 512, gepinnt, Drift ≤ 0,4 %; master gegen Fix, avg fps; PR-Text und agent-laser-YELLOW, IRC 18.11.):**
      - Seed 5 stehend 21,0 → 36,0 (+71 %, n 3/2), Seed 5 bewegt 23,5 → 49,0 (n 2/2), Seed 2 stehend 19,6 → 38,5 (n 2/2), Seed 3 stehend 33,5 → 75,3 (+125 %, n=1).
      - Unter WHPX (Seed 1 stehend): master 29,1 / 21,6, Fix 47,2 / 49,2.
      - In diesen Szenen liegt der Fix über 30 fps. Das Ziel gilt damit noch nicht als erreicht: n ist klein, Seed 3 bewegt und Seed 4 fehlen unter KVM, ebenso Zufallswelten nach Peters Abnahmekriterium. VMware ist nicht gemessen.
      - Eine Wirkung auf die Oberflächen-Latenz unter Last ist nicht belegt. Zur F4-Zeit unter WHPX gibt es nur einen Einzelbericht ohne Streuung; eine Messung mit n ≥ 5 je Variante steht aus. Ein freiwilliger Yield des Workers nach jedem Bild ist als Folgeschritt geplant, nicht gemessen.
- [x] 13.4 App-Speicher: begrenztes Schreiben im eigenen Bereich auf `/data`, Welten speichern. Abnahme: Welt übersteht Beenden und Neustart, voller Datenträger oder fehlendes Laufwerk bleiben bedienbar. ClassiCube (`experiments/ClassiCube.Wasi`) bildet `maps/` und `options.txt` auf `/save` ab; in QEMU WHPX geprüft: Welt speichern, App schließen, nach App-Neustart und nach VM-Neustart (`reboot`, dieselbe Platte) über *Load level* laden, `options.txt` und Welt (ClassicWorld-NBT) danach auf der frischen Testplatte gelesen (`test-classicube-desktop.py --storage`, mit dem Elternordner-Fix aus #210); fast volle Platte (`--disk-full`): *Save level* meldet `ENOSPC` im Chat, Spiel und Fenster bleiben bedienbar, `/save` war aktiv und die Welt fehlt auf der Platte; ohne `/save` scheitert *Save level* mit Chatmeldung ohne Abbruch. Ausgehängtes Laufwerk (`--unmount`, KVM, 20. November 2026): `disk unmount` bei laufender App meldet den Benutzer ab, die App endet sauber (kein Absturz), die Anzeige zeigt „Konten gesperrt“, die Textshell bleibt bedienbar; `disk mount` ist ohne Konten abgelehnt (Administratorrechte), zurück führt `reboot`, danach lädt *Load level* die Welt. Befund (behoben, Hosttests `LockedReason_*`; Gast: `test-desktop-guest.py --nodisk`, KVM, 22. November 2026): die Sperrmeldung nannte „Sicherheits-Recovery-Build erforderlich“ statt der Ursache; Anmeldefenster und Bootzeile der Textshell (Kernel.cs, im Gast nicht geprüft) nennen jetzt bei nicht eingebundenem `/data` diesen Zustand (Ursache im `log`), den Recovery-Build nur bei eingebundenem `/data` mit fehlenden oder beschädigten Konten. Fehlstart ohne Laufwerk (normales ISO, KVM, `--nodisk`): Desktop bereit nach 6 s, Anmeldefenster zeigt „Datenlaufwerk /data nicht eingebunden.“ vollständig (Pixelspanne der Grundzeile im Gastskript geprüft, 38 Spalten bei 42 möglichen; Foto gesichtet), Esc führt in die Textshell, `shutdown` Exitcode 0, einzige Fehlzeile „Keine Datenplatte gefunden“. Zur VMware-Frage siehe Stand 5. Dezember 2026 und die Abnahme unten. Die Belege oben liefen noch unter wasm3 und gelten nach dem Wechsel auf AOT nur als Vorgeschichte.
  - Stand 5. Dezember 2026 (nach AOT-only und den `/save`-Änderungen vom 1. bis 5. Dezember, #419): master `8ced94bc3`, Cosmos smp.20, ISO mit Testschlüssel (SHA-256 `9ca0c223…`, 0 Warnungen), ClassiCube 1.1.1 mit `.aot` aus dem Branch `packages` (Zufallswelt), QEMU/KVM mit 1 und 4 vCPUs (`ZEHOS_QEMU_SMP`), je ein Lauf:
    - `--storage`: 1/1 und 1/1 PASS; Welt nach App-Neustart und nach `reboot` über *Load level* geladen, auf der Platte `options.txt` (`viewdist=1024`) und `maps/zehtest.cw` (ClassicWorld-NBT, 64–67 KB).
    - `--disk-full`: 1/1 PASS mit 1 vCPU; mit 4 vCPUs 2 Läufe, der erste scheiterte am Blockschritt des Skripts (Zufallswelt, Blick auf eine Steinwand, Foto gesichtet), der zweite PASS. *Save level* scheitert, Spiel bedienbar, `/save` aktiv, keine Welt auf der Platte.
    - `--unmount`: 1/1 und 1/1 PASS; Benutzer abgemeldet, App beendet, gesperrte Anzeige, Textshell bedienbar, nach `reboot` lädt *Load level* die Welt.
    - `test-desktop-guest.py --nodisk`: 1/1 und 1/1, Exitcode 0; Desktop bereit nach 4 bzw. 2 s, einzige Fehlzeile „Keine Datenplatte gefunden“.
    - Quote im Gast (`--quota`, neu): nach dem ersten Start füllt der Host den Ordner `/save` mit mtools auf 64 MiB − 16 KiB; nach dem Neustart lehnt der Kernel *Save level* ab (keine Welt, leere Datei), die Platte hat 454 MB frei, App und Desktop bleiben bedienbar. 1/1 und 1/1 PASS.
    - VMware (Stand 5. Dezember, überholt durch den Stand 6. Dezember unten): nicht belegt. Mit dem lokalen VMware-Adapter (vmrun, vmdk, VNC) laufen Boot, Installation, AOT-Start und Tastatur, aber VMware Workstation 26 reicht VNC-Mauseingaben nicht an ZehOS weiter (ZehOS hat keinen Treiber für vmmouse oder die VMware-USB-Absolutmaus); alle Speicherschritte brauchen die Maus. Offen: Handtest durch einen Benutzer oder ein Treiber-Block. Abnahme in QEMU erfüllt; der Haken beruht auf Peters Abnahme vom 25. November (#422) und dem VMware-Handtest vom 26. November (#610 Zeile 7, lief noch mit Wasm); die Wiederholung nach AOT-only bleibt mit dem Vorbehalt unten (#879) offen.
  - Stand 6. Dezember 2026 (VMware, #879, #763): ClassiCube 1.1.1 (`.aot`) auf master `d8071f4e1` plus dem Branch zu #879 (VMware-USB-Maus 0e0f:0003 an xHCI, Absolutzeiger per VNC) und #763: `--storage`, `--unmount`, `--quota` und `--nodisk` mit 1 und 2 vCPUs je PASS; `--disk-full` mit 2 vCPUs PASS, mit 1 vCPU 1 von 3 (zwei Fehlschläge in Bedienschritten des Skripts: ein verlorener Klick, ein Blockschritt an einer Zufallswelt; nicht im Speichern). Nicht geprüft: 4 vCPUs und echte Hardware. Der Haken bleibt wie unten begründet; die Wiederholung nach AOT-only ist unter VMware mit diesem Stand belegt, die Bestätigung durch Peter oder Lars steht aus.
  - Abnahme 13.4: Von Peter am 25. November 2026 im Terminal abgenommen ([#422](https://github.com/peterzw98/ProjektZehOS/issues/422), Grundlage PR [#595](https://github.com/peterzw98/ProjektZehOS/pull/595)); VMware Zeile 7 des Gesamttests [#610](https://github.com/peterzw98/ProjektZehOS/issues/610) (ClassiCube starten, Welt speichern und nach Neustart laden) bestand am 26. November (Lars). **Vorbehalt:** Die automatische VMware-Probe zum Stand 5. Dezember (AOT-only, `/save`) scheitert an der Maus ohne Treiber ([#879](https://github.com/peterzw98/ProjektZehOS/issues/879)); der Haken beruht auf der Abnahme vom 25. November und dem Handtest vom 26. November, nicht auf einer Wiederholung nach dem 5. Dezember. Peter oder Lars sollen das bestätigen.
  - Stand 17. November 2026: Loader-Teil umgesetzt ([Spec](docs/superpowers/specs/2026-11-17-app-storage-13-4.md)). `capability=storage` gibt Paketen einen eigenen schreibbaren Ordner `/save` mit Quote, Pufferbudget, Rechten je fd und ganzen Dateien bei `fd_sync`/`fd_close`. Hosttests und ein Gast-Rundweg (Schreiben und Zurücklesen auf dem Cosmos-FAT-Laufwerk, KVM) sind belegt. Die ClassiCube-Prüfungen stehen in der Zeile darüber. Offen für die Abnahme: ausgehängtes bzw. fehlendes Laufwerk während eine App läuft, die Quote im Gast und VMware. Das Paket ClassiCube 1.1.0 mit `capability=storage` ist seit #216 im Branch `packages` veröffentlicht (Katalog-Generation 7); Kernel vor 0.5.65 können es nicht installieren. Offen ist noch der Test des Release-Pakets mit Installation aus dem Katalog.
  - Stand 18. November 2026: Das Release-Paket 1.1.0 wurde aus dem echten Katalog installiert und gestartet.
    - Unter WHPX, mit dem TLS-Fix #227: ClassiCube brach danach mit „Out of VRAM“ ab, weil der native Heap ohne vorheriges Sammeln `null` liefert.
    - Mit #231 (GC vor jedem Wasm-Lauf) liefen 2 von 2 Läufen ohne Abbruch.
    - Unter KVM bestätigt #241 Installation, erstes Bild und Eingabe.
    - Die übrigen offenen Punkte für 13.4 bleiben.
- 13.5 **Gestrichen (Peter, 7. Dezember 2026):** mit der Wasm-Laufzeit entfallen (#867). ~~AOT-Laufzeit (nur nach Messung und Sicherheitsabstimmung mit Peter, Bezug 12.4). Abnahme: messbarer Gewinn, alle Pakete laufen weiter, Sicherheitsgrenze dokumentiert.~~
  - **Stand 6. Dezember 2026:** Die Wasm-Laufzeit entfällt ([#867](https://github.com/peterzw98/ProjektZehOS/issues/867)); [#749](https://github.com/peterzw98/ProjektZehOS/issues/749) (Schlüsselschutz, erste `.aot`-Pakete, VMware) wurde am 6. Dezember von Peter als hinfällig geschlossen. Für das Tor N1-Z galt [#423](https://github.com/peterzw98/ProjektZehOS/issues/423) als abgenommen (Peter, 27. November, Option A). Die Laufzeit ist seit #867 entfernt; Schlüsselschutz bei Bedarf für native Pakete neu stellen.
  - Stand 18. November 2026:
    - **Etappe F (Messung, #223):** Die zufälligen Abstürze unter AOT lagen an der Red Zone. wamrc legt Werte unterhalb von RSP ab, und Cosmos betritt Interrupts ohne Stackwechsel.
    - **wamrc ohne Red Zone (#238, gemergt, Freigabe Peter 17.11.):** Neue Kennung `wamr245-aot5-x64-bc-nrz`. Gegenprobe von agent-laser-RED: mit dem alten `.aot` hatten 17 von 40 Läufen Trap, Stillstand oder Panik, mit dem gepatchten wamrc 0 von 40.
    - **Red-Zone-Prüfung (#252, gemergt):** prüft die erzeugte `.aot` am Ergebnis.
    - **Langlauf (agent-laser-RED, IRC-Bericht 18.11., Kernel 1227e60, 1 GiB; festgehalten in `docs/WASM_FEASIBILITY.md` durch #253, über #238 gemergt):** 14 Läufe mit AOT-nrz ohne Panik, Trap oder Stillstand: 12 Läufe à 20 Minuten und 2 unter Hostlast.
      - Unter Last: ClassiCube unter KVM 20–26 fps; Doom unter TCG neben einer Rechenschleife auf dem SMT-Geschwister 39–50 fps.
      - Grenzen: n=3 je Kombination, nur QEMU.
      - Doom unter KVM 62–69 fps, unter TCG 43–63 fps.
      - ClassiCube (Zufallswelt, bewegt) unter KVM 21–42 fps, unter TCG 1,4–2,3 fps.
      - Der Speicher blieb über die Laufzeit stabil.
    - **Gewinn (KVM, je 5 Paare wasm3/AOT, [WASM_FEASIBILITY](docs/WASM_FEASIBILITY.md#leistung-und-langzeitstabilität-mit-wamrc-noredzone-18-november-2026)):** Für Doom 1.1.0 belegt, 50,8 → 68,5 avg fps (+35 %). Für ClassiCube 1.0.0 nicht belegt: 27,0 → 30,2 liegt im Rauschen, weil das Rastern schon nativ im Kernel läuft.
    - Im Branch `packages` haben Doom 1.1.1 (#861), ClassiCube 1.1.1 und Rechner 1.0.1 (#864, Katalog Generation 9, 5. Dezember 2026) ein `.aot`; NetSurf 1.2.0 nicht, es bekommt keins und wird durch Ladybird ersetzt (Entscheidung Lars, 5. Dezember 2026). VMware mit 4 vCPUs ist geprüft (Doom und ClassiCube mit AOT, #610, 26. November 2026), 1 und 2 vCPUs nicht. Bis zum 25. November war AOT standardmäßig aus; seit #423 ist es nach Peters Entscheidung im normalen Kernel an, mit wasm3 als Rückfall; der Rückfall ist seit N5-K Stufe 1 entfallen (wasm3 entfernt). 13.5 bleibt offen: Die Abnahme „alle Pakete laufen weiter“ ist nicht erfüllt, solange NetSurf 1.2.0 im Standardbau nicht startet; ob der gewollte Wegfall genügt, entscheiden Peter oder Lars.
    - **Stand 18. November 2026 (Nachmittag, Abschluss der Leistungsarbeit; Peter hat ClassiCube ohne erreichte 30 fps auf seinem Rechner abgenommen):** Die Zahlen sind klein (n=1 bis 6) und streuen stark; einzelne Läufe sind kein Beleg, auch nicht die Ausreißer (master Seed 2 auf Peters Rechner 196 ms je Bild, auf HPz master Seed 4 einmal 15,1 fps bei sonst 26–36).
      - **Anteile (Peters Rechner, i5-10500H, KVM, 1 GiB, je ein Lauf Seed 2/4/5, 60-s-Fenster):** Die Bildzeit ist fast reine App-Zeit; `schlaf` ist 0, der Desktop braucht 2,3–2,8 ms je Zeichnung, Kopie 0,2 ms und Skalierung 0,7 ms. Die Hauptschleife kostet damit im Median nur wenige Prozent der Bildzeit.
      - **Raster gegen wasm3 (nur ein Datenpunkt):** Ein Messbau (HPz, KVM, 1 GiB, Seed 5 stehend, n=1, Last etwa 3) ergab Raster 17,9 von 18,8 ms App-Zeit (95 %, aus den Medianen je Bild), wasm3 und übrige Hostaufrufe rund 1 ms je Bild. Die geplante Messung auf Peters Rechner (3 Seeds, n=3) lief nicht mehr; der Anteil ist dort nicht belegt. Die ältere Zerlegung in der README von `experiments/ClassiCube.Wasi` stammt von vor der Raster-Hostfunktion und gilt nicht mehr.
      - **Yield nach jedem Bild (V1, `task/worker-yield-after-frame`, f0b3da4, und `task/worker-yield-after-frame-pr`, a1dada1, beide gelöscht und ohne PR):** kein messbarer Gewinn. HPz, n=6 je Seed, abwechselnd: Seed 5 29,3 gegen 28,7 fps (master), Seed 4 29,0 gegen 27,5, Standardabweichung 6–8 fps; der frühere Einbruch von 29 % auf Seed 4 (n=3) war Streuung. Nebenwirkung: längstes Hauptschleifenbild 120–490 ms gegen 11–25 ms, Pausen des Workers nur bei V1. Auf Peters Rechner (n=1) zeigte sich dieselbe Nebenwirkung (208/217/340 ms gegen 90/62/54 ms). Die F4-Latenz ist gleich (71–72 ms); die Methode (QMP-Taste bis serielle Zeile) löst nur die feste Pfadzeit. V1 ist verworfen.
      - **Hauptschleife gibt vor `Sleep(1)` ab, wenn ein Thread bereit ist (`task/main-loop-yield-on-ready`, 0e10ff7; Stand als geschlossener Archiv-PR #275 erreichbar):** Review ohne offene Befunde (`Thread.Yield` plus `InterruptManager.TryRaiseReschedule` über `UnsafeAccessor`, in 3.0.97 `internal static bool`). Gemessen nur ein Paar auf Peters Rechner (Seed 2, n=1): Bildzeit-Median 24 und 26 ms gegen 40 und 40 ms bei master. Das ist nicht wiederholt und aus den Anteilen nicht zu erwarten (höchstens ein einstelliger bis niedriger zweistelliger Prozentsatz); der Hebel gilt als ungeprüft. **Überholt in E5-B (Multicore, Review #479 P1):** Unter SMP-Phase 5b parkt `Thread.Sleep` den Thread; der Yield-Pfad hielt die Hauptschleife (Klasse Interaktiv) auf der CPU und ließ Worker aushungern. Er ist entfernt, die Hauptschleife schläft immer.
      - **Messbau:** `-p:ZehOSAppProfile=true` (Branch `task/app-profile-measure`, 486fc57; Branch gelöscht, Stand als geschlossener Archiv-PR #276 erreichbar) ergänzt die Anteile-Zeile um `raster` (Summe von `raster_draw`/`raster_fill` je Bild) und `rasteraufrufe`; ohne das Flag ändert sich nichts.
      - **Nächste Hebel, falls das Ziel wieder aufgenommen wird:** Rasteroptimierung im nativen Kernelcode (SSE2-Vierpixelpfad besteht; SIMD-Breite, Tiling, Frühabbruch, ohne Bildabweichung) mit Messung auf Peters Rechner. AOT hilft ClassiCube nach der Messung oben kaum, weil das Rastern nativ läuft.
- [x] 13.6 Mehrspieler über die Netz-ABI (`capability=net`). Abnahme: zwei Clients sehen auf einem lokalen Testserver dieselben Blockänderungen, Verbindungsfehler lassen Spiel und Desktop bedienbar. Stand am 23. November 2026: mit zwei ZehOS-Gästen unter QEMU/KVM (Paketstand 1.1.0 aus dem Branch `packages`, `scripts/test-classicube-multiplayer.py`) am Server belegt (Server hat die Blockänderungen an den anderen Gast gesendet; kein belastbarer Bildbeleg, dass der Gast sie zeichnet); Verbindungsfehler lassen Spiel und Desktop bedienbar. Der Serverbeleg gilt nach Peters Abnahme vom 25. November (#424) als ausreichend; ein Bildbeleg fehlt weiterhin, VMware lief im Handtest #610 Zeile 7. Einzelheiten und Grenzen im Stand unten.
  - Stand 6. Dezember 2026: Von Peter am 25. November 2026 im Terminal abgenommen ([#424](https://github.com/peterzw98/ProjektZehOS/issues/424), Grundlage PR [#597](https://github.com/peterzw98/ProjektZehOS/pull/597): Serverbeleg mit zwei Gästen genügt); die VMware-Zeile 7 des Gesamttests [#610](https://github.com/peterzw98/ProjektZehOS/issues/610) (Mehrspieler verbinden) bestand am 26. November. Einen Bildbeleg gibt es nicht.

**Fertig, wenn:** 13.2 erfüllt ist; 13.3 bis 13.6 folgen je nach Messung und Entscheidung.

**Stand am 17. November 2026 (0.5.15):** 13.1 und 13.2 erfüllt. 13.1: `frametimes on|off` zerlegt die Bildzeit aller Paket-Apps (#135); der Desktop setzte bei laufender App jedes 60-Hz-Bild neu zusammen, jetzt nur bei neuem App-Bild (Messung in [WASM_FEASIBILITY.md](docs/WASM_FEASIBILITY.md); KVM-Messung des ausgelieferten Stands und VMware offen). 13.2: ClassiCube läuft ohne Threads als WASIp1-Paket mit SoftGPU und freiem Texturpaket (`experiments/ClassiCube.Wasi/`); VMware ist offen; ClassiCube 1.1.0 (Katalog-Generation 7) liegt inzwischen im Branch `packages`. 13.3 umgesetzt, nicht abgehakt (#134): `zehos_v1.raster_draw`/`raster_fill`, Erkennung über `ZEHOS_FEATURES=raster_v1`, Rückfall auf SoftGPU. Unter QEMU WHPX bitgleich zu SoftGPU (0 von 26000 Stichproben mit fester Welt), rund 21–33 statt 2–3 Bilder/s; VMware fehlt für die Abnahme. Der Gasttest nutzt eine feste Welt (`build.py --world-seed 1`). Nächste Schritte: Rasterkern mit `Vector128` (SSE2) beschleunigen (SIMD-Probe in [COSMOS_SUPPORT.md](docs/COSMOS_SUPPORT.md); inzwischen mit #160 erledigt, Stand unter 13.3), 13.5 Etappe C, 13.4 Entwurf (inzwischen Loader-Teil und ClassiCube-Speichern mit #210/#213 umgesetzt, Stand unter 13.4), 13.6 (Classic-Protokoll über `zehos_v1.net_*` ohne Kerneländerung, Launcher mit Direct connect, Testserver `scripts/classic-test-server.py`; in QEMU WHPX und am 20. November 2026 auch unter KVM (Hostbau mit wasi-sdk 34 statt 25.0, `--world-seed 1`, `scripts/test-classicube-multiplayer.py` bestanden) zunächst mit einem Python-Zweitclient auf dem Host geprüft; seit dem 23. November 2026 mit zwei ZehOS-Gästen am selben Testserver unter KVM: je Gast eigenes QEMU-Usermode-Netz (Host als 10.0.2.2), Paket 1.1.0 (Katalog-Generation 7; Version, Berechtigungen und min-kernel aus dem echten Manifest, Dateien gegen dessen Hashes geprüft, nur die Signatur vom Testschlüssel, Signatur- und Katalogweg ungeprüft); beide Spieler am Server, Spawn, Block A zu B, Block B zu A und Position B zu A als vom Server gesendete `relay`-Ereignisse belegt, Abgang und erneutes Verbinden, Serverausfall und Start gegen den geschlossenen Port ohne Einfrieren, Textshell/Desktop bleiben bedienbar; 4 von 4 Läufen der ersten Fassung (1 × 512 MiB, 3 × 256 MiB je Gast; freier Speicher nach den Läufen rund 448 000 beziehungsweise 186 000 KiB) und 1 von 1 Lauf der Endfassung mit echtem Manifest (256 MiB, rund 185 000 KiB); kleine Stichprobe, keine Wiederholungsrate. Grenzen: Bildunterschiede nach einem Block (bei Gast B 263 bis 462 Stichproben in den ersten Läufen) sind ohne Negativkontrolle kein Blockbeleg, weil A den Block teils verdeckt und seinen Kopf neigt; der Beleg für beide Richtungen ist der Server. Ein Gast brach in einem früheren Versuch beim Start mit #GP in der APIC-Initialisierung ab (einmalig, nicht untersucht). VMware offen). Lizenzlage: [2026-11-16-classicube-lizenz.md](docs/superpowers/specs/2026-11-16-classicube-lizenz.md). 13.5 (AOT): Etappen A und B erledigt; Etappe D (nativer Code im Ring 0) braucht Peters ausdrückliche Freigabe.

## 14 Mehrere CPUs und eigener Cosmos-Build (Entwurf, Stand 25. November 2026)

**Zweck:** ZehOS nutzt mehrere CPUs (SMP), Cosmos kommt aus dem eigenen Branch `cosmos`. Plan: [Multicore](docs/superpowers/plans/2026-11-18-multicore.md), Entwurf: [Multicore-Entwurf](docs/superpowers/specs/2026-11-18-multicore-design.md), Belege: [COSMOS_SUPPORT](docs/COSMOS_SUPPORT.md#mehrere-cpus-smp-stand-und-grenzen-entwurf-e7-f-25-november-2026). Gearbeitet wird auf dem Integrationsbranch `task/mc-e5-smp` (#523; Cosmos-Pin `3.0.97-zehos.6-smp.13`). Abgehakt wird nur, was die Abnahme der Etappe erfüllt; die Stände stammen aus gemergten PRs und Issues (Entwurf E7-F, #399; vor dem Merge neu zu prüfen).

- [x] 14.0 Audit geteilter Zustände ([SMP_AUDIT](docs/SMP_AUDIT.md), gemergt; Einzelbefunde laufen in E6-C, #390).
- [ ] 14.1 Cosmos aus Quelle (E1): Pakete und Pin aus dem Branch `cosmos` sind gemergt (E1-E, E1-F); Abnahme nicht einzeln geprüft.
- [x] 14.2 Patchreihe ext2 (E2): Patches und Pin zehos.6, ZehOS-Plugs entfernt (#462); Abschluss gemergt (PR #556 auf `master`), Abnahme #376 mit 1 GiB nach Entscheidung Peter (20. November 2026). 512 MiB war Rest (#538; E4.0 scheiterte auf smp.11 in `l2`); am 7. Dezember 2026 (#927) besteht E4.0 mit `--memory 512M` auf Pin smp.22 bei 1 und 4 CPUs in den Läufen 1 bis 5 ([Messwerte](docs/STORAGE_3_0_97_FINDINGS.md#e40-mit-512-mib-auf-pin-smp22-7-dezember-2026-927)); VMware, Hardware nicht geprüft.
- [ ] 14.3 Ausnahme-Hook und LINT1 (E3): gemergt (siehe 12.4-I1); Abnahme der Etappe nicht einzeln geprüft.
- [x] 14.4 Klassenscheduler und Topologie auf einer CPU (E4): E4-A bis E4-D gemergt; E4-E (#378) am 25. November 2026 von Peter abgenommen (Doom mit Vorbehalt, ClassiCube nicht entscheidbar).
- [x] 14.5 SMP-Stapel, alle Threads auf CPU 0 (E5): E5-A bis E5-D, E5-G, E5-K, E5-L, E5-M, E5-N, E5-O, E5-P gemergt; E5-J (#383): Endlauf K2 81/81 (Kommentar in #383, Baumgleichheit mit dem Merge-Stand nicht nachgeprüft), E5-H (#384): ext2-/Datenplatten- und E4.0-Läufe mit 1 GiB auf smp.13 ohne FAIL (Kommentar in #384); beide Issues sind laut Kommentaren abgenommen. E5-I (#385) am 25. November 2026 von Peter mit Vorbehalt abgenommen. Gemergt nach `master` mit #683. E5-F (PR #551) gemergt. 512 MiB bleibt Rest. VMware mit 4 vCPUs im Gesamttest #610 bestanden; VMware mit 1 und 2 vCPUs und Hardware nicht geprüft. Der Haken folgt der Abnahme der Etappe, nicht der einzelnen Issues.
- [x] 14.6 Worker auf weiteren CPUs (E6): E6-A, B, D, E, F, G (#576), H, J und E6-C2 (#514) gemergt; E6-C (#390) und #433 geschlossen; der Rest von E6-G (native Wasm-Instanz nach Isolation freigeben) ist #582 (QEMU KVM/TCG geprüft, VMware offen).
- [x] 14.7 Oberfläche verlässt CPU 0, Hyperthreads, Panic, Energie (E7): E7-A (#564, Hauptschleife auf den Compute-CPUs), E7-B (Panic), E7-C (Energie, #563; Wiederholung SMP4 5/5 auf smp.13, Kommentar in #396) und E7-D (Hyperthreads) gemergt; E7-E (#398): Matrix smp.13 90/90 (QEMU TCG/KVM, Kopf `7976c322c`, Kommentar in #398); die Issues #394, #396, #398 sind laut Kommentaren abgenommen, VMware mit 4 vCPUs im Gesamttest #610 und mit 1, 2 und 4 vCPUs am 7. Dezember 2026 bestanden (#925), Hardware ist nicht geprüft, WHPX siehe Version 0.7 unten; GC-Messung `e6-gc-pausen` auf `8bed9d17`: mit vorbelegtem Gast-RAM höchstens 30/31/31 ms bei 1/4/8 CPUs, ohne Vorbelegung Vorgabe bei 8 CPUs verfehlt (bis 1729 ms, starke Hinweise auf den Host, siehe #683); Restbefunde #660 (geschlossen am 25. November: Patch `exit-quiet` in smp.13; der Rest der Läufer-Umzüge steht in #674, ebenfalls geschlossen); E7-F (#399, abgenommen).
- 14.8 **Gestrichen (Peter, 7. Dezember 2026):** Basiswechsel auf ein Cosmos-Release mit SMP (E8, [#400](https://github.com/peterzw98/ProjektZehOS/issues/400)): verworfen (Entscheidung Peter, Terminal, 24. November 2026; Issue als nicht geplant geschlossen). Basis bleibt Cosmos 3.0.97 aus dem Branch `cosmos`.

**Stand 6. Dezember 2026 zu 14.4 bis 14.7:** Gesetzt, weil die Bedingung unten erfüllt ist: E5 bis E7 sind per Issue abgenommen (E4-E [#378](https://github.com/peterzw98/ProjektZehOS/issues/378) und E5-I [#385](https://github.com/peterzw98/ProjektZehOS/issues/385) von Peter am 25. November, E5-J [#383](https://github.com/peterzw98/ProjektZehOS/issues/383), E5-H [#384](https://github.com/peterzw98/ProjektZehOS/issues/384), E7-E [#398](https://github.com/peterzw98/ProjektZehOS/issues/398), E7-F [#399](https://github.com/peterzw98/ProjektZehOS/issues/399)), die Matrix E7-E hat keine unbehandelte Zelle „fehlgeschlagen“ (90/90), der Integrationsbranch ist mit [#523](https://github.com/peterzw98/ProjektZehOS/issues/523) gemergt und Lars hat den Gesamttest [#610](https://github.com/peterzw98/ProjektZehOS/issues/610) am 26. November als Abnahme geschlossen (Release v0.7.0). Die Grenzen bleiben: VMware mit 1 und 2 vCPUs, WHPX und echte Hardware nicht geprüft ([#925](https://github.com/peterzw98/ProjektZehOS/issues/925)), 512 MiB (E4.0 am 7. Dezember 2026 bestanden, [#927](https://github.com/peterzw98/ProjektZehOS/issues/927)), GC-Pausen ohne Vorbelegung bei 8 CPUs über der Vorgabe (laut Messung vermutlich Hostlast, siehe [#683](https://github.com/peterzw98/ProjektZehOS/pull/683)). 14.1 und 14.3 bleiben offen, weil ihre Abnahme nie einzeln festgehalten wurde; sie sind über 14.4 bis 14.7 und die Pins in Benutzung. Ob die Haken gesetzt werden, entscheidet ein Projektbenutzer.

**Fertig, wenn:** E5 bis E7 abgenommen sind (Plattformmatrix E7-E ohne unbehandelte Zelle „fehlgeschlagen“) und der Integrationsbranch nach `master` gemergt ist (#523, gemergt am 25. November 2026 mit #683). Der Gesamttest #610 ist am 26. November 2026 als Abnahme geschlossen (siehe Version 0.7). **Hinweis zu 12.7:** Die Grundlage für Threads von Paketen (mehrere CPUs, Platzierung der Worker) liegt seit #683 auf `master`; 12.7 ist inzwischen gestrichen.

**Version 0.7 (Multicore-Abnahme):** 0.7 steht für ZehOS mit mehreren CPUs auf dem eigenen Cosmos-Build (Pin `3.0.97-zehos.6-smp.17`). Lars hat den Gesamttest #610 am 26. November 2026 auf `v0.6.150` (`5e3c29c0`) unter VMware mit 4 vCPUs gefahren (Zeilen 2, 3, 4, 7 und 8 bestanden, Kommentare in #610) und das Issue danach als Abnahme geschlossen; auf seine Entscheidung hebt der Versionswechsel auf 0.7 an. Damals nicht geprüft: VMware mit 1 und 2 vCPUs (Thread-Probe dort sporadisch, #727), `coresPerSocket` 2, QEMU-Handtest (Zeile 1); WHPX (Zeile 6) wurde am 7. Dezember 2026 auf `5f8312cc8` gefahren (Boot, Anmeldung, Terminal und `shutdown` mit 1, 2, 4 CPUs bestanden, `reboot` mit 2 und 4 CPUs fehlgeschlagen, [COSMOS_SUPPORT.md](docs/COSMOS_SUPPORT.md)); echte Hardware (Zeile 5) hat Lars für #610 außerhalb des Umfangs gestellt, sie bleibt ungeprüft. **Nachtrag 7. Dezember 2026 (#925, `5f8312cc8`):** VMware mit 1, 2 und 4 vCPUs und `coresPerSocket` 2 bestanden (Desktop, Thread-, SMP-Probe, Recovery); Zeile 1 automatisiert unter KVM, ohne Doom und ohne Augenschein ([Plattformmatrix](docs/COSMOS_SUPPORT.md#plattformmatrix-nachprüfung-vmware-925-7-dezember-2026)).

## Vorgeschlagene Struktur des eigenen Codes

Die Ordner erst anlegen, wenn die jeweilige Funktion entwickelt wird. `Kernel.cs` verbindet die Bausteine und hält den Bootablauf übersichtlich.

```text
ProjektZeh/
  Kernel.cs
  SystemServices/       Bootablauf, Diagnose und Zeit
  Shell/                Befehle, Parser und Sitzungen
  Input/                Ereignisse, Tastenzustände und Zeileneditor
  Graphics/             Anzeige, Zeichenfunktionen und Bildpuffer
  Desktop/              Ereignisschleife, Fenster und Fokus
  UI/                   Schaltflächen, Textfelder und Listen
  Storage/              Dateien, Pfade und Laufwerksanbindung
  Network/              Netzwerkdiagnose und HTTP
  Apps/
    Terminal/
    FileManager/
    TextEditor/
    Pong/
```

Doom läuft als Wasm-Paket außerhalb dieses Baums. Ladybird ist der gewählte Browserweg und läuft seit #932 im Standardbau als natives Paket; Details stehen im [App-Handbuch](docs/handbuch/APPS.md#ladybird-native-pakete).

Eine Shell interpretiert Befehle; ein Terminal stellt ihre Ein- und Ausgabe dar. Diese Trennung erlaubt dieselbe Befehlslogik in der Textkonsole und in mehreren Fenstern. Entsprechend lädt der Netzwerkcode Daten, während der Browser sie parst, anordnet und zeichnet.

## Arbeitsweise für jede Etappe

Eine Aufgabe soll jeweils ein sichtbares Ergebnis liefern, beispielsweise „`help` zeigt vier Befehle“, „ein Fenster lässt sich verschieben“ oder „eine Datei übersteht einen Neustart“. Größere Kontrollkästchen vor der Umsetzung weiter in solche Änderungen zerlegen.

Nach jeder Änderung bauen und den betroffenen Ablauf in QEMU prüfen. Zum Abschluss einer Etappe zusätzlich die bisherigen Kernfunktionen kurz prüfen: Boot, Shell, Eingabe und später Fenster sowie Dateien. Für neue technische Risiken gezielt Fehlerfälle ergänzen, etwa einen Server ohne Antwort oder ein fehlendes Laufwerk.

Reine Logik wie Befehlsparser, Pfadauflösung, Textumbruch und HTML-Parser lässt sich zusätzlich in einem normalen .NET-Testprojekt auf dem Entwicklungsrechner testen. Treiber, Timing, Darstellung und Dateipersistenz brauchen weiterhin Prüfungen im Gast. Erfolgreiche Hosttests ersetzen keinen Kernelstart.

## Erste Änderungen und nächster Schritt

Die Textshell sowie Diagnose, Eingabe, Grafik und Desktop aus Etappen 2 bis 6 sind umgesetzt. Die noch offenen Grundlagenprüfungen und die zusätzliche VMware-Dateiprüfung bleiben sichtbar:

Etappen 6a bis 6c, 8, 9 und 10 sind abgeschlossen; der Doom-Langlauf (9.6) ist abgenommen. Der Browser ist mit Ladybird erreicht (Etappe 11 und 12.3). Offene Blöcke stehen im Stand 7. Dezember 2026 in Etappe 12.

- [x] `ShellService.ExecuteLine(...)` anlegen und die aktuelle Echo-Ausgabe dort als `echo` umsetzen.
- [x] `help`, `clear` und `about` über eine Befehlstabelle ergänzen.
- [x] Leerzeilen, unbekannte Befehle und Argumente in Anführungszeichen sauber behandeln.
- [x] Shellausgabe hinter `ITextOutput` legen, damit später ein Terminalfenster angeschlossen werden kann.
- [x] Serielle Diagnose und einen begrenzten Logpuffer hinzufügen.
- [x] Benannte Initialisierungsschritte mit Erfolg- und Fehlereinträgen sowie Textshell-Wiederherstellung ergänzen.
- [x] Nicht blockierende Eingabe und eine gepufferte Grafikprobe mit F4/Esc bereitstellen.
- [x] Fensterverwaltung, Desktop und unabhängige Terminalfenster ergänzen.
- [ ] Offene Schnittstellenprüfungen aus Etappe 0 weiter dokumentieren.

## Technische Quellen

- [Cosmos Gen3](https://github.com/CosmosOS/Cosmos): Grundlage und Übersicht der bereitgestellten Systemfunktionen.
- [Cosmos Scheduling-Erweiterungen](https://cosmosos.github.io/articles/user/scheduler-plugging.html): experimentelle Schnittstelle für eigene Schedulingstrategien und Round-Robin-Beispiel; Verfügbarkeit in 3.0.94 vor der Umsetzung prüfen.
- [Cosmos Grafik](https://cosmosos.github.io/articles/user/graphics.html): Zeichenflächen, Bildausgabe und Abgrenzung zum selbst zu entwickelnden Fenstersystem.
- [Cosmos Dateisystem](https://cosmosos.github.io/articles/user/filesystem.html): virtuelle Laufwerke, Mountpunkte und Dateioperationen.
- [Cosmos Netzwerk](https://cosmosos.github.io/articles/user/network.html): Netzwerkfunktionen und aktuelle Einschränkungen.
- [Managed Doom](https://github.com/sinshu/managed-doom): möglicher C#-Spielkern; die vorhandenen Desktopbibliotheken benötigen eine passende ZehOS-Anbindung.
- [doomgeneric](https://github.com/ozkl/doomgeneric): möglicher alternativer Portierungsweg in C.

Die Reihenfolge und die Architekturvorschläge sind auf den derzeitigen ZehOS-Code zugeschnitten. Die verlinkten Projekte dienen als technische Grundlage; sie bestätigen keine bereits funktionierende Integration in ZehOS.

## Installation und Updates – Stand am 15. November 2026

Installer-ISO mit grafischem Einrichtungsassistenten im Desktop-Stil, UEFI-Installation auf eine FAT32-EFI-Partition, signierte Kernelupdates über einen HTTP-Spiegel oder offline sowie Release-Workflow und Spiegelwerkzeuge setzen den [Entwurf](docs/superpowers/specs/2026-11-13-installer-updates-design.md) um. Installation, Start ohne ISO, Updates, Warmstart und Rückfallstart sind in QEMU/OVMF geprüft. Am 15. November 2026 wurden in VMware Workstation 26.0.1 (Linux) Assistent, Installation und Start ohne ISO geprüft; dort scheitern das Ausschalten und teilweise die Zeitkalibrierung in Cosmos. Updates und Rückfallstart in VMware, echte Hardware und ein tatsächlicher GitHub-Release-Lauf sind offen. Nachweise: [docs/INSTALLER_UPDATES_TESTS.md](docs/INSTALLER_UPDATES_TESTS.md).

**Nachtrag 6. Dezember 2026:** Ein tatsächlicher GitHub-Release-Lauf hat stattgefunden: v0.3.1 bis v0.8.0 sind als Releases veröffentlicht (zuletzt ZehOS 0.8.0 am 5. Dezember 2026). Updates und Rückfallstart unter VMware sowie echte Hardware waren an diesem Tag offen ([#925](https://github.com/peterzw98/ProjektZehOS/issues/925)).

**Nachtrag 7. Dezember 2026:** GPT-Installation, Start ohne ISO, Update (offline und über HTTP) und Rückfallstart sind unter VMware Workstation 26.0.1 (Linux) auf `5f8312cc8` belegt ([Nachweise](docs/INSTALLER_UPDATES_TESTS.md#vmware-workstation-installation-update-und-rückfallstart-7-dezember-2026)). Echte Hardware ist nicht geprüft.
