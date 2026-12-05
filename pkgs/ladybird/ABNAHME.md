# Ladybird N6-B Abnahme

## Zweiter Vollbau

Ladybird `6fba5b78a`, acht Patches, N3-D/N5-C-Sysroot aus `f9a04c9b`. GCC 15.2.0, Cargo 1.98.0, Ninja 1.13.2 im musl-Builder. Zwei Jobs unter WSL. vcpkg löste offline 67 Ports auf. Der anschließende netzlose Vollbau aus leerem Build-Verzeichnis absolvierte 2.814/2.814 Ninja-Schritte in **1:16:39**. GNU time meldete maximal 3.298.404 KiB Prozess-RSS, die Container-cgroup 6.941.171.712 Byte beziehungsweise 6,46 GiB. GNU time meldete keinen Swap.

Alle zwölf Programme bestanden `check-headless.sh`. Interpreter `/lib/ld-musl-x86_64.so.1`, bytegleich zum Sysroot-Loader. Aufgelöste Laufzeitbibliotheken aus dem Sysroot `libstdc++.so.6` und `libgcc_s.so.1` sowie für RequestServer `libcurl.so.4`, `libssl.so.3` und `libcrypto.so.3`. Der curl-Header lag unter `/work/sysroot/usr/include/curl/curl.h`. Die Prüfung fand keine ELF-Suchpfade und keine Qt-, libdwarf-, libdrm-, Vulkan- oder dynamische ncursesw-Abhängigkeit.

| ELF-Datei | SHA-256 im zweiten Bau |
| --- | --- |
| AudioServer | `f9e79076a8e4f4ffe0825f22e5ce439fd1768351b450289ebdfdf580d286830e` |
| Compositor | `ec3631fe908a6294cf5c5b4269e9350e22f8c34e6405c4bfc37f2333a43a7dfc` |
| Hub | `5affc4302426b48f22a42989e8f8150f77e44b6e793ef0029b5c51c0b0b8f238` |
| ImageDecoder | `bab9a7304a04f890fe52ef01e1dd381773b57fd8bbedab25d18f526b5dc86aa2` |
| MediaServer | `520c24a8724ed07d0d6212b61e63354edaf0dd7cd070b728efcf46165553d9d3` |
| RequestServer | `02355ca844545766389e6d0d09681323ffc3642c0a008a33ab310f146e232103` |
| SystemProbe | `b20baca9d8734e5db298750e9c97d10f58a61c2ec8b7516a128646eb5156926e` |
| VideoDecoderServer | `639d91f3ac9cca67550b4e64a7d065d52a7c1a8d20207958a5aaa82258335cb1` |
| WebContent | `258da4f5400e513b1363a835bfe3bc3fb97a8b4f746828b7e5d7b3af42659f88` |
| WebDriver | `273b310cd325732b0339040fd7a3b97ff284348d0b91c88c87a124edf6b426ff` |
| WebRTCClient | `6a5d76c7a9254702a74c1d1a4973b38b382cfa4b0643d4c2283617e56858a4ac` |
| js | `a97f49d22cfeede662582da57c2dd745758de220460d837820f70bb7c523c4d5` |

Elf SHA-256 stimmen mit dem Abschluss von N6-A überein. Hub hatte dort SHA-256 `db33434fa8e0ad514edb5322b609e19fbe51b47700da556eb2b56845872377e2`. Erneutes Linken mit unveränderten Objekten aus dem zweiten Bau ergab dessen identische SHA-256. Die Ursache der Abweichung zwischen den Bauten ist mit den erhaltenen N6-A-Daten offen.

## Lizenz- und Relink-Prüfung

Die Ausgabe des ELF-Skripts ordnete 38 statische Archive 27 vcpkg-Ports mit Lizenztext zu und enthielt die Lizenzangaben aller 423 vendorten Rust-Crates. `avutil_license()` meldete `LGPL version 2.1 or later`. `avutil_configuration()` enthielt unter anderem `--enable-libdav1d --enable-libopus --disable-vulkan`. Die Optionen `--enable-gpl`, `--enable-version3` und `--enable-nonfree` fehlten.

`check-lgpl-relink.py` fand die Markersymbole aus den Ersatzarchiven in zehn Programmen. FFmpeg-Archive wurden in Compositor, Hub, MediaServer, VideoDecoderServer und WebContent ersetzt. Die libidn2- und libunistring-Archive wurden für diese fünf sowie AudioServer, ImageDecoder, RequestServer, SystemProbe und WebDriver ersetzt. WebRTCClient und js haben diese Archive in ihrer letzten Linkzeile nicht.

Mit Fenster-Frontend (`N6_WITH_ZEHOS_FRONTEND=1`, Paket `ladybird 0.0.0-r2` aus #866) ist `ladybird-zehos` das dreizehnte Programm. Es linkt FFmpeg (avcodec, avutil, swresample), libidn2 und libunistring ebenfalls statisch. Beide Prüfskripte erfassen es, wenn `ENABLE_ZEHOS_FRONTEND=ON` im CMake-Cache steht. Im netzlosen Builder `n7a3-gold` endeten `check-headless.sh` und `check-lgpl-relink.py` am 5. Dezember 2026 mit rc=0; die Relink-Probe ersetzte die Archive in elf Programmen, einschließlich `ladybird-zehos`.

## Lokaler signierter Paketsatz

| Paket | Dateien | Nutzdaten in Byte |
| --- | ---: | ---: |
| ladybird | 13 | 531.400.254 |
| ladybird-libs | 209 | 9.584.618 |
| icu-data | 2 | 33.134.950 |
| fonts-dejavu | 25 | 10.226.469 |
| musl | 2 | 676.508 |
| libcxx | 4 | 3.016.495 |
| openssl | 148 | 10.583.646 |
| libcurl | 15 | 1.085.863 |
| ca-certificates | 2 | 195.517 |

Der Katalog enthält neun Pakete. Größte Einzeldatei ist WebContent mit 166.473.608 Byte (158,8 MiB). Das Testrepo blieb lokal. Das zum MSI übertragene Archiv umfasste 244.692.631 Byte mit überprüfter SHA-256 `f003c8fc2c1d21e877a6a89f10898295fac83d7ad808fa76a9dd7c255b99e78a`. `Hub --help` lief im musl-Builder mit dem gepackten Ressourcenlayout.

Der gezielte Python-Test zum Headless-Paket bestand. In der vollständigen Python-Suite bestanden 668 von 679 Tests, neun wurden übersprungen. Die beiden übrigen Fehler betrafen byteweise Vergleiche der Doom- und Rechner-Quelldateien im Story-Stand mit unterschiedlichen Zeilenenden. Der Abgleich der relativen Dokumentationslinks war erfolgreich.

## Gastabnahme

WHPX unter Windows mit einer vCPU und 2.048 MiB RAM. Test-ISO aus `3f8389ac` mit SHA-256 `eaaa2b30941b84fc22227fbedc600d0dd02a618f4a48afb7261c328465f5bd8f`. Die Gastprobe aus `ec839f4f` lud den signierten Neun-Pakete-Katalog. Installieren dauerte 269 Sekunden. Alle fünf Auflösungen für Programme, Theme, ICU und Fontconfig waren korrekt. `remove ladybird` entfernte die Anwendung in 65 Sekunden, `remove --unused` die übrigen acht Pakete in 16 Sekunden. Der js-Pfad fehlte anschließend und ein zweiter Aufruf von `remove --unused` meldete einen leeren Bestand. Die Probe startete die Browserprogramme nicht.

Der Clerk bestätigte beide KVM-Läufe auf MSI mit demselben Testrepo und ISO. SMP 1 installierte den Satz in 94 Sekunden, SMP 4 in 85 Sekunden. Beide Läufe bestätigten den Katalog, alle neun installierten Pakete, die fünf Pfadauflösungen und die Entfernung samt Abhängigkeiten. Beide endeten mit Exit 0. Die KVM-Protokolle liegen beim Clerk unter `results/n6b-ec839f4f-smp1/` und `results/n6b-ec839f4f-smp4/`. Er entfernte die temporären Platten, das Testrepo und seinen Worktree. TCG und VMware bleiben offen.

## N6-E1 Fensterhost

Der musl-Builder unter WSL konfigurierte die Standardziele und separat das optionale Ziel `ladybird-zehos`. Der Offline-Bau des Fensterhosts mit GCC 15.2 und zwei parallelen Jobs ergab ein ELF mit 49.428.312 Byte. Zwei gezielte Python-Tests prüften das Paketmanifest mit und ohne Fensterhost. Das signierte Testrepo installierte unter WHPX mit einer vCPU alle zehn Pakete in 192 Sekunden. Der Gast löste `/usr/bin/ladybird` auf das gepackte ELF auf.

Die korrigierte Fensterprobe startete auf einer Kopie dieses Testimages dreimal über das Desktopmenü. Die sichtbaren 798 × 519 Pixel der gepackten `static.html` stimmten in allen drei Läufen exakt mit dem entsprechenden Ausschnitt der Linux-Referenz überein. Das Gerät meldete XRGB8888 und einen Stride von 798 Pixeln. Ein gepaddeter Stride wurde im Gast nicht beobachtet.

| WHPX-Lauf, eine vCPU | Abweichende Pixel | Klick auf X bis Exit 0 |
| --- | ---: | ---: |
| 1 | 0 / 414.162 | 4,26 s |
| 2 | 0 / 414.162 | 0,97 s |
| 3 | 0 / 414.162 | 4,35 s |

Der Clerk baute die KVM-Test-ISO mit `acd653bf` und dem öffentlichen Schlüssel des signierten Testrepos. Alle sechs Läufe endeten mit Exit 0 und ohne erzwungenes Fenstersignal. Der Gast meldete in jedem Lauf Stride 798 und die Bildprobe jeweils 0 von 414.162 abweichenden Pixeln.

| KVM auf MSI | Lauf 1 | Lauf 2 | Lauf 3 |
| --- | ---: | ---: | ---: |
| Eine vCPU, Klick auf X bis Exit 0 | 4,01 s | 4,51 s | 4,01 s |
| Vier vCPUs, Klick auf X bis Exit 0 | 0,40 s | 0,50 s | 0,50 s |

Die gesamte KVM-Matrix dauerte 880 Sekunden. Die Protokolle liegen beim Clerk unter `results/n6e1-acd653bf-smp{1,4}-run{1,2,3}/guest.log`.

Die Fünf-Sekunden-Grenze stammt aus der N6-E1-Abnahme. Die Probe misst konservativ ab Beginn der QMP-Klickfolge bis zur ersten Abfrage mit `LINUXRUN END exit 0`. Dazu gehören die Zeigerbewegung, die Verzögerung von 200 ms vor dem Drücken und gegebenenfalls Wartezeit bis zur nächsten Abfrage im 100-ms-Takt. Die schnellsten 0,40 s entsprechen bereits den vorgesehenen Pausen der Klickfolge. Im langsamsten KVM-Lauf blieben 0,49 s Abstand zur Grenze. Der Kernel startet seine eigene Fünf-Sekunden-Frist erst mit `LINUXRUN WINDOW CLOSED`. Das Skript verlangt diese Marke und verwirft Läufe mit `LINUXRUN WINDOW SIG`. Die vorliegenden Endzeiten allein erlauben keine Zuordnung der zusätzlichen Sekunden zu Eingabeverarbeitung, Thread-Abbau oder Prozessende.

Auch die drei WHPX-Läufe endeten ohne erzwungenes Fenstersignal. Exit 0 belegt das Ende des gesamten Laufs. Verbleibende Hilfsprozesse können dabei vom Runner beendet werden. Eine Hostprobe mit blockierendem Geräte-Stub bestätigte `PRESENT → EINTR → CLOSE` beim Stoppen des Workers. Ein verdecktes Fenster wurde dafür im Gast nicht geprüft.

## Größenprobe für WebContent

WebContent war das einzige Programm über 50 MiB. Gemessen wurden separate Ausgaben aus den Linkeingaben des N6-B-Baus.

| Variante | Byte | MiB |
| --- | ---: | ---: |
| Ungestripptes ELF aus N6-B | 166.473.608 | 158,8 |
| `strip --strip-debug` | 152.711.168 | 145,6 |
| `strip --strip-unneeded` | 116.507.376 | 111,1 |
| GNU-Linker mit `--gc-sections`, danach `strip --strip-unneeded` | 103.702.704 | 98,9 |

Für die letzte Variante wurde die ausgegebene Linkzeile von `ninja -C /work/build -t commands bin/WebContent` mit einem separaten Ausgabepfad und zusätzlich `-Wl,--gc-sections` ausgeführt. Die Sektionsbereinigung spart gegenüber dem reinen Strippen 12.804.672 Byte. Die Datei liegt 1.154.896 Byte unter der 100-MiB-Grenze. Das Paket `ladybird` mit der Variante enthielt 468.629.350 Byte Nutzdaten. Der Sysroot-Loader löste die Bibliotheken auf und `Hub --headless=text` gab den Text einer lokalen HTML-Datei mit diesem WebContent im abgeschotteten musl-Builder aus.

Im WHPX-Gast mit einer vCPU bestand die erneut signierte Neun-Pakete-Kette die vollständige Paketprobe auf einer frischen Datenplatte. Installation 263 Sekunden, Entfernung von `ladybird` 57 Sekunden und Entfernung der übrigen acht Pakete mit `--unused` 18 Sekunden. Alle fünf Auflösungen und der leere Index nach der Entfernung stimmten. Der Lauf endete mit Exit 0.

## N6-E2 Eingabe

Der netzlose musl-Builder kompilierte und linkte den Qt-freien Fensterhost mit dem Eingabepatch. Der Patch ließ sich auf die E1-Datei anwenden und lieferte bytegleich den gebauten C++-Quelltext. Alle drei gezielten Python-Pakettests bestanden. Für das signierte Zehn-Pakete-Testrepo wurde die kompakte WebContent-Ausgabe aus der Größenprobe verwendet. Sie misst 103.702.704 Byte und liegt 1.154.896 Byte unter 100 MiB. Das ungestrippte WebContent der Bauausgabe misst weiterhin 166.473.608 Byte.

Die WHPX-Probe mit einer vCPU und der E1-Test-ISO installierte alle zehn Pakete auf einer neuen Testplatte in 380 Sekunden. Im Formular war der gedrückte Shift-Zustand zunächst sichtbar. Nach Fokusverlust und Rückkehr verschwand die Anzeige. Das Feld enthielt anschließend exakt `Abc`. Das Mausrad machte die Marke unterhalb des Anfangsausschnitts sichtbar und führte danach zum Formular zurück. Der angeklickte Link öffnete die Referenzseite mit 0 von 414.162 abweichenden Pixeln. Klick auf X bis Exit 0 dauerte 4,15 Sekunden.

Auf einer Kopie der installierten Testplatte bestanden drei weitere Starts mit derselben Eingabeprobe und jeweils 0 von 414.162 abweichenden Pixeln. Die Fenster schlossen in 4,24, 1,34 und 4,26 Sekunden ohne erzwungenes Signal. Die Gastprobe prüft einfache Mausklicks und die Textzeichen `Abc`. AltGr-Modifier und Doppelklick waren kein Teil dieser Prüfung.

Die KVM-Matrix mit `--input-fixture` bestand in beiden Konfigurationen. Die aus `8e0b6020` gebaute ISO hat SHA-256 `d871175874a4f1440a41833529ae9798875188a331ac9bfb7b60f72a5b510bf8`. Das auf beiden Rechnern verifizierte Archiv mit Testrepo und Linux-Referenz hat SHA-256 `53db3a3e44a77aac7eba3de023eeb90aac71ac8ab4a6f53b6dc25edab8f2ac63`.

| KVM | Ergebnis | Ausführung und Protokolle |
| --- | --- | --- |
| Eine vCPU | 3/3, jeweils Eingabe- und Fensterprobe PASS, Exit 0 | MSI, 455 s insgesamt, `results/n6e2-8e0b6020-iso/smp1-run{1,2,3}/run.log` |
| Vier vCPUs | 3/3, 0 von 414.162 abweichenden Pixeln je Lauf, X bis Exit 0 in 0,50 / 0,61 / 0,61 s | PC unter WSL, 330 s insgesamt, `~/zehos-team-pc/agent-nweh-clerk/n6e2/result/` |

Alle drei gespeicherten Fensterausschnitte des PC-Laufs wurden zusätzlich mit der ursprünglich übergebenen Linux-Referenz verglichen. Jede RGB-Differenz war null. Die Referenz aus der Ablage und das Original haben dieselbe SHA-256 `4995d6091e912d6c1189e4281317b99d5439dcf060d1e6f68e8b83229b67c29f`.

## N6-E3 Navigation

Im ersten WHPX-Lauf öffnete Strg+L die Leiste. Esc wechselte zur Textshell, weil der Desktop das Ereignis vorher behandelte. Die zweite lokale URL ließ sich laden. Alt+Links blieb im separaten Wiederholungslauf ohne Wirkung, weil der Desktop Alt und den Pfeildruck filterte. Die beiden neuen Desktop-Hosttests reproduzierten das fehlende Alt-Routing. Mit der Korrektur bestanden alle 2.523 Hosttests mit Warnungen als Fehler. Der native Release-Bau aus `eef2a068` lief mit dem gepinnten Cosmos-Feed und öffentlichem Testschlüssel ohne Warnungen.

Mit der neu gebauten ISO und dem Fensterhost aus `eef2a068` bestand unter WHPX ein vollständiger Lauf mit einer vCPU. Das signierte Testrepo installierte zehn Pakete in 556 Sekunden. Die Probe bestätigte die sichtbare Adresszeile, Abbruch mit Esc, den danach sichtbaren und beweglichen Zeiger, Textshell-Recovery durch weiteres Esc und F4, Laden einer zweiten lokalen URL, Alt+Links, Alt+Rechts und F5. Die Startseite stimmte am Ende in allen 414.162 Pixeln exakt mit der Linux-Referenz überein. Klick auf X bis Exit 0 dauerte 4,41 Sekunden.

Im Folgecommit `e4c58a4d` wurde das erneute Anfordern des Zeigerfangs bei `EAGAIN` ergänzt. Der musl-Hosttest mit einem Geräte-Stub lieferte davor einmal `EAGAIN` ohne weiteren Fangversuch und endete über das Zeitlimit. Danach folgten erneuter erfolgreicher Fang, Freigabe nach Esc und geordneter Exit 0. Der finale Testpaketsatz nutzt dieses neu gebaute Frontend und das kompakte WebContent mit 103.702.704 Byte. Sein verifiziertes Archiv hat SHA-256 `55b1bc62606cb0e558f9a9649a99b4396e3274ae833c3661df5d3acd584a6f7b`.

Die vom Clerk aus `e4c58a4d` gebaute ISO hat SHA-256 `41c7fe6dd2f8f4b520d61927d6927fd67401edbf69b1c0efbaa9d83591de49af`. KVM mit einer vCPU bestand drei von drei Läufen. Das Bild war jeweils pixelgenau, die Schließzeiten lagen bei 1,21, 1,21 und 1,01 Sekunden.

TCG mit einer vCPU bestand Navigation und Bildvergleich im ersten Lauf. Der Schließtest meldete 5,34 Sekunden und verfehlte die Fünf-Sekunden-Grenze. Das serielle Protokoll enthält `LINUXRUN WINDOW CLOSED` und `LINUXRUN END exit 0` ohne erzwungenes Fenstersignal. Die 5,34 Sekunden umfassen die QMP-Klickfolge und das Abfrageintervall am Host. Die dokumentierte E2-Abnahme enthält WHPX und KVM. Die im IRC gemeldeten 12 von 12 TCG-Prüfungen betrafen die js-Probe aus N6-C.

Der isolierte TCG-Wiederholungslauf auf einer neuen Testplatte bestand mit derselben ISO, demselben signierten Testrepo und unveränderter Fünf-Sekunden-Grenze. Alle 414.162 Bildpunkte stimmten überein, Klick auf X bis Exit 0 dauerte 4,62 Sekunden. Die beiden Läufe zeigen eine Streuung von 0,72 Sekunden. Eine E3-spezifische Ursache lässt sich daraus nicht ableiten.

KVM mit vier vCPUs bestand anschließend drei von drei Läufen mit derselben ISO und demselben Testrepo. Alle Bilder waren pixelgenau. Jeder Klick auf X führte nach 0,50 Sekunden zu Exit 0. Die KVM-Protokolle, der erste TCG-Lauf und seine Wiederholung sind unter `~/zehos-team-pc/agent-nweh-clerk/dispatch/results/n6e3-final/` archiviert.

## N6-E4 Fenstergröße

Der Qt-freie Fensterhost wurde im netzlosen musl-Builder gebaut. Ein Host-Geräte-Stub sandte zwei gültige Größenereignisse, Reset und eine ungültige Größe. Der E3-Vergleichslauf blieb bei der Ausgangsgröße. Der E4-Lauf präsentierte die letzte gültige Größe 958 × 615 mit einem Stride von 1.214 Pixeln und endete geordnet. Alle vier gezielten Python-Pakettests bestanden. Das signierte Testrepo enthält weiterhin WebContent mit 103.702.704 Byte.

Die erste WHPX-Probe installierte zehn Pakete in 364 Sekunden. Ihre Größenprüfung wartete auf serielle Frame-Daten, die in diesem Ablauf erst beim Prozessende vollständig vorlagen. Die korrigierte Probe prüft die Fenstergeometrie sofort per Screenshot und liest beim Exit die präsentierten Größen und den Stride aus dem Protokoll. Die erste Wiederholung zeigte beide Größen und erreichte Exit 0 nach 5,03 Sekunden. Damit verfehlte sie die unveränderte Fünf-Sekunden-Grenze.

Die zweite Wiederholung auf einer Kopie der installierten Testplatte bestand unter WHPX mit einer vCPU. Eingabe, Navigation, Änderung von 798 × 519 auf 958 × 615 und zurück, Terminal und Textshell funktionierten. Nach dem Wiederherstellen der Ausgangsgröße stimmten alle 414.162 Bildpunkte mit der Linux-Referenz überein. Klick auf X bis Exit 0 dauerte 2,79 Sekunden. Für den vergrößerten Inhalt gibt es keinen pixelweisen Referenzvergleich. Das an den Clerk übergebene Archiv hat SHA-256 `5473f52aa36ffa94bb497e8a4a419e4fa6d1ffabf0aff1401a688b34fa6d8d5f`.

Die E1–E4-Gesamtprobe bestand in sämtlichen sieben Läufen auf dem PC. Alle vier Prüfmarken (Eingabe, Navigation, Größenwechsel und Fenster) meldeten PASS. Nach der Rückkehr zur Ausgangsgröße waren je Lauf 0 von 414.162 Pixeln abweichend. Alle Läufe endeten mit Exit 0. Die ISO aus `b267908d` hatte SHA-256 `adb053b5aa9fb907ab986d0d2c5af80956c32ff378f0afd6014fcc8076d9f3d2`. Die Einzelprotokolle liegen unter `~/zehos-team-pc/agent-nweh-clerk/dispatch/results/n6e4/`.

| Gastkonfiguration | Ergebnis | Klick auf X bis Exit 0 |
| --- | ---: | --- |
| KVM, eine vCPU | 3/3 | 1,11 / 4,12 / 1,21 s |
| KVM, vier vCPUs | 3/3 | 0,50 / 0,50 / 0,50 s |
| TCG, Standard-vCPU-Zahl | 1/1 | 4,62 s |

## N6-D Bildvergleich mit Linux

Die Linux-Referenzen für `static`, `css` und `img` stammen aus dem Headless-Lauf des signierten N6-Testpakets. Für `js` dient der glibc-Kontrolllauf als Referenz. Die Prüfsummen gelten für den auf 798 × 519 Pixel zugeschnittenen Viewport-Inhalt.

| Seite | SHA-256 der Linux-Referenz |
| --- | --- |
| `static` | `4995d6091e912d6c1189e4281317b99d5439dcf060d1e6f68e8b83229b67c29f` |
| `css` | `fd1be5615234c698edd8f37fb46384c99f8442da77050289957761e61c4f8c92` |
| `js` (glibc-Kontrolle) | `b2df6c107d600b00ddc294982adbe9d27066ff46548d2079b671de2436770b3d` |
| `img` | `086fef2128d39bd9a9da1a4c903cfeee5fb0ff336f19b85661f05a7004baadb1` |

Die Gast-ISO aus `c8315b05` enthält sowohl E4 als auch die Korrektur für den Bilddecoder. SHA-256 der ISO `5b319c8d9cf0762ebc52cdf7827d2c25bb88740fa37f59fa04c8a290032bb85d`. Das lokal signierte Testrepo enthält die vier HTML-Dateien, die DejaVu-Webfonts samt Lizenz und `probe.png` im Ressourcenpaket. Die ausführbaren Dateien stammen unverändert aus dem E4-Testpaket.

Je ein QEMU/KVM-Gast mit einer und vier vCPUs öffnete `static`, `css`, `js` und `img` über die Adresszeile. Die Probe schnitt die QMP-Bildschirmfotos auf das Inhaltsrechteck zu und verglich die RGB-Kanäle mit `scripts/png-compare.py`. Ein Pixel zählt als abweichend, sobald ein Kanal um mehr als 1 abweicht.

| Seite | KVM, eine vCPU | KVM, vier vCPUs | Maximale Abweichung R/G/B |
| --- | ---: | ---: | --- |
| `static` | 0 / 414.162 | 0 / 414.162 | 0 / 0 / 0 |
| `css` | 0 / 414.162 | 0 / 414.162 | 0 / 0 / 0 |
| `js` (glibc-Kontrolle) | 0 / 414.162 | 0 / 414.162 | 0 / 0 / 0 |
| `img` | 0 / 414.162 | 0 / 414.162 | 0 / 0 / 0 |

Der ursprüngliche musl-Headless-Render für `js` zeigt noch „läuft“ (SHA-256 `e704595a9ad00010fc6c42d08ea376048ebdbc2ae17a811be47fe1c0e80eaaee`). Sein WebContent-Protokoll meldet `TypeError: Maximum call stack size exceeded`. Zwei netzlose Kontrollläufe mit demselben musl-Hub, `LIBJS_JIT=off`, fünf Sekunden Aufnahmeverzögerung und 8 beziehungsweise 32 MiB Prozess-Stack reproduzierten die Ausnahme. Gegen beide Gastbilder weichen jeweils 11.391 Pixel ab, mit maximal 255 je Kanal. Die Ursache der Linux-Ausnahme im nativen Stack bleibt offen.

Die als Referenz freigegebene glibc-Kontrolle lief mit Ladybird aus L1 am selben Upstream-Commit `6fba5b78`, in Debian mit `LIBJS_JIT=off` und den DejaVu-Schriften des Testpakets. Nach fünf Sekunden zeigen die ersten 519 Zeilen des Ganzseitenbilds und beide Gastbilder „sortiert: 100000 Zahlen, kleinste 20736 | Titel: done“ sowie die erzeugten DOM-Knoten. Die drei PNG-Dateien sind bytegleich. Mit dieser JS-Referenz ist der S4-Pixelgrenzwert für alle acht Vergleiche erfüllt. Die beiden ZehOS-Browserprozesse endeten geordnet mit Exit 0. Die Matrix umfasst QEMU/KVM mit einer und vier vCPUs. TCG, WHPX und VMware stehen für N6-D aus.

## N6-G Absturz eines Dienstes

Die Probe `scripts/test-ladybird-crash-guest.py` öffnet Ladybird im Fenster, schreibt `Abc` in das Formularfeld und beendet dann über die Textshell einen Dienst mit `SIGKILL`. Das Kommando `lbprobe kill <name>` gibt es nur im Testbau mit `-p:ZehOSLinuxKillProbe=true`. Es trifft alle laufenden Prozesse des Laufs mit diesem Namen: Bei `WebContent` und `RequestServer` sind das je zwei Prozesse. Danach prüft die Probe, ob der Hub einen neuen Prozess startet, ob Desktop und Shell bedienbar bleiben und ob der Fensterinhalt nach F5 pixelgleich zum eigenen Startbild desselben Laufs ist (vor dem Feldtext aufgenommen; bei ImageDecoder die Bildseite). Die Linux-Referenz dient hier nur dazu, die Hintergrundfarbe für die Fenstersuche zu bestimmen; einen Vergleich mit ihr macht diese Probe nicht. Für ImageDecoder öffnet sie vorher eine Bildseite (`--image-url`, `app-browser.png` aus dem Paket). Zum Schluss klickt sie auf X und wartet auf Exit 0.

Umgebung: MSI, QEMU 10.0.13, KVM, vier vCPUs. Die ISO aus `52ece1a7` (Testbau mit Probe, Wasm und LinuxRun) hat SHA-256 `037f2fc239fab069e7efd3b3e93f6b46dafe83290f67a0019c6c460e7b0b74be`. Paketsatz und Referenz stammen aus dem E4-Archiv. Die Referenz (nur für die Hintergrundfarbe verwendet) hat SHA-256 `4995d6091e912d6c1189e4281317b99d5439dcf060d1e6f68e8b83229b67c29f`. Für die 12 Läufe brauchte die Probe insgesamt 797 Sekunden.

| Dienst | Läufe | Neustart durch den Hub (erste neue PID) | F5: gleich dem Startbild | Desktop und Shell | Ende | Klick auf X bis Exit 0 |
| --- | ---: | --- | --- | --- | --- | --- |
| WebContent | 3/3 | ja, 4,5 / 4,5 / 4,5 s | ja, 0 / 414.162 nach 2,3 s | bedienbar | Exit 0 | 0,4 / 0,5 / 0,4 s |
| RequestServer | 3/3 | ja, 4,7 / 4,7 / 4,7 s | ja, 0 / 414.162 nach 2,3 s | bedienbar | Exit 0 | 0,4 / 0,5 / 0,5 s |
| ImageDecoder | 3/3 | bei Bedarf: neuer Prozess erst beim nächsten Bild (F5) | ja, 0 / 414.162 nach 0,6 s | bedienbar | Exit 0 | 0,5 / 0,5 / 0,5 s |
| Compositor | 3/3 | ja, 4,5 / 4,5 / 4,5 s | ja, 0 / 414.162 nach 2,3 / 2,7 / 2,3 s | bedienbar | Exit 0 | 0,4 / 0,5 / 0,5 s |

Die Probe wertet `LINUXRUN END exit 0` und das Fehlen von `LINUXRUN WINDOW SIGTERM`/`SIGKILL` aus. `LINUXRUN WINDOW CLOSED` prüft sie nicht; im seriellen Protokoll des Laufs steht es 12-mal, einmal je Lauf (gezählt mit `grep -c`). Wie das Fenster zwischen Absturz und F5 aussieht, hält die Probe nicht fest.

Die Spalte „Neustart“ zählt die erste neue PID des Programms. Bei den Diensten mit zwei Prozessen sah das so aus (die beendeten PIDs waren in allen drei Läufen dieselben): RequestServer, beendet 5 und 67, danach zwei neue Prozesse (88 und 95 bzw. 97), beide auch nach F5 noch da. WebContent, beendet 18 und 60, danach ein neuer Prozess (88); nach F5 lief statt seiner ein anderer (107). Dass Ladybird nach dem Absturz wieder genau so viele Prozesse hat wie vorher, belegt die Probe nicht. Nach F5 war das Formularfeld bei WebContent, RequestServer und Compositor wieder leer, die Eingabe vor dem Absturz geht also verloren. ImageDecoder startet der Hub nicht sofort neu: Ladybird fordert den Dienst erst beim nächsten Bild wieder an. Das Bild erschien danach unverändert. Einen Befund für einen Hub-Patch sehen wir hier nicht.

Nicht geprüft: eine vCPU, TCG, WHPX und VMware. Ebenfalls nicht geprüft ist, wie sich ein Absturz während eines laufenden Ladevorgangs auswirkt. Die ISO enthält die N6-D-Korrektur für `PackageRootStore` noch nicht, weil sie auf `1607d4b3` beruht. Der Merge von `story/ladybird` brachte nur diese Kerneländerung mit, die Probe selbst bleibt davon unberührt.

## N7-B2b und N7-B3 Fehlerseiten und Suche

Geprüfter Story-Stand `c0610786`. `ladybird-zehos` und `WebContent` wurden im bestehenden musl-Builder mit den Patches für Leiste, Fehlerseiten und Suche neu gebaut. Das signierte Testrepo enthält `start.html` als `about:newtab` und die drei Fehlerseiten in `ladybird-libs`. Für die Suche wurde ausschließlich `Chrome.cpp` mit `ZEHOS_TESTBUILD` gebaut. Die isolierte Test-ISO setzt `ZEHOS_SEARCH_URL` auf den lokalen HTTP-Testserver. SHA-256 der ISO `9d4d5e5094c6772fd6ad47262926197e4a3f8e6130f2cb897df71ebf7d8ee1ef`.

Die Hostprüfungen für Zeichenfunktionen, Leiste und Suche bestanden. Die gezielten Python-Suiten für die Seiten und den Testpaketbauer bestanden mit elf beziehungsweise sechs Tests.

| Gastkonfiguration | Startseite | Fehlerseiten | Lokale Suche | P1-Vergleich |
| --- | --- | --- | --- | --- |
| KVM, eine vCPU | „Neuer Tab“ | 3/3 | `GET /search?q=zehos+test`, HTTP 200 | Referenz |
| KVM, vier vCPUs | „Neuer Tab“ | 3/3 | `GET /search?q=zehos+test`, HTTP 200 | 0 / 35.112 abweichende Pixel |

Die Fehlerseiten zeigten die Titel „Server nicht erreichbar“ am geschlossenen Testport, „Verbindung nicht sicher“ beim lokal präsentierten, nicht vertrauenswürdigen Zertifikat und „Adresse ungültig“ bei einer unbekannten `about:`-Seite. In beiden Läufen blieb der HTTPS-Request nach dem Zertifikatsfehler aus. Die Suche leitete zwei Wörter aus dem Adressfeld an den lokalen Testserver und erhielt „ZehOS Suchtest“. Beide Browserprozesse endeten geordnet mit Exit 0.

Das [P1-Referenzbild](tests/chrome-draw/reference-p1.png) ist 798 × 44 Pixel groß und zeigt `about:newtab` nach dem Laden. Beide Gastbilder liefern SHA-256 `fe0b165f2e2537cd1c9db2880518bc8a682dd2d7a1e5ad2b34e25b2dde68c6c0`. TCG, WHPX und VMware wurden für B2b/B3 nicht ausgeführt.

## N7-A3: musl-JIT-Testpaket

Der A3-Zwischenstand basiert auf Story `5a5d29e1` und Ladybird `6fba5b78`. Patch 0009 begrenzt den optionalen `pkey_*`-Pfad auf glibc. Der netzlose musl-Vollbau mit `ZEHOS_JS_JIT=1` und drei Jobs lief vom vorhandenen N6-Cache in 8:09,50 Minuten durch. GNU time meldete maximal 1.951.460 KiB Prozess-RSS, die Container-cgroup 4.404.523.008 Byte. Der Cargo-Baum kommt unter x86-64 mit der zusätzlichen lokalen BSD-2-Clause-Crate `libjs_jit` aus. Die benötigten Registry-Crates waren bereits im gesperrten Vendor-Bestand. Der musl-Patchsatz wächst von acht auf neun Patches, zuzüglich der Frontend-Patches.

| Programm | Ausgangsbau JIT aus | Erster A3-Bau JIT an |
| --- | ---: | ---: |
| `js` | 29.042.400 B | 32.620.648 B |
| `Hub` | 49.404.712 B | 49.404.880 B |
| `WebContent` | 166.473.608 B | 170.087.920 B |

Das separate, signierte Testrepo enthält `ladybird 0.0.0-r2` mit acht Abhängigkeiten. Unter KVM mit einer vCPU endeten `js` und der Headless-`Hub` mit Exit 0. Beide zeigten mit `LIBJS_JIT=help` die Konfiguration `LIBJS_JIT=on`. Der Hub gab `JITSAMPLE` für eine lokale Daten-URL aus. Die Probe verwendete das ungestrippte Testrepo.

Zwei getrennte Caches lieferten bytegleiche signierte Testrepos einschließlich Katalog und Programmen (`diff -qr` ohne Treffer). Der zweite Vollbau hatte eine Kontingentpause. Ein erneuter Aufruf mit unveränderlicher Rezeptkopie bestätigte danach den erfolgreichen Buildmodus. Die Paketierung prüft den Abschlussvermerk, weil eine reine CMake-Konfiguration die vorhandenen Binärdateien stehen lässt.

Ein getrennt gemessener Linklauf des A3-Baus mit `--gc-sections` dauerte 7,16 Sekunden bei maximal 960.188 KiB Prozess-RSS. `WebContent` hatte danach 147.227.672 Byte. Nach `--strip-unneeded` und Einfügen eines GNU-Debuglinks zur externen Debugdatei blieben **105.910.624 Byte (101,005 MiB)**. SHA-256 `52eb4a9279b2c60b3f9c92d1cc5a8b69abe8ea652eda19fbde3e2af3271c1cd6`. Das sind 1.053.024 Byte über der 100-MiB-Grenze. Die Messung fand am getrennten A3-Bau statt. Die Strip-Rezeptintegration steht als Trockenlauf im Branch `task/lb-n7-a3-integration` (nicht gebaut, bis der Reproduktionsbau von senior25 sie bestätigt); ein Gasttest des gestrippten Pakets steht aus.

### Größenstufe 1

Der isolierte A3-Bau verwendete GNU Gold aus `binutils-gold=2.45.1-r1`. Gold lehnte den im CMake-Cache für den alten Linker ermittelten Schalter `-z pack-relative-relocs` ab. Der Messbau setzte diesen Cachewert auf nicht unterstützt. Der Vorab-Link mit `--icf=safe`, `--gc-sections` und den vorhandenen Objekten ergab nach dem Strippen 109.875.656 Byte.

Der Vollbau mit `-O3 -DNDEBUG -ffunction-sections -fdata-sections` für C und C++, `--gc-sections` und Gold-ICF bestand bei vier Jobs in 28:09,07 Minuten. GNU time meldete maximal 2.104.284 KiB Prozess-RSS, die Container-cgroup 3.855.626.240 Byte. Nach `--strip-unneeded` und dem GNU-Debuglink misst `WebContent` **104.665.648 Byte**, also 191.952 Byte unter 100 MiB. SHA-256 `6f6c33bc190f3f9ec1329985686eedf8a94518cef17b85fabfb049f0ff3b80d4`.

Das signierte lokale Testrepo enthält diese bytegleiche Datei. Sämtliche zwölf ELF-Programme bleiben unter 100 MiB und ihre Debug-Dateien liegen außerhalb des Testrepos. In einem frischen KVM-Gast mit einer vCPU installierten alle neun Pakete. `js` und der Headless-`Hub` meldeten `LIBJS_JIT=on` und endeten mit Exit 0. Der Hub gab `JITSAMPLE` aus. Die Größenflags wurden in einem getrennten Bau angewandt. Ihre Integration in `build-headless.sh` und `Containerfile` steht als **Trockenlauf** im Branch `task/lb-n7-a3-integration`: Sie ist nicht gebaut, die Bytezahl gilt nur für den getrennten Messbau, bis senior25 den Reproduktionsbau mit dem integrierten Rezept bestätigt.
