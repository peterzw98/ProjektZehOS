# Arbeitspakete Pakete-Stufen, Welle 1 und 2: Übersicht

Gehört zu [Pakete, Stufen 0 bis 3: Übersicht](2026-12-09-pakete-stufen-plan.md). Stand 9. Dezember 2026, Codebasis `origin/master` @
`96ac5bc6e`. Auftrag Peter (Terminal, 9.12.): die Blöcke der Wellen 1 und 2 so beschreiben, dass ein kleines Modell sie ohne eigenes Nachdenken
umsetzen kann. **Nichts davon ist zur Umsetzung beauftragt.**

Zuerst lesen: [Regeln für alle Pakete](2026-12-09-pakete-ap-00-regeln.md).

## Wie belastbar ist welches Paket

| Stufe | Bedeutung |
| --- | --- |
| A | probeweise umgesetzt: Ein kleines Modell (Haiku 5.5) hat das Paket auf `master` nach den Schritten umgesetzt; gelaufen sind **nur** die Testklassen des Pakets (P4a: `PackageStore2Tests`, 33 Tests; K1a: `BootSlotsTests` und `BootOptionsTests`, 30 Tests). Der volle Hosttestlauf, der native Bau und Gastläufe stehen aus. Bei P4a wirkt der neue Marker `initialized2` in jedem Bestand; ob ein Test außerhalb der Klasse davon betroffen ist, zeigt erst der volle Lauf |
| B | Werkzeug geprüft: Das mitgelieferte Skript läuft auf `master` durch und besteht seine Selbstprüfung; der Bau wurde nicht ausgeführt |
| C | wörtlich vorgegeben, **nicht gebaut**: Code und Tests stehen Zeile für Zeile im Paket, sind aber nur aus dem gelesenen Code abgeleitet |
| D | Entwurf: Vertrag, Verhalten und Tests sind festgelegt, der Code nicht Zeile für Zeile; braucht ein mittleres Modell |
| E | Versuchsprotokoll: feste Schritte und Beobachtungstabelle, aber die Befunde müssen gedeutet werden |

Peter hat am 9.12. entschieden, weitere Probeläufe wegzulassen. Pakete der Stufe C können deshalb kleine Fehler enthalten (falscher Name
einer Hilfsmethode, fehlendes `using`); jedes nennt, wann anzuhalten ist.

## Pakete

| Kürzel | Paket | Modell | Stufe | Braucht | Story-Branch |
| --- | --- | --- | --- | --- | --- |
| P4a | [Rollback im Paketbestand](2026-12-09-pakete-ap-p4a-rollback-bestand.md) | mittel | A | – | `feature/paketmanager` |
| P4b | [Befehl `pkg rollback`](2026-12-09-pakete-ap-p4b-pkg-rollback.md) | klein | C | P4a | `feature/paketmanager` |
| P4c | [`pkg rollback` im Recovery-Bau](2026-12-09-pakete-ap-p4c-rollback-recovery.md) (enthält P5) | klein | C | P4b | `feature/paketmanager` |
| P2a | [Teilabruf (HTTP Range)](2026-12-09-pakete-ap-p2a-http-range.md) | klein | C | – | `feature/paketmanager` |
| P2b | [Wiederaufnahme abgebrochener Downloads](2026-12-09-pakete-ap-p2b-wiederaufnahme.md) | mittel | D | P2a, P4a | `feature/paketmanager` |
| P2c | [Kataloggrenzen messen](2026-12-09-pakete-ap-p2c-katalog-messen.md) | klein | C | – | `feature/paketmanager` |
| P2d | [Platzprüfung und früherer Stand](2026-12-09-pakete-ap-p2d-platz-und-frueherer-stand.md) | klein | C | P4a | `feature/paketmanager` |
| P0 | [Festlegung Paketformat 3](../specs/2026-12-09-paketformat-3.md) | – | erledigt (Doku) | – | – |
| P0b | [Parser für Format 3](2026-12-09-pakete-ap-p0b-parser-format-3.md) | mittel | C | – | `feature/paketmanager` |
| P0c | [Schutz beim Rückfall, Werkzeuge Format 3](2026-12-09-pakete-ap-p0c-schutz-rueckfall.md) | mittel (Teil B groß) | C | P0b; Teil B: Entscheidung zur Mitnahme | `feature/paketmanager` |
| P1 | [Große Dateien direkt auf den Server](2026-12-09-pakete-ap-p1-grosse-dateien-server.md) | mittel | D | Hosting und Zugang entschieden (10.12.: HTTPS-Upload mit Clientzertifikat); Einrichtung nur durch Peter oder Lars | `feature/paketmanager` |
| K1a | [Zustand der Startplätze, Slot-Option, Bootkonfiguration](2026-12-09-pakete-ap-k1a-startplatz-zustand.md) | klein | A | – | `feature/kernel-ab` |
| K1b | [Update schreibt in den inaktiven Startplatz](2026-12-09-pakete-ap-k1b-update-in-startplatz.md) | mittel | C | K1a | `feature/kernel-ab` |
| K1c | [Installer legt beide Startplätze an](2026-12-09-pakete-ap-k1c-installer-startplaetze.md) | mittel | C (Teil B: D) | K1a, K1b | `feature/kernel-ab` |
| K3 | [Kernel als Paket aus dem Katalog](2026-12-09-pakete-ap-k3-kernelpaket.md) | mittel | D | K1b, P0b | `feature/kernel-ab` |
| L0 | [`CosmosLinuxRun.cs` zerlegen](2026-12-09-pakete-ap-l0-linuxrun-zerlegen.md) mit [Skript](2026-12-09-pakete-ap-l0-split_linuxrun.py) | klein | B | kein offener Branch an der Datei | `feature/laufschicht` |
| L1a | [Laufregister statt Ein-Lauf-Sperre](2026-12-09-pakete-ap-l1a-laufregister.md) | Erkundung/mittel | D | L0, N3 (weich) | `feature/laufschicht` |
| L1b | [`/data`-Halten je Lauf, Energieaktionen, `finishedHome`](2026-12-09-pakete-ap-l1b-datenhalt-energie.md) | mittel | C | L1a | `feature/laufschicht` |
| N1 | [C#-Laufzeit auf der ABI](2026-12-09-pakete-ap-n1-csharp-laufzeit.md) | Erkundung | E | – | `experiment/…` |
| N3 | [Zweiter Lauf gleichzeitig](2026-12-09-pakete-ap-n3-zweiter-lauf.md) | Erkundung | E | – | `experiment/…` |
| N4 | [Automatischer Rückfall](2026-12-09-pakete-ap-n4-rueckfall-prototyp.md) | Erkundung | E | Vertrag aus K1a | `experiment/…` |
| N5 | [Dekompressor im Kernel](2026-12-09-pakete-ap-n5-dekompressor.md) | Erkundung | E | – | `experiment/…` |

Aus den Wellen 1 und 2 fehlen hier bewusst: **N2** (C#-Fenster; baut auf dem Ergebnis von N1 auf) und **K2** (Rückfallmechanik; hängt an
Tor GK aus N4).

## Was sofort nebeneinander starten kann

| Strang | Reihenfolge |
| --- | --- |
| Paketbestand | P4a → P4b → P4c; nach P4a auch P2d |
| Paketquelle | P2a → P2b (P2b braucht auch P4a) |
| Format | P0b → P0c |
| Messung | P2c |
| Server | P1 (Upload mit Clientzertifikat, sicherheitskritisch: zwei Reviewer) |
| Startplätze | K1a → K1b → K1c; K3 nach K1b und P0b |
| Laufschicht | L0 → L1a → L1b |
| Nachweise | N1, N3, N4, N5 |

Dateien, an denen nur ein Paket zur Zeit arbeiten darf:

| Datei | Pakete in dieser Reihenfolge |
| --- | --- |
| `ProjektZeh/Packages/PackageStore2.cs` | P4a → P2d → P0b → P0c → P2b |
| `ProjektZeh/Packages/PackageService2.cs` | P4b → P2d → P2b |
| `ProjektZeh/Shell/PackageShellCommands.cs` | P4b → P4c |
| `ProjektZeh.Tests/PackageStore2Tests.cs` | P4a → P2b |
| `ProjektZeh.Tests/PackageService2Tests.cs` | P4b, P2a, P2d (verschiedene Stellen; nacheinander mergen) |
| `ProjektZeh/Kernel.cs` | P4a, P4c, K1b, P2b (je eine Stelle; nacheinander mergen) |
| `ProjektZeh/Update/FileUpdateTarget.cs` | nur K1b |
| `ProjektZeh/Packages/PackageManifest2.cs` | P0b → P0c |
| `docs/PACKAGE_FORMAT.md` | viele; jedes Paket nur an seiner Stelle |

## Was sich gegenüber dem Plan geändert hat

| Punkt | Plan | Jetzt | Grund |
| --- | --- | --- | --- |
| P5 „Paketcode ohne Linux-Lauf“ | eigener Block | geht in P4c auf | Der Paketcode ist schon in jedem Bau enthalten; abgeschaltet ist in Recovery nur die Eintragung des Befehls |
| P0 | Arbeitspaket (Doku) | als Festlegung geschrieben | Entwurfsarbeit, die nicht delegiert wird |
| P0b | ein Block | P0b (Parser) und [P0c](2026-12-09-pakete-ap-p0c-schutz-rueckfall.md) (Schutz beim Rückfall, Werkzeuge) | zu viel für ein Paket |
| P2c | Katalog streamen oder aufteilen | nur messen | der echte Katalog hat 2570 Bytes bei einer Grenze von 4 MiB |
| P2d | Platzprüfung nachschärfen | früheren Stand bei Platzmangel verwerfen | die Prüfung selbst ist schon richtig |
| K1 | ein Block | K1a, K1b, K1c | drei getrennt prüfbare Schritte |
| K1b | neue Schnittstelle des Updateziels | Logik nur in `FileUpdateTarget` | `UpdateService` und seine Tests bleiben unverändert |
| Ladybird und L0 | Kollision | kein Branch der letzten zehn Tage ändert `CosmosLinuxRun.cs` | L0 prüft das trotzdem in seiner Vorprüfung |

## Entscheidungen des Planers, von Peter bestätigt (13.12.)

| Paket | Entscheidung |
| --- | --- |
| P2d | Der frühere Paketstand wird bei Platzmangel automatisch verworfen (sonst könnte ein System mit kleiner Platte nicht mehr aktualisieren) |
| K1b | Bis K2 bleibt nach einem Fehlstart der defekte Platz der Standardeintrag; das nächste Update ersetzt ihn |
| K1c | Beide Menüeinträge starten mit 1920×1080; der bisherige Rückfalleintrag mit 1024×768 entfällt |
| K3 | Das Kernelpaket trägt zwei Signaturen: `manifest.sig` mit dem Paketschlüssel (wie jedes Paket) und `update.sig` mit dem Kernelupdate-Schlüssel; nur die zweite entscheidet über den Kernel |
| Format 3 | Namen der Fähigkeiten `userfiles`, `system`, `compositor`; Dienstkennzeichen `start=boot|login`; Komprimierung nur `zstd` als eigene `packed`-Zeile |
| L1a | Der Mehrfachlauf ist ein Bauschalter (`ZehOSMultiRun`) und im Normalbau aus, bis L1b bis L1f gemergt sind |

## Noch nicht geschrieben

- N2, K2 (warten auf Ergebnisse von N1 und N4)
- alle Blöcke ab Welle 3 des Plans
