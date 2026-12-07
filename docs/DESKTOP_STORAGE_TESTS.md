# Desktop-Dateifehler prüfen (Roadmap 7.5)

## Geprüfter Stand am 13. November 2026

Basis `7264b34`, Cosmos **3.0.94**, SDK **10.0.112**, gebündeltes QEMU **10.2.2**. Keine Kernelquellen oder Paketversionen geändert. Der normale native x64-Release-Build ist erfolgreich; **155 MSTest-Hosttests** bestehen mit Warnungen als Fehler. Sechs neue Desktop-Testfälle leiten Eingaben durch `Desktop`, `WindowManager`, `TerminalApp`, Shell und Dateidienst. Sie prüfen Fehlerausgabe, Weiterarbeit, getrennte Entwürfe und einen injizierten Ersetzungsfehler mit Wiederherstellung und erneutem Schreiben. Die injizierte Ausnahme ist kein Hostnachweis für einen echten vollen Datenträger.

Die zusätzliche Gastprüfung lief mit `q35`, CPU `max`, 512 MiB RAM, Standard-VGA und PS/2-Eingabe, einmal ohne Datenlaufwerk und einmal mit einer eigenen 64-MiB-SATA/AHCI-Testkopie. Eingaben wurden über QEMU gesendet, die Bildausgabe anhand von Screenshots geprüft. Die normalen Datenimages des Projekts wurden nicht verwendet.

| Fall | Tatsächliches QEMU-Ergebnis |
| --- | --- |
| Kein Datenlaufwerk | Boot zu zwei Terminals. `ls`, `cat fehlt.txt` und `write neu.txt Inhalt` liefern Pfadfehler; `cat ""` liefert `InvalidPath`. Danach funktioniert `echo weiter-ohne-disk`. |
| Fehlende Datei/Verzeichnis auf eingebundener Platte | `cat fehlt.txt` und `cd fehlt` liefern einen Fehler zum angeforderten Pfad. `cat ""` wird weiterhin abgelehnt. Nachfolgende Befehle werden ausgeführt. |
| Voller FAT32-Datenträger | `write original.txt nachher` und `write neu.txt Inhalt` melden `No space left on device`. `cat original.txt` zeigt weiterhin `vorher`. |
| Bereinigung nach Schreibfehler | `ls` zeigt nur `FILLER.BIN` und `original.txt`, keine `.tmp`-/`.bak`-Datei und keine neu angelegte Zieldatei. |
| Bedienung nach Fehlern | `echo` funktioniert. Esc öffnet die bedienbare Textshell; F4 kehrt zum erhaltenen Desktop zurück. |
| Neustart | `reboot` startet erneut zum Desktop; `cat original.txt` zeigt weiterhin `vorher`, anschließend funktioniert `echo nach-neustart`. `shutdown` beendet QEMU. |

Der Ablauf wurde nochmals mit einer durch den eingecheckten Helfer erzeugten vollen Kopie ausgeführt. Das Ausgangsimage blieb SHA256-gleich: `dfc5eb8fb87afc19d7343feaaed1c90decad326201bb1829da4f2f74b8f256b0`. Dieser Hash beschreibt nur die lokale Probe, keine herunterzuladende Referenzdatei.

**Offen:** VMware und echte Hardware wurden hierbei nicht geprüft. Das bestehende VMware-Profil besitzt kein Datenlaufwerk. Es wird keine Sicherheit bei Stromausfall behauptet. Die damals synchronen Dateioperationen konnten die kooperative Desktop-Schleife anhalten; die Entkopplung steht im [Abschnitt zu #926](#desktop-schleife-bei-großen-dateioperationen-926).

## Wiederholen mit einer isolierten Testplatte

Voraussetzungen: bestehende passende Cosmos-Werkzeuge und .NET 10, QEMU sowie Python 3 auf dem Host. `python3` heißt auf manchen Systemen `python`. Keine Werkzeuge oder Pakete werden durch diese Befehle installiert.

1. Den normalen Release-Build erstellen:

   ```sh
   cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
   ```

2. Unter `.tools/storage-error-probe` eine **neue** leere 64-MiB-Datei erstellen. Dieser Befehl bricht bei vorhandenem Ziel ab:

   ```sh
   python3 -c "from pathlib import Path; p=Path('.tools/storage-error-probe'); p.mkdir(parents=True, exist_ok=True); f=(p/'source.img').open('xb'); f.truncate(64*1024*1024); f.close()"
   cosmos run --iso ProjektZeh/output-x64/ProjektZeh.iso --arch x64 --disk .tools/storage-error-probe/source.img,ahci -- -action shutdown=poweroff,reboot=reset
   ```

3. Im Gast mit `disk list` den Namen der eigenen leeren Testplatte prüfen. Im Referenzprofil heißt sie `sata0`. Nur auf dieser Platte ausdrücklich `disk init sata0`, dann `disk mount sata0` ausführen. Mit `write original.txt vorher` eine Datei anlegen, mit `cat original.txt` vergleichen und mit `shutdown` sauber aushängen und beenden. Kein laufendes oder unsauber ausgehängtes Image weiterverarbeiten.

4. Die vollständig belegte **neue Kopie** erzeugen und ausschließlich diese starten:

   ```sh
   python3 scripts/create-full-fat32-test-copy.py .tools/storage-error-probe/source.img .tools/storage-error-probe/full.img
   cosmos run --iso ProjektZeh/output-x64/ProjektZeh.iso --arch x64 --disk .tools/storage-error-probe/full.img,ahci -- -action shutdown=poweroff,reboot=reset
   ```

5. Im Desktop die Befehle aus der Ergebnistabelle ausführen. Vor dem Reboot Originalinhalt und Verzeichnisliste prüfen, danach den Inhalt nochmals vergleichen. Die Probe ohne Datenplatte mit demselben `cosmos run`-Befehl **ohne** `--disk` wiederholen. Bei manuellen Prüfungen auch im anderen Terminal einen Entwurf stehen lassen und nach dem Fehler wieder aktivieren.

Der Helfer ist ausschließlich ein Offline-Testdatenwerkzeug. Er liest das Ausgangsimage und erzeugt das Ziel mit exklusivem `CreateNew`-Verhalten. Er bearbeitet keine vorhandene Datei. Unterstützt wird eine einzelne FAT32-LBA-Partition mit 512-Byte-Sektoren, zwei identischen gespiegelten FATs und einem einzelnen Wurzelcluster mit freiem Verzeichniseintrag. Abweichende oder beschädigte Profile werden abgelehnt; dies ist kein allgemeiner FAT-Reparaturdienst und keine vollständige Dateisystemprüfung.

Die hinzugefügte Datei `FILLER.BIN` verkettet alle noch freien Cluster. Beide FATs und vorhandene FSInfo-Zähler werden angepasst. Vorhandene Dateiketten bleiben unverändert; Datenbereiche der Fülldatei werden nicht neu beschrieben. Cosmos 3.0.94 lässt den FSInfo-Sicherungssektor leer; ein solcher Sektor bleibt leer. Ein vorhandener gültiger Sicherungssektor wird aktualisiert. Die Testkopie darf keine wichtigen Daten enthalten und wird nicht als normales Datenlaufwerk weiterverwendet.

Die Hostprüfungen des Helfers decken die vollständige Clusterkette, Dateierhalt, beide FATs, FSInfo, Verzeichnis-Endmarker, gelöschte Lücken, unveränderte Quelle, Schutz vorhandener Ziele und ungültige Eingaben ab:

```sh
python3 -m unittest discover -s scripts/tests -v
dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror
```

## Desktop-Schleife bei großen Dateioperationen (#926)

Dateibefehle der Shell, Dateimanager und Texteditor führen ihre Dateioperationen seit #926 auf eigenen Workern aus (`FileJob`); die Schleife holt nur das Ergebnis ab. `cp` und Listen geben `StorageLock` zwischen kurzen Abschnitten frei, damit auch die verbleibenden Zugriffe der Schleife nur kurz warten.

`frametimes on` misst den Anteil `schleife` (Abstand zweier Schleifenrunden); `frametimes off` schreibt die Zusammenfassung zusätzlich auf die serielle Schnittstelle (`FRAMETIMES Anteile ...`). Festgelegte Grenze: **p95 ≤ 25 ms, Maximum ≤ 150 ms**.

```sh
ZEHOS_QEMU_SMP=1 python3 scripts/test-desktop-storage-guest.py --iso <ISO>   # ebenso mit 4; --steps 1,3 wählt Schritte
```

Das Skript belegt je Schritt eine eigene Wegwerfplatte; die acht Schritte stehen in seinem Kopf. Ob `cp` im entscheidenden Moment läuft (Strg+C, `disk unmount`, Abmeldung, `shutdown`), belegen die Schreibzähler von QEMU; ohne diesen Beleg scheitert der Schritt.

Messung am 7. Dezember 2026 mit einer früheren Fassung des Skripts (fünf statt vier gemessene `cp`), normaler Release-Bau, QEMU/KVM, q35, 512 MiB, AHCI, FAT32-Wegwerfplatte, Host nicht exklusiv. Schritt 1 lief zweimal (ruhigerer Host; daneben weitere Gäste), Schritt 2 steht mit dem Lauf neben weiteren Gästen. Werte p95 / Maximum in Millisekunden:

| Last | 1 CPU | 4 CPUs | vorher (ein Lauf je Zelle) |
| --- | --- | --- | --- |
| Fünfmal `cp` 64 MiB, im anderen Terminal laufend `echo` und `ls` (500 Einträge) | 10,7 / 21,7; 20,0 / 60,0 | 10,1 / 20,0; 11,5 / 40,2 | Maximum 18 353 (1 CPU) und 16 411 (4 CPUs): Stillstand für ein `cp` |
| Dateimanager öffnet einen Ordner mit 500 Dateien (fünf zugeordnet und sichtbar), danach `echo` in einem Terminal | 17,1 / 30,5 | 11,8 / 40,1 | nicht vergleichbar gemessen |
| Dauer je `cp` in Zeile 1 | 9,7 s; 31 s | 3,3 s; 7,0 s | 18,4 s und 16,4 s ohne Eingabe daneben |

Die Dauer hängt stark von der Last ab: Wartet ein anderer Thread auf `StorageLock`, pausiert `cp` nach jedem Block, und mit einer CPU kostete das dauernde `ls` daneben auf belastetem Host bis zu 31 s je Kopie. Das bevorzugt bewusst die Bedienung. Die Messung „vorher“ lief auf `058215363` mit nur dem Messanteil.

Weitere Schritte, mit 1 und 4 CPUs bestanden: Strg+C während `cp` (kein Ziel, keine `.tmp`); volle Platte (sechs fertige Kopien SHA-256-gleich, danach `No space left on device`, Terminal bedienbar, Original unverändert); ohne Laufwerk; `disk unmount` aus einem zweiten Terminal während `cp` wird mit `StorageBusy` („Kopieren laeuft“) abgelehnt; `shutdown` und Abmelden während `cp` hinterlassen kein Ziel. Nach jedem Schritt mit geschriebenen Daten ist `fsck.fat -n` ohne Befund.

**Weiterhin auf der Schleife** (synchron, kann die Anzeige anhalten): Einstellungen laden und speichern samt eigenem Hintergrundbild (bis 16 MiB, hochgerechnet etwa 0,25 s Lesen plus Dekodieren), Programm laden bei `run <datei>` (bis 128 MiB, hochgerechnet etwa 2 s), Nacharbeit nach Paketläufen mit Home, `disk`, `update install`, Kontobefehle und die Datenträgeransicht des Taskmanagers. Neben einem `cp` warten sie nur auf einen Block (256 KiB), nicht auf die ganze Datei.

**Grenzen:** `rm`, `mv`, Schreiben und Ersetzen sind je ein Abschnitt und nach Beginn nicht abbrechbar. `rm` von 64 MiB hielt die Sperre bei der Voruntersuchung 1,6 bis 4,9 s; so lange wartet auch jeder Zugriff der Schleife auf die Platte. Überschreitet so ein Schritt beim Ausschalten zwei Sekunden, bricht die Energieaktion mit einer Meldung ab. Ändert sich die Quelle während `cp` bei gleicher Länge, fällt das nicht auf. Recovery- und Installer-Bau bleiben synchron.

**Offen:** VMware, echte Hardware, TCG und derselbe Ablauf auf ext2. Die allgemeine Sperrprobe (`test-storage-ext2-root.py --diagnose-run` 14 und 15) besteht mit 4 CPUs im Gast auch mit der geänderten `StorageLock`.
