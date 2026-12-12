# Ladybird ohne Qt für ZehOS vorbereiten

Der Qt-freie Vollbau und die ELF-Prüfung aller zwölf Ziele liefen in WSL ohne Container-Netz. Die Programme und Ressourcen liegen in einem signierten lokalen Testrepo.

## Bedienung, Installation und Grenzen (Stand `master`)

Die Bedienung des Fensters (Adressleiste, Tabs, Lesezeichen), die Installation aus einem lokalen Testrepo und die Grenzen stehen im [Handbuch](../../docs/handbuch/APPS.md#ladybird-native-pakete). Kurz, mit dem Beleg je Punkt in dieser Datei und in der [Abnahme](ABNAHME.md):

| Aussage | Stand |
| --- | --- |
| Installation `pkg install --from <Testrepo> ladybird` (bis PKG-B `pkg native update/install`), Menüeintrag **Ladybird** | belegt mit lokalem Testrepo und Testschlüssel (N6-B, N6-E1); Kernel nur mit `-p:ZehOSLinuxRun=true`; veröffentlicht als `0.0.0-r2` (JIT-Bau) in `catalog2` seit #885; Installation über den Server ohne `--from` im Gast belegt (KVM, eine vCPU, Kernel von `master` mit LinuxRun) |
| Adressleiste, Verlauf, Neuladen, Fehler- und Startseiten, Suche | belegt (N6-E3, N7-B2b/B3); Suche nur gegen einen lokalen Testserver |
| Tabs (höchstens acht), Strg+T/W/Bild↑↓, Überlaufliste | belegt (N7-B4, `ui-zehos-7-tabs.patch`); Abnahme siehe [N7-B4-Bericht](../../docs/superpowers/plans/2026-12-04-ladybird-n7b4-abnahme.md) |
| Lesezeichen (Strg+D, Stern, Leiste), dauerhaft nur mit `capability=files`, Konto und Datenplatte | belegt (N7-B5, `ui-zehos-8-lesezeichen.patch`); Abnahme siehe [N7-B5-Bericht](../../docs/superpowers/plans/2026-12-04-ladybird-n7b5-persistenz.md) |
| Rezeptstandard ohne JIT (`ZEHOS_JS_JIT=0`); das veröffentlichte Paket `0.0.0-r2` ist der JIT-Bau, JIT ab Werk an, `LIBJS_JIT=off` schaltet ab | JIT-Bau mit Fenster belegt (#866: Fensterprobe pixelgleich, `js` 12/12, `LIBJS_JIT=help` meldet `on`, KVM 1 und 4 vCPUs); Abweichung von Tor N6-Z „JIT aus“ von Peter freigegeben (#885) |
| Gast-RAM: geprüft mit 2 GiB; Startseite ab 450 MiB, 384 MiB nicht | belegt ([N6-H2-Kennzahlen](../../docs/superpowers/plans/2026-12-02-ladybird-n6-h2-kennzahlen.md)); `memory-mib=1536` (Manifest, seit Paket 3c) wertet der Kernel noch nicht aus |
| Schreiben nur in `~/.ladybird` und `~/Downloads`, je 64 MiB Nettowachstum je Start | Kernel belegt ([Linux-ABI](../../docs/LINUX_ABI.md), `LinuxHome`); Downloads im Browser (N7-B6, `ui-zehos-9-downloads.patch`): drei KVM-Läufe, Dateien bis etwa 32 MiB je Download (Teil- und Zieldatei teilen das Kontingent); TCG und VMware offen |
| VMware, echte Hardware, Plattformmatrix, TCG-Zeiten für Tabs und Lesezeichen, WHPX für Tabs und Lesezeichen | **offen** |

## Quelle und Patches

Ladybird `6fba5b78a1043fe93b3451204e04dcc0e3bd983a` stammt aus dem [Quellarchiv des Upstreams](https://codeload.github.com/LadybirdBrowser/ladybird/tar.gz/6fba5b78a1043fe93b3451204e04dcc0e3bd983a).

```text
SHA-256  28adad1c17dc31c0d1b7f6e95dc86e572c8863238a26f47823269498a688e4f5
```

`ENABLE_GUI_TARGETS=OFF` lässt `Services` und Teile der Browserbibliotheken aus. Der neue Schalter `ENABLE_QT_FRONTEND=OFF` lässt bei `ENABLE_GUI_TARGETS=ON` nur die Qt-Suche und das UI-Frontend aus. Der Hub und seine Dienste bleiben in der Zielmenge. Patch 0006 lässt für curl die vcpkg-Features `openssl` und `websockets` stehen. Brotli, HTTP/2, HTTP/3 und zstd sind für die gemeinsame N5-C-Laufzeit vorerst deaktiviert. Patch 0007 bindet `CURL::libcurl` an die N5-C-Bibliothek, sobald `ZEHOS_SYSROOT` gesetzt ist. Die CMake-Suchparameter allein hatten den vcpkg-Config-Import nicht überstimmt.

Die ersten vier musl-Patches stammen aus `task/ladybird-n1d2-alles` bei `99fb75b7` und umfassen 87 geänderte Zeilen. Der Qt-Patch fügt fünf Zeilen hinzu und entfernt zwei. Der curl-Feature-Patch und der FFmpeg-Feature-Patch fügen jeweils eine Zeile hinzu und entfernen fünf. Der Sysroot-Import für curl fügt 14 Zeilen hinzu und entfernt eine.

Patch 0009 begrenzt die optionalen `pkey_*`-Aufrufe auf Linux x86-64 mit glibc. Für musl verwendet der JIT den vorhandenen `mprotect`-Pfad mit getrennten RW- und RX-Phasen.

```sh
recipe="$PWD/pkgs/ladybird"
# Versionsreihenfolge (0001..0009, ui-zehos-1..15); die Shell-Reihenfolge stellte ui-zehos-10..13 vor ui-zehos-2.
for patch in $(ls "$recipe"/patches/*.patch | sort -V); do
    git -C "$src" apply --check "$patch"
    git -C "$src" apply "$patch"
done
```

## Cargo-Quellen für den netzlosen Bau

Die Lockdatei im Hauptverzeichnis enthält 423 Registry-Pakete mit Prüfsumme und 32 lokale Einträge. Die zweite Lockdatei gehört zu Flap. Das Skript vendort beide mit `--locked` und prüft beide Metadatensätze mit leerem Cargo-Cache und `--offline`. Erzeuge das Archiv unter Linux oder WSL mit GNU tar und GNU Coreutils. Im Alpine-Builder wird es nur entpackt und verwendet.

```sh
bash pkgs/ladybird/prepare-cargo-vendor.sh "$src" "$work/cargo-vendor.tar.gz"
```

Mit Cargo 1.96.1 waren zwei Archive aus dem gefüllten lokalen Cache bytegleich. SHA-256 `72c04cc0d742a039c921bc4adcc7f50b21b2fdd12d21355fc508851387d5a149`. Cargo 1.98.0 aus dem N3-D-Container hat beide Lockdateien aus dem entpackten Archiv ohne Netzwerk und ohne vorgefüllten Registry-Cache aufgelöst. Nach dem Entpacken liegen `.cargo/config.toml` und `vendor/` nebeneinander. Cargo bestimmt den Vendor-Pfad relativ zum Elternordner von `.cargo`. [Cargo-Dokumentation](https://doc.rust-lang.org/cargo/reference/config.html#config-relative-paths)

## Vorbereitung mit Netz

Vor der Konfiguration werden der N3-D-Sysroot mit den N5-C-Bibliotheken und das Cargo-Archiv bereitgestellt. Der Bausysroot braucht außerdem die Linux-UAPI-Header `linux`, `asm` und `asm-generic` aus `linux-headers=7.0.0-r1` des N3-D-Builders.

Der HSTS-Datensatz von Chromium `9b11d8e5ba397c2b843defa634210e8baabfc925` gehört nach `$cache/HSTSPreload/transport_security_state_static.json`. SHA-256 nach Base64-Dekodierung `fafed0c6c578cd51575a9808137db1268b44c55b31b41dd5a1ff1d5b8e475018`. Ladybirds HSTS-Generator erzeugte aus dieser Datei Header und Implementierung. [Chromium-Datensatz](https://chromium.googlesource.com/chromium/src/+/9b11d8e5ba397c2b843defa634210e8baabfc925/net/http/transport_security_state_static.json?format=TEXT)

Baue das Zusatzimage mit den versionierten Werkzeugen. `base_image` bezeichnet das bereits lokal gebaute N3-D-Image mit Manifest-Digest. Dieser Schritt braucht Zugriff auf Alpine. Halte den ermittelten Digest für alle folgenden Läufe fest.

```sh
podman build --pull=never --build-arg "ZEHOS_BUILDER_IMAGE=$base_image" \
    -t localhost/zehos-ladybird-builder pkgs/ladybird
podman image inspect --format '{{.Digest}}' localhost/zehos-ladybird-builder
```

Lege den Arbeitsordner auf dem nativen WSL-Dateisystem an. Er enthält `source/`, `build/`, `sysroot/`, `cache/`, `host-home/` und den Story-Stand `f9a04c9b` mit der N3-D-Toolchain unter `project/`. vcpkg liegt am Baseline-Commit `8f363bdc11359ede4bc51e5eb32a2617538049c8` als echtes Verzeichnis unter `source/Build/vcpkg-distribution/`. Im Container zeigen `source/Build/distribution` auf `/work/build` und `source/Build/caches` auf `/work/cache`.

Der geprüfte Lauf übernahm den vcpkg-Quellcache aus der früheren musl-Probe desselben Commits. SHA-256 des dort gebauten vcpkg-Programms `a47694e8a09c49991e8689b0e1e11daf6459353b7f8e38870211b5681bbd68a7`. Bei leerem Cache für den unten gezeigten vcpkg-Aufruf während der Vorbereitung `--network=none` weglassen und `--fetch` an den Python-Aufruf anhängen. Die Portrezepte prüfen ihre Quellarchive. Der optionale lokale Binärcache liegt unter `cache/vcpkg-binary-cache/` und wird beim Restore über die vcpkg-ABI-Hashes bestimmt.

## Netzloser Bau

Setze `image` auf `localhost/zehos-ladybird-builder@sha256:…` mit dem festgehaltenen Digest. Der vcpkg-Lauf ohne `--fetch` befüllt `build/vcpkg_installed/`.

```sh
podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
    --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$work:/work:rw" --workdir /work/source \
    --env HOME=/work/host-home --env LADYBIRD_SOURCE_DIR=/work/source \
    --env LADYBIRD_MAIN_SOURCE_DIR=/work/source --env VCPKG_ROOT=/work/source/Build/vcpkg-distribution \
    --env VCPKG_FORCE_SYSTEM_BINARIES=1 --env VCPKG_MAX_CONCURRENCY=2 \
    --entrypoint /usr/bin/python3 "$image" \
    Meta/ladybird.py deps --preset Distribution --cc gcc --cxx g++ --jobs 2

mkdir -p "$work/vendor-bundle"
tar -xzf "$work/cargo-vendor.tar.gz" -C "$work/vendor-bundle"
podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
    --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$work:/work:rw" \
    --volume "$PWD/pkgs/ladybird/build-headless.sh:/build-headless.sh:ro" \
    --entrypoint /bin/bash "$image" /build-headless.sh /work 2
```

Mit `--env N6_CONFIGURE_ONLY=1` endet der Container nach erfolgreicher Konfiguration und Prüfung der RequestServer-Linkzeile. Der Vollbau misst Laufzeit und maximalen Prozess-RSS mit GNU time. Wenn verfügbar, schreibt er das Speichermaximum des Containers nach `build/memory-peak-bytes.txt`.

Compiler und Laufzeitprüfung bestätigten für den RequestServer `curl/curl.h`, `libcurl.so.4`, `libcrypto.so.3` und `libssl.so.3` aus dem N5-C-Sysroot. Der vcpkg-Curl-Overlay enthält zwei lokale Änderungen am Connection-Polling, die N5-C nicht übernimmt. Gleichzeitige Requests und Wiederverwendung einer Verbindung sind deshalb Teil der Netzabnahme in N6-F.

Für den Vollbau werden die Hub-Dienste und `js` als Ziele gewählt. Der Build deaktiviert `cpptrace`, damit LibGC libdwarf unter LGPL nicht statisch einbindet. LibGC nutzt den Upstream-Fallback mit `backtrace.h`, sofern der Header verfügbar ist. Patch 0008 schaltet das Vulkan-Feature von FFmpeg und damit seine libdrm-Anbindung ab. Der Software-Decoder dav1d bleibt erhalten. `js` verwendet wie in der N1-Probe das statische ncursesw-Archiv des versionierten Build-Images.

## Bauprotokoll und Lizenzen

Der erste Vollbau absolvierte mit zwei Jobs 2.814 Ninja-Schritte in 1:48:34. GNU time meldete 3.283.052 KiB maximalen Prozess-RSS, die Container-cgroup 7,18 GiB Speichermaximum. Die erste ELF-Prüfung fand zwei zusätzliche dynamische Abhängigkeiten im Builder. Für den geprüften Endstand wurde FFmpeg ohne Vulkan neu gebaut. `js` wurde mit statischem ncursesw neu gelinkt. Der anschließende inkrementelle Build für die FFmpeg-Änderung lief 14,41 Sekunden. Der zweite Vollbau und der Vergleich der ELF-Dateien stehen in der [N6-B-Abnahme](ABNAHME.md).

Bei allen zwölf finalen ELF-Dateien waren die Laufzeitbibliotheken im N3-D/N5-C-Sysroot auflösbar. Der musl-Loader des Builders war bytegleich mit dem aus dem Sysroot. Die Prüfung fand keinen ELF-Suchpfad und keine dynamischen Abhängigkeiten von Qt, libdwarf, libdrm oder ncursesw.

Das Lizenzinventar erfasste 38 statisch eingebundene vcpkg-Archive aus 27 Ports mit Lizenztext sowie die Lizenzangaben aller 423 vendorten Rust-Abhängigkeiten. Statisches ncursesw kommt zusätzlich aus dem versionierten Alpine-Build-Image.

## N6-B im lokalen Testrepo

`ladybird` enthält die zwölf Programme unter `/usr/lib/ladybird/bin/`. Der vorgesehene Headless-Aufruf nimmt eine URL entgegen, etwa `run --pkg /usr/lib/ladybird/bin/Hub --headless=text --disable-sandbox file:///data/static.html`. Der Lauf dieses Programms im Gast gehört zur Headless-Abnahme. `ladybird-libs` enthält die Ressourcen des statischen Baus und die Lizenztexte der vcpkg-Ports. `icu-data` installiert die vom Programm relativ zur eigenen Datei gesuchten Daten unter `/usr/lib/ladybird/share/Lagom/icu/`. `fonts-dejavu` enthält DejaVu 2.37 und die Konfiguration für das in Ladybird statisch gelinkte Fontconfig. `musl`, `libcxx`, `openssl`, `libcurl` und `ca-certificates` ergänzen die Kette aus N3-D und N5-C. Der Desktop-Einstieg `/usr/bin/ladybird` gehört zu N6-E.

Der Rezeptschalter `ZEHOS_JS_JIT` steht standardmäßig auf `0`. Setze ihn im Builder auf `1`, um `ENABLE_JS_JIT=ON` zu konfigurieren. Paketieren erfolgt dann mit `scripts/build-ladybird-test-repo.py --jit` in ein neues, separates Testrepo. Der Paketname bleibt `ladybird`, die Version lautet `0.0.0-r2`. Der Paketbauer prüft den CMake-Cache und verlangt `--jit` für einen JIT-Bau. Im Gast zeigt `run --pkg LIBJS_JIT=help /usr/lib/ladybird/bin/js -c 1+1` die wirksame Konfiguration. `LIBJS_JIT=off` schaltet den JIT zur Laufzeit ab.

Entpacke das [offizielle Archiv `dejavu-fonts-ttf-2.37.tar.bz2`](https://dejavu-fonts.github.io/Download.html) nach Prüfung der SHA-256 `fa9ca4d13871dd122f61258a80d01751d603b4d3ee14095d65453b4e846e17d7`. Die fünf vorhandenen Laufzeitpakete liegen mitsamt `manifest.toml` und `files/` unter `$work/packages/<id>/`. Verwende einen eigenen Testschlüssel. Für den Gastbau wird nur dessen `public.b64` gebraucht.

```sh
python3 scripts/build-package.py keygen "$test_key_dir"
python3 scripts/build-ladybird-test-repo.py \
    --work "$work" --dejavu "$dejavu" --key "$test_key_dir/private.pem" --repo "$repo"
ZEHOS_QEMU_SMP=1 python3 scripts/test-ladybird-package-guest.py \
    --iso "$iso" --repo "$repo" --work "$run1" --accel kvm
ZEHOS_QEMU_SMP=4 python3 scripts/test-ladybird-package-guest.py \
    --iso "$iso" --repo "$repo" --work "$run4" --accel kvm
```

Baue das Test-ISO mit `-p:ZehOSPackageKeyPath=<Testschlüsselordner>/public.b64` (LinuxRun ist seit #932 Standard). Im Gast lädt `pkg install --from /data/testrepo ladybird` die signierten Kataloge und installiert dann die Kette. Die Probe prüft die Installation und Entfernung auf jeweils einer neu erzeugten Datenplatte. Sie startet keinen Browser.

### Gestrippte Pakete

`build-headless.sh` linkt mit `-Wl,--gc-sections` und prüft das auf der WebContent-Linkzeile. Das Testrepo baust du mit `--strip --debug-dir <Ordner>`: `build-ladybird-test-repo.py` paketiert Kopien mit `strip --strip-unneeded`, legt die Debuginfo als `<Name>.debug` (mit `.gnu_debuglink`) in den Ordner außerhalb des Pakets und bricht bei Dateien ab 100 MiB ab. Dateien ab 50 MiB werden mit Größe und SHA-256 ausgegeben. Der Messwert am echten Bau steht noch aus (Bauplatz).

### ELF, Lizenzen und erneutes Linken

Führe die beiden Prüfungen im selben netzlosen Builder wie den Vollbau aus, mit `$work` unter `/work` und dem Rezept unter `/recipe`. Die Relink-Probe braucht einen beschreibbaren Ordner zur Ablage der Kopien.

```sh
bash /recipe/check-headless.sh /work > /work/elf-und-lizenzen.txt
python3 /recipe/check-lgpl-relink.py /work/build /work/relink > /work/relink.txt
```

Das ELF-Skript verwendet den musl-Loader aus dem Sysroot und protokolliert die Auflösung, die statischen Archive je Programm und die Lizenzangaben der Rust-Vendor-Quellen. Der Lizenztest meldet aus `libavutil-ladybird.a` die tatsächlich wirksame Lizenz und Konfiguration. FFmpeg 9.0.2 meldete `LGPL version 2.1 or later`. `--enable-gpl`, `--enable-version3` und `--enable-nonfree` fehlten, und `--disable-vulkan` war gesetzt. [FFmpeg-Lizenzhinweise](https://ffmpeg.org/legal.html)

Die vcpkg-Ports libidn2 2.3.7 und libunistring 1.2 liefern laut ihrem `copyright` jeweils die Bibliothek unter LGPL-3.0-or-later oder GPL-2.0-or-later. Für die statischen Bibliotheken in diesem Testbau wird LGPL-3.0-or-later gewählt. Die Probe kopiert die betroffenen vcpkg-Archive, ergänzt je Archiv ein Testsymbol und linkt die betroffenen Programme mit der gespeicherten Ninja-Linkzeile erneut. Der Linker muss jedes Testsymbol aus der Ersatzkopie auflösen. Das Original aus dem Vollbau und der signierte Paketsatz behalten ihren Inhalt.

Der Paketsatz bleibt auf die lokale Abnahme beschränkt. Für eine spätere Weitergabe müssten zusammengehörige Quellarchive, Port-Patches, Anwendungsobjekte, Werkzeuge und Linkanweisungen bereitgestellt werden. [LGPL 2.1, Abschnitt 6](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html) · [LGPL 3, Abschnitt 4](https://www.gnu.org/licenses/lgpl-3.0.html)

## N6-E1 ZehOS-Fenster

`ui-zehos-1-host.patch` fügt das Qt-freie Ziel `ladybird-zehos` hinzu. Setze beim Aufruf von `build-headless.sh` im Container zusätzlich `N6_WITH_ZEHOS_FRONTEND=1`. Der Builder verwendet die Header und die Bibliothek aus dem N3-D-Sysroot.

Für ein lokales Menü-Testrepo baue zusätzlich `libzehos` unter `$work/packages/libzehos` und übergib `--with-frontend` an `build-ladybird-test-repo.py`. Der Menüeintrag **Ladybird** startet das ELF unter `/usr/lib/ladybird/bin/ladybird-zehos`. `/usr/bin/ladybird` ist der öffentliche Link darauf. Der ZehOS-Menüstart lädt die im Testpaket abgelegte [static.html](../../experiments/Ladybird.Probe/pages/static.html).

Der Hub besitzt genau einen CPU-View. Das Frontend prüft Pixelformat, Abmessungen und Zeilenabstand in Bytes und übergibt den Stride in Pixeln. Ein eigener Worker hält die letzte Bildkopie und ruft `zehos_present`, `zehos_should_exit` und `zehos_close` auf. Beim Schließen verlässt das Frontend den Hub-Eventloop und zerstört den View. Die Plattformfunktionen ohne E1-Implementierung melden sich beim ersten Aufruf.

Erzeuge die Linux-Referenz mit demselben Bau und denselben Schriften. `Hub --headless=screenshot --disable-sandbox --window-width=798 --window-height=519 --screenshot-path=<Referenz.png> file:///<Pfad>/static.html` kann die ganze Seite speichern. Die Gastprobe verwendet daraus den sichtbaren Bereich und vergleicht jeden RGB-Kanal mit Toleranz 1.

```sh
ZEHOS_QEMU_SMP=1 python3 scripts/test-ladybird-window-guest.py \
    --iso "$iso" --repo "$repo" --reference "$reference" --work "$run1" --accel kvm
ZEHOS_QEMU_SMP=4 python3 scripts/test-ladybird-window-guest.py \
    --iso "$iso" --repo "$repo" --reference "$reference" --work "$run4" --accel kvm
```

Jede Stufe verwendet eine neu erzeugte FAT32-Platte und prüft standardmäßig drei Menüstarts. Das Schließen über X muss innerhalb von fünf Sekunden zu Exit 0 führen.

## N6-E2 Eingabe

`ui-zehos-2-input.patch` erweitert den ZehOS-Worker um `zehos_poll_event`. Der Hub-Eventloop übernimmt die gepufferten Ereignisse für den aktiven View. Der Fensterhost verwendet die Textzeichen des ZehOS-Layouts, Maustasten und Koordinaten aus dem zuletzt gezeichneten Bild sowie die Schritte des Mausrads. Fokusverlust setzt gehaltene Tasten und Maustasten zurück. Die Größenänderung folgt in N6-E4.

`ui-zehos-7-tabs.patch` bereitet die 40 Pixel hohe Tableiste aus N7-B4 vor. Plus und Strg+T öffnen einen Tab, Kreuz und Strg+W schließen ihn. Strg+Bild↑/↓ wechselt zwischen den Tabs. In der Überlaufliste wählen die Pfeiltasten und Enter. Zum Schließen der Liste den Pfeil erneut anklicken oder daneben klicken. Esc bleibt der ZehOS-Recovery vorbehalten. Die Grenze von acht Tabs bestand im Gast (KVM, vier vCPUs, 2 und 6 GiB RAM; der neunte Tab wird abgewiesen, [N7-B4-Bericht](../../docs/superpowers/plans/2026-12-04-ladybird-n7b4-abnahme.md)).

Für die Eingabeprobe ergänze `--input-fixture` sowohl beim Paketbau mit `--with-frontend` als auch beim Gastskript. Der Menüstart lädt dann [form.html](../../experiments/Ladybird.Probe/pages/form.html). Die Probe hält Shift beim Fokuswechsel, tippt `Abc`, scrollt abwärts und wieder zurück und öffnet anschließend den Link zu `static.html`. Bildvergleich und Schließprüfung laufen danach mit derselben Linux-Referenz wie in N6-E1.

## Netzprobe N6-F

`scripts/build-ladybird-net-repo.py` signiert ein N6-B-Testrepo mit einem Testschlüssel neu, hängt dem Paket `ca-certificates` eine Test-CA an und ersetzt `zehos-start.html` durch eine Startseite, die den Host-Testserver aufruft. `scripts/test-ladybird-net-guest.py` startet im Gast Ladybird dreimal je Durchlauf: HTTPS mit Test-CA, HTTP und HTTPS mit nicht vertrauter CA. Geprüft werden 40 gleichzeitige Abrufe, die Auflösung von `DejaVu Sans`, der Zertifikatsfehler („SSL verification failed“) und das geordnete Schließen. Ein Bild-Decoder-Probe-Element (`<img>` mit PNG) wird mitgemeldet; es lädt im Gast nicht (`onerror`), die Abrufe über `fetch` laufen.

Ablauf (`x` bei `--repo` und `--work` des PKI-Schritts ist nur ein Platzhalter für die Pflichtargumente; `$pki` und `$work` sind neue Ordner, `$source` ein N6-B/E1-Testrepo, `$iso` ein ISO mit dem Testschlüssel wie bei N6-B):

```sh
python3 scripts/build-package.py keygen "$key_dir"
python3 scripts/test-ladybird-net-guest.py --iso "$iso" --repo x --pki "$pki" --work x --make-pki-only
python3 scripts/build-ladybird-net-repo.py --source "$source" --key "$key_dir/private.pem" \
    --ca "$pki/ca-a.pem" --start-page "$pki/start.html" --repo "$repo"
ZEHOS_QEMU_SMP=1 python3 scripts/test-ladybird-net-guest.py --iso "$iso" --repo "$repo" --pki "$pki" --work "$work" --accel kvm --runs 3
```

Der Lauf liest den Fehlertext „SSL verification failed“ aus dem Seriellprotokoll (Ausgabe von WebContent), prüft in https keine fehlgeschlagenen TLS-Handshakes (http hat keinen Handshake) und mindestens zwei gleichzeitige Verbindungen; die Zahl der gleichzeitigen Verbindungen wird nur gemeldet.

## N6-E3 Navigation

Über der Seite steht die 44 Pixel hohe Werkzeugleiste (N7-B1, Entwurf `docs/design/ladybird-browser-ui.html`): Zurück, Vor, Neu laden (während des Ladens Stopp) und das Adressfeld, das ruhend den Host hervorhebt; unten in der Leiste läuft beim Laden ein Balken in acht Stufen. Die Seite beginnt unter der Leiste, ein Klick bei y = 44 im Fenster kommt bei Ladybird als y = 0 an. Strg+L oder ein Klick ins Feld öffnet die Adresszeile mit ausgewählter aktueller URL. Eingabe ersetzt die Auswahl; Pfeiltasten, Pos1, Ende, Rücktaste, Entf und Strg+A bearbeiten, Enter lädt die eingegebene Adresse. Tab und Umschalt+Tab führen den Fokus über die Knöpfe, Enter oder Leertaste lösen den fokussierten Knopf aus. Solange die Zeile offen ist, fängt sie den Mauszeiger ein, damit ZehOS das erste Esc an die Anwendung weitergibt. Enter, Esc, ein Klick in die Seite, Fokusverlust und das Schließen des Fensters geben den Zeiger frei. F4 und ein weiteres Esc erreichen wie gewohnt die Textshell. Kann Ladybird die Eingabe nicht als URL aufbereiten, wird das Feld rot, und eine Sprechblase nennt den Grund. Alt+Links und Alt+Rechts wechseln im Verlauf, F5 lädt die aktuelle Seite neu; Klicks auf die Knöpfe wirken genauso. Nach Alt+Tab mit nur einem Fenster muss Alt für einen weiteren Verlaufsschritt neu gedrückt werden.

Für die Navigationsprobe ergänze `--navigation-fixture` beim Paketbau mit `--with-frontend` und beim Gastskript. Der Menüstart lädt `static.html`. Die Probe bricht eine Eingabe mit Esc ab, tippt den lokalen Pfad von [nav.html](../../experiments/Ladybird.Probe/pages/nav.html), prüft den Verlauf in beide Richtungen und lädt die Seite nach einer sichtbaren Änderung neu. Dieselben Schritte laufen danach über Klicks auf Zurück, Vor und Neu laden an den Rasterpunkten des N7b-Plans; ein Klick ins Feld öffnet die Zeile, Fokusverlust über F4 schließt sie. Zuletzt lädt die Probe [klick.html](../../experiments/Ladybird.Probe/pages/klick.html) mit der erwarteten Seitengröße und klickt in die erste und die tiefste klickbare Seitenzeile des Fensters (P1: Fensterzeile 44 und 514; die 4 Inhaltszeilen darunter sind im nicht maximierten Fenster Rand für die Größenänderung); die Seite färbt ihre Felder grün, wenn die Klicks als Seitenzeile 0 und 470 ankommen. Den Abschluss bilden derselbe Referenzvergleich und die Schließprüfung wie in N6-E1.

Das Gastskript sucht die Seite unter der Werkzeugleiste und vergleicht nur den Seitenbereich (P1: 798 × 475) mit der Linux-Referenz; die Referenz muss dafür mindestens so hoch sein wie die Seite. `--chrome P1|P2|P3` wählt das Fensterraster (Standard P1; P2 und P3 sind ohne Frontend ungeprüft). Jeder Lauf speichert die Werkzeugleiste als `ladybird-leiste-<n>.png` im Arbeitsordner und meldet ihre SHA-256 in `LADYBIRD_BAR`. Ein Leistenbild aus dem ersten abgenommenen Gastlauf dient danach über `--bar-reference` als Referenz (höchstens 1 je Kanal); es liegt außerhalb des Repos, nur seine SHA-256 steht in der Abnahme.

## N7-B2 Fehler- und Startseiten

`zehos-seiten/` enthält die deutschen Seiten aus N7-B2a. `scripts/build-ladybird-test-repo.py` legt sie ins Paket `ladybird-libs`: die drei Fehlerseiten als `share/Lagom/ladybird/templates/zehos-fehler-*.html` und `start.html` mit eingesetztem Commit (`Ladybird 6fba5b78 auf ZehOS`) als `about-pages/newtab.html` (`about:newtab`). Der Patch `ui-zehos-6-seiten.patch` (N7-B2b) wählt in `LibWeb/Loader/GeneratedPagesLoader.cpp` die Seite nach dem Fehlertext:

| Fehlertext enthält | Seite |
| --- | --- |
| `SSL verification failed`, `SSL handshake failed` | `fehler-zertifikat.html` („Verbindung nicht sicher“) |
| `Unable to connect`, `Unable to resolve host`, `Unable to resolve proxy`, `Timeout reached` | `fehler-nicht-erreichbar.html` |
| `invalid scheme`, `invalid 'about:' URL`, `No such about page`, `not formatted properly` | `fehler-ungueltig.html` |
| alles andere (etwa HTTP-Fehler ohne Inhalt) oder Vorlage fehlt | Upstream-`error.html` |

Unbekannte Schemata wie `foo:bar` erreichen diese Seiten nicht: `WebView::sanitize_url` nimmt nur Fetch-Schemata an, die Leiste wird rot (N6-E3), und Links darauf gibt Ladybird an externe Programme weiter. Das Frontend schreibt jeden Seitentitel als `ZEHOS_TITLE <titel>` auf stdout. Die Netzprobe prüft damit in `wrongca` die Zertifikatsseite und in der Stufe `unreachable` (`--modes unreachable`) die Seite „Server nicht erreichbar“ und „Erneut versuchen“ (Tab, Enter) nach dem Öffnen des Ports. Derselbe Patch behebt in `ChromeDraw.h` das Face-Leck bei `FT_Set_Pixel_Sizes` und hält Glyphen außerhalb Latin-1 in einer `deque` (Hosttest `tests/chrome-draw/run-host.sh`).

## N7-B6 Download-Panel

`ui-zehos-9-downloads.patch` setzt die Tabs- und Lesezeichen-Patches voraus. Nach dem ersten Download öffnet der Pfeil rechts in der Leiste das Panel. Es zeigt Fortschritt und Fehler, lässt aktive Downloads abbrechen und entfernt abgeschlossene Einträge aus der Liste. Für fehlgeschlagene HTTP-Downloads mit belegtem GET startet „Erneut“ einen neuen Abruf. Bei pausierten Übertragungen setzt „Erneut“ den vorhandenen Download fort.

Ladybird legt `Downloads` unter dem Benutzerordner an, den `HOME` unter `/home/` bezeichnet. Bei `HOME=/` zeigt das Panel den fehlenden Zielordner. Sind Namen bereits vergeben, vergibt der vorhandene Downloader freie Namen mit Nummernzusatz. Der bisherige LibFileSystem-Rückfallpfad legt das Ziel exklusiv an und kopiert die Daten. Dabei kann die Zieldatei vor dem Abschluss kurz sichtbar sein.

Der ZehOS-Menüstart bindet den dauerhaften Downloadordner für angemeldete Konten mit Datenlaufwerk und `capability=files` ein. Im Kopier-Rückfallpfad beanspruchen Teildatei und fertiggestellte Kopie kurz gleichzeitig Platz. Mit frischem 64-MiB-Schreibkontingent und freiem Speicher liegt die praktische Obergrenze einer Datei dort bei etwa 32 MiB. Beim geordneten Fensterschließen beendet Ladybird laufende Downloads und räumt ihre Teildateien auf. Endet der Browser anders (Absturz, Reset, Ausschalten ohne F4/Esc-Ordnung), bleiben Teildateien in `~/Downloads` zurück; sie sind unvollständig und der Benutzer löscht sie von Hand.

„Erneut“ ruft die Adresse mit einem neuen GET ab. Cookies, Referer und weitere Kopfzeilen der ersten Anfrage gehen dabei verloren; Downloads, die davon abhängen (Anmeldung, Einmal-Links), schlagen beim Wiederholen womöglich erneut fehl. Scheitert der neue Start, legt `download_file` einen eigenen Eintrag mit Fehlerstatus an (Lesestand des Patches, nicht im Gast gelaufen); fehlt dagegen schon der Zielpfad, bleibt die alte Zeile unverändert stehen.

## N6-E4 Fenstergröße

Ziehe am Fensterrand, um Ladybird zu vergrößern oder zu verkleinern. Bei Ereignistyp 10 zeichnet Ladybird den Inhalt in der gemeldeten Größe neu. Ältere Kernel ohne diese Größenmeldung verwenden weiter die anfängliche Bildgröße.

Für die E1–E4-Gesamtprobe ergänze `--full-fixture` beim Testpaketbau mit `--with-frontend` und beim Gastskript. Die Probe prüft Eingabe und Navigation, vergrößert das Fenster, stellt die anfängliche Größe wieder her und prüft das Terminal sowie die Textshell. Bildvergleich und Schließprüfung folgen wie in N6-E1.

## N7-B5 Lesezeichen

`ui-zehos-8-lesezeichen.patch` setzt den Tabs-Patch `ui-zehos-7-tabs.patch` voraus. Strg+D oder der Stern in der Adresse setzen oder entfernen das Lesezeichen der geöffneten Seite. Die Leiste öffnet gespeicherte Seiten per Klick. Die Schaltfläche „»“ zeigt bei Platzmangel die Liste, die sich mit dem Mausrad durchgehen lässt.

Im normalen Browserprofil mit einem beschreibbaren `HOME` unter `/home/` legt Ladybird `.ladybird/lesezeichen.tsv` an. Der Menüstart bindet das persistente Profil ein, wenn das Konto angemeldet, ein Datenlaufwerk eingebunden und `capability=files` gesetzt ist. Bei `HOME=/` und in benannten, benutzerdefinierten oder temporären Browserprofilen zeigt die Leiste „Projekt ZehOS“ im Nur-Lese-Modus. Bei einer beschädigten Datei bleibt die Leiste leer. Ladybird protokolliert beim Start den Lesefehler und erhält die Datei auch dann, wenn sie erst nach dem Start beschädigt wird.

Während der Aktualisierung verhindern `.ladybird/lesezeichen.guard` und das Verzeichnis `.ladybird/lesezeichen.lock` konkurrierende Schreibvorgänge. Nach einem Absturz löst der nächste ZehOS-Browserstart eine verwaiste Sperre und räumt unvollständige temporäre Lesezeichendateien auf. Auf Systemen mit Verzeichnis-Zeitstempeln gilt die Sperre nach 60 Sekunden als verwaist.

## Tabs und offene Seiten (#945)

`scripts/test-ladybird-tabs-guest.py` startet Ladybird auf einem neuen qcow2-Overlay über einer Datenplatte mit installiertem Ladybird und Konto `tester` (die Platte bleibt unverändert). Die Probe lässt google.com und test.de je 60 Sekunden in eigenen Tabs offen und prüft alle 2 Sekunden, ob der Seitenbereich weiß wird. Danach öffnet sie in jeder Runde Tabs bis `--tabs`, wechselt durch alle und schließt sie bis auf zwei. Fehlschläge sind ein Ende von Ladybird, „thread registry is full“, ein Absturz eines Ladybird-Prozesses und ein weißer Tab. Grenzen: Die Probe prüft den Seitenbereich an festen Koordinaten des ersten Fensters auf 1920x1080 und wartet feste Zeiten; die Seiten kommen aus dem Netz und ändern sich. Einen Fehlschlag deshalb einmal wiederholen, bevor er als Befund gilt.

Seit Pin `3.0.97-zehos.6-smp.22` hat das Cosmos-Threadregister 512 Einträge; ein Linux-Lauf belegt höchstens 416 davon, der Rest bleibt dem Kernel und anderen Apps (`LinuxRunLimits`). Ladybird braucht rund 35 Threads je Tab; mit sechs Tabs wurden 241 Threads gemessen. Geprüft mit Pin `smp.22` (KVM): `--tabs 6 --rounds 10 --idle 90` mit einer und vier vCPUs und `--tabs 8 --rounds 2 --idle 30` mit vier vCPUs, je ein Lauf ohne weißen Tab, abgewiesenen Thread oder Absturz. Acht Tabs mit beliebigen Seiten sind hochgerechnet, nicht gemessen. Ein bestandener Wiederholungslauf schließt einen seltenen Fehler nicht aus, und das Weiß-Kriterium kann bei verschobenem Fenster fälschlich bestehen.

```sh
ZEHOS_QEMU_SMP=4 python3 scripts/test-ladybird-tabs-guest.py --iso "$iso" --disk "$platte" --work "$work" --tabs 6 --rounds 10 --idle 90
```

## Zoom, Dunkel-Schalter, neuer Tab per Link (N7-B Paket 1, #831)

`ui-zehos-10-zoom-dunkel-neuer-tab.patch` setzt `ui-zehos-1` bis `ui-zehos-9` voraus.

- **Zoom:** Strg+Plus, Strg+Minus und Strg+0 (auf der deutschen Belegung die Tasten `+` und `-`, dazu `=`) rufen `zoom_in`, `zoom_out` und `reset_zoom` der View; Ladybird legt den Zoom je Host in den Einstellungen ab. Im Adressfeld steht rechts (links vom Stern) eine Pille „110 %“, nur bei Zoom ungleich 100 %. Ein Klick setzt auf 100 % zurück. Das Mausrad zoomt nicht.
- **Dunkles Design:** Strg+Umschalt+D schaltet Leiste, Tabs, Lesezeichen und Download-Panel zwischen hell (Vorgabe) und dunkel um. Der Schalter gilt nur für die laufende Sitzung; Paket 3 (Einstellungsseite) übernimmt ihn dauerhaft.
- **Mittelklick und Strg+Klick:** Ladybird meldet diese Klicks über `Application::open_blank_new_tab`; ohne UI-Prozess lieferte das nichts, der Klick verpuffte. Neu: `Hub::ApplicationHost::open_blank_new_tab` (Vorgabe: nichts), das ZehOS-Frontend legt den Tab an. Mittelklick und Strg+Klick öffnen im Hintergrund, Strg+Umschalt+Klick im Vordergrund; bei acht Tabs passiert nichts (Strg+Umschalt+Klick und die Acht-Tab-Grenze sind in der Gastprobe nicht belegt).
- **Prüfung:** Hosttest `tests/chrome-draw/test-zoom.cpp` (nur Pille, Klick, Thema; Tasten und Dunkel in `Chrome.cpp` deckt er nicht ab); Gastprobe `scripts/test-ladybird-paket1-guest.py` (Zoom, Strg+0, Pillenklick, Dunkel-Schalter, Mittelklick; Testrepo mit `link.html`, ISO mit `-p:ZehOSLinuxRun=true`, Referenz wie beim Fenstertest). `Hub::View::update_zoom` meldet nach dem Zoom den Viewport neu (`handle_resize`, wie Qt); ohne das blieb die Seite nach dem Zoom leer.

## Zwischenablage und Vollbild (N7-B Paket 6b, #831)

`ui-zehos-11-zwischenablage-vollbild.patch` setzt `ui-zehos-1` bis `ui-zehos-10` und libzehos-dev API 2 voraus (`ZEHOS_API_VERSION >= 2`, sonst bricht der Bau mit `#error` ab). Gebaut (WSL, result5) und im Gast geprüft (siehe Prüfung).

- **Zwischenablage (nur `text/plain`):** `Hub::ApplicationHost` bekommt `set_clipboard_text`/`clipboard_text`; `Hub::Application` ruft sie ohne UI-Prozess vor der prozessinternen Ablage. Das ZehOS-Frontend legt den Text mit `zehos_clipboard_set` im Kernel ab und liest ihn mit `zehos_clipboard_get`; Strg+C/X/V/A der Seite macht LibWeb selbst und kommt über denselben Weg. Die Ablage gilt nur für das aktive Fenster (`-EAGAIN` sonst → prozessinterne Ablage). Kernel vor API 2 (`-ENOTTY` bei der Probe beim Start): `supports_clipboard_type` bleibt `false`, alles prozessintern wie vorher.
- **Adresszeile:** Strg+C/X/V bei offener Zeile; die Auswahl ist alles oder nichts (Strg+A, dann Strg+C), Einfügen ersetzt eine Auswahl oder fügt an der Schreibmarke ein, Zeilenumbrüche fallen weg, höchstens 2048 Zeichen.
- **Vollbild:** F11 schaltet `zehos_fullscreen`; im Vollbild gibt es weder Leiste noch Tabzeile (Leistenhöhe 0), die Seite bekommt das ganze Fenster, Tastatur und Zeiger gehören der Seite (F4 und Esc bleiben bei ZehOS). Element-Vollbild (`requestFullscreen`): nur für den sichtbaren Tab (sonst `deny_fullscreen_window`), sonst wie F11; `ZEHOS_EV_FULLSCREEN 0` (Esc → Textshell → F4 zurück, Seite beendet es selbst, Tabwechsel, Schließen) beendet auch den Seitenzustand (`exit_fullscreen`). Ohne Kernelunterstützung lehnt der Browser das Element-Vollbild ab, F11 bleibt ohne Wirkung.
- **Prüfung:** Hosttest `tests/chrome-draw/test-clipboard.cpp` (Kopieren, Ausschneiden, Einfügen, Grenzen, Leistenhöhe 0); Code in `Hub::Application`, `Chrome.cpp` und `main.cpp` kompiliert.
  Gastprobe `scripts/test-ladybird-paket6b-guest.py` (ISO mit Pin `smp.22`, Testrepo mit `fs.html` und einem aus `pkgs/libzehos` gebauten `libzehos` mit API 2; das veröffentlichte `libzehos` 1.0.0-r2 hat die Zwischenablage nicht, Ladybird endet dann mit „symbol not found“): Text in der Adresszeile kopieren und im Terminal mit Strg+Umschalt+V einfügen, F11 an/aus (Taskleiste weg/wieder da), `requestFullscreen` per Klick (Seite grün, Bildschirm voll), Esc → Textshell, F4 → Fenster, Seite wieder rot. KVM mit 1 und 4 vCPUs je ein Lauf bestanden. Grenzen: Einfügen ist nur an der Änderung der Eingabezeile erkannt (Bild liegt im Arbeitsordner), Farbvergleich statt Pixelreferenz, Zwischenablage nur Adresszeile (nicht Seitentext), Hintergrundtab und Mehrfach-Tabs nicht geprüft.

## Einstellungen (N7-B Paket 3, #831)

`ui-zehos-12-einstellungen.patch` setzt `ui-zehos-1` bis `ui-zehos-11` voraus. Peters Entscheid: eigene deutsche Seite, nicht `about:settings`.

- **Menü ⋮:** ganz rechts in der Werkzeugleiste (32×32); der Download-Knopf rückt links daneben, das Adressfeld wird um 40 Pixel schmaler. Der Eintrag „Einstellungen“ und Strg+Komma öffnen `about:einstellungen` in einem neuen Tab (bei acht Tabs ersetzt die Seite den aktiven Tab).
- **Seite:** `zehos-seiten/einstellungen.html`, wird nur beim Bau des Testrepos (`scripts/build-ladybird-test-repo.py`) ins Image gelegt; ein Rezept im Paket `ladybird-libs` gibt es noch nicht (offen). Sie ist eine Anwendungsseite (`WebUI::add_application_page`); das ZehOS-Frontend beantwortet ihre Nachrichten über `ApplicationWebUI` (`laden`, `setzen` mit `schluessel` und `wert`, Antwort `einstellungen`). Der Hub setzt diese Rückrufe sonst nur für einen UI-Prozess (`ConnectionFromUI`), den ZehOS nicht hat.
- **Einträge:** Design hell/dunkel (Vorgabe hell; Strg+Umschalt+D schaltet um und speichert jetzt), Startseite (Start und neue Tabs; leer oder ungültig: `zehos-start.html`; erlaubt http, https, file, about), Suchmaschine fürs Adressfeld (Vorgabe Google; die Anbieter aus `SearchEngine.cpp` ohne Kagi und Yandex). „Verlauf löschen“ (Abschnitt Datenschutz, zweistufig) kam mit dem Verlauf (Paket 4, unten).
- **Speicher:** `~/.ladybird/einstellungen.tsv` (Zeilen `schluessel<TAB>wert`, atomar per Temp-Datei und `rename`, nur mit `capability=files` und Konto wie die Lesezeichen). Abweichung vom Entwurf: nicht über `WebView::Settings` (JSON), weil Lesezeichen schon eine eigene Ablage in `~/.ladybird/` haben und die Leiste die Werte ohne Hub-Einstellungen liest. Ohne schreibbares Profil gelten Änderungen bis zum Ende der Sitzung; die Seite zeigt einen Hinweis. Keine Sperre zwischen zwei Browserprozessen (letzte Schreibung gilt).
- **Grenze Auswahlfelder:** Das ZehOS-Frontend zeichnet kein Popup für `<select>`; es setzt `on_request_select_dropdown` der View nicht (anders als `UI/Qt/WebContentView.cpp`). Ein Klick auf ein Auswahlfeld einer Webseite öffnet deshalb nichts, die Auswahl lässt sich mit der Maus nicht ändern (Gastbefund in `about:einstellungen`; ob Pfeiltasten im fokussierten Feld wirken, ist nicht geprüft). Die Einstellungsseite wählt die Suchmaschine deshalb über Radioknöpfe, die sie aus `suchmaschinen` der Antwort `einstellungen` baut; ein Klick sendet `setzen` mit `suche`. Prüfung: Python-Test `test_einstellungen_ohne_auswahlfeld`; Gastprobe der Radioknöpfe steht aus.
- **Grenze:** Eine offene Einstellungsseite folgt Strg+Umschalt+D nicht; sie zeigt den Stand beim Laden. Das Suchfeld der Seite „Neuer Tab“ nimmt seit `ui-zehos-16` die eingestellte Suchmaschine (unten).
- **Prüfung:** Hosttest `tests/chrome-draw/test-settings.cpp` (Werte, Ablage, kaputte Zeilen, ohne Home, Menü-Knopf in der Leiste), Python-Tests für Seite und Paketabbild. Ladybird-Bau (`Chrome.cpp`, `main.cpp`) und Gastprobe: siehe unten.
- **Gastprobe:** `scripts/test-ladybird-einstellungen-guest.py` (ISO mit Pin `smp.22`, Testrepo mit `--with-frontend --jit`): Menü ⋮ → „Einstellungen“, Design Dunkel und Startseite `fs.html` speichern, Fenster schließen und neu starten (Leiste dunkel, Startseite rot), Strg+Komma, Esc/F4. KVM mit 1 und 4 vCPUs bestanden, auch „kein Duplikat“ (zweites Strg+Komma aktiviert den vorhandenen Tab; smp1/smp4). Ein sehr schnelles zweites Strg+Komma kann noch ein Duplikat ergeben. Grenzen: Suchmaschine nicht geprüft, nur Hell → Dunkel, feste Pixelpunkte; der erste Klick in die neue Einstellungsseite wirkt nicht (Abhilfe: vorher auf eine leere Stelle der Seite klicken, so macht es die Probe; ohne Vorklick schlägt sie fehl).

## Absturzseite (Paket 3c)

`ui-zehos-13-absturzseite.patch` setzt `ui-zehos-1` bis `ui-zehos-12` voraus. Stürzt der WebContent-Prozess eines Tabs ab, merkt sich das Frontend die abgestürzte Adresse für diesen Tab (nur http, https, file) und lädt `about:absturz` (`zehos-seiten/absturz.html`; als `about-pages/absturz.html` liegt sie nur im Testrepo, `scripts/build-ladybird-test-repo.py`; ein Rezept im Paket `ladybird-libs` gibt es noch nicht (offen)): deutsche Meldung und „Neu laden“ statt weißer Fläche. Die Seite fragt die Adresse mit der WebUI-Nachricht `laden` ab und löst mit `neu_laden` ohne Adresse aus. Das Frontend ordnet die Nachricht über `ApplicationWebUI::view_id()` (im Patch ergänzt) ihrem Tab zu und antwortet nur, wenn dieser Tab selbst `about:absturz` zeigt und ein Ziel hat. Das Ziel verfällt, sobald der Tab eine andere Seite übernimmt (Commit) oder geschlossen wird; bis dahin wirkt „Neu laden“ auch ein zweites Mal (ui-zehos-15). Ein Fragment wie `about:absturz#file:///…` von einer fremden Seite bewirkt daher nichts, die Sperre Web→file bleibt. Stürzt die Absturzseite selbst ab, lädt das Frontend nichts neu (keine Schleife). Gebaut (result13, result14) und im Gast geprüft mit `scripts/test-ladybird-absturz-guest.py`, KVM 1 vCPU: Absturz, Neu laden, Fragment ohne Wirkung bestanden; 4 vCPUs nur für den Stand vor der Härtung (Adresse im Fragment). Neu laden nach Tabwechsel nicht geprüft.

`ui-zehos-15-absturz-folge.patch` setzt `ui-zehos-1` bis `ui-zehos-14` voraus und härtet die Absturzseite nach: Das Frontend merkt sich je View, dass `about:absturz` lädt, bis die Seite übernommen ist. Stirbt auch der Ersatzprozess vorher (etwa bei Speichermangel), meldet Ladybird wieder die alte Adresse; der Tab bleibt dann stehen statt endlos neu zu laden. Das Ziel verfällt schon beim Commit einer anderen Seite (nicht erst, wenn sie fertig geladen ist), und `neu_laden` nimmt es nicht mehr weg. Nicht gebaut und nicht im Gast geprüft.

## Verlauf (Paket 4)

`ui-zehos-14-verlauf.patch` setzt `ui-zehos-1` bis `ui-zehos-13` voraus. Plan: [Kurzplan Paket 4](../../docs/superpowers/plans/2026-12-06-ladybird-n7b-paket4-verlauf-plan.md).

- **Speicher:** Ladybirds `HistoryStore` im ZehOS-Frontend (= Hub-Prozess), Datei `~/.ladybird/History.db` (SQLite, WAL), Ablauf wie `UI/Qt/Application.cpp` (Schemata erst prüfen, dann migrieren). `UI/ZehOS/ChromeHistory.h`.
- **Besuche:** `Hub::ApplicationHost` hat jetzt `did_visit_page`, `did_change_visited_page_title` und `did_clear_history_since` (leer als Vorgabe); `Hub::View` und `Hub::Application` rufen sie, wenn kein UI-Prozess da ist. Aufgezeichnet wird, was `HistoryStore` selbst annimmt: http, https und file (nicht about, data, resource).
- **Grenzen** (weil jeder SQL-Fehler beim Schreiben, auch `SQLITE_FULL` am 64-MiB-Kontingent, den Browser beendet): beim Start Einträge älter als 90 Tage und alles über die neuesten 10 000 löschen (auch in `OmniboxEngagements`), dann `wal_checkpoint(TRUNCATE)`; ist `History.db` mit `-wal` schon vor dem Öffnen größer als 16 MiB, bleibt die Datei unberührt und der Verlauf gilt nur für die Sitzung. Je Sitzung höchstens 8 MiB Adressen und Titel; Adressen über 8 KiB werden nicht, Titel über 1 KiB ohne Titel gespeichert. Zahlen in `UI/ZehOS/ChromeHistoryRules.h`.
- **Rückfall Speicher je Sitzung:** temporäres oder fremdes Profil, `HOME` nicht unter `/home/`, `--disable-sql-database`, Fehler beim Öffnen, Migrieren oder Aufräumen, Schema einer neueren Ladybird-Version, Datei zu groß. Die Verlaufsseite nennt den Grund.
- **Seite:** Strg+H öffnet `about:history` (vorhandener Tab wird aktiviert; bei acht Tabs im aktiven Tab). `zehos-seiten/verlauf.html` ersetzt im Testrepo Ladybirds `about-pages/history.html`: Suche, Gruppen nach Tag, „Eintrag entfernen“, „Website vergessen“, „Mehr anzeigen“ (50 je Abruf). Gegenseite `UI/ZehOS/ChromeHistoryPage.h`, Portierung von `UI/Qt/HistoryPage.cpp` mit denselben Nachrichten (`loadHistoryEntries`, `removeHistoryEntry`, `forgetHistorySite`), ohne Favicons, Antwort zusätzlich mit `persistent` und `hinweis`.
- **Löschen:** Einstellungen → Datenschutz → „Verlauf löschen“ → „Wirklich löschen?“ (Nachricht `verlauf_loeschen`, nur mit Klick in der Seite, `consume_user_activation`). Offene Verlaufsseiten laden neu. War die Datei zu groß, entfernt „Verlauf löschen“ `History.db`, `-wal` und `-shm`; der nächste Start speichert wieder.
- **Prüfung:** Hosttest `tests/chrome-draw/test-history.cpp` (Seitengröße, Größengrenze, Schreibbudget) und `test-history-prune.py` (Aufräum-SQL gegen SQLite: 11 000 Einträge, 500 älter als 90 Tage → 10 000, keiner älter); Python-Tests für Seiten, Patch und Paketabbild. Ladybird-Bau und Gastprobe stehen aus.

## Suchfeld „Neuer Tab“ (ui-zehos-16)

`ui-zehos-16-grenzen.patch` setzt `ui-zehos-1` bis `ui-zehos-15` voraus. Das Suchfeld von `start.html` (`about:newtab`) suchte fest bei Google. Jetzt öffnet es `about:suche?q=…` (`zehos-seiten/suche.html`, im Testrepo als `about-pages/suche.html`; Rezept im Paket `ladybird-libs` offen wie bei den anderen Seiten). Die Seite fragt das Frontend mit der WebUI-Nachricht `suchen` (`q`, höchstens 2048 Bytes) nach dem Ziel, das Frontend baut es mit `Chrome::search_target` wie das Adressfeld (eingestellte Suchmaschine, im Testbau `ZEHOS_SEARCH_URL`) und antwortet nur mit http- oder https-Adressen (`ziel`); die Seite ersetzt sich per `location.replace`, Zurück führt also zur Startseite. Öffnet eine fremde Seite `about:suche`, ergibt das nur eine Suche. Das Feld sucht immer, auch wenn die Eingabe wie eine Adresse aussieht (wie vorher). Prüfung: Python-Tests für Seiten, Patch und Testrepo; Ladybird-Bau und Gastprobe stehen aus.

Der erste Klick in eine neu geöffnete Einstellungsseite (Grenze oben bei der Gastprobe) ist mit diesem Patch nicht behoben; die Ursache ist nicht gefunden.

## Kontextmenü (ui-zehos-17)

`ui-zehos-17-kontextmenue.patch` setzt `ui-zehos-1` bis `ui-zehos-16` voraus. Rechtsklick in der Seite öffnet ein schwebendes Menü wie die Tabliste: „Link in neuem Tab öffnen“ und „Link-Adresse kopieren“ (nur über einem Link; neu öffnen nur `http:`/`https:`-Links und `file:`-Links von einer `file:`-Seite, alle anderen Schemata wie `about:`, `blob:`, `view-source:`, `javascript:` oder `data:` nur kopieren), „Zurück“ (nur mit Verlauf), „Neu laden“. Ohne UI-Prozess meldet `Hub::View::did_request_context_menu` die Anfrage an `ApplicationHost::did_request_context_menu` (Position in Seitenpixeln, Link); das Frontend zeigt das Menü nur für den aktiven Tab. Es fängt den Mauszeiger nicht ein (ein Fang würde den Zeiger verstecken), deshalb erreicht Esc das Menü nicht, sondern wie gewohnt die Textshell. Ein Klick daneben, eine Taste, das Mausrad, ein Tabwechsel oder ein geschlossener Tab schließen es; „Link in neuem Tab“ öffnet bei acht Tabs im aktiven Tab. Kopieren geht über die Zwischenablage aus Paket 6. Nicht enthalten: Bild-, Text- und Medienmenüs, Bedienung mit Pfeiltasten. Prüfung: 27 Patches wenden gegen den Pin an; Ladybird-Bau und Gastprobe stehen aus.

## Suche in der Seite (ui-zehos-18)

`ui-zehos-18-seitensuche.patch` setzt `ui-zehos-1` bis `ui-zehos-17` voraus. Strg+F öffnet rechts unter der Werkzeugleiste eine schwebende Suchzeile (verdeckt die Seite dort, verkleinert sie nicht). Jede Eingabe sucht sofort mit Ladybirds `find_in_page` (ohne Groß-/Kleinschreibung, alle Treffer markiert); der Zähler zeigt „aktueller/alle“ aus `on_find_in_page`, „0/0“ rot. Enter und ▼ springen zum nächsten, Umschalt+Enter und ▲ zum vorigen Treffer; × oder Strg+F (solange die Zeile die Tastatur hat) schließen sie und entfernen die Markierungen. Die Zeile fängt den Mauszeiger nicht ein (ein Fang würde den Zeiger verstecken), deshalb erreicht Esc sie nicht, sondern wie gewohnt die Textshell (F4/Esc-Recovery). Ein Klick in die Seite lässt die Zeile offen und gibt die Tastatur an die Seite, Klick auf die Zeile oder Strg+F holt sie zurück; andere Kürzel (Strg/Alt) wirken weiter, Strg, Alt oder Umschalt allein lassen der Zeile die Tastatur. Tabwechsel oder das Schließen eines Tabs links vom aktiven beendet die Suche. Höchstens 256 Zeichen, kein Cursor innerhalb des Texts (nur Rücktaste). Prüfung: 28 Patches wenden gegen den Pin an; Ladybird-Bau und Gastprobe stehen aus.

## Adressvorschläge (ui-zehos-19)

`ui-zehos-19-adressvorschlaege.patch` setzt `ui-zehos-1` bis `ui-zehos-18` voraus. Beim Tippen ins Adressfeld erscheint darunter eine Liste mit höchstens sechs Vorschlägen (Titel, darunter Adresse): zuerst bis zu drei Lesezeichen, deren Titel oder Adresse den Text enthält (ASCII ohne Groß-/Kleinschreibung), dann Einträge aus dem Verlauf (`HistoryStore::autocomplete_entries`, lokale SQLite-Datenbank aus Paket 4), doppelte Adressen nur einmal. Es gibt keine Netzanfragen, auch nicht an Suchanbieter. Pfeil runter/hoch wählt, Enter oder Klick lädt den Vorschlag (durch `sanitize_url`); ohne Auswahl lädt Enter den getippten Text wie bisher. Die Liste fehlt, solange der Text die markierte aktuelle Adresse ist. Ohne Verlauf (temporäres Profil) kommen nur Lesezeichen. Strg+X und Strg+V bilden die Liste zum neuen Text neu; bis das Einfügen ankommt, ist keine alte Liste mit Auswahl offen. Grenze: Solange das Adressfeld bearbeitet wird, fängt die Leiste den Zeiger (schon vor diesem Patch, `Chrome::editing()`); der Mauszeiger ist dann unsichtbar, Vorschläge wählt man daher praktisch nur per Pfeiltasten und Enter. Prüfung: 29 Patches wenden gegen den Pin an; Ladybird-Bau und Gastprobe stehen aus.

## Eingabe bei stehendem Hauptthread (ui-zehos-20, #1029)

`ui-zehos-20-eingabe-rueckstau.patch` setzt `ui-zehos-1` bis `ui-zehos-19` voraus. Der Worker des Frontends liest die Ereignisse von `/dev/zehos` alle 16 ms und legt sie für den Hauptthread in einen Puffer mit 128 Plätzen; ein voller Puffer verwirft alles Gesammelte wie ein Reset (gehaltene Tasten los, Adresszeile zu, `Chrome::dismiss`). Steht der Hauptthread, etwa während `posix_spawn` des WebContent für einen neuen Tab (der aufrufende Thread wartet bis zum `execve` des Kinds, `docs/LINUX_ABI.md` V15) und unter Host-Last länger, läuft der Puffer beim Tippen einer Adresse nach etwa 3 s über: Die Zeile ist zu, der Rest der Eingabe und Enter gehen an die Seite, der Tab bleibt ohne Anfrage auf der Startseite. Das ist aus dem Code abgeleitet; ob es die beobachteten Fälle „keine Anfrage“ erklärt, ist eine Annahme, im Gast trat der Überlauf bisher nicht auf. Jetzt liest der Worker nur so viele Ereignisse, wie der Puffer noch fasst (`InputBatch.h`, `Batch::room`); der Rest wartet im Fach des Kernels. Der Verlust verschiebt sich damit nur: Das Fach fasst 1024 Ereignisse; bei etwa 40 Ereignissen/s (Tippen und Zeigerbewegung) ist es nach gut 25 s Stillstand voll, dann verwirft der Kernel still das älteste Ereignis, also gerade Strg+T und den Anfang der Adresse, ohne Reset. Solange der Puffer voll ist, liest der Worker auch Größe, Vollbild und Reset erst später. Prüfung: Hosttest `tests/chrome-draw/test-input.cpp` (Überlauf mit dem alten Ablauf nachgestellt, mit Grenze keiner; 2000 Zufallsfolgen mit Reset, Bildbestätigung, Größe und Vollbild, verglichen mit einem Modell ohne Platzgrenze; das Kernelfach ist dort unbegrenzt, der Zeigerfilter nicht nachgebildet), 30 Patches wenden gegen den Pin an, `UI/ZehOS/main.cpp` mit Patch auf dem Host mit g++ 14 übersetzt (`-c`, generierte IPC-, Bindings- und CSS-Header aus den Python-Generatoren des Pins, Rust-FFI-Header von LibURL von Hand nachgebildet, andere als leere Platzhalter; kein Link, nicht mit dem Builder-Compiler). Ladybird-Bau und Gastprobe mit diesem Patch stehen aus. Gastprobe `scripts/test-ladybird-hostlast-guest.py` mit dem veröffentlichten Paket r5 (ohne diesen Patch, KVM, vier vCPUs, 2560 MiB, nuc, 09.12.2026): ohne Last 10 von 10 Anfragen in höchstens 0,26 s; QEMU und zwei Rechenprozesse auf zwei Host-CPUs 10 in 5 s, 10 später (5,1 bis 18,2 s), keine verlorene oder falsche Adresse; QEMU und drei Rechenprozesse auf einer Host-CPU in drei Läufen (20, 5, 5 Versuche) keine Anfrage: Der erste neue Tab zeigt die Adresse als Titel und lädt endlos, Strg+W und Strg+T wirken nicht mehr, der Gast meldet keinen Socket. Den Überlauf selbst zeigte keiner dieser Läufe. Grenze: Der Patch verhindert den Verlust, nicht das Stehen; warum Ladybird unter Last steht, ist nicht geklärt.

## Ton (ui-zehos-21, #1156)

`ui-zehos-21-ton.patch` gibt dem `AudioServer` ein Backend für `/dev/dsp` (OSS, [Linux-ABI](../../docs/LINUX_ABI.md), „Ton über /dev/dsp“). Ohne den Patch findet der Bau kein PulseAudio, meldet `No audio backend available`, und der `AudioServer` spielt jede Seite stumm (`No platform audio backend; playing into nothing`). Mit `ENABLE_ZEHOS_FRONTEND=ON` wählt `Meta/CMake/audio.cmake` das Backend `OSS`; andere Dateien von Ladybird ändert der Patch nicht, außer der Quellenliste des `AudioServer`.

- **Format:** 48 kHz, Stereo, 16 Bit, wie der Mischer des Kernels. Der `AudioServer` mischt alle Tabs in einen Strom, der Kernel zählt also einen Strom je Browser.
- **Vorrat:** 85 ms im Kernel (vier Abholungen des Mischers). `SNDCTL_DSP_GETODELAY` zählt den Ring der Soundkarte nicht mit; der Patch rechnet dafür fest 75 ms hinzu, damit das Bild dem Ton nicht vorausläuft. Der Wert folgt aus vier Perioden zu 21 ms im HDA-Treiber und ist nicht nach Gehör geprüft.
- **Ohne Tongerät** (`open` liefert `-ENODEV`) bleibt es beim stummen Abspielen; Videos laufen weiter.
- **Grenzen:** keine Aufnahme (Mikrofon), keine Geräteauswahl. H.264 und AAC fehlen weiter (Patente); VP8, VP9, AV1, Opus, Vorbis, MP3 und FLAC sind im Paket.
- **Prüfung:** Patchfolge auf dem Quellarchiv angewendet; `AudioServer` einzeln im Alpine-Builder gebaut und im Gast geprüft (KVM, vier vCPUs, WAV-Aufnahme des Testtons). **Offen:** voller Bau nach `build-headless.sh`, VMware, Gleichlauf nach Gehör. Einzelheiten im [Befund](../../docs/superpowers/plans/2026-12-10-ladybird-video-befund.md).

## Video in Zielgröße (ui-zehos-22, #1173)

`ui-zehos-22-video-zielgroesse.patch` ändert den Weg eines Videobilds im `Compositor`, wenn es keine GPU gibt. Bisher wurde jedes Bild in voller Größe nach RGBA gewandelt und dann von Skia bilinear skaliert; dieser Schritt kostet rund 20 ns je Zielpixel. Jetzt skaliert `Gfx::PlaneScaler` die Y-, U- und V-Ebenen (SSSE3, mit Skalarweg), `YUVData::to_scaled_bitmap` wandelt das Ergebnis streifenweise nach BGRx, und Skia kopiert 1:1.

- **Unverändert bleiben** GPU, HDR, mehr als 8 Bit, RGB-Ebenen, gedrehte, gespiegelte oder verzerrte Videos, `image-rendering: pixelated`, Canvas/WebGL und Ziele über 4096×2304 Pixel.
- **Bild:** gleiche Abtastpunkte wie Skia, 7-Bit-Gewichte. Farbwerte werden interpoliert statt verdoppelt; bei 1:1 ist das Ergebnis dasselbe wie vorher.
- **Lage auf halben Pixeln:** Der Bruchteil geht in die Abtastpunkte ein, den Rand glättet Skia wie bisher.
- **Prüfung:** Hosttest `tests/chrome-draw/test-plane-scaler.cpp`; die Ladybird-Tests in `Tests/Compositor/TestYUVData.cpp` (Vergleich mit Skia, Grenze 8 je Farbkanal, gemessen höchstens 5) liefen im Ladybird-Bau mit `TestCompositor` und bestanden. Zeichenweg und Bildspeicher im Compositor haben keinen eigenen Test, nur die Gastläufe. Messung, Grenzen und offene Punkte stehen im [Plan](../../docs/superpowers/plans/2026-12-11-ladybird-compositor-1173.md).
