# Bericht N4: automatischer Rückfall auf den alten Kernel

Ergebnis des Versuchs nach dem [Protokoll N4](../plans/2026-12-09-pakete-ap-n4-rueckfall-prototyp.md) für Tor GK und Arbeitspaket K2. Der Versuch liegt auf
`experiment/n4-rueckfall` @ `ab19e194d` (Ordner `experiments/BootFallback/`), Basis `master` @ `552fc641f`. Er wird nicht gemergt.

## Kurz

Auf OVMF trägt die Variante: Ein eigenes UEFI-Programm vor Limine zählt Fehlversuche und fällt ohne Eingriff auf den alten Kernel zurück. **VMware ist
nicht gelaufen**, auf dem Versuchsrechner gibt es kein VMware. Tor GK ist deshalb nur zur Hälfte beantwortet.

Vier Befunde ändern den Plan:

1. **„Neue Datei schreiben, dann umbenennen“ ist auf der ESP nicht abbruchfest.** Bei 3 von 20 Abbrüchen war die Zustandsdatei nach dem nächsten Start
   zerstört. Gestartet hat das System trotzdem jedes Mal. Das Überschreiben einer gleich langen Datei an Ort und Stelle hatte diesen Schaden nicht (F3).
2. **Limine schaltet den Firmware-Wächter ab** und wartet bei einem defekten Kernel auf eine Taste. Ein eigener Zeitgeber im Vorschaltprogramm löst das (F2).
3. **Ein Kernel, der nach dem Start hängt, braucht einen Hardware-Wächter** oder den Netzschalter. Der TCO-Wächter von QEMU `q35` reicht dafür aus. Der
   gute Kernel muss ihn dann abschalten, sonst wird auch er neu gestartet.
4. **Beim letzten Versuch steht `trial=b`, `tries=0` in der Datei.** Der Text von K1a verbot diesen Zustand. Das integrierte `BootSlots.Parse`
   (`feature/kernel-ab` @ `53627459b`) lässt ihn schon zu; der Plantext ist nachzuziehen.

## Umgebung

| | |
| --- | --- |
| Rechner | Intel Core i5-10500H, Linux 6.12, KVM; andere Gastläufe und Bauten liefen teilweise mit |
| QEMU, Firmware | QEMU 10.0.13, `q35`, `OVMF_CODE_4M.fd` (Debian), 2 vCPUs, 2048 MiB, Platte an AHCI |
| Platte | 32 GiB GPT, installiert mit dem Installer-ISO dieses Stands (`setup install sata0 --layout gpt --erase`); jeder Lauf auf einer eigenen Kopie |
| Kernel | Platz A `0.8.901`, Platz B `0.8.902`, Cosmos `3.0.97-zehos.6-smp.23`; Bau mit `-warnaserror` ohne Fehler |
| Limine | 10.8.5, `BOOTX64.EFI` aus dem Cosmos-Paket |
| Werkzeuge | clang 19.1.7 und `lld-link`, mtools, `fsck.fat` 4.2 |

## Antworten auf F1 bis F6

### F1: Weitergabe des Platzes an Limine

Weg (a) funktioniert: Das Programm kopiert `limine-a.conf` oder `limine-b.conf` nach `boot/limine/limine.conf`, und zwar nur, wenn sich der Inhalt
unterscheidet. Die Wege (b) und (c) wurden deshalb nicht mehr probiert.

Besser ist ein Weg, der nicht im Protokoll stand, hier **(d)**: je Platz ein Ordner mit eigenem Limine und eigener `limine.conf` (`/EFI/zehos-a/`,
`/EFI/zehos-b/`). Limine liest zuerst die Konfiguration neben seiner eigenen Datei; im Lauf startete B, obwohl `boot/limine/limine.conf` weiter A nannte. Das
Programm startet nur noch das passende Limine und schreibt keine Konfiguration. Kosten: 300 KiB für die zweite Kopie.

### F2: Schreiben und Kettenstart

Auf OVMF zuverlässig: 50 Starts ohne Schreiben und 50 Starts, bei denen das Programm jedes Mal schrieb, ergaben keinen Fehlstart und keine falsche Datei. Auf VMware nicht geprüft.

Der Firmware-Wächter (`SetWatchdogTimer`) hilft nicht. Limine 10.8.5 schaltet ihn ab: Mit einem auf 30 s gestellten Wächter stand der Gast nach 60 s noch
in der Fehlermeldung von Limine. Ein eigener Zeitgeber (`CreateEvent`, `SetTimer`, danach `ResetSystem`) läuft dagegen weiter, solange die Boot Services
bestehen, weil das Vorschaltprogramm geladen bleibt. Er endet mit `ExitBootServices`, also sobald Limine den Kernel startet.

### F3: Abbruch beim Schreiben

QEMU wurde je Reihe 20-mal mit `kill -9` beendet, gleichmäßig über das Schreibfenster verteilt. Damit die Abbrüche zwischen die einzelnen Schreibzugriffe fallen,
waren diese gedrosselt. Für das Überschreiben liefen zwei Reihen (4 und 1 Schreibzugriff je Sekunde).

| Schreibweise | Schreibzugriffe je Start | danach gestartet | Zustandsdatei danach gültig |
| --- | --- | --- | --- |
| neue Datei, alte löschen, umbenennen (Protokoll), mit Weg (a) | 42 | 20 von 20 | **17 von 20** |
| an Ort und Stelle überschreiben, mit Weg (d) | 3 | 40 von 40 | 40 von 40 |

Ursache des Schadens, an einem der drei Images auf der Platte nachgesehen: UEFI kennt kein ersetzendes Umbenennen, die alte Datei muss vorher gelöscht
werden. Der FAT-Treiber der Firmware gibt dabei zuerst die Cluster frei und entfernt danach den Verzeichniseintrag. Nach einem Abbruch dazwischen zeigt der
alte Eintrag auf einen freien Cluster. Der nächste Start vergibt diesen Cluster neu, und zwei Dateien teilen ihn sich. In `zehos-slots.txt` stand danach der
Anfang der `limine.conf`, und `fsck.fat` meldete „share clusters“. Beim übernächsten Start greift Regel 4: Platz A startet, die Probe ist vergessen.

Beim Überschreiben an Ort und Stelle ändert sich nur die Ziffer in `tries=`. Die Datei bleibt gleich lang, ihr Inhalt liegt in einem Sektor, und es wird kein
Cluster vergeben oder freigegeben. Die aufgezeichnete Schreibfolge (`writelog.py`) besteht aus drei einzelnen Sektoren: zwei Verzeichnissektoren, zuletzt der
Datensektor. Vor dem dritten Zugriff gilt der alte Stand, danach der neue. `fsck.fat` meldete nach keinem der 40 Abbrüche einen zusätzlichen Schaden, und beide
Kernel waren unverändert. Beim Umbenennen schreibt der Treiber dagegen erst beide FAT-Kopien und dann das Verzeichnis. Sind die Versuche verbraucht, startet das Programm `active`, ohne zu schreiben; `trial` und `rejected` räumt dann der
Kernel auf. Das weicht von Regel 2 im Protokoll ab.

Grenze: `kill -9` zeigt die Reihenfolge der Schreibzugriffe. Einen halb geschriebenen Sektor oder einen Schreibpuffer in der Platte bildet es nicht nach.

### F4: Aktualisierung des Vorschaltprogramms

Nicht ausprobiert, nur bewertet. Der Vorschlag im Protokoll ist richtig: Ein Kernelupdate ersetzt das Programm nie, nur der Installer schreibt es. Ein Fehler
darin verhindert jeden Start, und `BOOTX64.EFI` zu ersetzen hat dasselbe Abbruchproblem wie F3. Das Programm sollte deshalb klein bleiben und bei jedem
eigenen Fehler trotzdem Limine starten; der Prototyp macht das so. Für die Rettung bleibt das Installer-ISO. Bestehende Installationen bekommen das Programm
nur durch eine Neuinstallation oder einen einmaligen, ausdrücklich bestätigten Umstellungsschritt. Das ist in K2 zu entscheiden.

### F5: Secure Boot

Nicht ausprobiert, nur bewertet. Die Firmware prüft dann das Vorschaltprogramm, und `LoadImage` prüft auch Limine; beide brauchen eine Signatur. Die
Limine-Datei enthält eine Stelle für die Prüfsumme ihrer Konfiguration (`CONFIG_B2SUM`). Eine feste Konfiguration je Platz, Weg (d), passt dazu. Weg (a)
schreibt die Konfiguration um und passt nicht dazu.

### F6: Ort von Limine

Der Vorschlag funktioniert: Das Vorschaltprogramm ist `/EFI/BOOT/BOOTX64.EFI`, Limine liegt als `/EFI/BOOT/LIMINE.EFI` daneben und findet
`boot/limine/limine.conf` weiterhin. Empfohlen ist wegen F1 trotzdem die Ablage nach Weg (d).

## Läufe

| Nr. | OVMF | VMware |
| --- | --- | --- |
| R1 | bestanden: A startet, Dateien unverändert | **offen** |
| R2 | bestanden: B startet, `tries=2`. Zusätzlich geprüft: `active=b`, letzter Versuch (`tries=0`) und Rückfall bei `active=b` auf B | **offen** |
| R3 | bestanden: drei Fehlversuche ohne Eingriff, danach A, `rejected=0.8.902`; 98 s bei 30 s Zeitgeber | **offen** |
| R4 | ohne Hardware-Wächter: der Gast bleibt stehen; drei Neustarts von außen, danach startet A. Mit TCO-Wächter: ohne Eingriff nach 188 s wieder A | **offen** |
| R5 | bestanden: A startet, nichts angelegt | nicht verlangt |
| R6 | bestanden mit zehn ungültigen Dateien, darunter Müll, 0 und 600 Bytes: A startet, nichts geändert | nicht verlangt |
| R7 | startet immer; die Zustandsdatei hält nur beim Überschreiben an Ort und Stelle, siehe F3 | nicht verlangt |
| R8 | bestanden: drei Fehlversuche, danach A, 99 s bei 30 s Zeitgeber | nicht verlangt |
| R9 | bestanden: 50 Starts, 0 Fehlstarts, Dateien unverändert; dazu 50 schreibende Starts ohne Abweichung | **offen** |

R1 bis R6, R8 und R9 liefen mit Weg (a) und Umbenennen, also mit der Schreibweise aus dem Protokoll. Mit dem empfohlenen Aufbau, Weg (d) und Überschreiben,
liefen R1, R2 und R7. Der Zeitgeber stand in R3, R4 und R8 auf 30 s statt auf 120 s, der TCO-Wächter auf
60 s. Einen Lauf bis zum Ablauf der 120 s gab es nicht.

## Ohne Vorschaltprogramm

- **Defekte Kerneldatei** (die ersten 4096 Bytes genullt): Limine zeigt `PANIC: limine: Unknown kernel executable format` und „Press a key to return to
  menu“. Es startet nicht neu und nimmt nicht den anderen Eintrag. Nach 45 s stand die Meldung unverändert da.
- **Hängender Kernel:** Das Bild bleibt stehen. Weder Limine noch die Firmware greifen ein.

## Größe und Bau

Eine C-Datei ohne libc und ohne gnu-efi. Das Programm ist 8 bis 10 KiB groß. `experiments/BootFallback/build.sh <ausgabe.efi> [-D…]` baut es mit `clang` und
`lld-link`. Beide gehören heute nicht zu den geforderten Bauwerkzeugen von ZehOS; nimmt K2 das Programm auf, ist das eine neue Abhängigkeit und braucht
eine Freigabe.

## Empfehlung zu Tor GK

**Trägt mit Einschränkung, vorbehaltlich VMware.**

- Auf OVMF fängt der Weg defekte und fehlende Kernel ohne Eingriff ab.
- Einen hängenden Kernel fängt er ohne Eingriff nur dort ab, wo es einen Hardware-Wächter gibt. Sonst zählt jeder Neustart von Hand als Versuch, und nach dem
  dritten startet der alte Kernel.
- Ob VMware einen nutzbaren Wächter hat, ist offen.
- Fällt F2 auf VMware durch, gilt das Abbruchkriterium des Protokolls, und E1 geht an Peter zurück.

## Folgen für K1a, K1b und K2

1. **Vertrag:** `tries=0` mit gesetzter Probe ist gültig und muss es bleiben. Sonst kann sich der neue Kernel beim letzten Versuch nicht als gut markieren.
   K1b verwirft künftig `trial` gleich `active`; der Prototyp nimmt das noch an, K2 muss die Regel übernehmen.
2. **Schreibweise:** Das Programm sollte nur die Ziffer an Ort und Stelle ändern. Regel 2 verliert dann das Schreiben beim Rückfall; der Kernel setzt beim Start
   von `active` mit `tries=0` selbst `trial=none` und `rejected`.
3. **Kernelseite:** `FileService` ersetzt Dateien über zufällig benannte Zwischendateien und zweimaliges Umbenennen. Zwischen den beiden Schritten fehlt
   `zehos-slots.txt`, und das Vorschaltprogramm kann die Zwischendatei nicht finden. Es startet dann A, auch wenn B aktiv war. K2 sollte die Datei auch im
   Kernel an Ort und Stelle schreiben, dafür mit fester Länge. Das ist aus dem Code abgeleitet (`FileService.cs`), nicht im Gast geprüft.
4. **Konfiguration:** Mit Weg (d) entfallen in K1b die Schritte, die `limine.conf` umschreiben. Der Installer (K1c) legt beide Ordner an.
5. **„Gut gestartet“:** Jeder Stromausfall vor der Markierung kostet einen Versuch. Vorschlag: markieren, sobald Datenplatte und Konten geladen sind und der
   Desktop oder die Textshell bereit ist, ohne auf eine Anmeldung zu warten.
6. **Wächter:** Der eigene Zeitgeber ist nötig. Den TCO-Wächter nur während einer Probe scharf schalten, und erst, wenn der Kernel ihn beim Markieren
   abschaltet; ohne das Abschalten wurde in der Gegenprobe auch der gute Kernel neu gestartet. Der Zugriff ist chipsatzabhängig und auf echter Hardware nicht
   geprüft.
7. **Prüfung des Kernels:** Für den Rückfall ist keine Signaturprüfung im Vorschaltprogramm nötig, ein defekter Kernel zählt als Fehlversuch. Schutz vor
   absichtlich ausgetauschten Kerneln gibt es ohne Secure Boot ohnehin nicht.

## Nicht geprüft

VMware (R1 bis R4 und R9), Windows als Gastgeber, echte Hardware, andere Firmware als OVMF, Secure Boot, BIOS-Start, MBR-Installationen, die Auswahl des anderen
Platzes von Hand im Menü während einer Probe, Stromausfall mit Schreibpuffer der Platte.

## Wiederholen

Auf `experiment/n4-rueckfall`, Kernel A, B und `kaputt-haengt.elf` (`-p:ZehOSBootHangProbe=true`) sowie das Installer-ISO bauen, dann:

```sh
python3 experiments/BootFallback/install.py --iso <installer.iso> --payload <ordner> --boot-config <erwartete limine.conf> --version 0.8.901 --work <neu>
experiments/BootFallback/build.sh <kit>/n4t.efi -DN4_TIMER
experiments/BootFallback/build.sh <kit>/n4i.efi -DN4_TIMER -DN4_PER_SLOT -DN4_INPLACE
python3 experiments/BootFallback/runs.py --kit <kit> --installed <neu>/target.img --work <w> prepare r1 r2 r3 r5 r6 r7 r8 r9
python3 experiments/BootFallback/runs.py --kit <kit> --installed <neu>/target.img --work <w> --efi n4i.efi --inplace --iops 1 r1 r2 r7
```

`<kit>` enthält `a.elf`, `b.elf`, `kaputt-haengt.elf` und `limine.efi`; `kaputt-sofort.elf` legt `prepare` an.
