# Apps für ZehOS bauen und als Paket veröffentlichen

Stand: 6. Dezember 2026 (N5-K Stufe 2, #867). Apps sind **native Linux-Programme (x86-64, musl)** in signierten Paketen des Formats 2. Die frühere Wasm-Laufzeit (Format 1, WAMR, `wamrc`, `zehos_v1`-Importe) ist entfernt; alte Wasm-Pakete startet kein Kernel mehr (`pkg list` zeigt sie als „startet nicht mehr“, `pkg remove <id>` entfernt sie). Formatdetails stehen in [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md), die vom Kernel angebotenen Systemaufrufe in [LINUX_ABI.md](LINUX_ABI.md). Gestartet werden native Pakete nur in einem Kernel mit `-p:ZehOSLinuxRun=true`.

## Was eine App ist

- Ein **Linux-Programm für x86-64** (statisch oder dynamisch gegen musl, ELF), als `exec`-Datei im Paket und im Manifest als `entry` genannt. Pakete ohne `entry` sind Bibliotheken oder Werkzeuge ohne Menüeintrag.
- **Grafische Apps** zeichnen über `/dev/zehos` (Fenster, Tasten, Zeiger; Bibliothek `libzehos`, Header `zehos.h`) oder über SDL3 (Abschnitt unten). Sie starten aus dem Startmenü. Konsolenprogramme starten mit `run --pkg <id>` im Terminal.
- **Rezepte** liegen unter `pkgs/<id>/`: `package.toml` (Bauumgebung und Quellen), `manifest.toml` (Paketfelder), `build.sh`. Beispiele: `pkgs/doom` (doomgeneric mit `libzehos`), `pkgs/classicube`, `pkgs/netsurf`, `pkgs/rechner`, `pkgs/toybox`, `pkgs/sdl3-beispiele`; Bibliotheken wie `pkgs/musl`, `pkgs/libzehos`, `pkgs/openssl`.
- **Fähigkeiten** (`capability=` im Manifest) gibt der Kernel nur auf Wunsch: `net` (Netzwerk), `storage` (eigener Ordner `/save`), `files` (Home des Kontos, `~/.<id>` und `~/Downloads`). Ohne sie sieht das Programm nichts davon. Einzelheiten: [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md#manifest) und [LINUX_ABI.md](LINUX_ABI.md).
- **Abhängigkeiten:** `depends=musl>=…` und weitere Pakete nennt das Manifest; `pkg install` zieht sie nach. `memory-mib` nennt den Speicherbedarf des Programms (1–4096); liegt weniger frei, warnt ZehOS vor dem Start, begrenzt aber nichts.

## Was der Kernel bietet und was nicht

- Der Kernel ist kein vollständiges Linux: Welche Systemaufrufe, Dateisysteme, Signale, Threads und Sockets es gibt, steht in [LINUX_ABI.md](LINUX_ABI.md). Was dort fehlt, liefert `ENOSYS`; vor dem Bau eines größeren Programms dort nachsehen, besonders bei Threads, `fork`, Dateiabbildung und Netzwerk.
- **Eine App zur Zeit:** Das Startmenü startet höchstens ein Programm zugleich.
- **Fehler im Programm:** Welche Ausnahmen und Signale ein Programm trifft, steht in [LINUX_ABI.md](LINUX_ABI.md) (Abschnitte „Ausnahmen als Signal“ und „Prozess und Terminal“); die Zuverlässigkeit der Isolation ist dort nicht für beliebige Programme belegt.
- **Speicher:** Nach Anmeldung, Netzstart und Paketinstallation waren unter QEMU/KVM rund 425 MB belegt (18. November 2026). In einer VM mit 512 MiB bleibt dafür wenig für große Programme; Messwerte für ClassiCube stehen im [Handbuch](handbuch/APPS.md).
- **Paketformat:** höchstens 4096 Dateien und Links, 1 GiB je Paket, Pfade nur unter `usr/`, `lib/`, `etc/` (siehe [Manifest](PACKAGE_FORMAT.md#manifest)).
- **Dauer unter QEMU TCG:** Jede Datei wird beim Installieren und beim ersten Start nach jedem Neustart per SHA-256 geprüft; große Pakete brauchen dort Minuten.
- **Alte Wasm-Apps:** Das Format 1 ist nur noch lesbar (Anzeige und Entfernen). Neue Apps sind nativ; für eine frühere Wasm-App (Doom, NetSurf, ClassiCube) gibt es die nativen Rezepte unter `pkgs/`.

## Veröffentlichen

1. Paket bauen (Abschnitt unten) und die Lizenztexte aller Bestandteile unter `usr/share/licenses/<id>/` mitliefern. GPL-Code verlangt zusätzlich, dass die Quellen öffentlich erreichbar sind (der Branch `packages` führt dafür einen Quellsatz `sources/<id>-<version>-r<release>/`).
2. Einen Arbeitsbranch von `packages` abzweigen (etwa `git worktree add -b pakete/<id>-<version> ../pakete origin/packages`) und darin eine **neue** Version oder Revision signieren. Veröffentlichte Versionen sind unveränderlich; jede Änderung braucht eine höhere Version oder Revision.

   ```bash
   python3 scripts/package2.py package --key <privater-Schlüssel.pem> --repo <packages-Worktree> --spec <paket>.toml <datei>=<pfad> ...
   ```

3. Den Katalog mit **höherer Generation** neu signieren; das Werkzeug lehnt eine gleiche oder kleinere ab.

   ```bash
   python3 scripts/package2.py catalog --key <privater-Schlüssel.pem> --repo <packages-Worktree> --generation <n+1>
   ```

   **Dateien ab 50 MiB** gehen nicht in den Branch (GitHub lehnt über 100 MB ab): `deploy/package-repo/publish.sh <packages-Worktree> https://upload.<domain> --cert … --key … --cacert …` lädt sie auf den Server (nur mit einem Clientzertifikat, das Peter oder Lars ausgestellt haben; Einzelheiten in `deploy/package-repo/README.md`). Danach die Pfade aus `.uploaded` nicht committen (`git rm --cached`); `sources/<name>/BLOBS` kommt in den Branch. Erst signieren, dann hochladen: Das Manifest nennt Hash und Größe, der Server prüft den Hash.

4. Den Arbeitsbranch committen, pushen und per Pull Request nach `packages` bringen; direkte Pushes auf `packages` lehnt GitHub ab. Nach dem Merge übernimmt der Server (`deploy/package-repo`) den Stand innerhalb von 5 Minuten und schaltet ihn als Ganzes um.
5. In ZehOS: `pkg install <id>` oder `pkg upgrade`; beide laden den signierten Katalog (`catalog2`) automatisch. `pkg update` bleibt als freiwilliger Einzelabruf verfügbar.

Den privaten Herausgeberschlüssel nie ins Repository, in Logs oder auf den Server legen. Geht er verloren, lassen sich keine Pakete mehr veröffentlichen. Ein neuer Schlüssel braucht ein Kernelupdate mit neuem `ProjektZeh/Packages/package-key.pub`. Vorschlag für Schutz, Sicherung und Signierablauf: [PAKETSCHLUESSEL.md](PAKETSCHLUESSEL.md).

### Format 3 veröffentlichen

Ein Kernel vor P0b (erste Version mit Format 3: `PackageManifest2.FirstFormat3Kernel`) sperrt den **ganzen** Paketbestand, sobald ein aktives Manifest mit `zehos-package 3` oder neuer vorkommt. Veröffentliche das erste Format-3-Paket deshalb erst, wenn ein Release mit P0b in beiden Startplätzen der Nutzer liegen kann, frühestens nach dem zweiten Kernelrelease ab P0b. Der Kernel schützt zusätzlich: `pkg install` und `pkg rollback` lehnen Format 3 ab, solange der andere Startplatz einen älteren Kernel trägt (Meldung `<id> <version> braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS <kernel>, …`); bis die Abfrage der Startplätze angeschlossen ist (K1b), gilt dieser Schutz noch nicht.

## Paket auf dem Host bauen

N3-C baut unter Linux oder WSL. Ein Rezeptordner wie `pkgs/hello/` enthält
`package.toml`, `manifest.toml` und `build.sh`. Für `manifest.toml` gilt
[Paketformat 2](PACKAGE_FORMAT.md). `package.toml` nennt ein bereits lokal
vorhandenes Container-Image per vollständigem Digest. Für jede externe
Quelle enthält es einen `[[source]]`-Abschnitt mit `name`, öffentlicher
HTTPS-`url` und `sha256`. Der Bau erhält nur die drei Rezeptdateien,
`patches/*.patch` und ausdrücklich unter `local = ["datei"]` benannte
Dateien aus dem Rezeptordner. Für alle Downloads zusammen gilt 1 GiB.

`build.sh` läuft unter `/bin/sh` ohne Netzwerk. `/recipe` und die vorab
geprüften Downloads in `/sources` sind nur lesbar. Zwischenprodukte gehören
nach `/tmp`, reguläre Paketdateien unter `usr/`, `lib/` oder `etc/` nach
`/output/files`. Virtuelle Links stehen im Manifest. Lizenztexte werden
zum Beispiel unter `/output/files/usr/share/licenses/hello/` abgelegt.
Ein Signaturschlüssel gehört außerhalb des Rezeptordners.

```bash
python3 scripts/build-native-package.py pkgs/hello --output out/hello
python3 scripts/package2.py package --key /sicher/test-key.pem --repo out/test-repo \
  --spec out/hello/manifest.toml out/hello/files/usr/bin/hello=usr/bin/hello \
  out/hello/files/usr/share/licenses/hello/LICENSE=usr/share/licenses/hello/LICENSE
```

Der erste Befehl verwendet standardmäßig Rootless-Podman mit der Identität
des aufrufenden Benutzers. Alternativ ist `--runtime docker` mit einem lokalen
Docker-Dienst ohne Umabbildung der Benutzerkennungen möglich. Rootless-Docker
und automatische SELinux-Relabels für eingehängte Pfade sind nicht eingerichtet.
Verwende pro
gleichzeitigem Bau ein eigenes Ausgabeverzeichnis. Die Umbenennung folgt dem
[Verhalten des Paketwerkzeugs](PACKAGE_FORMAT.md#werkzeug).
Die neue Ausgabe enthält `files/`, `manifest.toml` und `build-info.json`
mit Image-Digest, Lizenz, Quellen und Prüfsummen der Eingaben und Produkte.
Der zweite Befehl signiert
das Paket für das angegebene lokale Repository. Toolchain-Freigabe,
Gastabnahme und Veröffentlichung folgen in eigenen Arbeitsschritten.

## Native Programme mit SDL3

Native Programme (Format 2) können SDL3 oder, über `sdl2-compat`, die SDL2-API nutzen. Es gibt Fenster mit Software-Bild und Ton über `/dev/dsp` (siehe „Ton“ unten), keine GPU
(OpenGL, Vulkan), keine Gamepads oder Joysticks, keine Kamera. Die Pakete sind `sdl3`, `sdl3-dev`, `sdl2-compat` und `sdl2-compat-dev` (Rezepte unter
`pkgs/`, Beispiele unter `pkgs/sdl3-beispiele/`).

### Pakete und Rezeptmuster

- **`sdl3`** (3.4.22) enthält `libSDL3.so.0.4.22` mit dem eingebauten Videotreiber `zehos` (Patch `0001-video-zehos.patch`) und den Ereignissen (Patch
  `0002-zehos-events.patch`). Die Bibliothek braucht nur musl und `libzehos` (`depends` im Manifest); `libzehos` bringt der Treiber für `/dev/zehos` mit.
  `sdl3-dev` liefert Header, `libSDL3.a`, `sdl3.pc`, die CMake-Config und den Linkernamen `libSDL3.so`.
- **`sdl2-compat`** (2.32.74) ist `libSDL2-2.0.so.0` und lädt `libSDL3.so.0` zur Laufzeit mit `dlopen`; die SDL2-Bibliothek hat deshalb **nur musl als `NEEDED`**,
  und `sdl3` steht in `depends`, damit sie beim Start da ist. `sdl2-compat-dev` bringt Header, `sdl2-config`, `sdl2.pc` und die CMake-Config.
  Programme gegen die SDL2-API nennen im Manifest **`sdl2-compat`** in `depends` (zum Beispiel `depends = ["musl>=…", "sdl2-compat>=…"]`); `sdl3` kommt über
  dessen `depends` mit. Nur Programme gegen die SDL3-API nennen `sdl3` (Muster `pkgs/sdl3-beispiele/sdl2-demo.toml` und `sdl3-demo.toml`).
- **Ein Rezept, zwei Pakete:** `pkgs/sdl3` und `pkgs/sdl3-dev` haben dieselbe `build.sh`; sie liest die `id` aus `/recipe/manifest.toml` und legt nur den
  Teil ins Paket, der zu dieser `id` gehört. Dasselbe gilt für `sdl2-compat` und `sdl2-compat-dev`. Ein Rezept sieht nur seinen Ordner, deshalb liegen
  gemeinsame Dateien (`libzehos.c`, `zehos.h`, Patches) in beiden Ordnern; `scripts/tests/test_sdl3_pkg.py` und `scripts/tests/test_sdl2_compat_pkg.py`
  prüfen, dass die Kopien gleich sind. Dein eigenes Paket mit `-dev`-Teil folgt diesem Muster.
- **Rezeptregeln:** Quellen kommen mit `sha256` aus `[[source]]` in `package.toml`; Patches liegen unter `patches/` und laufen in Namensreihenfolge; nicht
  gebrauchte Backends sind **ausdrücklich** abgeschaltet (`-DSDL_X11=OFF`, `-DSDL_WAYLAND=OFF` …; bei Audio sind nur `OSS` und `DUMMYAUDIO` an, alle anderen Backends `OFF`), damit ein späteres Image nichts still einschaltet. Die
  Links `libSDL3.so.0` und `libSDL3.so` stehen im Manifest unter `[link]`, nicht in der Bauausgabe. Die Lizenztexte (auch der eingebetteten Teile) kommen
  unter `usr/share/licenses/<id>/` mit.
- **Eigenes Programm bauen:** gegen `sdl3-dev` beziehungsweise `sdl2-compat-dev` (mit musl-dev und libzehos-dev) in einem Sysroot, dynamisch gelinkt
  (`find_package(SDL3 CONFIG COMPONENTS SDL3-shared)` oder `find_package(SDL2 CONFIG)`, siehe `pkgs/sdl3-beispiele/CMakeLists.txt`). Das Manifest nennt
  `entry`, `name`, `memory-mib`, `exec` und `depends = ["musl>=…", "sdl3>=…"]` (Muster `pkgs/sdl3-beispiele/sdl3-demo.toml`). `pkgs/sdl3-beispiele/`
  hat bisher kein eigenes `build-native-package.py`-Rezept; der Paketbauer bindet kein Sysroot ein.
- **Fenster:** Der Treiber nutzt die Fenster-Surface (`SDL_GetWindowSurface`, `SDL_UpdateWindowSurface`, Software-Renderer `SDL_CreateRenderer(window, "software")`
  oder `SDL_CreateWindowAndRenderer`). Das Bild geht als XRGB8888 an `/dev/zehos`. Das Programm muss aus dem Startmenü laufen (`run` im Terminal: kein Gerät,
  `SDL_CreateWindow` scheitert); höchstens 4 Fenster je Prozess.

### Zwischenablage und Vollbild (`libzehos` API 2)

Seit `libzehos` 1.1.0 (`ZEHOS_API_VERSION` 2, #831 Paket 6, soname bleibt `libzehos.so.1`) gibt es `zehos_clipboard_set`/`zehos_clipboard_get` für die
systemweite Zwischenablage (nur Text, UTF-8, höchstens `ZEHOS_CLIP_MAX` = 64 KiB; dieselbe Ablage wie im Terminal) und `zehos_fullscreen` für Vollbild.
Beides gilt nur für das aktive Fenster (sonst `-EAGAIN`). Vollbild wirkt asynchron: Das Ereignis `ZEHOS_EV_FULLSCREEN` (Typ 12, `code` 1 an, 0 aus) zeigt den
tatsächlichen Zustand, danach kommt die neue Größe als `ZEHOS_EV_RESIZE`. ZehOS beendet das Vollbild auch selbst (Fensterwechsel, Esc oder F4 zur Textshell,
Auflösung); das Programm erfährt es über dasselbe Ereignis. Bauzeitprüfung mit `#if ZEHOS_API_VERSION >= 2`; liefert ein älterer Kernel `-ENOTTY`, bleibt
die Ablage prozessintern und das Vollbild aus. Einzelheiten in [LINUX_ABI.md](LINUX_ABI.md), Abschnitt „Fenster über /dev/zehos“.

### Lizenzen

`libzehos` (Paket `libzehos`, Header `zehos.h`) steht seit #888 unter **LGPL-2.1-or-later** (vorher GPL-2.0-or-later). `libSDL3` linkt dagegen dynamisch; SDL3 und
`sdl2-compat` stehen unter Zlib. Wer ein SDL3- oder SDL2-Programm weitergibt, hält damit die LGPL für `libzehos` ein (Lizenztext und Hinweis auf die Quelle der
Bibliothek mitliefern, Austausch der Bibliothek nicht verhindern); das eigene Programm bleibt davon frei. Die Lizenzfelder in den Manifesten von `sdl3` und `sdl3-dev`
nennen nur den Inhalt des jeweiligen Pakets, nicht `libzehos`.

### Ereignisabbildung

`/dev/zehos` liefert die Ereignisse 1–10 (Tabelle in [LINUX_ABI.md](LINUX_ABI.md)); der Treiber setzt sie so um:

| Gerät | SDL3 |
| --- | --- |
| Taste (Scancode, Make/Break) | `SDL_EVENT_KEY_DOWN/UP` mit SDL-Scancode aus einer Tabelle; Wiederholung als erneutes Drücken (SDL setzt `repeat`) |
| Text (Unicode-Skalar) | `SDL_EVENT_TEXT_INPUT`, nur bei aktiver Texteingabe (`SDL_StartTextInput`) |
| Zeiger, Taste links/rechts/Mitte | `SDL_EVENT_MOUSE_MOTION`, `SDL_EVENT_MOUSE_BUTTON_DOWN/UP` (`SDL_BUTTON_LEFT/RIGHT/MIDDLE`); ein Tastendruck aktiviert das Fenster |
| Rad | `SDL_EVENT_MOUSE_WHEEL`, nur senkrecht (`y`), positiv aufwärts; aktiviert kein Fenster |
| Zeiger relativ (`SDL_SetWindowRelativeMouseMode`) | über `zehos_pointer_capture`; Bewegung als relative Mausbewegung; Esc gibt den Zeiger frei (die Taste kommt trotzdem an) |
| Größenänderung (10) | `SDL_EVENT_WINDOW_RESIZED`; die Fenster-Surface wird in der neuen Größe neu angelegt |
| Reset (Fokusverlust, Fensterwechsel) | gehaltene Tasten und Maustasten werden losgelassen, ein eingefangener Zeiger frei |
| Schließen (X, `should_exit`) | `SDL_EVENT_WINDOW_CLOSE_REQUESTED`; beim letzten Fenster danach `SDL_EVENT_QUIT` |
| Bildbestätigung (11) und unbekannte Typen | werden ignoriert |

Tastaturbelegung ist die deutsche Tastatur des Kernels (Spalten Normal, Shift, AltGr); AltGr meldet SDL als `SDLK_MODE` mit `SDL_KMOD_MODE`.

### Ton

Programme spielen über das Zeichengerät `/dev/dsp` (OSS-Teilmenge, nur Ausgabe). SDL3 ab `sdl3` 3.4.22-r2 nutzt es als Treiber `oss` (Beispiel `pkgs/sdl3-beispiele/ton.c`); ohne SDL genügt `open`, `ioctl`, `write`. Das Vorbild ohne SDL ist `pkgs/audio-test/dsptone.c` (22050 Hz mono, 660 Hz, `SNDCTL_DSP_SYNC` am Ende).

| Aufruf | Verhalten |
| --- | --- |
| `open("/dev/dsp", O_WRONLY)` | ein Strom im Mischer je `open`; Lesezugriff `-EACCES`, ohne Audiogerät `-ENODEV`, über 16 Ströme je Prozess `-EMFILE`, über 32 insgesamt `-EBUSY`; keine `capability` nötig |
| `ioctl` `SPEED` / `CHANNELS` / `SETFMT` | 8000 bis 48000 Hz (geklemmt) / 1 oder 2 (sonst 2) / immer `AFMT_S16_LE`; der tatsächliche Wert wird zurückgeschrieben, prüfen |
| `write` | ganze Frames s16 LE; blockiert, bis alles im Ring liegt; mit `O_NONBLOCK` Teilzahl oder `-EAGAIN` |
| `poll` | `POLLOUT` ab einem freien Frame (Prüfung alle 10 ms) |
| `ioctl` `SYNC`, `RESET`, `GETOSPACE`, `GETODELAY` | warten bis leer, verwerfen, freier Platz, Rückstand |

Grenzen: kein Eingang (Aufnahme), nur 16 Bit; der Mischer mischt alle Programme und wendet Gesamtlautstärke, „Stumm“ und die Lautstärke je Programm an (Einstellungen → Ton, Taskleiste, Shell `audio`). Ohne Audiogerät (QEMU ohne `-device intel-hda`) liefert `open` `-ENODEV`: Das Programm muss weiterlaufen und den Fehler melden. Die genauen Nummern und Fehlerfälle stehen in [LINUX_ABI.md](LINUX_ABI.md#ton-über-devdsp-aud-3).

### Grenzen

- **Keine GPU, keine Gamepads:** Joystick, Haptik und Kamera sind beim Bau ausgeschaltet; ein Programm initialisiert `SDL_INIT_VIDEO | SDL_INIT_EVENTS` und für Ton zusätzlich `SDL_INIT_AUDIO` (Treiber OSS, siehe „Ton“).
  OpenGL-, Vulkan- und GPU-Fenster gibt es nicht (nur Software-Surface oder Software-Renderer).
- **Mehrere Fenster und Bildabgabe:** `SDL_UpdateWindowSurface` wartet im Kernel (`PRESENT`), solange das Fenster verdeckt oder nicht aktiv ist oder
  länger als 250 ms nicht gezeichnet wurde. Ein Fenster **ohne Fokus nimmt keine Bilder an**: Ein Thread, der ein hinteres Fenster neu zeichnet, hält
  dort an, bis der Benutzer es aktiviert; ein Signal bricht mit `-EINTR` ab (das Bild fällt weg, SDL meldet dann `SDL_EVENT_QUIT`). Mit mehreren
  Fenstern in **einem** Thread friert damit das ganze Programm ein, wenn es ein inaktives Fenster zeichnet. Abhilfe ohne SDL-Treiber: Der Kernel
  bietet `ioctl ZEHOS_IOC_PRESENT_NOWAIT` (`-EAGAIN` statt Warten, Bild fällt dann weg) und `POLLOUT` auf dem Fenster-fd (Bild würde angenommen, SDL-K,
  siehe [LINUX_ABI.md](LINUX_ABI.md)). Der SDL-Treiber nutzt beides noch nicht und gibt den fd nicht heraus; ein Programm, das ein inaktives Fenster
  nicht anhalten darf, zeichnet nur das aktive Fenster oder nutzt `libzehos` und `/dev/zehos` direkt.
- **Reihenfolge der Ereignisse:** Jedes Fenster hat eine eigene Warteschlange. SDL fragt zuerst das Fenster mit Fokus, dann die anderen ab; wechselt der
  Fokus zwischen zwei Abfragen mehrfach, kann die Reihenfolge der Fenster nicht stimmen. Den Fokus meldet das Gerät nicht; der Treiber schließt ihn aus
  Tasten, Text und Klicks.
- **Keine Layout-Abfrage:** Die Belegung ist fest die deutsche des Kernels. Eine Abfrage oder ein Wechsel des Layouts ist nicht vorgesehen;
  ein Programm darf nicht von einer anderen Belegung ausgehen.
- **Kein E0-Merker, Ziffernblock:** Die normalisierten Tastencodes tragen kein E0-Merkmal; Navigation und Ziffernblock teilen sich einen Code. Die Tabelle
  wählt die Taste **außerhalb** des Ziffernblocks (Pfeile, Bild auf/ab, Pos1/Ende, Enter, Strg), Ziffern kommen als Text. Programme erhalten daher nie
  `SDL_SCANCODE_KP_ENTER`, `KP_0`–`KP_4` oder `KP_6`–`KP_9` als Tasten, nur `KP_MULTIPLY`, `KP_MINUS`, `KP_PLUS` und `KP_5` (Code 76) kommen vor.
- **Startmenü ohne `argv`:** Das Menü startet das Programm ohne Argumente (`argc` = 1, nur `argv[0]` mit dem Pfad). Dateien, Optionen oder Kommandozeile
  braucht das Programm aus anderen Quellen (Konfigurationsdatei im App-Speicher, Auswahldialog im Programm).
- **Ein Programm zur Zeit:** Das Menü startet höchstens ein Programm zugleich; ein zweiter Start meldet „Es laeuft schon ein Programm“.
- **Nicht geprüft:** VMware und echte Hardware; die Gastprobe (`scripts/test-sdl-guest.py`) läuft unter QEMU.
