# Phase D: Desktop-Umzug (Stufe 1, Paketseite)

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** Desktop und eingebaute Apps laufen als signierte Pakete im Ring 3, jede App als eigener Prozess (E6). Die ganze Phase beginnt erst nach **Tor G0** und nach dem Merge von
#1106. Sie geht von C# aus; fällt G0 negativ aus, ist diese Datei neu zu schreiben.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Zusammenbau | `Desktop` bekommt Dienste per Konstruktor; einziger `new Desktop` in `DisplayService` | `Graphics/Desktop.cs:128`, `DisplayService.cs:43` |
| Schnittstellen | nur `IApplication`, `INetworkService`, `IStorageService`; sonst konkrete Klassen | `Apps/IApplication.cs` |
| Teilfassade | `SettingsServices` (Record mit Diensten und Funcs) für die Einstellungsseiten | `Apps/Settings/SettingsServices.cs` |
| Aufträge | `UiJob` reicht Closures an `BackgroundTaskService`; die Arbeit läuft im Kernel-Worker | `UI/UiJob.cs` |
| Umfang | `Apps/` 42 Dateien, rund 7200 Zeilen; `Graphics/` rund 4700; `UI/` 13 Dateien, rund 1800 | – |
| Cosmos | `UI/`, `Apps/` und fast ganz `Graphics/` sind frei von Cosmos; Ausnahmen `DisplayService.cs`, `CosmosGermanFont.cs` | – |
| Nachbarn | UI-Quellen benutzen `Input`, `Shared`, `Storage`, `Security`, `Scheduling`, `Network`, `Runtime` (CoinFlip) | – |
| Rückfall | Fehler beim Start oder Zeichnen führen über `FailGraphics` in die Textshell; F4 und Esc im Kernel | `Runtime/InteractiveSession.cs:72-196` |
| Tests | Hostprojekt bindet `UI/**`, `Apps/**` und die Desktopquellen ein; rund 77 Testdateien, 44 Golden-Bilder; `DesktopScenario` baut echte Dienste | `ProjektZeh.Tests.csproj:120-144` |
| Builder | kein .NET im Native-Builder | `deploy/native-builder/Containerfile` |

Gruppen (gleiche Buchstaben wie die Dienstgruppen L3b bis L3f, damit Server, Fassade und Stub zusammenpassen):

| Gruppe | Dienste | Betroffene Oberfläche |
| --- | --- | --- |
| b Dateien | `FileService`, `FileJob` | Dateimanager (rund 1500 Zeilen mit Papierkorb und Auswahl-Dialog), Editor, Bildbetrachter, Handbuch |
| c Konto | Konten, Rechte, Kennwortaufträge, Anmeldeeinstellungen | Einstellungsseiten Konto, Benutzer, Anmeldung |
| d Netz, Speicher, Pakete, Updates | `INetworkService`, `IStorageService`, `PackageOperations`, `UpdateController` | Einstellungsseiten Netzwerk, Laufwerke, Updates; Paketverwaltung |
| e Terminal | `ShellService` mit Rohtasten, Pager, verdeckter Eingabe | `TerminalApp`, `TerminalWorkspaceApp` (rund 1100 Zeilen) |
| f Rahmen | Sitzung, Energie, Audio, Zeit, Systemwerte, Anzeige | Desktop, Fensterverwaltung, Taskleiste, Startmenü, Meldungen, Taskmanager, Bildschirmfoto, übrige Einstellungsseiten |
| frei | keine | Pong, Einführung |

Die Einstellungsseiten verteilen sich auf c, d und f; `SettingsServices.cs` hat deshalb einen Besitzer, der die Reihenfolge der Gruppen dort regelt.

## Folgen von E6 (ein Prozess je App)

Peter hat am 9.12. entschieden: jede eingebaute App läuft als eigener Prozess. Das ändert die Blöcke so:

- **Zuschnitt:** Das Desktop-Paket enthält nur den Rahmen (Fensterverwaltung, Taskleiste, Startmenü, Meldungen). Dateimanager, Editor,
  Einstellungen, Paketverwaltung, Terminal, Taskmanager, Pong und Einführung werden je ein natives Programm, das sein Fenster wie jedes andere Paket
  über `/dev/zehos` öffnet. Ob jede App ein eigenes Paket ist oder mehrere Programme in einem Paket liegen, legt D0 fest.
- **D0:** baut mehrere Programme aus gemeinsamen Quellen (`UI/`, `PixelSurface`, Schrift, Client-Bibliothek für die Dienste).
- **D2:** wird kleiner; es verwaltet nur fremde Fenster (L4c) und zeichnet den Rahmen.
- **D3:** jede App bindet nur die Stubs ihrer Gruppe ein; die Gruppen b bis f bleiben.
- **L1:** ist damit harte Voraussetzung für jede zweite geöffnete App, nicht nur für fremde Programme; die Obergrenze für Läufe (L1c) muss den
  Desktop und alle offenen Apps tragen.
- **Zu messen in N1, bevor D0 beginnt:** Größe, Speicher im Leerlauf, Startzeit und **Zahl der Threads** eines C#-Prozesses. Jede App bringt ihre
  eigene .NET-Laufzeit mit (eine gemeinsame gibt es bei NativeAOT nicht); Cosmos hat 512 Threadregister für alle Läufe zusammen.
- **Über Prozessgrenzen:** Zwischenablage für Text geht über das Gerät (64 KiB); die Datei-Zwischenablage des Dateimanagers und der
  Auswahl-Dialog des Editors bleiben innerhalb ihrer App. Einstellungen, die der Rahmen sofort übernehmen soll (Farben, Taskleiste), brauchen eine
  Benachrichtigung über die Dienstschnittstelle (in L3-0 aufnehmen).
- **Vorteil:** Stürzt eine App ab, bleiben Desktop und andere Apps stehen; einzelne Apps lassen sich getrennt aktualisieren und zurückrollen.

## Blöcke

### D0: Bau und Paket für C#

- **Ziel:** Ein C#-Projekt für `linux-musl-x64` (NativeAOT) wird im Native-Builder und in der CI gebaut und als Paket verpackt; die gemeinsamen
  Quellen (`UI/`, `PixelSurface`, Schrift, Fensterlogik) werden von Kernel, Hosttests und Paket eingebunden.
- **Bereiche:** `deploy/native-builder/`, `pkgs/<desktop>/`, `scripts/build-native-package.py`, Workflow `native-packages.yml`, neue Projektdatei.
- **Braucht:** G0, E8, E6; Abhängigkeitsliste aus N2.
- **Abnahmeskizze:** Die CI baut ein Paket mit einer leeren Fensterfläche; es startet im Gast.
- **Parallel:** zu D1 und zu L3, L4.

### D1: Fassaden im Kernel

- **Ziel:** Zwischen Oberfläche und Diensten stehen Schnittstellen; Closures in `UiJob` sind durch benannte Aufträge ersetzt. Der Desktop läuft
  danach **weiter im Kernel**, mit unveränderten Hosttests und Golden-Bildern. Das ist der Schritt, der den Umzug vorbereitet, ohne Ring 3 zu
  brauchen.
- **Teile:** D1a stellt `UiJob` auf benannte Aufträge nach L3-0 um (einmal, vor den Gruppen). D1b bis D1f nach der Gruppentabelle oben. D1d wartet
  bei den Updates auf K3, falls K3 gerade `UpdateController` umbaut.
- **Bereiche:** `Apps/**`, `Graphics/Desktop*.cs`, `Apps/Settings/SettingsServices.cs`, `UI/UiJob.cs`, Tests.
- **Braucht:** G0, #1106 gemergt, L3-0 (gemeinsamer Entwurf von Auftragsmodell und Operationen, damit Fassade und Dienstgerät zusammenpassen).
- **Engstellen:** `Graphics/Desktop.cs` (nur D1f), `SettingsServices.cs` (ein Besitzer), `UiJob.cs` (nur D1a).
- **Abnahmeskizze:** alle Hosttests und Golden-Bilder unverändert grün; im Diff kein Aufruf einer konkreten Dienstklasse aus `Apps/` und
  `Graphics/Desktop*` mehr; Gastlauf Desktop wie vorher.
- **Parallel:** D1b bis D1f nebeneinander nach D1a.

### D2: Desktop-Prozess

- **Ziel:** Hauptschleife im Paket: Bildfläche (L4a), Eingabe (L4b), Fensterverwaltung für eigene Apps und für vermittelte Fenster fremder Läufe
  (L4c, ersetzt `NativeWindowApp` auf der Kernelseite), Zeiger, Zwischenablage.
- **Bereiche:** neues Paketprojekt; `Graphics/WindowManager.cs` und `Desktop*.cs` als gemeinsame Quellen.
- **Braucht:** D0, L4a, L4b; für fremde Fenster L4c.
- **Abnahmeskizze:** Desktop-Paket zeigt Hintergrund, Taskleiste und die freien Apps (Pong, Einführung), dazu ein natives Fenster (Rechner);
  Bildrate und Eingabeverzögerung im Bericht.

### D3: Stubs über die Dienstschnittstelle

- **Ziel:** Jede Fassade aus D1 bekommt eine Umsetzung, die über L3 mit dem Kernel spricht.
- **Teile:** D3b bis D3f passend zu L3b bis L3f; je Teil derselbe Bearbeiter wie der Server (senkrechter Schnitt).
- **Bereiche:** Paketprojekt (Client-Bibliothek), Fakes für Hosttests.
- **Braucht:** D1 und L3 der jeweiligen Gruppe.
- **Abnahmeskizze:** je Gruppe laufen die App-Tests gegen Fake und im Gast gegen den Kernel; Rechtefälle wie im Kernel (Normalbenutzer sieht keine
  Verwaltung).

### D4: Start, Übergang und Rückfall

- **Ziel:** Nach der Anmeldung (bleibt im Kernel, E7) startet der Kernel das Desktop-Paket über L5 mit der Identität des Kontos. Stürzt es ab oder
  fehlt es, greift der Rückfall: Neustart, dann Desktop im Kernel (solange vorhanden, E9), dann Textshell mit Hinweis auf `pkg rollback`. Sperren
  und Abmelden nimmt dem Prozess Bild und Eingabe.
- **Bereiche:** `Runtime/InteractiveSession.cs`, `Graphics/DisplayService.cs`, `Graphics/LoginScreen.cs`, Einstellung für die Wahl des Desktops.
- **Braucht:** D2, D3, L5, L4d, P4b (Tor GP), E7, E9.
- **Abnahmeskizze:** kaputtes Desktop-Paket installieren, anmelden: nach begrenzten Versuchen steht die Textshell, `pkg rollback` stellt den Desktop
  wieder her; F4 und Esc funktionieren, während der Paket-Desktop läuft; Recovery-Bau startet ohne Desktop-Paket.

### D5: Prüfung

- **Ziel:** dieselbe Prüftiefe wie heute: Hosttests gegen Fassaden, Golden-Bilder mit demselben Zeichner, Gastskripte für den Desktop als Paket.
- **Bereiche:** `ProjektZeh.Tests/` (`DesktopScenario` mit austauschbaren Diensten), `scripts/test-*-guest.py`.
- **Braucht:** D3, D4.
- **Abnahmeskizze (Tor GD):** die Gastläufe aus #1106 (Desktop 1080 und 1024, Einstellungen, Dateien/Editor, Konto, Bildschirmfoto) bestehen mit dem
  Paket-Desktop in QEMU und VMware; ein Terminalfenster mit der Kernelshell ist benutzbar (Gruppe e, E17); Golden-Bilder identisch; Speicherbedarf und Startzeit im Bericht.

### D6: Umschalten

- **Ziel:** Der Desktop wird aus dem Kernelabbild entfernt; Installer und ISO liefern das Desktop-Paket mit, damit ein frisch installiertes System
  ohne Netz einen Desktop hat.
- **Bereiche:** `ProjektZeh.csproj` (Quellen und Schalter), `Installer/` (Paketbestand vorbefüllen), ISO-Bau, Handbuch, `ROADMAP.md`.
- **Braucht:** Tor GD, P5 (Installer-Bau mit Paketbestand), P2d (Platzprüfung), E15. Freigabepunkt: Veröffentlichung des Desktop-Pakets in
  `packages`.
- **Zu klären im Block:** Was der Kernel für Anmeldung und Sperrbildschirm an UI-Quellen behält; ob der Installer-Assistent (`SetupWizard`) im
  Kernel bleibt (Empfehlung: ja, der Installer-Bau hat keine Pakete).
- **Abnahmeskizze:** frische Installation ohne Netz startet in den Paket-Desktop; Update eines bestehenden Systems behält den Desktop; Kernelabbild
  ist messbar kleiner.

## Reihenfolge und Parallelität

```
G0 ──► D0 ────────────────────────► D2 ──┐
G0 ──► L3-0 ──► D1a ──► D1b..f ──► D3b..f ──► D4 ──► D5 ──► GD ──► D6
       (D3 braucht L3 je Gruppe; D2 braucht L4a/b; D4 braucht L4d, L5, P4b; D6 braucht P5, P2d)
```

Die Gruppen b bis f laufen in D1 und D3 nebeneinander. Die Terminalgruppe (e) ist die riskanteste und darf als letzte umziehen, muss aber
vor Tor GD fertig sein (E17): Solange der Desktop doppelt existiert (E9), bleibt das Terminal über den Kernel-Desktop erreichbar; nach D6 nicht mehr.
