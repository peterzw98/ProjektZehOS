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

Alle drei Läufe endeten ohne erzwungenes Fenstersignal. Exit 0 belegt das Ende des gesamten Laufs. Verbleibende Hilfsprozesse können dabei vom Runner beendet werden. Eine Hostprobe mit blockierendem Geräte-Stub bestätigte `PRESENT → EINTR → CLOSE` beim Stoppen des Workers. Ein verdecktes Fenster wurde dafür im Gast nicht geprüft. Die KVM-Abnahme mit je drei Läufen für SMP 1 und 4 steht aus.
