# Pakete, Stufen 0 bis 3 und Paketmanager: Umsetzungsplan (Übersicht)

Stand 9. Dezember 2026. Auftrag Peter (Terminal, 9.12.): aus der Ideensammlung
[`specs/2026-12-09-pakete-stufen-ueberblick.md`](../specs/2026-12-09-pakete-stufen-ueberblick.md) einen Umsetzungsplan ableiten, der die Arbeit in
Phasen gliedert und zeigt, was parallel und was nacheinander laufen muss. **Status: Planentwurf mit Entscheidungen vom 9.12. (Abschnitt 6); nichts davon ist zur Umsetzung beauftragt.**

**Codebasis:** PR #1106 (`feature/bedienbarkeit` @ `858507cc2`), im Plan als gemergt vorausgesetzt (Entscheidung Peter, 9.12.). Arbeitsbranches gehen
nach dem Merge von `master` ab. Gelesen wurde nur; nichts wurde gebaut oder im Gast ausgeführt.

**Feinheit:** Die Phasendateien enthalten **Blöcke**, noch keine fertigen Arbeitspakete. Jeder Block nennt Ziel, berührte Bereiche, Voraussetzungen,
Ergebnis und eine Abnahmeskizze. Signaturen, Testnamen und Branchnamen fehlen absichtlich; sie entstehen, wenn ein Block beauftragt wird.

Arbeitspakete zu den Wellen 1 und 2: [Übersicht der Arbeitspakete](2026-12-09-pakete-ap-uebersicht.md). Dort steht auch, was sich beim
Ausarbeiten gegenüber diesem Plan geändert hat (P5 geht in P4c auf, K1 ist dreigeteilt, P2c misst nur).

Phasen:

| Kürzel | Phase | Entspricht | Datei |
| --- | --- | --- | --- |
| N | Nachweise | Stufe 0 plus Prototypen | [phase-n-nachweise](2026-12-09-pakete-stufen-phase-n-nachweise.md) |
| P | Paketmanager | Paketmanager (1) bis (4) | [phase-p-paketmanager](2026-12-09-pakete-stufen-phase-p-paketmanager.md) |
| K | Kernel als Paket mit Rückfall | Stufe 3 | [phase-k-kernelupdate](2026-12-09-pakete-stufen-phase-k-kernelupdate.md) |
| L | Laufschicht im Kernel | Stufe 1, Kernelseite | [phase-l-laufschicht](2026-12-09-pakete-stufen-phase-l-laufschicht.md) |
| D | Desktop-Umzug | Stufe 1, Paketseite | [phase-d-desktop-umzug](2026-12-09-pakete-stufen-phase-d-desktop-umzug.md) |
| S | Dienste als Prozesse | Stufe 2 | [phase-s-dienste](2026-12-09-pakete-stufen-phase-s-dienste.md) |

## 1. Ziel und Nicht-Ziele

1. Der Paketmanager kann zurückrollen, große Pakete wiederaufnehmen und (optional) komprimierte Dateien laden; Pakete lassen sich ohne Git-Branch veröffentlichen.
2. Der Kernel wird als signiertes Paket in einen zweiten Startplatz geladen; ein Kernel, der nicht hochkommt, wird ohne Zutun durch den vorherigen ersetzt.
3. Mehrere native Programme laufen gleichzeitig, jedes mit der Identität und den Dateirechten des angemeldeten Kontos.
4. Desktop und eingebaute Apps laufen als signierte Pakete im Ring 3, jede App als eigener Prozess (E6); Textshell, Anmeldung und Recovery bleiben
   im Kernel.
5. Von Stufe 2 nur, was ohne neue Hardwareschnittstellen für Ring 3 geht.

**Nicht-Ziele:** Stufe 4 (Mikrokern), Abkehr von Cosmos, Treiber im Ring 3, Verlagerung des IP-Stacks oder der Dateisysteme für Root und `/data`
(Begründung in Phase S), Issues oder PRs in Upstream-Repositories.

## 2. Was die Recherche gegenüber der Ideensammlung geändert hat

Die Ideensammlung wurde auf `315d08395` geschrieben. Geprüft auf `858507cc2`; Zeilennummern können sich bis zum Merge verschieben.

| Punkt | Ideensammlung | Stand im Code | Folge für den Plan |
| --- | --- | --- | --- |
| Platzprüfung | fehlt | `PackageService2.CheckSpace` (`PackageService2.cs:578`) schätzt vorab; ohne `freeBytes`-Delegat entfällt sie | P2 schrumpft auf Wiederaufnahme und Katalog; Platzprüfung nur nachschärfen |
| Format 1 | 128 MiB nur Format 1 | Format 1 (Wasm) wird nicht mehr installiert oder gestartet, nur noch gelesen und entfernt (`PackageManifest.cs:21` trägt weiter die 128 MiB); Format 2: 1 GiB je Paket | keine Arbeit für Format 1 |
| Manifest | „neues optionales Feld“ | Parser ist strikt (feste Reihenfolge, unbekannte Schlüssel ungültig, Kopf `zehos-package 2`, `PackageManifest2.cs:86`); beim Lesen sperrt **jede** Formatabweichung den ganzen Bestand (`docs/PACKAGE_FORMAT.md`, „Lesen“) | jedes neue Feld bricht alte Kernel; Formatänderungen bündeln (P0, P0b); Format-3-Pakete dürfen nicht aktiv sein, solange ein Rückfall auf einen Kernel ohne Format 3 möglich ist (Regel in P0, Kante zu K) |
| `pkg` in Recovery | „aus Textshell und Recovery erreichbar“ | Recovery-, Sicherheits-Recovery- und Installer-Bau setzen `ZehOSPackages=false` (`ProjektZeh.csproj:44`) | eigener Block P4c, mit Entscheidung |
| Limine-Startzähler | offen | Limine 10.8.5 (`scripts/build-cosmos.sh:51`) kennt laut `CONFIG.md` keinen Zähler, schreibt nichts und verzweigt nicht bedingt | Rückfall braucht einen Vorschalt-Loader oder UEFI `BootNext`; Prototyp N4 entscheidet |
| Cosmos-Patch | `user-cr3` aus fremdem Fork | Cosmos kommt aus dem Branch `cosmos` dieses Repositorys (Pin `deploy/cosmos/COMMIT`, Version `3.0.97-zehos.6-smp.23`); Ring 3 braucht mehrere Patches | Patchbedarf ist je Block als Freigabepunkt markiert |
| Dateizugriff | `AuthorizeProcessRoot` prüft Rechte | prüft nur einmal beim Start gegen die Sitzung; danach schreibt der Prozess ungeprüft; alle Prozesse haben UID 1000 (`ElfLoader.cs:22`), `setuid` fehlt | L2 ist ein eigener Block mit Sicherheitsgewicht |
| IPC | „memfd und `SCM_RIGHTS` zwischen Prozessen“ | Unix-Sockets, `SCM_RIGHTS`, memfd und PIDs gelten **je Lauf**; zwischen zwei Läufen gibt es nichts | Empfehlung: der Kernel vermittelt Fenster und Dienste, kein IPC zwischen Läufen (E5) |
| Desktop-Kopplung | 50 bis 70 Operationen | grob 90 bis 120 benutzte Operationen; nur `INetworkService` und `IStorageService` sind Schnittstellen; `UiJob` reicht Closures an Kernel-Worker | Zwischenschritt D1 (Fassaden im Kernel) vor dem Umzug |
| UI-Quellen | „als Quelle einbinden“ | `UI/` und `Apps/` sind frei von Cosmos; in `Graphics/` hängen nur `DisplayService.cs` und `CosmosGermanFont.cs` an Cosmos | günstig für N2 und D0 |
| C# im Builder | nicht vorhanden | `deploy/native-builder/Containerfile` hat kein .NET; `experiments/Wasm.CSharpProbe` ist Wasm, kein NativeAOT | .NET SDK im Builder ist eine neue Abhängigkeit (E8) |
| Stufe 2 | Treiber „unsicher“ | für Ring 3 gibt es weder IO-Ports noch MMIO, IRQ-Weiterleitung, DMA oder IOMMU; IP-Stack, FAT, ext2 und fast alle Treiber liegen in Cosmos | nur Audio und Hilfsdienste sind planbar |
| Größte Datei | Kandidat über 100 MB | `ladybird/0.0.0-r2/.../WebContent` hat rund 104,7 MB und liegt schon im Branch `packages` | P1 ist nicht mehr hypothetisch |

Bekannte Uneinheitlichkeit in der Doku (nicht Teil dieses Plans): `docs/LINUX_ABI.md:200` nennt den Pin `story/ladybird-cosmos`,
`deploy/cosmos/README.md` den Branch `cosmos`; zu `clone3` widersprechen sich zwei Stellen derselben Datei.

## 3. Abhängigkeiten

```
 Start (nach Merge von #1106)
   │
   ├─ N1 C#-Laufzeit ─► N2 C#-Fenster ─► TOR G0 ─► L3-0, L4a, L4b, D0
   ├─ N3 Zweitlauf ─► (Befunde für L1)
   ├─ N4 Rückfall ─► TOR GK ─► K2
   ├─ N5 Dekompressor ─► P3
   │
   ├─ P0 Formatfahrplan ─► P0b Parser Format 3 ─► K3, P3, L2c, L3a, L4d, S2
   ├─ P4a Rollback ─► P4b pkg rollback ─► P4c Recovery
   │        ├─► P2d Platzprüfung
   │        └─► P2b Wiederaufnahme ─► P3 Komprimierung          (P2b braucht auch P2a)
   ├─ P5 Paketcode ohne Lauf ─► P4c, K3 (Recovery), D6 (Installer)
   ├─ P1 Upload ohne Git, P2a HTTP Range, P2c Katalog            (ohne Vorgänger)
   │
   ├─ K1 Startplätze ─► K2 Rückfall ─► K4 Kaputt-Tests
   │               └─► K3 Kernelpaket
   │
   └─ L0 Zerlegen ─► L1a Laufregister ─► L1b..f, L4c, L5
                              └─► L2a Identität ─► L2b ─► L2c ─► L3b
                                            ├─► L2d
                                            └─► L3a Dienstgerät ─► L3c..f

 TOR G0 ─► L3-0 Entwurf Protokoll ─► D1b..f Fassaden ─┐
                                  └─► L3a             ├─► D3b..f Stubs ─► D4 ─► D5 ─► TOR GD ─► D6
 TOR G0 ─► D0 Bau ─► D2 Desktop-Prozess (braucht L4a, L4b) ───────────────┘
                     L4a, L4b ─► L4d Rolle ─► D4        (D4 braucht außerdem L5 und P4b)
```

Harte Kanten (ohne sie ist der Folgeblock nicht abnehmbar):

| Folgeblock | braucht | Grund |
| --- | --- | --- |
| L3-0, L3, L4a, L4b, alles in D | Tor G0 | Sprache des Desktop-Pakets steht erst nach N1 und N2 fest |
| L1a, L2a | L0 | beide ändern `Runtime/CosmosLinuxRun.cs` (3058 Zeilen, eine statische Klasse) |
| L2a | L1a | beide ändern die Laufverwaltung; die Identität hängt am Laufregister |
| L3a | L3-0, L2a, P0b | Protokoll, Identität des Aufrufers, Fähigkeit im Manifest |
| L3b | L2c | Dateidienste setzen den vollen Dateizugriff voraus |
| L4c | L1a, E5 | Desktop und Apps sind verschiedene Läufe |
| L4d | L4a, L4b, P0b | Rolle wird über eine Fähigkeit im Manifest vergeben |
| L2c, S2, K3, P3 | P0b | alle brauchen neue Manifestfelder; der Parser wird einmal erweitert |
| D1 | L3-0 | Fassaden und Dienstgerät teilen das Auftragsmodell |
| D2 | D0, L4a, L4b | Desktop-Prozess braucht Bau, Bildfläche und Eingabe |
| D3 | D1 und L3 je Gruppe | Stub ersetzt die Fassade aus D1 durch Aufrufe über L3 |
| D1d (Updates) | K3, falls K3 läuft | K3 ändert `UpdateController` und die Updateseite; die Fassade entsteht danach |
| erste Aktivierung eines Format-3-Pakets | P0b im Feld und kein Startplatz mit älterem Kernel | sonst sperrt ein Kernel-Rückfall den ganzen Paketbestand |
| D4 | D2, D3, L4d, L5, P4b (Tor GP) | ein kaputtes Desktop-Paket muss aus der Textshell zurückrollbar sein |
| D6 | Tor GD, P5, P2d, E15 | Installer muss den Paketbestand vorbefüllen; Platzprüfung muss stehen |
| P2b | P2a, P4a | Range im HTTP-Client; `PackageStore2.Stage` wird von P4a zuerst umgebaut |
| P2d | P4a | Platzprüfung muss behaltene Rollback-Stände mitzählen |
| P3 | P0b, P2b, N5 | Format, Stage und Bibliothekswahl |
| P4c | P4b, P5, E10 | Recovery-Bau hat heute keinen Paketcode |
| K2 | Tor GK (N4), K1 | Variante des Rückfalls; Startplätze müssen existieren |
| K3 | P0b, K1, E2; für Recovery P5 | Pakettyp `kernel`; Ziel ist der inaktive Startplatz |
| K4 | K2 | prüft den Rückfall |
| S1 | L1, L5, E16 | Mischer und Programme sind verschiedene Läufe |
| S2 | L5, L1, P0b | Dienststart und Kennzeichen im Manifest |
| S3 | L2, L1 | Programme mit Benutzerrechten |

Weiche Kanten: K3 nutzt P4a als Muster, nicht als Code. L1 profitiert von den Befunden aus N3, kann aber ohne sie beginnen. N3 ist mit dem Programm
aus N2 aussagekräftiger, braucht es aber nicht.

## 4. Was parallel geht

Parallel heißt hier: **keine gemeinsamen Dateien** und keine harte Kante. Sieben Stränge laufen nebeneinander, sobald #1106 gemergt ist:

| Strang | Blöcke in Reihenfolge |
| --- | --- |
| Nachweise | N1 → N2; N3; N4; N5 (untereinander parallel) |
| Paketbestand | P4a → P4b → P4c; nach P4a auch P2d und P2b → P3 |
| Paketformat und -quelle | P0 → P0b; P2a; P2c; P5 (untereinander parallel) |
| Server | P1 |
| Kernelupdate | K1 → K2 → K4; K3 nach K1 und P0b |
| Laufschicht | L0 → L1a → (L1b..f ∥ L2a → L2b → L2c) → L5; nach G0: L3-0 → L3a → L3b..f; L4a ∥ L4b → L4d; L4c |
| Desktop | nach G0: D0 → D2; L3-0 → D1a → D1b..f → D3b..f; dann D4 → D5 → D6 |

Engstellen über Phasen hinweg. In diesen Dateien arbeitet immer nur ein Block; die Reihenfolge ist die Spalte „nacheinander“:

| Datei | Blöcke | nacheinander |
| --- | --- | --- |
| `Runtime/CosmosLinuxRun.cs` (nach L0: Laufverwaltung) | L0, L1a, L2a, L4d, L5 | in dieser Reihenfolge; vor L0 mit der laufenden Ladybird-Arbeit abstimmen |
| `Kernel.cs` | P2d, P4c, P5, K2 (Markierung „gut gestartet“), L1b, L1d (Startmenü-Einträge, Z. 320), L3a, L5 | kleine Eingriffe, aber dieselbe Datei: je Welle ein Besitzer, der die Reihenfolge festlegt |
| `Packages/PackageManifest2.cs` | nur P0b | alle anderen Blöcke benutzen die Felder, ändern den Parser nicht |
| `Packages/PackageStore2.cs` | P4a → P2b → P3 | fest |
| `Packages/PackageService2.cs` | P4a → P2d → P2b | fest |
| `Runtime/InteractiveSession.cs` | L4b → L4d → L5 → D4 | fest |
| `Update/UpdateService.cs` | K1 → K3 | K2 berührt nur die Markierung |
| `Graphics/Desktop.cs` | nur D1f, danach D2 | L1d ändert das Startmenü in `Kernel.cs`, nicht hier |
| `Apps/Settings/SettingsServices.cs` | D1c, D1d, D1f | ein Besitzer |
| `ProjektZeh.csproj` | P5, P4c, D6 | fest |
| `docs/PACKAGE_FORMAT.md`, `docs/LINUX_ABI.md`, `docs/PAKETE_ERSTELLEN.md` | viele | jeder Block nur in seinem eigenen Abschnitt |

Wellen, aus den harten Kanten abgeleitet (je Welle alles gleichzeitig möglich, sofern die Engstellen oben beachtet werden):

| Welle | Blöcke | Endet mit |
| --- | --- | --- |
| 1 | N1, N3, N4, N5, P0, P1, P2a, P2c, P4a, P5, K1, L0 | Tor GK (aus N4) |
| 2 | N2, P0b, P4b, P2b, P2d, K2, L1a | Tore G0 (aus N2) und GP (aus P4b) |
| 3 | P4c, P3, K3, K4, L1b..f, L2a, L4c, L5; nach G0: L3-0, L4a, L4b, D0 | Paketmanager und Stufe 3 fertig |
| 4 | L2b, L2d, L3a, L4d, D1a → D1b..f, D2 | Desktop-Paket zeichnet im Gast |
| 5 | L2c, L3c..f, danach je Gruppe D3c..f (derselbe Bearbeiter: erst Server, dann Stub) | – |
| 6 | L3b, D3b | alle Dienstgruppen über die Grenze |
| 7 | D4 | Start und Rückfall |
| 8 | D5 | Tor GD |
| 9 | D6; S2, S3 (S1 nur nach E16) | Desktop nicht mehr im Kernel |

Die Tabelle zeigt, was sich logisch nicht stört. Wie viele Blöcke tatsächlich gleichzeitig laufen, begrenzen Bau- und Gastplätze der Rechner.

**Kritischer Pfad:** L0 → L1a → L2a → L3a → L3-Gruppen mit D3 → D4 → D5 → D6. Der längste Teil liegt im Kernel (L), nicht in den Nachweisen. N1 und N2
müssen nur fertig sein, bevor Welle 3 die Blöcke hinter G0 anfängt; deshalb beginnen L0 und N1 am selben Tag. Alles in P und K liegt neben dem
kritischen Pfad und kann vorher fertig sein.

## 5. Tore

| Tor | Nach | Frage | Ja | Nein |
| --- | --- | --- | --- | --- |
| G0 | N1, N2 | Läuft C# (NativeAOT `linux-musl-x64`) stabil auf der ZehOS-ABI, mit Fenster, GC und Threads, in vertretbarer Größe und Startzeit? | D und L3/L4 starten wie geplant | Peter entscheidet: Lücken der ABI schließen (neuer Block in L), Desktop in C oder Rust neu schreiben (laut Ideensammlung 100 bis 200 PT zusätzlich) oder Stufe 1 beim Desktop stoppen. L1 und L2 behalten ihren Wert in jedem Fall |
| GK | N4 | Welche Rückfallvariante trägt auf QEMU (OVMF) und VMware? | K2 mit der gewählten Variante | bleibt nur der manuelle Menüeintrag; K1 und K3 lohnen trotzdem |
| GP | P4b | Rollt ein absichtlich kaputtes Paket im Gast aus der Textshell zurück? | D4 darf sich darauf stützen | D4 und damit D6 bleiben gesperrt |
| GD | D5 | Trägt der Desktop als Paket in QEMU und VMware, mit Rückfall in die Textshell **und mit einem benutzbaren Terminal** (E17)? | D6 | Desktop bleibt zusätzlich im Kernel |

L1 und L2 warten **nicht** auf G0: Mehrere Programme gleichzeitig und Dateirechte je Prozess nützen auch ohne Desktop-Umzug (heute meldet der zweite
Start „Es laeuft schon ein Programm“).

## 6. Entscheidungen

### Entschieden (Peter, Terminal, 9.12.2026)

| Nr. | Frage | Entscheidung | Folge |
| --- | --- | --- | --- |
| E1 | Rückfall auf den alten Kernel | kleines eigenes UEFI-Programm vor Limine | N4 prüft diese Variante zuerst; zeigt N4, dass sie nicht trägt, geht die Frage zurück an Peter |
| E3 | Veröffentlichung | Branch `packages` bleibt für Manifeste und Katalog (mit Review); große Dateien gehen direkt auf den Server | P1 baut den Upload nur für Inhaltsdateien und GPL-Quellen; Hosting und Zugang klärt P1 mit Peter und Lars |
| E7 | Anmeldung, Kennworteingabe, Sperrbildschirm | bleiben im Kernel | Desktop startet erst nach der Anmeldung mit der Identität des Kontos |
| E8 | .NET SDK im Native-Builder | ja, Version aus `global.json` | D0; für N1 genügt ein lokaler Bau |
| E9 | Übergang | Desktop bleibt zusätzlich im Kernel bis Tor GD | D4, D6 |
| E10 | `pkg rollback` im Recovery-Bau | ja, Bestand ohne Netz und ohne Lauf | P5, P4c |
| E11 | Stufe 2 über Hilfsdienste hinaus | nein | S4 bis S6 bleiben zurückgestellt |
| E12 | Formatänderungen | einmal `zehos-package 3` mit allem | P0, P0b |
| E13 | Voller Dateizugriff | eigene Fähigkeit, nur für Pakete des Herausgebers, Prüfung je Zugriff | L2c |
| E14 | Zweiter Lauf im Nachweis | Wegwerf-Versuch, nur die Befundliste zählt | N3 |
| E15 | Desktop-Paket im Installer | ja, als Option bei der Installation | D6; Lesart „wählbar im Installer“, bei D6 mit Peter bestätigen |
| E16 | Audio-Mischer als Prozess | zurückgestellt | S1 ruht |
| E17 | Terminal im Paket-Desktop | Kernelshell über die Dienstschnittstelle ist Pflicht für Tor GD; natives Terminal (S3) zusätzlich | L3e, D3e |
| E6 | Prozesse | **ein Prozess je App** (gegen die Empfehlung „ein Prozess“) | siehe Phase D, Abschnitt „Folgen von E6“; N1 misst Speicher und Threads je Prozess |
| E2 | Schlüssel für Kernelpakete | der bisherige Kernelupdate-Schlüssel, getrennt vom Paketschlüssel | K3 |
| E4 | Systemdienste | Gerät mit Nachrichten und Versionsfeld, keine neuen Syscalls | L3-0, L3a |
| E5 | Fenster fremder Programme | zuerst vermittelt der Kernel (A); das Protokoll zwischen Prozessen (B) ist das spätere Ziel | L1f ohne IPC zwischen Läufen, L4c; L4c so schneiden, dass die Vermittlung ersetzbar bleibt; B bekommt nach Stufe 1 einen eigenen Plan |
| – | Zerlegung von `CosmosLinuxRun.cs` gegenüber Ladybird | erst offene Ladybird-Branches mergen, dann L0 | L0 braucht einen Termin vom Lead der Ladybird-Arbeit |

### Noch offen

Keine Entscheidung blockiert mehr einen Block. Zu bestätigen bleibt nur die Lesart von E15 („im Installer wählbar“ statt „immer dabei“), spätestens
bei D6. Tor GK kann E1 noch einmal öffnen.

Begründung zu E5: B ist der Aufbau von Wayland und hält den Kernel auf Dauer kleiner. Es braucht aber IPC zwischen Läufen (Sockets, Dateiübergabe und geteilten
Speicher über Laufgrenzen, samt Regeln, wer mit wem reden darf), und alle vorhandenen Pakete (SDL3, Ladybird, Doom, `libzehos`) müssten auf das
neue Protokoll oder eine Übersetzungsschicht umziehen. A ist nicht langsamer, wenn der Kernel die Bildpuffer in den Compositor abbildet statt
kopiert. A verbaut B nicht: Die Vermittlung in L4c lässt sich später durch ein Protokoll zwischen Prozessen ersetzen, ohne dass D2 neu geschrieben
wird. Mit E6 (ein Prozess je App) wird jede eingebaute App ein gewöhnliches natives Programm an `/dev/zehos`; das passt ohne Zusatzarbeit zu A.

## 7. Freigabepunkte

Diese Punkte halten einen Block an, egal was der Graph sagt:

| Punkt | Betrifft | Regel |
| --- | --- | --- |
| Cosmos-Patch oder Pin | voraussichtlich L4a (Bildpuffer abbilden), möglich L1c (Threadregister, Reserve), K2 bei `BootNext` (Runtime Services) | nur mit Freigabe; neuer Commit, neue Version im Branch `cosmos` |
| Merge nach `packages` | P1 (Umstellung), P3 (erste komprimierte Pakete), K3 (erstes Kernelpaket), D6 (Desktop-Paket) | veröffentlicht sofort, nur auf ausdrücklichen Auftrag |
| Schlüssel | K3 (E2), P1 (E3) | private Schlüssel nie im Repository, in Logs oder auf dem Server |
| Neue Abhängigkeit | N1/D0 (.NET SDK im Builder), N5/P3 (Komprimierungsbibliothek), N4/K2 (Monocypher, falls der Loader selbst prüft) | Lizenz und Kompatibilität aus Primärquellen, Wahl begründen |
| Paketvertrag | L2, L3, L4, P0b, P3 | `docs/PAKETE_ERSTELLEN.md`, `docs/PACKAGE_FORMAT.md` und `docs/LINUX_ABI.md` im selben PR nachziehen |

## 8. Aufwand

Die Zahlen sind die Schätzungen der Ideensammlung (Personentage eines erfahrenen Entwicklers, hohe Unsicherheit), mit Korrekturen aus Abschnitt 2.
Eigene Messungen gibt es nicht.

| Phase | Ideensammlung | Anmerkung |
| --- | --- | --- |
| N | 3 bis 8 | N3 bis N5 kommen hinzu, je 1 bis 3 |
| P | 21 bis 43 | P2 eher am unteren Rand (Platzprüfung vorhanden); P0, P0b, P4c und P5 kommen hinzu |
| K | 30 bis 60 | hängt an E1; das Vorschalt-Programm ist kleiner als ein Loader, der den Kernel selbst lädt |
| L und D zusammen | 125 bis 235 | L0 und D1 sind zusätzliche Vorarbeit; E5 (Kernel vermittelt) spart das Protokoll zwischen Prozessen; die Dienstschnittstelle ist größer als angenommen |
| S | 215 bis 480 | geplant sind nur S1 bis S3 (laut Ideensammlung 15 bis 30) |

## 9. Überschneidung mit laufender Arbeit

Offene PRs außer #1106 gibt es nicht (Stand 9.12.).

| Arbeit | Berührt | Kollidiert mit |
| --- | --- | --- |
| #1106 Bedienbarkeit (offen, Draft) | `Graphics/Desktop*.cs`, `Apps/Packages/PackageManagerApp.cs`, `Packages/PackageOperations.cs`, Anmeldung | D1, D2, P4b; deshalb beginnt alles erst nach dem Merge |
| Plan Anmeldebildschirm (8.12.) | `LoginScreen`, `InteractiveSession`, `AccountService` | E7, L3c, D4 |
| Ladybird (aktiv: `fix/lb-1039-newtab` vom 9.12., `task/lb-*` vom 6. und 7.12.) | `Processes/`, `Runtime/CosmosLinuxRun.cs`, `LinuxRunLimits` | L0, L1: die Zerlegung in L0 kollidiert mit jedem offenen Ladybird-Branch; Zeitpunkt mit dem Lead der Ladybird-Arbeit abstimmen |
| Multicore / Cosmos smp.24 | Cosmos-Pin, Threads, Signale | L1c, N1 (Speicherbarriere über `mprotect` braucht korrektes TLB-Shootdown auf allen Kernen) |
| Audio (erledigt) | `Audio/`, `LinuxDspDevice`, `CosmosLinuxRun.Audio` | L1e, S1 |

## 10. Regeln für jede Umsetzung

Es gilt `AGENTS.md`; für diesen Plan besonders: Kernel- und Bootänderungen brauchen nativen Bau, Recovery-Bau und Gastlauf in QEMU und VMware,
Schreibtests nur auf Kopien des Datenimages; jeder Block bekommt ein unabhängiges Review vor dem PR; veröffentlichte Paketversionen sind
unveränderlich; keine Issues oder PRs in Cosmos oder anderen Upstream-Repositories.

## 11. Nicht geprüft

- Nichts wurde gebaut oder im Gast gestartet; alle Aussagen zum Verhalten stammen aus Code und Doku.
- Die Syscalls des .NET-GC (`gc/unix/gcenv.unix.cpp`) und die cgroup-Abfragen der Laufzeit wurden nicht gelesen; N1 klärt das im Gast.
- Dass Limine nichts schreibt, ist aus dem Fehlen in `CONFIG.md` geschlossen, nicht aus dem Quelltext belegt.
- UEFI `BootNext` wurde nicht an der Spezifikation geprüft (Seite nicht abrufbar).
- Größe der ESP bestehender MBR-Installationen und ob zwei Kernel plus Sicherung hineinpassen (klärt K1).
- Die Zahl der Dienstoperationen ist per `grep` geschätzt; die genaue Liste entsteht in L3-0.
- Ob Limine eine andere Konfigurationsdatei oder einen Eintrag von einem vorgeschalteten Programm übernimmt (klärt N4).
- Secure Boot wurde nicht betrachtet; heute startet ZehOS ohne.
- Die Patchliste im Branch `cosmos` (`PATCHES.md`) wurde nicht gelesen.
- Binärgrößen von NativeAOT auf musl sind nicht gemessen.
