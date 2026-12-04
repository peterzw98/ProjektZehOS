# Ladybird N7-B5 Lesezeichen im persistenten Profil

Stand 4. Dezember 2026. Der Browserstand `34064962` überträgt den Lesezeichen-Patch auf B4 aus Story `111e2522`. Das Paket wurde offline mit `N6_WITH_ZEHOS_FRONTEND=1` und `ZEHOS_JS_JIT=0` gebaut. Das Diagnose-ISO stammt aus `f59a6d7f0`. Kernelquellen unter `ProjektZeh/` und Cosmos-Pin sind bis `111e2522` identisch.

| Artefakt | SHA-256 |
| --- | --- |
| ISO | `6dab072bec9e023bf6d80ac8f14f9d18d36c53280badd68fcd643127fbdcbf2c` |
| B5-Katalog | `e4cd87d518eda49952ebf631a87f383d3c3e7a2fe394c974dbbc9487bcf0a860` |
| `ladybird-zehos`, paketiert | `5ad9cbd664b2ba492ecbf629d08102a5ed63c109f5a670aff49cf1cad3ba5c74` |
| Linux-Referenz `css.png` | `9e7f4e3735c687cf25eebbc93028a72488056dcb980ec0db3b1304c0bea461fe` |

Die C++-Hostsuite bestand einschließlich des Falls, dass ein anderer Schreiber die TSV nach dem Start beschädigt. Der nächste Speicherzugriff meldet den Fehler und erhält die Datei. Die Python-Ladybird-Suite hatte 51 bestandene Tests und einen übersprungenen Test. Im Browser werden die Maße für das Zeichnen des offenen Menüs vom aktuellen Frame abgeleitet. Die Klickprüfung verwendet die bestätigten Maße aus Typ 11.

Die Gastprobe installiert das signierte Paket auf einer neuen FAT32-Datenplatte und startet Ladybird aus dem Menü mit `HOME=/home/tester`. Sie setzt die lokale CSS-Prüfseite mit Strg+D als Lesezeichen, schließt den Browser und startet ZehOS neu. Derselbe Benutzer meldet sich wieder an. Ein Klick in die Lesezeichenleiste muss die CSS-Seite pixelgleich zur Linux-Referenz anzeigen. Danach entfernt ein Klick auf den Stern den Eintrag. Nach geordnetem Ausschalten liest `mtype` die Datei `::/home/tester/.ladybird/lesezeichen.tsv` auf einer Rohkopie. Der Vorlauf belegte den Neustart und eine leere TSV. Bei der ersten Abfrage war der Offset für eine vvfat-Platte gewählt. Die vom Pakettest erzeugte FAT32-Partition beginnt bei Sektor 2048.

Beide finalen Durchläufe bestanden unter QEMU/KVM mit 2048 MiB RAM, einmal mit einer und einmal mit vier vCPUs. Die CSS-Seite hatte in beiden Läufen 0/321.594 abweichende Pixel. Nach dem Stern-Klick war die Datei auf der FAT32-Kopie jeweils vorhanden und leer. TCG, VMware und der Nur-Lese-Menüstart im Gast wurden in dieser Serie nicht geprüft.

## Nachprüfung der Wiederherstellung

Der Fix `0cc3a3aa` serialisiert Änderungen mit einer `flock`-Sperre auf `lesezeichen.guard`. Beim Laden kann der Browser ein leeres verwaistes Lock-Verzeichnis abräumen. Für Verzeichnisse mit Zeitstempel liegt die Schwelle bei mehr als 60 Sekunden. ZehOS meldet für diese Verzeichnisse `mtime=0` und schließt über sein Start-Gate parallele native Läufe aus. Verwaiste temporäre TSV-Dateien werden unter derselben Sperre bereinigt. Der Hosttest prüft frische und alte Verzeichnisse, `mtime=0`, einen belegten Guard und den Dateinamensfilter. Vor der Korrektur scheiterte der Test an der verwaisten Sperre. Danach bestand die C++-Hostsuite. Der unabhängige Nachreview ergab keinen P1- oder P2-Befund.

Die zusätzliche Probe unter QEMU/KVM mit vier vCPUs setzte das Lesezeichen mit Strg+D, startete ZehOS neu und öffnete die CSS-Seite erneut über die Lesezeichenleiste. Nach geordnetem Ausschalten blieb das Lesezeichen erhalten. `mtype` las auf der FAT32-Rohkopie aus `::/home/tester/.ladybird/lesezeichen.tsv` die Zeile mit Titel `css` und URL `file:///usr/lib/ladybird/share/Lagom/ladybird/css.html`. Der SHA-256 des dafür signierten Katalogs ist `c98963e0e99ba064fb77bec539861c9f056a9f30c79d7383f4aa52b01898ba35`.

Für die Nur-Lese-Probe erhielt das ansonsten gleiche Testpaket nur die Fähigkeit `net`. Unter QEMU/KVM mit vier vCPUs startete es aus dem Menü ohne persistentes Home, zeigte die lokale CSS-Seite und meldete auf Strg+D „Lesezeichen sind in diesem Profil nur lesbar“. Der Browser beendete sich mit Exitcode 0. Die Meldung steht im vollständigen seriellen Protokoll vor dem Schließen des Fensters. Der SHA-256 des Nur-Lese-Katalogs ist `4348b23ee32609e0d940943b7efd73ff73406b8f761f1c0de759ffc46bbc6a41`.
