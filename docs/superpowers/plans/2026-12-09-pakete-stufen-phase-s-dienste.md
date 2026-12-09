# Phase S: Dienste als Prozesse (Stufe 2)

Teil von [Pakete, Stufen 0 bis 3](2026-12-09-pakete-stufen-plan.md). Status: Planentwurf, nicht beauftragt.

**Auftrag Peter (9.12.):** alles aus Stufe 2 versuchen; wenn es sich als zu groß herausstellt, nur Audio und einfache Dienste.

**Ergebnis der Prüfung:** Netzwerkstack, Dateisysteme und Treiber sind zu groß, weil ihre Voraussetzungen fehlen. Sie stehen unten als S4 bis S6 mit
dem, was vorher existieren müsste, aber ohne Blöcke zum Abarbeiten. Planbar sind S1 bis S3.

Maßstab für „zu groß“: Der Teil ist kein Verlagern von vorhandenem Projektcode, sondern ein Neuschreiben, oder er braucht Kernelschnittstellen für
Hardware, die es für Ring 3 nicht gibt.

## Ausgangslage

| Thema | Stand | Quelle |
| --- | --- | --- |
| Audio | Treiber in Cosmos (`HdAudioDriver`); Mischer und Dienst eigener Code (`AudioMixer` 324 Zeilen, `AudioService` 186); Prozesse nutzen `/dev/dsp` | `Audio/`, `Processes/Syscalls/LinuxDspDevice.cs` |
| Netz | IP- und TCP-Stack in Cosmos; eigener Code rund 2400 Zeilen (DHCP-Wahl, SNTP, DNS, TLS über BouncyCastle) | `Network/` |
| Netz für Prozesse | TCP nach außen über den Kernel, UDP und Server nur Loopback, kein IPv6, kein `SOCK_RAW`; TLS bringen Pakete selbst mit | `Processes/Syscalls/LinuxSyscallsInet.cs`, `LinuxInetRemote.cs` |
| Dateisysteme | FAT und ext2 in Cosmos; eigener Code `FileService` (1671 Zeilen); für Prozesse `ILinuxFileStore`, nur im Kernel einhängbar; kein `mount`, kein FUSE | `Storage/`, `Processes/Vfs/` |
| Treiber | fast alle in Cosmos; im Projekt Tastatur, Maus, USB-Tablet, VMware-Uhr, virtio-Entropie | `Input/*Plug.cs`, `Security/CosmosVirtioEntropyDriver.cs` |
| Hardware für Ring 3 | nichts: keine IO-Ports, kein MMIO, keine IRQ-Weiterleitung, kein DMA, keine IOMMU | Suche ohne Treffer |
| Dienststart | keiner (kommt mit L5) | – |

## Planbare Blöcke

### S1: Audio-Mischer als Prozess

- **Ziel:** Mischen, Lautstärke je Programm und Stummschaltung laufen in einem Dienstpaket; der Treiber bleibt im Kernel.
- **Braucht:** L1 (Mischer und Programme sind verschiedene Läufe), L5 (Dienststart), dazu zwei neue Kernelteile: eine PCM-Senke für genau einen
  Prozess und die Umleitung von `/dev/dsp` anderer Läufe zum Mischer (Vermittlung durch den Kernel wie bei Fenstern, E5).
- **Bereiche:** `Audio/`, `LinuxDspDevice.cs`, Laufverwaltung, neues Paket.
- **Bewertung:** Die neuen Kernelteile sind voraussichtlich größer als der Mischer, den sie ersetzen, und die Latenz (heute Stücke von rund 21 ms im
  Kernelthread) wird schlechter, nicht besser. Der Gewinn ist allein, dass Mischlogik per Paket aktualisierbar wird. **Empfehlung: zurückstellen
  (E16)** und erst nach Stufe 1 neu bewerten.
- **Abnahmeskizze:** zwei Programme tönen gleichzeitig über den Dienst; Absturz des Dienstes führt zu Stille und Neustart, nicht zum Hänger;
  Aussetzer im Vergleich zum Kernelmischer gemessen.

### S2: Dienste auf dem Dienststart

- **Ziel:** Der Mechanismus aus L5 trägt neben dem Desktop auch Dienste ohne Fenster: Start beim Boot oder bei der Anmeldung, Überwachung, begrenzter
  Neustart, Anzeige im Taskmanager.
- **Braucht:** L5, L1, P0b (Kennzeichen „Dienst“ im Manifest).
- **Bereiche:** Laufverwaltung, Taskmanager.
- **Abnahmeskizze:** ein Testdienst läuft ohne Desktop in der Textshell, übersteht Abmelden nach festgelegter Regel und wird vor Energieaktionen
  beendet.

### S3: Hilfsprogramme mit Benutzerrechten

- **Ziel:** Dateibefehle und Werkzeuge laufen als Programme mit den Rechten des Kontos (toybox gibt es als Paket); ein natives Terminal kann eine
  Programm-Shell starten.
- **Braucht:** L2 (Rechte je Prozess), L1 (mehrere Terminals gleichzeitig).
- **Bereiche:** `pkgs/toybox`, Terminal-Anbindung, Handbuch.
- **Grenze:** Die Kernelshell bleibt für Recovery, Verwaltung (`pkg`, `update`, Konten, Laufwerke) und als Rückfall. S3 ersetzt sie nicht.
- **Weitere Kandidaten, jeweils klein und einzeln zu bewerten:** Bildschirmfoto als Programm (braucht L4), Zeitabgleich als Dienst (braucht UDP nach
  außen für Prozesse, das es nicht gibt), Protokollanzeige als Programm. Kennwortprüfung bleibt im Kernel.
- **Abnahmeskizze:** Benutzer A kann mit `ls`, `cp`, `rm` aus dem Paket nur, was er laut `FileAccessControl` darf.

## Zurückgestellt: zu groß

### S4: Netzwerk im Ring 3

- **Warum zu groß:** Der Stack gehört Cosmos. Ein Stack im Ring 3 hieße, einen fremden Stack (etwa lwIP oder smoltcp) als Paket zu portieren und dem
  Prozess rohe Ethernet-Rahmen zu geben. Der Kernel braucht das Netz aber selbst für `pkg` und `update`: Liegt der Stack in einem Paket, kann ein
  System ohne dieses Paket kein Paket mehr laden.
- **Müsste vorher existieren:** Gerät für rohe Rahmen an genau einen Prozess; Rückweg, über den der Kernel Verbindungen beim Dienst bestellt;
  Notfallweg für `pkg` und `update` ohne Dienst; L1, L5.
- **Kleiner Teil, der ginge:** den Abruf für `pkg` in ein Hilfsprogramm mit eigenem TLS legen und BouncyCastle aus dem Kernel nehmen. Dasselbe
  Henne-Ei-Problem, deshalb nicht empfohlen.

### S5: Dateisysteme im Ring 3

- **Warum zu groß:** FAT und ext2 gehören Cosmos. Root und `/data` braucht der Kernel, bevor irgendein Prozess laufen kann (Programme, Konten und
  Paketbestand liegen dort).
- **Was ginge:** ein Dateisystemdienst hinter `ILinuxFileStore` nur für zusätzliche Orte in Prozesswurzeln (etwa ein Archiv oder ein Netzlaufwerk).
  Dafür gibt es heute keinen Bedarf.
- **Müsste vorher existieren:** Vermittlung von Dateiaufrufen an einen anderen Lauf mit Zeitgrenzen; L1, L5.

### S6: Treiber im Ring 3

- **Warum zu groß:** Es fehlt alles: IO-Ports, MMIO-Abbildung, IRQ-Weiterleitung, DMA mit physischen Adressen. Jedes davon ist ein Cosmos-Patch
  (Freigabe), und ohne IOMMU kann ein Treiberprozess über DMA den ganzen Speicher erreichen, es gibt also keinen Sicherheitsgewinn. Die Treiber
  selbst müssten neu geschrieben werden, weil sie in Cosmos liegen.
- **Müsste vorher existieren:** die vier Schnittstellen oben, eine IOMMU-Anbindung und eine Entscheidung, Treiber nicht mehr aus Cosmos zu beziehen.
  Das widerspricht „Cosmos bleibt der Kernel“.

## Reihenfolge

S2 nach L5 und P0b. S3 nach L2 und L1. S1 nur nach E16. Alle drei liegen hinter Stufe 1 und stören deren kritischen Pfad nicht.
