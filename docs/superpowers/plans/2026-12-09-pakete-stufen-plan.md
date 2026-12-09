# Pakete, Stufen 0 bis 3 und Paketmanager: Umsetzungsplan (Übersicht)

Stand 9. Dezember 2026. Auftrag Peter (Terminal, 9.12.): aus der Ideensammlung
[`specs/2026-12-09-pakete-stufen-ueberblick.md`](../specs/2026-12-09-pakete-stufen-ueberblick.md) einen Umsetzungsplan ableiten, der die Arbeit in
Phasen gliedert und zeigt, was parallel und was nacheinander laufen muss. **Status: Planentwurf, nichts davon ist zur Umsetzung beauftragt.**

**Codebasis:** PR #1106 (`feature/bedienbarkeit` @ `858507cc2`), im Plan als gemergt vorausgesetzt (Entscheidung Peter, 9.12.). Arbeitsbranches gehen
nach dem Merge von `master` ab. Gelesen wurde nur; nichts wurde gebaut oder im Gast ausgeführt.

**Feinheit:** Die Phasendateien enthalten **Blöcke**, noch keine fertigen Arbeitspakete. Jeder Block nennt Ziel, berührte Bereiche, Voraussetzungen,
Ergebnis und eine Abnahmeskizze. Signaturen, Testnamen und Branchnamen fehlen absichtlich; sie entstehen, wenn ein Block beauftragt wird.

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
4. Desktop und eingebaute Apps laufen als ein signiertes Paket im Ring 3; Textshell, Anmeldung und Recovery bleiben im Kernel.
5. Von Stufe 2 nur, was ohne neue Hardwareschnittstellen für Ring 3 geht.

**Nicht-Ziele:** Stufe 4 (Mikrokern), Abkehr von Cosmos, Treiber im Ring 3, Verlagerung des IP-Stacks oder der Dateisysteme für Root und `/data`
(Begründung in Phase S), Issues oder PRs in Upstream-Repositories.

## 2. Was die Recherche gegenüber der Ideensammlung geändert hat

Die Ideensammlung wurde auf `315d08395` geschrieben. Geprüft auf `858507cc2`; Zeilennummern können sich bis zum Merge verschieben.

| Punkt | Ideensammlung | Stand im Code | Folge für den Plan |
| --- | --- | --- | --- |
| Platzprüfung | fehlt | `PackageService2.CheckSpace` (`PackageService2.cs:578`) schätzt vorab; ohne `freeBytes`-Delegat entfällt sie | P2 schrumpft auf Wiederaufnahme und Katalog; Platzprüfung nur nachschärfen |
| Format 1 | 128 MiB nur Format 1 | Format 1 (Wasm) ist entfernt; 128 MiB gilt nur für den Linux-Interpreter; Format 2: 1 GiB je Paket | keine Arbeit für Format 1 |
| Manifest | „neues optionales Feld“ | Parser ist strikt (feste Reihenfolge, unbekannte Schlüssel ungültig, Kopf `zehos-package 2`, `PackageManifest2.cs:86`) | jedes neue Feld bricht alte Kernel; Formatänderungen bündeln (Block P0) |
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
                 ┌────────────── N1 C#-Laufzeit ──┐
                 │               N2 C#-Fenster ───┼──► TOR G0 (trägt C#?) ──► L3, L4, D1..D6
 Start ──────────┤               N3 Zweitlauf ────┼──► L1 (Befunde)
 (nach Merge     │               N4 Rückfall ─────┼──► TOR GK (Loader-Variante) ──► K2
  von #1106)     │               N5 Komprimierung ┴──► P3
                 │
                 ├── P4a Rollback im Bestand ──► P4b pkg rollback ──► P4c Recovery   (P4a ──► P2d Platzprüfung)
                 │         │                          │
                 │         └──► P2b Wiederaufnahme ──► P3 Komprimierung
                 ├── P0 Formatfahrplan ──► P3, K3
                 ├── P1 Upload ohne Git (unabhängig)
                 ├── P2a HTTP Range ──► P2b
                 ├── P2c Katalog (unabhängig)
                 │
                 ├── K1 Startplätze A/B ──► K2 Rückfall ──► K4 Kaputt-Tests
                 │                     └──► K3 Kernelpaket (braucht P0, P4a als Muster)
                 │
                 └── L0 CosmosLinuxRun zerlegen ──► L1 mehrere Läufe ──► L4c, L5, S1
                                                └──► L2 Rechte je Prozess ──► L3, D3, S3

 TOR G0 ──► D0 Bau ∥ D1 Fassaden ──► D3 Stubs ──► D4 Start/Rückfall ──► D5 Prüfung ──► D6 Umschalten
            L3a Dienstgerät ──► L3b..f ──┘      (D4 braucht P4b und L5)
            L4a/b Bild, Eingabe ──► D2 Desktop-Prozess ──┘
```

Harte Kanten (ohne sie ist der Folgeblock nicht abnehmbar):

| Folgeblock | braucht | Grund |
| --- | --- | --- |
| alles in D, L3, L4 | Tor G0 | Sprache des Desktop-Pakets steht erst nach N1 und N2 fest |
| L1, L2, L3 | L0 | alle drei ändern `Runtime/CosmosLinuxRun.cs` (3058 Zeilen, eine statische Klasse) |
| L3 (Dienste) | L2a | Rechteprüfung der Dienstaufrufe braucht die Identität des Prozesses |
| L4c (fremde Fenster) | L1 | Desktop und Apps sind verschiedene Läufe |
| D2 | L4a, L4b | Desktop-Prozess braucht Bildfläche und Eingabe |
| D3 | D1 und L3 je Gruppe | Stub ersetzt die Fassade aus D1 durch Aufrufe über L3 |
| D4 | P4b, L5 | ein kaputtes Desktop-Paket muss aus der Textshell zurückrollbar sein |
| D6 | Tor GD (aus D5), E15 | Desktop erst aus dem Kernel entfernen, wenn der Gastlauf als Paket trägt |
| P2b | P2a, P4a | Range im HTTP-Client; `PackageStore2.Stage` wird von P4a zuerst umgebaut |
| P2d | P4a | Platzprüfung muss behaltene Rollback-Stände mitzählen |
| P3 | P0, P2b, N5 | Format, Stage und Bibliothekswahl |
| K2 | Tor GK (N4), K1 | Variante des Rückfalls; Startplätze müssen existieren |
| K3 | P0, K1 | Pakettyp `kernel`; Ziel ist der inaktive Startplatz |
| K4 | K2 | prüft den Rückfall |
| S1 | L1 | Mischer und Programme sind verschiedene Läufe |
| S3 | L2, L5 | Programme mit Benutzerrechten, Dienststart |

Weiche Kanten: K3 nutzt P4a als Muster, nicht als Code. L1 profitiert von den Befunden aus N3, kann aber ohne sie beginnen.

## 4. Was parallel geht

Parallel heißt hier: **keine gemeinsamen Dateien** und keine harte Kante. Fünf Stränge laufen nebeneinander, sobald #1106 gemergt ist:

| Strang | Blöcke in Reihenfolge | Engstellen (ein Bearbeiter zur Zeit) |
| --- | --- | --- |
| Nachweise | N1 → N2; N3; N4; N5 (untereinander parallel) | keine, alles unter `experiments/` und auf Wegwerfbranches |
| Paketbestand | P4a → P4b → P4c; nach P4a auch P2d und P2b → P3 | `Packages/PackageStore2.cs`, `PackageService2.cs`, `Shell/PackageShellCommands.cs` |
| Paketquelle | P2a; P2c; P0 (untereinander parallel) | `Network/CosmosNetworkService.cs` (P2a), `PackageCatalog2.cs` (P2c), `PackageManifest2.cs` (P0, ein Besitzer) |
| Server | P1 | `deploy/package-repo/` |
| Kernelupdate | K1 → K2 → K4; K3 nach K1 und P0 | `Installer/*InstallJob.cs`, `Update/*` |
| Laufschicht | L0 → (L1 ∥ L2) → nach G0: L3a → L3b..f; L4a ∥ L4b → L4c, L4d; L5 | `Runtime/CosmosLinuxRun.cs` bis L0 fertig ist; `Kernel.cs` |
| Desktop | nach G0: D0 ∥ D1b..f → D2, D3b..f → D4 → D5 → D6 | `Graphics/Desktop.cs`, `Apps/Settings/SettingsServices.cs` |

Wellen (Vorschlag, je Welle alles gleichzeitig möglich):

| Welle | Blöcke | Endet mit |
| --- | --- | --- |
| 1 | N1, N3, N4, N5, P0, P1, P2a, P2c, P4a, K1, L0 | Tor GK (aus N4) |
| 2 | N2, P4b, P2b, K2, K3, L1a, L2a | Tor G0 (aus N1, N2) |
| 3 | P4c, P2d, K4, L1b..f, L2b..d, L3a, L4a, L4b, D0, D1b..f | Stufe 3 und Paketmanager (1), (2), (4) fertig |
| 4 | L3b..f mit D3b..f (je Gruppe erst Server, dann Stub, derselbe Bearbeiter), L4c, L4d, L5, D2, P3 | Desktop-Paket startet im Gast |
| 5 | D4, D5 | Abnahme Stufe 1 mit Rückfall |
| 6 | D6, S1 bis S3 | Desktop nicht mehr im Kernel |

Die Tabelle zeigt, was sich logisch nicht stört. Wie viele Blöcke tatsächlich gleichzeitig laufen, begrenzen Bau- und Gastplätze der Rechner.
Kritischer Pfad: N1 → N2 → G0 → L3a/L4 → D2/D3 → D4 → D5 → D6. Alles in P und K liegt daneben und kann vorher fertig sein.

## 5. Tore

| Tor | Nach | Frage | Ja | Nein |
| --- | --- | --- | --- | --- |
| G0 | N1, N2 | Läuft C# (NativeAOT `linux-musl-x64`) stabil auf der ZehOS-ABI, mit Fenster, GC und Threads, in vertretbarer Größe und Startzeit? | D und L3/L4 starten wie geplant | Peter entscheidet: Lücken der ABI schließen (neuer Block in L), Desktop in C oder Rust neu schreiben (laut Ideensammlung 100 bis 200 PT zusätzlich) oder Stufe 1 beim Desktop stoppen. L1 und L2 behalten ihren Wert in jedem Fall |
| GK | N4 | Welche Rückfallvariante trägt auf QEMU (OVMF) und VMware? | K2 mit der gewählten Variante | bleibt nur der manuelle Menüeintrag; K1 und K3 lohnen trotzdem |
| GP | P4b | Rollt ein absichtlich kaputtes Paket im Gast aus der Textshell zurück? | D4 darf sich darauf stützen | D6 (Umschalten) bleibt gesperrt |
| GD | D5 | Trägt der Desktop als Paket in QEMU und VMware, mit Rückfall in die Textshell? | D6 | Desktop bleibt zusätzlich im Kernel |

L1 und L2 warten **nicht** auf G0: Mehrere Programme gleichzeitig und Dateirechte je Prozess nützen auch ohne Desktop-Umzug (heute meldet der zweite
Start „Es laeuft schon ein Programm“).

## 6. Offene Entscheidungen

Empfehlungen stammen aus der Recherche; entschieden ist nichts. „Blockiert“ nennt den ersten Block, der ohne Antwort nicht beginnen kann.

| Nr. | Frage | Empfehlung | Entscheidet | Blockiert |
| --- | --- | --- | --- | --- |
| E1 | Rückfall: kleines eigenes UEFI-Programm vor Limine, UEFI `BootNext` oder nur Menü? | Vorschalt-Programm (zählt auf der ESP, startet dann Limine); `BootNext` nur, wenn N4 zeigt, dass der Kernel Runtime-Variablen setzen kann | Peter nach N4 | K2 |
| E2 | Schlüssel für Kernelpakete: Paketschlüssel oder Updateschlüssel? | Updateschlüssel behalten und getrennt lassen; ein kompromittierter Paketschlüssel darf den Kernel nicht ersetzen | Peter | K3 |
| E3 | Hosting und Upload-Zugang des Paketservers; wer darf hochladen, wo liegen GPL-Quellen? | Upload nur von Projektbenutzern, signiert wird weiter außerhalb des Servers | Peter, Lars | P1 |
| E4 | Systemdienste: Gerät, Unix-Socket oder Syscalls? | Gerät mit Nachrichten (der Kernel ist der Server; Unix-Namen gelten nur je Lauf) | Peter | L3a |
| E5 | Fenster fremder Programme: Kernel vermittelt oder Protokoll zwischen Prozessen? | Kernel vermittelt; vorhandene Pakete sprechen unverändert `/dev/zehos` | Peter | L4c |
| E6 | Ein Desktop-Prozess mit allen eingebauten Apps oder ein Prozess je App? | ein Prozess; später einzelne Apps (Pong, Einführung) als Probe herauslösen | Peter | D0 |
| E7 | Bleiben Anmeldung, Kennworteingabe und Sperrbildschirm im Kernel? | ja; der Desktop-Prozess startet erst nach der Anmeldung mit der Identität des Kontos | Peter | L3c, D4 |
| E8 | .NET SDK im Native-Builder (neue Abhängigkeit, Version, Bezugsweg)? | ja, auf die Version aus `global.json` festgelegt | Peter | N1 für CI, D0 |
| E9 | Übergang: Desktop zeitweise doppelt (Kernel und Paket) oder harter Schnitt? | doppelt bis Tor GD, dann D6 | Peter | D4 |
| E10 | `pkg rollback` im Recovery-Bau: Paketdienst dort einschalten (ohne Linux-Lauf) oder nur in der Textshell des Normalbaus? | Bestandsteil ohne Netz und ohne Lauf einschalten | Peter | P4c |
| E11 | Stufe 2 über Audio und Hilfsdienste hinaus? | nein, siehe Phase S | Peter | S4 bis S6 |
| E12 | Alle Formatänderungen in einer Version `zehos-package 3` bündeln? | ja (Typ `kernel` und Komprimierungsfeld zusammen), sonst zwei Brüche für alte Kernel | Peter | P0 |
| E13 | Neue Dateifähigkeit für vollen Zugriff nach Kontorechten: Name, wer darf sie bekommen? | eigene Fähigkeit, nur für Pakete des Herausgebers; Prüfung je Zugriff über `FileAccessControl` | Peter | L2c |
| E14 | N3 als Wegwerf-Versuch oder als erster Teil von L1? | Wegwerf-Versuch; nur die Befundliste zählt | Peter | N3 |
| E15 | Frische Installation ohne Netz: liefert der Installer das Desktop-Paket mit? | ja, sonst startet ein neu installiertes System ohne Desktop | Peter | D6 |
| E16 | Lohnt der Audio-Mischer als Prozess (324 Zeilen im Kernel, braucht neue Kernelgeräte)? | zurückstellen, bis Stufe 1 trägt | Peter | S1 |

## 7. Freigabepunkte

Diese Punkte halten einen Block an, egal was der Graph sagt:

| Punkt | Betrifft | Regel |
| --- | --- | --- |
| Cosmos-Patch oder Pin | voraussichtlich L4a (Bildpuffer abbilden), möglich L1c (Threadregister, Reserve), K2 bei `BootNext` (Runtime Services) | nur mit Freigabe; neuer Commit, neue Version im Branch `cosmos` |
| Merge nach `packages` | P1 (Umstellung), P3 (erste komprimierte Pakete), K3 (erstes Kernelpaket), D6 (Desktop-Paket) | veröffentlicht sofort, nur auf ausdrücklichen Auftrag |
| Schlüssel | K3 (E2), P1 (E3) | private Schlüssel nie im Repository, in Logs oder auf dem Server |
| Neue Abhängigkeit | N1/D0 (.NET SDK im Builder), N5/P3 (Komprimierungsbibliothek), N4/K2 (Monocypher, falls der Loader selbst prüft) | Lizenz und Kompatibilität aus Primärquellen, Wahl begründen |
| Paketvertrag | L2, L3, L4, P0, P3 | `docs/PAKETE_ERSTELLEN.md`, `docs/PACKAGE_FORMAT.md` und `docs/LINUX_ABI.md` im selben PR nachziehen |

## 8. Aufwand

Die Zahlen sind die Schätzungen der Ideensammlung (Personentage eines erfahrenen Entwicklers, hohe Unsicherheit), mit Korrekturen aus Abschnitt 2.
Eigene Messungen gibt es nicht.

| Phase | Ideensammlung | Anmerkung |
| --- | --- | --- |
| N | 3 bis 8 | N3 bis N5 kommen hinzu, je 1 bis 3 |
| P | 21 bis 43 | P2 eher am unteren Rand (Platzprüfung vorhanden); P4c und P0 kommen hinzu |
| K | 30 bis 60 | hängt an E1; das Vorschalt-Programm ist kleiner als ein Loader, der den Kernel selbst lädt |
| L und D zusammen | 125 bis 235 | L0 und D1 sind zusätzliche Vorarbeit; E5 (Kernel vermittelt) spart das Protokoll zwischen Prozessen; die Dienstschnittstelle ist größer als angenommen |
| S | 215 bis 480 | geplant sind nur S1 bis S3 (laut Ideensammlung 15 bis 30) |

## 9. Überschneidung mit laufender Arbeit

Offene PRs außer #1106 gibt es nicht (Stand 9.12.).

| Arbeit | Berührt | Kollidiert mit |
| --- | --- | --- |
| #1106 Bedienbarkeit (offen, Draft) | `Graphics/Desktop*.cs`, `Apps/Packages/PackageManagerApp.cs`, `Packages/PackageOperations.cs`, Anmeldung | D1, D2, P4b; deshalb beginnt alles erst nach dem Merge |
| Plan Anmeldebildschirm (8.12.) | `LoginScreen`, `InteractiveSession`, `AccountService` | E7, L3c, D4 |
| Ladybird (pausiert) | `Processes/`, `Runtime/CosmosLinuxRun.cs`, `LinuxRunLimits` | L0, L1; vor L0 den Stand der `task/lb-*`-Branches klären |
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
- Die Zahl der Dienstoperationen ist per `grep` geschätzt.
- Die Patchliste im Branch `cosmos` (`PATCHES.md`) wurde nicht gelesen.
- Binärgrößen von NativeAOT auf musl sind nicht gemessen.
