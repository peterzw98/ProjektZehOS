# Phase L: Laufschicht im Kernel (Stufe 1, Kernelseite)

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** Der Kernel bekommt, was ein Desktop im Ring 3 braucht: mehrere Läufe zugleich, Rechte je Prozess, eine Dienstschnittstelle, die
Compositor-Rolle und einen Dienststart. L0 bis L2 nützen auch ohne Desktop-Umzug und warten nicht auf Tor G0. L3 und L4 beginnen erst danach.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Ein Lauf | `busy` (CAS), `current`, `finishedHome`, `dataHold`, `const Pid = 1`, ein Mischer; alles statisch in einer Klasse mit 3058 Zeilen | `Runtime/CosmosLinuxRun.cs:63-137`, `Processes/LinuxRunGate.cs:14` |
| Handler | `UserMode.SyscallHandler` und weitere sind globale Zeiger in Cosmos und rufen `Current()` | `CosmosLinuxRun.cs:2153,2169` |
| Je Lauf | Unix-Namen, Inet-Ports, PID-Raum, offene Dateien samt `SCM_RIGHTS`, `/dev/zehos`-Hub, Paketbindung, Netzquote (64 Verbindungen) | `Processes/LinuxSpawn.cs`, `LinuxUnixNames.cs`, `docs/LINUX_ABI.md:460,468` |
| Speicher | eigene Seitentabelle je Prozess; Reserve, OOM-Opferwahl und Threadplätze rechnen mit einem Lauf; Cosmos hat 512 Threadregister | `CosmosLinuxRun.cs:1212-1221`, `LinuxRunLimits.cs` |
| Energie | `RunningAppReason` liest `DataHeld`; eine Lease hält `/data` | `Kernel.cs:333,1054` |
| Identität | UID und GID fest 1000; `getuid` liefert das Feld; `setuid` fehlt; die Sitzung dient nur beim Start zur Berechnung von Home und `/save` | `Processes/ElfLoader.cs:22`, `LinuxUserProcess.cs:142` |
| Dateien | Paketwurzel, `/save` (Fähigkeit `storage`), `~/.<id>` und `~/Downloads` (Fähigkeit `files`, je 64 MiB); danach keine Rechteprüfung | `CosmosLinuxRun.cs:1608,1663` |
| Rechte im Kernel | `FileAccessControl.Check(Sitzung, Pfad, Recht)`; `FileService` prüft gegen die `ActiveSession` | `Security/FileAccessControl.cs:97`, `Storage/FileService.cs:1503` |
| IPC | Unix-Sockets, `SCM_RIGHTS`, memfd mit `MAP_SHARED`, Pipes, eventfd, epoll, futex, Signale, Threads: vorhanden, aber nur innerhalb eines Laufs | `docs/LINUX_ABI.md` |
| Fenster | `/dev/zehos`: CREATE, PRESENT (Kopie aus memfd), Zeigerfang, Zwischenablage, Vollbild; 4 Fenster je Prozess, bis 1920×1200; Eingabe nur fürs aktive Fenster | `Processes/Syscalls/ZehosDeviceProtocol.cs:28`, `LinuxZehosDevice.cs` |
| Anzeige | `DisplayService` zeichnet in die Cosmos-`Canvas`; ganze Szene bei Änderung, sonst nur Zeigerflächen | `Graphics/DisplayService.cs:96`, `Desktop.cs:1034` |
| Dienststart | keiner: kein init, keine Überwachung, kein Neustart | – |

## Blöcke

### L0: `CosmosLinuxRun.cs` zerlegen (zuerst, allein)

- **Ziel:** die statische Klasse in Dateien nach Aufgaben teilen (Laufverwaltung, Vorbereitung von Home und `/save`, Handler, Speicherbudget,
  Fensteranbindung), **ohne Verhaltensänderung**.
- **Bereiche:** `Runtime/CosmosLinuxRun*.cs`.
- **Entschieden:** erst die offenen Ladybird-Branches mergen, dann L0.
- **Braucht:** Abstimmung mit der laufenden Ladybird-Arbeit (`fix/lb-1039-newtab` vom 9.12., `task/lb-*`): Die Zerlegung verschiebt fast jede
  Zeile der Datei; offene Branches dort müssen vorher gemergt sein oder danach neu aufsetzen.
- **Abnahmeskizze:** Hosttests und ein Gastlauf mit vorhandenen Paketen (Rechner, Doom, Ladybird) unverändert; der Diff verschiebt nur.
- **Warum zuerst:** L1, L2 und L3 ändern alle diese Datei; ohne Zerlegung kann nur einer arbeiten.

### L1: Mehrere Läufe zugleich

| Teil | Inhalt | Bereiche | Braucht |
| --- | --- | --- | --- |
| L1a | Laufregister statt `busy` und `current`; Zuordnung Thread zu Lauf für die globalen Handler; PID je Lauf bleibt | Laufverwaltung, `LinuxRunGate.cs` | L0 |
| L1b | `/data`-Halten als Zähler; Energieaktionen fragen alle Läufe; `finishedHome` je Lauf | Laufverwaltung, `Kernel.cs:333,1054` | L1a |
| L1c | Speicherreserve, OOM-Opferwahl und Threadplätze über Läufe verteilen; Obergrenze für Läufe | Speicherbudget, `LinuxRunLimits.cs`, `LinuxOom` | L1a |
| L1d | Start aus Startmenü, Shell und Terminal mit mehreren Läufen; Zuordnung Fenster und Terminal zu Lauf; Abbruch eines Laufs | Fensteranbindung, `Apps/Native/`, Shellbefehl `run`, Startmenü-Einträge in `Kernel.cs:320` | L1a |
| L1e | `/dev/dsp` je Lauf am gemeinsamen Mischer (der Mischer kennt schon Besitzer) | `LinuxDspDevice.cs`, `Audio/` | L1a |
| L1f | Netzquote und Loopback je Lauf prüfen; Namen bleiben je Lauf getrennt | `LinuxInetRemote.cs`, `LinuxUnixNames.cs` | L1a, E5 |

- **Eingang:** Befundliste aus N3.
- **Freigabepunkt:** L1c, falls mehr Threadregister oder eine andere Reserve einen Cosmos-Patch brauchen.
- **Bewusst nicht:** IPC zwischen Läufen (E5).
- **Abnahmeskizze:** zwei und vier Pakete gleichzeitig im Gast (darunter Ladybird); Abschalten mit laufenden Programmen; ein Lauf stürzt ab, die
  anderen laufen weiter; Speicherdruck trifft den richtigen Lauf; QEMU und VMware, ein und mehrere Kerne.
- **Parallel:** nach L1a sind L1b bis L1f nach der Zerlegung aus L0 in getrennten Dateien; `Kernel.cs` nur in L1b.

### L2: Identität und Dateirechte je Prozess

| Teil | Inhalt | Bereiche | Braucht |
| --- | --- | --- | --- |
| L2a | Zuordnung Konto zu UID; ein Lauf trägt die Sitzung des Starters (auch nach Abmelden klar geregelt: Lauf endet oder verliert Rechte) | `Security/AccountService.cs`, `ElfLoader.cs`, `UserImage.cs`, `LinuxUserProcess.cs`, Laufverwaltung | L1a |
| L2b | Rechteprüfer in der Dateischicht der Prozesse: jeder Zugriff auf Plattenpfade geht durch `FileAccessControl` mit der Sitzung des Laufs | `Processes/Vfs/DirectoryFileStore.cs`, `LinuxFileSystem.cs`, `Storage/FileService.cs` (Weg ohne `ActiveSession`) | L2a |
| L2c | neue Fähigkeit für vollen Dateizugriff nach Kontorechten (ganzes Home und freigegebene Orte, ohne 64-MiB-Kontingent) | Vorbereitung von Home, `docs/PAKETE_ERSTELLEN.md` (das Manifestfeld liest P0b) | L2b, P0b, E13 |
| L2d | `stat`-Eigentümer und Modus aus den Kontorechten; `setuid`-Familie bewusst `-ENOSYS` oder `-EPERM`, dokumentiert | `LinuxSyscallsMore.cs`, `docs/LINUX_ABI.md` | L2a |

- **Sicherheitsgewicht:** L2b ist eine Vertrauensgrenze. Der Block braucht Fehlerfalltests (fremdes Home, Elternordner ohne Recht, Umbenennen über
  Rechtegrenzen, symbolische Verweise) und ein Review mit Sicherheitsblick.
- **Abnahmeskizze:** Programm des Benutzers A kann Dateien von B nicht lesen, auch nicht über `..` oder Verweise; Administrator wie im Kernel;
  bestehende Pakete mit `files` verhalten sich wie vorher.
- **Parallel:** L2a folgt auf L1a (beide ändern die Laufverwaltung). Danach läuft L2 neben L1b bis L1f in anderen Dateien.

### L3: Systemdienst-Schnittstelle (nach Tor G0)

- **Ziel:** Ein Prozess mit passender Fähigkeit ruft Kerneldienste über ein Gerät auf; der Kernel prüft jede Anfrage gegen die Identität aus L2
  und die Fähigkeit des Pakets.
- **Umfang:** grob 90 bis 120 Operationen, die Desktop und Apps heute direkt benutzen (geschätzt per `grep`).

| Teil | Inhalt | Operationen grob | Braucht |
| --- | --- | --- | --- |
| L3-0 | Entwurf (nur Doku): Nachrichtenformat, Versionsfeld, **Auftragsmodell** (benannte Aufträge mit Fortschritt, Abbruch und Ergebnis als Ersatz für Closures in `UiJob`), Liste der Operationen je Gruppe | – | G0, E4 |
| L3a | Transport (Gerät mit Nachrichten), Rechtegerüst, Auftragsverwaltung im Kernel | – | L3-0, L2a, P0b |
| L3b | Dateien: nur was POSIX nicht kann (Papierkorb, Ersetzen mit Sicherung, freier Platz, Laufwerkswechsel); normale Dateiarbeit läuft über L2 | wenige statt rund 26 | L3a, L2c |
| L3c | Konto, Rechte, Kennwortaufträge, Anmeldeeinstellungen, Abmelden und Sperren | rund 25 | L3a, E7 |
| L3d | Netzwerk, Speicher und Laufwerke, Updates, Pakete (alles Aufträge) | rund 25 | L3a |
| L3e | Terminal: Shellsitzung des Kernels über die Grenze (Eingabe, Rohtasten, verdeckte Eingabe, Pager, Unterbrechen) | rund 12 | L3a |
| L3f | Energie, Audio, Zeit, Systemwerte, Anzeigeeinstellungen, Bildschirmfoto | rund 15 | L3a |

- **Bereiche:** je Teil eine eigene Datei unter `Processes/Syscalls/` (Server) und ein gemeinsames Protokoll; `Kernel.cs` für den Zusammenbau;
  `docs/LINUX_ABI.md`, `docs/PAKETE_ERSTELLEN.md`.
- **Senkrechter Schnitt:** Jeder Teil L3b bis L3f gehört mit seinem Stub D3b bis D3f zusammen und wird am besten vom selben Bearbeiter nacheinander
  gebaut (Server, dann Stub), damit das Protokoll nicht zweimal entworfen wird.
- **Heikel:** L3e. Die Alternative ist ein Terminal, das eine Shell als Programm startet (toybox); das gehört zu S3 und ersetzt die Kernelshell
  nicht. L3e darf als letzte Gruppe kommen, ist aber Pflicht für Tor GD (E17): Nach D6 kann ein Terminal im Kernel nirgends mehr zeichnen.
- **Abnahmeskizze:** je Teil Hosttests des Servers mit Rechtefällen (Normalbenutzer, Administrator, fehlende Fähigkeit, ungültige Nachricht,
  Überlänge); Ausnahmen erreichen die native Grenze nicht.
- **Parallel:** L3b bis L3f nach L3a, je eigene Datei.

### L4: Compositor-Rolle (nach Tor G0)

| Teil | Inhalt | Bereiche | Braucht |
| --- | --- | --- | --- |
| L4a | Bildfläche für genau einen Prozess: Größe und Format abfragen, Fläche abbilden oder ohne Zwischenkopie übergeben, Teilflächen ausgeben | neues Gerät, `Graphics/DisplayService.cs`, Cosmos-Anzeige | G0; Messwerte aus N2 |
| L4b | Eingabe für den Compositor unabhängig von Fenstern (Tasten, Text, Zeiger absolut und relativ); F4 und Esc-Rückfall bleiben im Kernel | neues Gerät, `Input/`, `Runtime/InteractiveSession.cs` | G0 |
| L4c | Vermittlung: Fenster anderer Läufe (`/dev/zehos` unverändert) erscheinen beim Compositor als Flächen mit Titel und Größe; ihre Bilder werden in den Compositor abgebildet oder ein zweites Mal kopiert (Messung aus N2 entscheidet); Eingabe, Fokus, Schließen und Zwischenablage gehen zurück | `LinuxZehosDevice.cs`, `ZehosDeviceProtocol.cs`, neues Compositor-Protokoll | L1a, E5 |
| L4d | Rolle vergeben und entziehen: Fähigkeit im Manifest, höchstens ein Compositor, bei Absturz holt der Kernel Bild und Eingabe zurück | Laufverwaltung, `InteractiveSession.cs` | L4a, L4b, P0b |

- **Freigabepunkt:** L4a, falls das Abbilden des Bildpuffers einen Cosmos-Patch braucht (heute greift `DisplayService` per `UnsafeAccessor` auf
  `Canvas._display` zu).
- **Entscheidung im Block:** Zeigt N2, dass die Kopie bei 1920×1080 reicht, kann L4a zunächst ein Vollbildfenster über das bestehende `PRESENT`
  sein. Das ist der kleinste Weg und verschiebt die Abbildung.
- **Abnahmeskizze:** Testprogramm als Compositor zeigt zwei fremde Fenster (Rechner, Doom), verteilt Eingabe, überlebt den Absturz eines Fensters;
  nach `kill` des Compositors steht die Textshell; Bildrate bei 1920×1080 im Bericht.
- **Parallel:** L4a und L4b sofort nebeneinander; L4c nach L1a; L4d zuletzt.

### L5: Dienststart und Überwachung

- **Ziel:** Der Kernel startet bestimmte Pakete selbst (nach der Anmeldung den Desktop, später Dienste), überwacht sie und startet sie begrenzt neu;
  nach N Fehlstarts fällt er zurück.
- **Bereiche:** Laufverwaltung, `Runtime/InteractiveSession.cs`, `Kernel.cs`, Einstellung, welches Paket die Rolle hat.
- **Braucht:** L1a. Wird von D4 und S benutzt.
- **Abnahmeskizze:** Testpaket, das sofort endet, wird dreimal gestartet, danach Meldung und Textshell; Recovery-Bau startet nichts davon.

## Reihenfolge und Parallelität

```
L0 ──► L1a ──► L1b..f
           ├─► L5
           ├─► L4c                       (braucht E5)
           └─► L2a ──► L2b ──► L2c ──► L3b
                   ├─► L2d
                   └─► L3a ──► L3c..f     (L3a braucht L3-0 und P0b)
G0 ──► L3-0
G0 ──► L4a ∥ L4b ──► L4d                 (L4d braucht P0b)
```

Engstellen: die Laufverwaltung (L1a → L2a → L4d → L5 nacheinander), `Kernel.cs` (L1b, L1d, L3a, L5; dazu P2d, P4c und P5 aus Phase P),
`Runtime/InteractiveSession.cs` (L4b → L4d → L5, danach D4), `docs/LINUX_ABI.md` (jeder Block nur eigener Abschnitt). Den Manifest-Parser ändert
kein Block dieser Phase; die Fähigkeiten für L2c, L3 und L4d liest P0b.
