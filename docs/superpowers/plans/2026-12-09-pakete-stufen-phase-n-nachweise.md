# Phase N: Nachweise (Stufe 0 und Prototypen)

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Zweck:** die fünf Annahmen prüfen, an denen der Rest hängt, bevor teure Blöcke beginnen. Jeder Nachweis ist klein, liefert einen Bericht mit
Messwerten und ändert **nichts am Produkt**: Code liegt unter `experiments/` oder auf einem Wegwerfbranch. Die Nachweise sind untereinander unabhängig,
nur N2 baut auf N1 auf.

| Block | Frage | Speist |
| --- | --- | --- |
| N1 | Läuft die NativeAOT-Laufzeit von .NET 10 (`linux-musl-x64`) auf der ZehOS-ABI? | Tor G0 |
| N2 | Kann ein C#-Programm mit den vorhandenen UI-Quellen ein Fenster zeichnen, und wie schnell? | Tor G0, L4 |
| N3 | Was bricht, wenn die Ein-Lauf-Sperre fällt? | L1 |
| N4 | Welcher Rückfall trägt mit Limine auf OVMF und VMware? | Tor GK, K2 |
| N5 | Läuft ein rein verwalteter Dekompressor im Kernel? | P3 |

## N1: C#-Laufzeit auf der ABI

- **Ziel:** Ein C#-Programm (Hallo Welt, dann Threads, Speicherdruck mit mehreren GC-Läufen, Timer, Dateizugriff) läuft als natives Paket im Gast und
  endet sauber.
- **Bereiche:** neues Verzeichnis unter `experiments/`, ein Paketrezept unter `pkgs/` oder ein lokaler Bau; kein Kernelcode. Fehlt etwas in der ABI,
  wird es **notiert, nicht eingebaut**.
- **Braucht:** .NET-10-SDK mit NativeAOT für musl auf einem **Linux-Baurechner** (Alpine-Container oder WSL mit musl-Sysroot); NativeAOT baut nach
  Stand der Recherche nicht von Windows für Linux, das ist beim Einrichten zu prüfen. E8 betrifft nur den Weg in den Builder; ein lokaler Bau
  genügt für den Nachweis.
- **Zu beobachten** (aus den Laufzeitquellen, `PalUnix.cpp`):
  - `membarrier` fehlt in der ABI; die Laufzeit weicht auf einen `mprotect`-Trick aus, der auf mehreren Kernen korrektes TLB-Shootdown braucht.
  - Thread-Anhalten per Signal (`pthread_kill`, in musl `tgkill`), Signalmaske je Thread, `sigaltstack`.
  - `/proc/self/maps` gibt es (`docs/LINUX_ABI.md:787`), aber ohne Programmdatei und Versatz; `/proc/self/auxv` und cgroup-Dateien sind in der
    ABI-Tabelle nicht belegt.
  - `madvise` ist für die meisten Hinweise ohne Wirkung (`docs/LINUX_ABI.md:43`): gibt der GC Speicher je zurück?
- **Liefert:** Bericht mit Liste „vorhanden, fehlt, falsch“ je Syscall und Datei, Größe der Binärdatei (mit und ohne `InvariantGlobalization`,
  `OptimizationPreference=Size`), Startzeit, Speicherbedarf im Leerlauf, **Zahl der Threads je Prozess** (wegen E6: jede App ist ein eigener
  Prozess, Cosmos hat 512 Threadregister), Verhalten auf 1 und auf mehreren Kernen.
- **Abnahmeskizze:** 100 Starts ohne Hänger; ein Lauf mit mindestens 1000 GC-Läufen über mehrere Threads endet mit Code 0; in QEMU und VMware.

## N2: C#-Fenster mit vorhandenen UI-Quellen

- **Ziel:** Das Programm aus N1 bindet `UI/UiButton` und `Graphics/PixelSurface` als Quellen ein, öffnet über `/dev/zehos` ein Fenster, zeichnet
  60 Bilder per `PRESENT`, reagiert auf Zeiger und Tasten und endet.
- **Bereiche:** `experiments/`; die Quellen aus `ProjektZeh/UI/` und `ProjektZeh/Graphics/` werden nur eingebunden, nicht geändert. Zeigt sich eine
  Abhängigkeit auf Nachbarordner (`Input`, `Shared`), wird sie gelistet; das ist die Vorarbeit für D0.
- **Braucht:** N1.
- **Liefert:** Zeit je Bild bei Fenstergröße und bei 1920×1080 (die Kopie je `PRESENT` sind rund 8 MB), Liste der Quellabhängigkeiten. Für L4c
  zusätzlich eine Abschätzung der **zweiten** Kopie: Ein Compositor im Ring 3 muss auch die Bilder fremder Läufe bekommen (heute kopiert der
  Kernel sie in einen Doppelpuffer, `NativeWindowApp.cs:70`).
- **Abnahmeskizze:** sichtbares Fenster mit bedienbarer Schaltfläche im Gast; Messwerte im Bericht. Der Vergleich mit dem Zeichnen im Kernel sagt,
  ob L4a (Bildfläche ohne Kopie) Pflicht oder Kür ist.

## N3: Zweiter Lauf gleichzeitig

- **Ziel:** herausfinden, welche Annahmen brechen, wenn zwei Läufe zugleich existieren (N2-Programm und ein C-Paket wie `rechner`).
- **Bereiche:** Wegwerfbranch; `Runtime/CosmosLinuxRun.cs` wird so weit aufgebohrt, dass ein zweiter Lauf startet. **Nichts davon wird gemergt** (E14).
- **Braucht:** nichts; mit N2 aussagekräftiger.
- **Verdachtsliste aus dem Code:** `busy` und `current` (ein Lauf), `finishedHome` („ein Platz genügt“), `dataHold` (eine Lease), `const Pid = 1`,
  global gesetzte `UserMode.*Handler`, Speicherreserve und OOM-Opferwahl je Lauf, Threadplätze (`MaxRunThreads` bei 512 Registern in Cosmos),
  ein `/dev/zehos`-Hub je Lauf, `/dev/dsp` am einen Mischer, Netzquote je Lauf.
- **Liefert:** Befundliste je Punkt (bricht, hält, unklar) mit Symptom. Sie wird zur Eingangsliste von L1.
- **Abnahmeskizze:** keine Produktabnahme; der Bericht nennt je Verdachtspunkt ein beobachtetes Ergebnis.

## N4: Rückfall mit absichtlich kaputtem Kernel

- **Ziel:** eine Variante finden, bei der ein Kernel, der nicht bis zur Markierung „gut gestartet“ kommt, **ohne Bedienung** durch den vorherigen
  ersetzt wird.
- **Ausgangslage:** Limine 10.8.5 kennt `default_entry`, `timeout` und `remember_last_entry`, aber keinen Zähler; es schreibt nichts und verzweigt
  nicht bedingt. Ein vom Kernel geführter Zähler allein genügt nicht: Stürzt der neue Kernel vor dem Zählen ab, setzt niemand zurück.
- **Varianten:**

  | Variante | Idee | Risiko |
  | --- | --- | --- |
  | A Vorschalt-Programm | kleines UEFI-Programm als `BOOTX64.EFI`; liest und schreibt eine Zustandsdatei auf der ESP, wählt den Startplatz und startet Limine mit der passenden Konfiguration | eigener C-Bau für UEFI; Schreiben auf FAT aus der Firmware |
  | B `BootNext` | Kernel setzt die UEFI-Variable für genau einen Versuch; der Standardeintrag bleibt der alte Kernel | Kernel nutzt heute keine UEFI Runtime Services; vermutlich Cosmos-Patch |
  | C nur Menü | wie heute, mit festen Startplätzen | kein automatischer Rückfall |

- **Bereiche:** `experiments/`; Skript nach dem Muster von `scripts/test-power-commands.ps1`; Kopien der Images.
- **Prüffragen zu Variante A:** Wie erfährt Limine den gewählten Platz (eigene Konfigurationsdatei je Platz, Umschreiben von `limine.conf` durch das
  Vorschalt-Programm, oder lädt das Programm den Kernel doch selbst)? Das Vorschalt-Programm ist danach die einzige Komponente ohne Rückfall: Wie
  wird es selbst aktualisiert, und was passiert bei einem Fehler darin? Verträgt sich der Weg mit Secure Boot, falls das später gewünscht wird?
- **Liefert:** je Variante: geht oder geht nicht auf OVMF und VMware, Aufwand, Verhalten bei Stromausfall mitten im Umschalten.
- **Abnahmeskizze:** Kernel, der sofort anhält, und Kernel, der nach dem Bildaufbau hängt; in beiden Fällen startet nach höchstens N Versuchen der
  alte Kernel. Ergebnis ist Tor GK und Entscheidung E1.

## N5: Dekompressor im Kernel

- **Ziel:** Entscheiden, ob P3 möglich ist und mit welcher Bibliothek.
- **Kandidaten:** ZstdSharp.Port (MIT, rein verwaltet, nutzt `System.Runtime.Intrinsics` mit Software-Rückfall), SharpZipLib (MIT, rein verwaltet,
  letzter Stand 2023). `System.IO.Compression` scheidet aus, weil es eine native Bibliothek braucht.
- **Bereiche:** Hosttest und ein Gastlauf hinter einem Bauschalter auf einem Wegwerfbranch.
- **Liefert:** läuft im Gast oder nicht (die Intrinsics entscheiden sich dort, nicht auf dem Host), Durchsatz, Speicherbedarf, Zuwachs des
  Kernelabbilds, Lizenztext.
- **Abnahmeskizze:** ein 64-MiB-Strom wird im Gast entpackt und sein SHA-256 stimmt.
- **Hinweis:** N5 eilt nicht; P3 ist optional und liegt am Ende.

## Parallel

Alle fünf Blöcke haben getrennte Verzeichnisse. N1 → N2 ist die einzige Reihenfolge. N1, N3, N4 und N5 können am ersten Tag beginnen.
