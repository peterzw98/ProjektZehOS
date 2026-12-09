# Versuchsprotokoll N4: automatischer Rückfall auf den alten Kernel

| | |
| --- | --- |
| Phase | [N Nachweise](2026-12-09-pakete-stufen-phase-n-nachweise.md) |
| Modellstufe | Erkundung (mindestens Opus 5.5: UEFI-Programm in C, Deutung von Firmwareverhalten) |
| Braucht | Linux-Baurechner mit `clang`, `lld` (oder `gnu-efi`), QEMU mit OVMF; VMware Workstation für die Gegenprobe |
| Liefert | Bericht für Tor GK; Vorlage für K2 |
| Branch | `experiment/n4-rueckfall` von `master`; wird nicht gemergt |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Frage

Trägt die entschiedene Variante (E1): Ein kleines eigenes UEFI-Programm startet **vor** Limine, zählt Fehlversuche in der Zustandsdatei der
Startplätze und wählt den Platz, ohne dass jemand eingreift? Auf OVMF (QEMU) **und** VMware?

Limine 10.8.5 kann das nicht selbst: Es kennt `default_entry`, `timeout`, `remember_last_entry`, aber keinen Zähler, schreibt keine Dateien und
verzweigt nicht bedingt (aus `CONFIG.md` geschlossen; nicht am Quelltext belegt).

## Vertrag, auf den der Versuch aufsetzt (aus Arbeitspaket K1a)

Auf der Bootpartition liegen `boot/kernel-a.elf`, `boot/kernel-b.elf`, `boot/zehos-slots.txt` und `boot/limine/limine.conf`. Die Zustandsdatei
hat genau acht Zeilen (`\n`), höchstens 512 Bytes:

```text
zehos-slots 1
active=<a|b>
a=<Version|empty>
b=<Version|empty>
trial=<a|b|none>
tries=<0..9>
rejected=<Version|none>
end
```

Gedachter Ablauf im Produkt (K1b, K2):

1. Das Update schreibt den neuen Kernel in den inaktiven Platz und setzt `trial=<dieser Platz>`, `tries=3`. `active` bleibt beim alten Platz.
2. Das Vorschalt-Programm liest die Datei bei jedem Start:
   - `trial=none`: starte `active`.
   - `trial=<p>` und `tries>0`: schreibe `tries-1` zurück, starte `p`.
   - `trial=<p>` und `tries=0`: schreibe `trial=none`, `rejected=<Version von p>`, starte `active`.
3. Der neue Kernel, sobald er gut gestartet ist, schreibt `active=<sein Platz>`, `trial=none`, `tries=0`.
4. Ist die Datei unlesbar oder ungültig: starte Platz A und ändere nichts.

## Offene technische Fragen (der Versuch beantwortet sie)

| Nr. | Frage | Wie klären |
| --- | --- | --- |
| F1 | Wie gibt das Programm den gewählten Platz an Limine weiter? | Kandidaten in dieser Reihenfolge probieren: (a) zwei fertige Konfigurationsdateien und das Programm kopiert die passende nach `boot/limine/limine.conf`; (b) das Programm schreibt nur die Zeile `default_entry:` neu; (c) das Programm lädt den Kernel selbst (kein Limine) |
| F2 | Kann ein UEFI-Programm auf OVMF und VMware zuverlässig eine Datei auf der FAT32-ESP **schreiben** und danach ein zweites EFI-Programm starten (`LoadImage`/`StartImage`)? | ausprobieren, je 50 Starts |
| F3 | Was passiert bei Stromausfall mitten im Schreiben der Zustandsdatei? | QEMU beim Schreiben beenden (`kill -9`), 20-mal; danach muss Regel 4 greifen oder die alte Datei gelten. Schreibweise: neue Datei unter anderem Namen schreiben, dann umbenennen |
| F4 | Wie wird das Vorschalt-Programm selbst aktualisiert, und was passiert bei einem Fehler darin? | nur beschreiben: Es ist die einzige Komponente ohne Rückfall. Vorschlag bewerten: Es wird nie durch ein Kernelupdate ersetzt, nur durch den Installer |
| F5 | Verträgt sich der Weg mit Secure Boot, falls das später gewünscht wird? | nur beschreiben (heute startet ZehOS ohne) |
| F6 | Wo liegt Limine dann? | Vorschlag: das Vorschalt-Programm ist `/EFI/BOOT/BOOTX64.EFI`, Limine liegt als `/EFI/BOOT/LIMINE.EFI` daneben; prüfen, ob Limine seine Konfiguration dann noch unter `boot/limine/limine.conf` findet |

## Schritte

### 1. Prüfstand ohne ZehOS-Änderung

- Installiertes System in QEMU mit OVMF herstellen, wie in `docs/INSTALLER_UPDATES_TESTS.md` beschrieben (dort stehen die Befehle für
  Installation und Start von der Platte). Arbeite nur auf **Kopien** der Images.
- Auf der ESP dieser Kopie von Hand die Zielstruktur anlegen: `ProjektZeh.elf` nach `boot/kernel-a.elf` und `boot/kernel-b.elf` kopieren, die
  Zustandsdatei und die `limine.conf` aus dem Vertrag anlegen (Text für `active=a` steht in K1a). Die ESP lässt sich mit `mtools` bearbeiten;
  `scripts/fetch-data-disk-file.py` zeigt das Muster.
- Start prüfen: Das System startet aus Platz A; mit `default_entry: 2` aus Platz B.

### 2. Kaputte Kernel

Zwei Dateien für Platz B:

| Datei | Herstellung | Verhalten |
| --- | --- | --- |
| `kaputt-sofort.elf` | die ersten 4096 Bytes einer Kopie von `ProjektZeh.elf` mit Nullen überschreiben | Limine lehnt die Datei ab oder der Kernel stürzt sofort ab |
| `kaputt-haengt.elf` | Kernel aus einem Bau mit einem Probeschalter, der nach dem Bildaufbau in einer Endlosschleife bleibt (Schalter nach dem Muster `ZehOSThreadProbe` in `ProjektZeh.csproj`, Aufruf früh in `Kernel.cs`; nur auf dem Experiment-Branch) | Bild erscheint, danach nichts |

Beobachte zuerst **ohne** Vorschalt-Programm, was Limine und die Firmware bei `kaputt-sofort.elf` tun (bleibt Limine im Menü, startet die
Firmware neu?). Das bestimmt, ob ein Fehlversuch überhaupt wieder beim Vorschalt-Programm ankommt. Für `kaputt-haengt.elf` kommt niemand von
selbst zurück: Dafür braucht es einen Neustart von außen (Benutzer hält den Netzschalter) oder einen Wächter. Notiere, ob OVMF/VMware einen
Hardware-Watchdog anbieten, den das Vorschalt-Programm scharf schalten könnte (UEFI `SetWatchdogTimer`).

### 3. Vorschalt-Programm

Ordner `experiments/BootFallback/` mit einer C-Datei (freistehend, ohne libc, Ziel `x86_64-unknown-windows` mit `-ffreestanding -fshort-wchar
-mno-red-zone`, gelinkt als `EFI_APPLICATION`) und einem `build.sh`. Funktionen:

1. Zustandsdatei über das `EFI_SIMPLE_FILE_SYSTEM_PROTOCOL` des Geräts lesen, von dem das Programm selbst geladen wurde
2. streng parsen (dieselben Regeln wie `BootSlots.Parse` in K1a); bei Fehler Regel 4
3. nach den Regeln oben entscheiden und die Datei zurückschreiben (neue Datei, dann umbenennen; F3)
4. Platz an Limine weitergeben (F1) und Limine starten (F6)
5. vor dem Start den Firmware-Watchdog auf 120 s setzen (falls Schritt 2 zeigt, dass es einen gibt)

Keine Signaturprüfung in diesem Versuch. Ob das Programm den Kernel selbst prüfen muss, bewertet der Bericht nur.

### 4. Läufe

Je Lauf auf OVMF, danach die mit „VM“ markierten auch in VMware:

| Nr. | Ausgangszustand | Erwartung | VM |
| --- | --- | --- | --- |
| R1 | `active=a`, `trial=none` | startet A; Datei unverändert | ja |
| R2 | `trial=b`, `tries=3`, B ist ein guter Kernel | startet B; Datei zeigt `tries=2`. (Das Zurücksetzen durch den Kernel gibt es noch nicht; von Hand `active=b trial=none` schreiben und R1 wiederholen) | ja |
| R3 | `trial=b`, `tries=3`, B = `kaputt-sofort.elf` | drei Fehlstarts, danach startet A ohne Eingriff; Datei: `trial=none`, `rejected=<Version B>` | ja |
| R4 | wie R3 mit `kaputt-haengt.elf` | mit Watchdog: wie R3. Ohne Watchdog: nach jedem von Hand ausgelösten Neustart ein Versuch weniger, nach dem dritten startet A | ja |
| R5 | Zustandsdatei fehlt | startet A, legt nichts an | nein |
| R6 | Zustandsdatei mit Müll, mit 0 Bytes, mit 600 Bytes | startet A, ändert nichts | nein |
| R7 | Abbruch beim Schreiben (F3), 20-mal | danach immer startfähig | nein |
| R8 | `boot/kernel-b.elf` fehlt, `trial=b` | gilt als Fehlversuch (wie R3) | nein |
| R9 | 50 Starts hintereinander mit R1 | kein Fehlstart, Datei nie beschädigt (F2) | ja |

## Abbruchkriterien

- F2 scheitert auf VMware oder OVMF (Schreiben oder Kettenstart unzuverlässig): anhalten, berichten. Dann geht E1 zurück an Peter (Variante
  `BootNext` oder nur Menü).
- Fünf Arbeitstage Aufwand erreicht: berichten, was da ist.

## Bericht

Datei `docs/superpowers/specs/<Datum>-n4-rueckfall-bericht.md`, Doku-PR nach `master`. Inhalt:

1. Antworten auf F1 bis F6, je mit dem Beleg aus den Läufen
2. Tabelle R1 bis R9 für OVMF und VMware
3. Verhalten von Limine und Firmware bei einem defekten Kernel ohne Vorschalt-Programm
4. Größe und Bauweg des Vorschalt-Programms; benötigte Werkzeuge
5. Empfehlung zu Tor GK: trägt / trägt mit Einschränkung (welche) / trägt nicht
6. Folgen für K2: wo die Markierung „gut gestartet“ sitzen sollte, ob ein Watchdog nötig ist, ob das Programm signieren oder prüfen muss

## Fertig, wenn

- R1 bis R9 auf OVMF gelaufen sind und die markierten Läufe in VMware,
- der Bericht als Doku-PR offen ist und `experiment/n4-rueckfall` gepusht ist.
