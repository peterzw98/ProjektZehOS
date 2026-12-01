# Ladybird N5: Arbeitspakete für den Umstieg der Apps auf native Pakete

Stand 1. Dezember 2026, Basis `story/ladybird` `530630be`. Ziel und Reihenfolge stehen im [N5-Umriss](2026-11-24-ladybird-n5-umstieg.md), der Rahmen im [Entwurf, Abschnitte 5, 6 und 8](../specs/2026-11-24-native-pakete-design.md). Der [Zeitplan](2026-12-04-ladybird-n2-n6-zeitplan.md) ist seit 1.12. von Peter freigegeben. Dieser Plan schneidet N5 in Pakete, die mehrere Agenten nebeneinander bearbeiten können.

## Ausgangslage (gelesen auf `530630be`)

- Vier eigene Wasm-Pakete im Katalog v1 (Generation 7): `rechner` 1.0.0, `doom` 1.1.0, `classicube` 1.1.0, `netsurf` 1.2.0. Quellen unter `experiments/Rechner.Wasi`, `Wasm.DoomProbe`, `ClassiCube.Wasi`, `NetSurf.Wasi`. Alle Plattformschichten sind C und rufen `zehos_v1` auf.
- Genutzte Hostfunktionen: `present`, `present_indexed` (Doom), `poll_event` mit Typ 9 und 10, `pointer_capture` (Doom, ClassiCube), `ticks_ms`, `sleep_ms`, `should_exit`, Netz `net_*` mit `ZEHOS_NET_TLS` (NetSurf, TLS im Kernel), TCP ohne TLS (ClassiCube), `raster_draw`/`raster_fill` (ClassiCube), WASI-Preopen `/save` (ClassiCube).
- Native Pakete (Format 2, `runtime=linux-x64-v1`) lassen sich installieren und mit `run --pkg` aus der Shell starten. Es gibt kein Fenster für native Prozesse, keinen Menüstart, kein `/save`, keine Durchsetzung von `capability=` und kein `AF_INET` außer Loopback (`LinuxUnixSocket.Inet.cs`, V27).
- N3-D (sysroot) ist seit 1.12. freigegeben: Alpine 3.24.4 mit festem Digest, GCC 15.2.0, Rust 1.98.0 für `x86_64-unknown-linux-musl`. N3-F (`/dev/zehos`, `libzehos`, Menü) steht aus.
- `master` enthält Wasm-Änderungen, die auf der Story fehlen (#752, #761, #770 in `CosmosWasmNetwork.cs`, `WasmRuntime*.cs`, `zehos_host_wamr.c`). Vor N5-K muss `master` in die Story.

## Voraussetzungen aus anderen Phasen

| Kürzel | Inhalt | Zuständig | Blockiert |
| --- | --- | --- | --- |
| N3-D | sysroot `musl`, `libcxx`, `libzehos`-Header, `-dev`, `toybox` | `agent-peter-senior` | alle Ports |
| N3-F | `/dev/zehos` nach dem Vertrag unten, `libzehos`, Startmenü aus `entry` | `agent-peter-senior2` nach N4-Z | N5-D bis N5-G, N6-E |
| N4-Z | Tor N4 | Lead | N5-J |

## Vertrag `libzehos` (verbindlich für N3-F und alle Ports)

Die Schnittstelle bildet `zehos_v1` eins zu eins nach, damit die Plattformschichten der Wasm-Ports nur die Aufrufe tauschen. Header `zehos/zehos.h` im Paket `libzehos-dev`, Bibliothek `libzehos.so.1` (und `.a`).

```c
typedef struct { int32_t type, code, x, y; } zehos_event; /* Typen 1-10 wie poll_event, PAKETE_ERSTELLEN.md */

int  zehos_open(const char *title, int width, int height);      /* Fenster anlegen; fd >= 0 oder -errno */
int  zehos_present(int fd, const uint32_t *pixels, int w, int h, int stride_px); /* 0x00RRGGBB; 0 oder -errno */
int  zehos_present_indexed(int fd, const uint8_t *idx, const uint32_t pal[256], int w, int h);
int  zehos_poll_event(int fd, zehos_event *ev);                  /* 1 Ereignis, 0 keins, -errno */
int  zehos_pointer_capture(int fd, int on);                      /* 0 oder -errno (-EAGAIN ohne Fokus) */
int  zehos_should_exit(int fd);                                  /* 1 nach Schließen des Fensters */
void zehos_close(int fd);
```

- Gerät: `open("/dev/zehos", O_RDWR)` legt genau ein Fenster an, `close` schließt es. `ioctl(fd, ZEHOS_IOC_PRESENT, &(struct zehos_frame){memfd, offset, w, h, stride})` übergibt das Bild. Der Kernel kopiert in N3 (kopierende Anzeige), Grenzen wie `present` (höchstens 1920×1200, `stride` ≥ `w`). `read(fd, buf, 16·n)` liefert ganze Ereignisse, `-EAGAIN` ohne Ereignis bei `O_NONBLOCK`. `poll`/`epoll` auf dem fd meldet `POLLIN` bei wartendem Ereignis (N4-Teil von N3-F).
- Schließen des Fensters: Es gibt kein eigenes Ereignis (Typ 8 bleibt „Eingabe zurücksetzen“); `zehos_should_exit` liefert 1, und `poll` meldet `POLLHUP`. Nach 5 s ohne Prozessende sendet der Kernel `SIGTERM`, nach weiteren 2 s `SIGKILL`. Pause: Bei verdecktem oder inaktivem Fenster blockiert `ZEHOS_IOC_PRESENT` wie `present`.
- Ein Prozess darf höchstens 4 Fenster öffnen (`-EMFILE` darüber). Ohne `capability` ist `/dev/zehos` erlaubt.
- `ticks_ms` und `sleep_ms` entfallen: `clock_gettime(CLOCK_MONOTONIC)` und `nanosleep` sind vorhanden.

## Arbeitspakete

| ID | Inhalt | Rolle | Branch | Braucht |
| --- | --- | --- | --- | --- |
| N5-A | Netz für native Programme | senior | `task/lb-n5-netz` | N4 Sockets (gemergt) |
| N5-B | `/save` und `capability=storage` | engineer | `task/lb-n5-save` | — |
| N5-C | sysroot-Zusatzpakete `openssl`, `libcurl`, `ca-certificates` | senior25 (PC) | `task/lb-n5-tls-pakete` | N3-D |
| N5-D | Rechner nativ | engineer2 | `task/lb-n5-rechner` | N3-D, N3-F |
| N5-E | Doom nativ | engineer2 | `task/lb-n5-doom` | N3-D, N3-F |
| N5-F | ClassiCube nativ | senior2 | `task/lb-n5-classicube` | N3-F, N5-A, N5-B |
| N5-G | NetSurf nativ | engineer | `task/lb-n5-netsurf` | N3-F, N5-A, N5-C |
| N5-H | gleiche `id`: Menü und Upgrade v1 → v2 | senior | `task/lb-n5-upgrade` | N3-F |
| N5-I | Leistung nativ gegen AOT | engineer | kein Code, Bericht | N5-E, N5-F |
| N5-J | Sicherheitsprüfung, Fuzz mit fester Saat | senior | `task/lb-n5-fuzz` | N4-Z |
| N5-K | wasm3 entfernen, danach WAMR und `zehos_v1` | senior2 | `task/lb-n5-ohne-wasm3` | Tor N5-Z, Freigabe Peter |

### N5-A Netz für native Programme

- **Dateien:** `ProjektZeh/Processes/Syscalls/LinuxUnixSocket.Inet.cs`, neu `ProjektZeh/Processes/Syscalls/LinuxInetRemote.cs`, `LinuxSyscallsSocket.cs`, `ProjektZeh/Runtime/CosmosLinuxRun.cs`, `docs/LINUX_ABI.md`.
- **Inhalt:** `AF_INET`/`SOCK_STREAM` zu Nicht-Loopback-Adressen über `INetworkService` und denselben TCP-Weg wie `CosmosWasmNetworkConnector` (ohne TLS). Loopback bleibt der V27-Weg. `connect` blockierend und mit `O_NONBLOCK` (`-EINPROGRESS`, Bereitschaft über `poll`/`epoll`, Ergebnis über `SO_ERROR`). Grenzen je Lauf wie Wasm: 4 gleichzeitige entfernte Verbindungen (`-EMFILE` darüber), Empfangspuffer 64 KiB.
- **DNS ohne allgemeines UDP:** Der Lauf bekommt `/etc/resolv.conf` mit `nameserver 127.0.0.53`. Ein Loopback-UDP-Dienst im Kernel auf 127.0.0.53:53 beantwortet A-Anfragen über die vorhandene Kernel-Auflösung und liefert für AAAA eine leere Antwort. Allgemeines UDP nach außen gehört nicht zu N5.
- **Rechte:** Ohne `capability=net` liefert `socket(AF_INET)` für Nicht-Loopback `connect` `-EACCES`; Loopback und `AF_UNIX` bleiben erlaubt (Entwurf Abschnitt 5). Lesen aus `PackageManifest2` beim Start in `CosmosLinuxRun`.
- **Tests:** Hosttests mit einem Fake-`INetworkService`: Verbindungsaufbau, `-ECONNREFUSED`, `-EINPROGRESS` + `SO_ERROR`, fünfte Verbindung `-EMFILE`, ohne `net` `-EACCES`, DNS-Antwort für A und leeres AAAA. Gastprogramm `experiments/LinuxAbi/src/s3/inet_remote.c`: `getaddrinfo("10.0.2.2")`, HTTP-GET gegen den QEMU-Host, erwartete Ausgabe `inet-remote ok`.
- **Fertig:** Hosttests grün, `test-linux-all` KVM 1 und 4 CPUs ohne Rückschritt, `inet_remote` KVM 3/3 und TCG 1/1, Review ohne P1/P2.

### N5-B `/save` und `capability=storage`

- **Dateien:** neu `ProjektZeh/Processes/Vfs/SaveFileStore.cs`, `ProjektZeh/Processes/Vfs/LinuxFileSystem.cs` (Einhängepunkt), `CosmosLinuxRun.cs`, Wiederverwendung von `SavePathGuard`, `SaveDiskSpace` und dem Wurzelpfad aus `WasmSaveStore.CreateRoot`.
- **Inhalt:** Mit `capability=storage` und angemeldetem Benutzer wird `/save` auf `/data/.zehos-apps/<id>/<konto-id>` eingehängt, also auf denselben Ordner wie bei Wasm. Grenzen wie Wasm: 64 MiB gesamt, 16 MiB je Datei, 1024 Einträge (`-EDQUOT`/`-ENOSPC`). `rename` innerhalb `/save` ersetzt atomar mit der vorhandenen Sicherungslogik. Ohne Anmeldung, ohne `/data` oder ohne `storage` fehlt `/save` (`-ENOENT`).
- **Tests:** Hosttests für Quoten, atomares Ersetzen, fehlendes `/data`, fehlende Fähigkeit, Ausbruch über `..` und Links. Gastprobe `save_roundtrip.c` schreibt, ersetzt und liest eine Datei, dazu Lesen eines vorhandenen Wasm-Speicherstands.
- **Fertig:** Hosttests grün, Gastprobe KVM 1 und 4 CPUs, Review ohne P1/P2.

### N5-C sysroot-Zusatzpakete für TLS

- **Entscheidung:** Native Programme machen TLS selbst. Ladybird braucht OpenSSL und curl ohnehin, daher teilen NetSurf und Ladybird dieselben Pakete. Der Kernel-TLS-Weg (`ZEHOS_NET_TLS`) bleibt Wasm-only.
- **Inhalt:** Rezepte `pkgs/openssl`, `pkgs/libcurl`, `pkgs/ca-certificates` für `scripts/build-native-package.py` mit dem freigegebenen Container; Versionen aus Alpine 3.24.4 mit Quellprüfsummen, Lizenztexte ins Paket. `ca-certificates` legt `/etc/ssl/certs/ca-certificates.crt` ab.
- **Tests:** Zwei netzlose Bauten bytegleich. Gastprogramm `tls_get.c` (libcurl) holt `https://10.0.2.2:<port>/` vom Testserver aus `scripts/` mit Test-CA und prüft die Zertifikatskette, Gegenprobe mit falscher CA schlägt fehl.
- **Fertig:** lokales Testrepo mit drei Paketen, Gastprobe KVM 2/2. Bau auf diesem PC oder in WSL, danach Container und Images löschen. Keine Veröffentlichung.

### N5-D Rechner nativ und N5-E Doom nativ

- **Dateien:** `pkgs/rechner/` und `pkgs/doom/` (`package.toml`, `build.sh`, `patches/`), Plattformschichten neu als `experiments/Rechner.Wasi/src/app_native.c` und `experiments/Wasm.DoomProbe/platform/doomgeneric_native.c` auf `libzehos`. Die Wasm-Quellen bleiben bis N5-K unverändert.
- **Inhalt:** gleiche `id` und Version mit Suffix der nativen Runtime (`rechner` 2.0.0, `doom` 2.0.0), `entry=/usr/bin/<id>`, `memory-mib` aus der Wasm-Messung plus 50 %. Doom liest `freedoom1.wad` aus dem eigenen Paket.
- **Tests:** vorhandene Rechnertests `tests/calc_test.c` nativ. Gastlauf über das Menü: Start, erstes Bild, Eingabe, Schließen über X mit Prozessende innerhalb 5 s, Wiederstart. Für Doom zusätzlich Zeigerfang an und aus.
- **Fertig:** je KVM 1 und 4 CPUs 3/3 und TCG 1/1, Lizenztexte im Paket, Review ohne P1/P2.

### N5-F ClassiCube nativ

- **Inhalt:** Plattformschicht `platform/*_ZehOS.c` auf `libzehos` und POSIX-Sockets. Der Rasterizer läuft im Prozess: SoftGPU von ClassiCube unverändert im Ring 3 statt `raster_draw`. `/save` über N5-B mit derselben `id`, bestehende `maps/` und `options.txt` werden gelesen und erst nach dem ersten erfolgreichen Speichern überschrieben.
- **Tests:** Gastlauf mit lokalem Classic-Server (vorhandenes Testwerkzeug der Wasm-Probe), Welt laden, Block setzen, `/save` schreiben, Neustart lädt den Stand. Leistung in N5-I.
- **Fertig:** KVM 1 und 4 CPUs 3/3, TCG 1/1, alter Wasm-Speicherstand gelesen, Review ohne P1/P2.

### N5-G NetSurf nativ

- **Inhalt:** Framebuffer-Frontend `frontend/zehos.c` auf `libzehos` statt `zehos_v1.present`. Abruf über den curl-Fetcher von NetSurf mit `libcurl` und `openssl` aus N5-C statt `fetch_http.c`. Fenstergröße über Ereignis Typ 10 wie bisher.
- **Tests:** `NETSURF_GUEST`-Ablauf aus `experiments/NetSurf.Wasi` gegen den nativen Start: lokale Seite, HTTP, HTTPS mit Test-CA, Maximieren und Zurück.
- **Fertig:** KVM 1 und 4 CPUs 3/3, TCG 1/1, gleiche Seitenbilder wie die Wasm-Version (Anteil nicht-weißer Pixel), Review ohne P1/P2.

### N5-H Gleiche `id`: Menü und Upgrade

- **Dateien:** `ProjektZeh/Kernel.cs` (`ListPackageApplications`), `ProjektZeh/Packages/PackageService*.cs`, `PackageShellCommands`.
- **Regel:** Ist eine `id` in v1 und v2 installiert, zeigt das Menü einen Eintrag und startet die native Version. `pkg upgrade` installiert die native Version, ohne das v1-Paket zu entfernen. `pkg remove <id>` fragt nach der Form (`--wasm`/`--native`). Bis N5-K bleibt die Wasm-Version startbar über `pkg run --wasm <id>`.
- **Tests:** Hosttests für Menüliste mit beiden Formen, Upgrade, Entfernen je Form, beschädigtes v2 fällt auf v1 zurück und meldet es.
- **Fertig:** Hosttests grün, Gastlauf Upgrade `rechner` v1 → v2 im laufenden Desktop.

### N5-I Leistung

Doom und ClassiCube nativ gegen AOT (`wamr245-aot5-x64-bc-nrz`), Bildzeiten mit `scripts/measure-wasm-frametimes.py` beziehungsweise einer nativen Entsprechung, gleiche Szene, je 10 Läufe KVM 1 und 4 CPUs, 3 TCG. Tor-Kriterium: Median der Bildzeit nativ höchstens so hoch wie AOT. Bericht unter `docs/superpowers/plans/`.

### N5-J Sicherheitsprüfung

- **Inhalt:** Liste aller Aufrufe aus `LINUX_ABI.md` mit Zeiger- und Längenprüfung (Fundstelle je Aufruf). Fuzzer `experiments/LinuxAbi/src/fuzz/syscall_fuzz.c`: feste Saat `0x5A45484F53`, 10⁶ Aufrufe mit zufälligen Argumenten aus Zeigerklassen (NULL, Kernelbereich, ungemappt, halb gemappt, gültig), Nummern aus der unterstützten Liste plus 20 unbekannte.
- **Fertig:** kein Kernelfehler, kein Hänger, der Fuzz-Prozess endet nur durch eigenes Signal, ein zweiter Prozess läuft daneben unverändert weiter, Shell danach bedienbar. KVM 1 und 4 CPUs je 3 Läufe, gefundene Fehler als eigene Fixes mit Regressionsprobe.

### N5-K Entfernen

Erst nach Tor N5-Z und ausdrücklicher Freigabe von Peter. Stufe 1: `master` in die Story mergen, wasm3 und die Motorwahl entfernen (`ProjektZeh/ThirdParty/wasm3`, `zehos_host_wasm3.c`, `WasmEngineSelection`), CI-Jobs `netsurf` und `rechner` auf native Bauten umstellen, Lizenzzeilen in `README.md`. Stufe 2 ein Release später: WAMR, `zehos_v1`, `ProjektZeh/Runtime/Wasm`, `Apps/Wasm`, `Native/Wasm`, `Native/AotProbe`, Buildflags `ZehOSWasm*`, Doku (`AGENTS.md` Abschnitt Wasm, `PAKETE_ERSTELLEN.md`, `PACKAGE_FORMAT.md` v1, `docs/regeln/WASM_PAKETE.md`). Installierte v1-Pakete werden gemeldet, nicht gelöscht. Abnahme: Kernelbau ohne Wasm-Quellen, Hosttests, Desktop und die vier nativen Apps im Gast.

## Nebeneinander

| Gleichzeitig möglich | Berührte Bereiche |
| --- | --- |
| N5-A, N5-B, N5-C | Socket-Dateien / Vfs-Einhängung / nur `pkgs/` |
| N5-D, N5-E nach N3-F | je eigenes `pkgs/<id>` und Plattformdatei |
| N5-F, N5-G, N5-H | ClassiCube-Quellen / NetSurf-Quellen / `Kernel.cs` und `Packages/` |
| N5-J neben allen Ports | nur `experiments/LinuxAbi/src/fuzz` und Fixes |

`CosmosLinuxRun.cs` berühren A und B: B setzt auf A auf (Reihenfolge A vor B in dieser Datei). Gastläufe auf dem MSI höchstens drei bauende Läufe gleichzeitig.

## Tor N5-Z

Vier Apps laufen nativ aus dem Menü mit gleicher `id`, alte Speicherstände von ClassiCube werden gelesen, Doom und ClassiCube sind nicht langsamer als AOT (N5-I), die Sicherheitsprüfung N5-J ist ohne offene P1/P2. Gastläufe je App 10 KVM und 3 TCG, jeweils 1 und 4 CPUs. Entscheidung Peter.

## Offen, Entscheidung Peter

1. Veröffentlichung der nativen Pakete im Branch `packages` (je PR, Freigabe). Bis dahin nur lokale Testrepos.
2. Bleibt der v1-Katalog auf dem Server nach N5-K für ältere Kernel stehen? Vorschlag: ja, eingefroren.
3. Die Wahl OpenSSL statt Kernel-TLS für native Programme (N5-C) gilt als Vorschlag, bis Peter widerspricht.
