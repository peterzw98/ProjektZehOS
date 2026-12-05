# Ladybird N6: Arbeitspakete für Ladybird im Fenster

Stand 1. Dezember 2026, Basis `story/ladybird` `530630be`. Ziel und Schritte stehen im [N6-Umriss](2026-11-24-ladybird-n6-ladybird.md), die Tore im [Gesamtplan](2026-11-24-ladybird-nativ.md#tore). Der [Zeitplan](2026-12-04-ladybird-n2-n6-zeitplan.md) ist seit 1.12. von Peter freigegeben. Das Fenster nutzt den `libzehos`-Vertrag aus dem [N5-Plan](2026-12-01-ladybird-n5-plan.md#vertrag-libzehos-verbindlich-für-n3-f-und-alle-ports), Netz und TLS kommen aus N5-A und N5-C.

## Ausgangslage (gelesen auf `530630be`)

- Ladybird `6fba5b78`, `ENABLE_JS_JIT=OFF`, gebaut mit `experiments/Ladybird.Probe/musl/build.sh` in Alpine (vcpkg, 4 Patches mit 87 Zeilen). Der Bau zieht Qt-Entwicklungspakete; der gebaute `Hub` läuft ohne Qt. Ein Frischbau ohne Qt und gegen den sysroot ist nicht belegt.
- Im Gast läuft headless `Hub --headless=screenshot --disable-sandbox --force-cpu-painting` aus einem Tarball auf einer Laufplatte (`scripts/ladybird-demo-run.sh`, Testbau `-p:ZehOSLinuxRun=true`). Belegt sind:
  - Abnahme 8/8 (static, css, js, img bei 1 und 4 CPUs),
  - Dauerlauf `static` mit 4 CPUs 30/30,
  - je 3/3 mit 1 GiB und mit 768 MiB,
  - mit `zehos.linuxsmp=1` 13/13 plus 6/6.
- Bildvergleich: Nur der Anteil nicht-weißer Pixel ist belegt; Canvas Frame 90 ist bytegleich mit Linux. Ein Pixelvergleich mit höchstens 1 Abweichung je Kanal fehlt.
- `js` ist statisch, 11/11 bei 1 und 4 CPUs, gleiche Ausgabe wie Linux. Gelaufen ist es von einer losen Platte, nicht aus einem Paket.
- Diese Teile fehlen ganz:
  - Fenster für native Prozesse, `/dev/zehos`, `libzehos`, `UI/ZehOS`,
  - echtes Netz und TLS,
  - eine PSS-Messung im Gast (`/proc/<pid>/smaps*` fehlt),
  - ein Beleg dafür, dass der Hub einen toten Dienst neu startet.
- L1-Speicher unter Linux: `static` 334 MiB PSS, `js` 438 MiB. No-Go-Grenze 2 GiB PSS auf `static.html`.
- L1-Bau: ein Prozess bis 4,6 GiB, das System bis 24,8 GiB, ein Arbeitsordner von 6,7 GiB. Der Bau läuft deshalb **auf diesem PC oder in WSL**, nicht auf dem MSI (16 GB).

## Voraussetzungen

| Kürzel | Inhalt | Blockiert |
| --- | --- | --- |
| N3-D | sysroot, Toolchain freigegeben am 1.12. | N6-A |
| N3-F | `/dev/zehos`, `libzehos`, Menüstart | N6-E |
| N4-Z | Tor N4, danach Vorgabe `zehos.linuxsmp=1` | N6-H, Tor |
| N5-A, N5-C | Netz, `openssl`, `libcurl`, `ca-certificates` | N6-F |

N6-A bis N6-D hängen nur an N3-D. Sie können sofort nach dem sysroot starten, also vor N3-Z und N4-Z. Das Tor N6-Z bleibt an N3-Z und N4-Z gebunden.

## Arbeitspakete

| ID | Inhalt | Rolle | Branch | Braucht |
| --- | --- | --- | --- | --- |
| N6-A | Bau gegen den sysroot, ohne Qt, mit Lizenzen und Quellen | senior25 (PC) | `task/lb-n6-bau` | N3-D |
| N6-B | Paketschnitt und lokales Testrepo | engineer | `task/lb-n6-pakete` | N6-A |
| N6-C | `js` aus dem Paket | engineer2 | `task/lb-n6-js` | N6-B |
| N6-D | Headless-Bildvergleich gegen Linux, Satz S4 | engineer2 | `task/lb-n6-bilder` | N6-B |
| N6-E1 | Frontend-Gerüst: `ZehOSApplicationHost`, Bild im Fenster, Schließen | senior | `task/lb-n6-e1-host` | N3-F, N6-A |
| N6-E2 | Eingabe: Tastatur, Text, Maus, Rad | senior | `task/lb-n6-e2-eingabe` | N6-E1 |
| N6-E3 | Navigation: Adresszeile, Zurück/Vor, Neu laden | engineer | `task/lb-n6-e3-navigation` | N6-E2 |
| N6-E4 | Fenstergröße und Abnahme N6-E im Gast | engineer | `task/lb-n6-e4-groesse` | N6-E3 |
| N6-F | Netz, TLS, Schriften | engineer | `task/lb-n6-netz` | N5-A, N5-C, N6-B |
| N6-G | Absturz eines Dienstes | senior2 | `task/lb-n6-absturz` | N6-E4 |
| N6-H1 | `/proc/<pid>/smaps_rollup` (Kernelteil der Kennzahlen) | senior2 | `task/lb-n6-smaps` | — |
| N6-H2 | Kennzahlen: PSS, Startzeit, Dauerlauf, Größe | engineer, Läufe: Clerk | `task/lb-n6-messung` | N6-E4, N6-H1 |

### N6-A Bau gegen den sysroot

- **Dateien:**
  - Rezepte `pkgs/ladybird/` (`package.toml`, `build.sh`, `patches/` mit den 4 bestehenden Patches),
  - `pkgs/ladybird-deps/` für den vcpkg-Teil.
  - Die Bauweise aus `experiments/Ladybird.Probe/musl/build.sh` wird übernommen; das Skript selbst bleibt als Probe stehen.
- **Inhalt:**
  - CMake ohne Qt: Heute baut `build.sh` das Ziel `js` mit `-DENABLE_GUI_TARGETS=OFF`, das Ziel `all` mit GUI-Zielen und Qt-Entwicklungspaketen. Ein Schalter, der den Hub ohne Qt baut, ist ungeprüft. Zuerst prüfen, ob es ihn auf `6fba5b78` gibt; sonst ein Patch, der gezählt wird.
  - Abhängigkeiten über vcpkg mit festgeschriebenen Quellen und SHA-256. Die Rust-Teile (rund 30 Crates laut Machbarkeitsbericht) kommen über `cargo vendor` mit `Cargo.lock` und Prüfsummen. Nach dem Quellbezug läuft der Bau ohne Netz (`build-native-package.py`).
  - Ausgabe ist ein Dateibaum unter `/usr/lib/ladybird/`.
  - Lizenzbestand für das ganze Bündel nach dem Muster von `experiments/Ladybird.Probe/musl/lizenzen-js.md`. LGPL-Teile wie libdwarf müssen ersetzbar bleiben (dynamisch oder als Objektdateien beigelegt).
- **Fertig:**
  - Zwei Bauten sind bytegleich oder die Abweichungen sind erklärt.
  - Bauzeit und Spitzenspeicher stehen im Bericht.
  - `ldd` zeigt keine Qt-Bibliotheken.
  - Container, Arbeitsordner und Images sind danach gelöscht.

### N6-B Paketschnitt

- **Pakete:**
  - `ladybird` (Programme, `entry=/usr/bin/ladybird`, `capability=net`, `memory-mib` siehe N6-H),
  - `ladybird-libs` (`liblagom-*`),
  - `icu-data` (27,7 MB),
  - `fonts-dejavu` mit `fontconfig` und `fonts.conf`.
  - `libstdc++`, `libgcc_s` und `ld-musl` kommen aus dem sysroot, `openssl`, `libcurl` und `ca-certificates` aus N5-C.
  - Grenzen je Paket: 1 GiB und 4096 Dateien. Eine Datei über 100 MiB braucht die offene Ablageentscheidung aus N3 (`liblagom-web.so` hatte unter glibc 272 MB). Der Plan nimmt zuerst die lokale Ablage im Testrepo.
- **Fertig:**
  - `pkg native install ladybird --from <testrepo>` installiert die ganze Kette.
  - `pkg native remove --unused` räumt sie wieder ab.
  - Gastlauf KVM 2/2.
  - Keine Veröffentlichung, das Ladybird-Bündel wird nicht veröffentlicht.

### N6-C `js` aus dem Paket

- **Inhalt:** `scripts/test-linux-js.py` bekommt `--from-package`. Der Start läuft über `run --pkg /usr/bin/js` statt über die lose Platte.
- **Fertig:** `1+1`, Schleife und `sort.js` mit gleicher Ausgabe wie unter Linux. 11/11 bei 1 und 4 CPUs, TCG 1/1.

### N6-D Headless-Bildvergleich

- **Inhalt:**
  - Neues Werkzeug `scripts/png-compare.py` (Hosttest unter `scripts/tests/`). Es vergleicht zwei PNGs Pixel für Pixel und meldet die größte Abweichung je Kanal und die Zahl abweichender Pixel; Exitcode 0 bei höchstens 1 je Kanal.
  - Linux-Referenzbilder für `static`, `css`, `js`, `img` aus demselben Paketstand mit gleicher Fenstergröße 798×519 und gleichen Schalterwerten.
  - Die Bilder liegen außerhalb des Repos, im Repo stehen nur ihre SHA-256 im Bericht.
- **Fertig:** Alle vier Seiten halten die Grenze bei 1 und 4 CPUs. Abweichungen werden mit Ursache aufgeführt, zum Beispiel Schriftglättung.

### N6-E Frontend `UI/ZehOS` (vier Pakete, nacheinander)

Gemeinsam: ein Fenster, ein Tab, keine Lesezeichen, kein Verlauf. Jedes Paket bringt eine **eigene** Patchdatei mit, die auf die vorige aufsetzt
(`pkgs/ladybird/patches/ui-zehos-1-host.patch` bis `-4-groesse.patch`); so lässt sich jedes Paket allein reviewen und zurücknehmen. Gebaut wird inkrementell auf dem PC
(senior25 oder der Autor in WSL); zwei Pakete bauen nie gleichzeitig. Die Patchzeilen je Paket stehen im Bericht.

- **N6-E1 Gerüst:** Klasse `ZehOSApplicationHost : Hub::ApplicationHost`. Von den 19 Methoden nur die nötigen, die übrigen mit leerem Rumpf, der das Protokoll
  einmal meldet (Liste im Bericht). Anzeige: in `did_present_frame` die geteilte Bitmap über `zehos_present` mit ihrem tatsächlichen Zeilenabstand zeichnen (`pitch`
  vorher prüfen). Schließen: `zehos_should_exit` beendet den Hub geordnet, die Dienste enden mit ihm. **Abnahme:** Start über das Menü, `static.html` im Fenster wie bei
  N6-D (`png-compare.py` auf einem Bildschirmfoto des Fensterinhalts), Schließen über X beendet alle Prozesse innerhalb 5 s; KVM 1 und 4 CPUs je 3/3.
- **N6-E2 Eingabe:** Ereignistypen 1/2 → `KeyEvent`, 3 → Text, 4–7 → `MouseEvent` mit Rad, 8 setzt gehaltene Tasten zurück. **Abnahme:** Klick auf einen Link wechselt die
  Seite, Tippen in ein Formularfeld zeigt den Text, Mausrad scrollt; Testseite `experiments/Ladybird.Probe/pages/form.html` (neu, Link + Eingabefeld). KVM je 3/3.
- **N6-E3 Navigation:** Strg+L öffnet eine einzeilige Adresszeile, die das Frontend selbst oben zeichnet; Enter lädt, Esc bricht ab. Alt+Links/Rechts zurück und vor,
  F5 neu laden. **Abnahme:** Gastskript tippt eine zweite lokale URL, geht zurück und vor, lädt neu; KVM je 3/3, TCG 1/1.
- **N6-E4 Größe und Abnahme:** Ereignistyp 10 löst `set_viewport_size` und ein neues Bild aus. **Abnahme N6-E gesamt:** Größe ändern zeichnet neu, Shell und andere
  Fenster bleiben bedienbar, alle Fälle aus E1–E3 erneut; KVM 1 und 4 CPUs je 3/3, TCG 1/1, Review ohne P1/P2.

### N6-F Netz, TLS, Schriften

- **Inhalt:**
  - RequestServer über `libcurl` und `openssl` aus N5-C mit `ca-certificates`. Die Verbindungsgrenze je Lauf ist die native aus N5-A (64), nicht die Wasm-Grenze 4.
  - Die Testseite liefert der Testserver mit Test-CA über HTTPS.
  - Gegenprobe mit falscher CA: Die Seite zeigt den Zertifikatsfehler und der Hub läuft weiter.
  - Schriften kommen aus `fonts-dejavu`. Die bisherige Bündel-`fonts.conf` wird zum Paketinhalt.
- **Fertig:** HTTP und HTTPS je KVM 3/3. Eine öffentliche Seite wird einmal von Hand geprüft und mit Bild im Bericht festgehalten.

### N6-G Absturz eines Dienstes

- **Inhalt:**
  - Gastprobe, die nacheinander `WebContent`, `RequestServer`, `ImageDecoder` und `Compositor` mit `SIGKILL` beendet.
  - Gemessen wird, ob der Hub den Dienst neu startet und ob die Seite nach F5 wieder lädt.
  - Startet der Hub einen Dienst nicht neu, ist das ein Befund für den Lead: Patch im Hub oder dokumentierte Grenze, Entscheidung Peter.
  - In jedem Fall gilt: Desktop und Shell bleiben bedienbar und der Hub beendet sich sauber.
- **Fertig:** Je Dienst 3 Läufe auf KVM mit 4 CPUs. Das Ergebnis steht als Tabelle im Bericht.

### N6-H Kennzahlen

- **Kernelteil (senior2):**
  - `/proc/<pid>/smaps_rollup` mit den Zeilen `Rss`, `Pss`, `Shared_*` und `Private_*`, berechnet aus den Seitentabellen des Laufs. Geteilte Frames werden durch die Zahl ihrer Abbildungen geteilt.
  - Dateien: `ProjektZeh/Processes/LinuxProcView.cs`, `ProjektZeh/Processes/Syscalls/LinuxProcFiles.cs` (heute nur `maps`), `docs/LINUX_ABI.md`.
  - Hosttests mit zwei Prozessen, die einen `memfd` teilen.
- **Messung (engineer):**
  - PSS-Summe aller Ladybird-Prozesse auf `static.html` im Fenster.
  - Zeit vom Klick im Menü bis zum ersten Bild.
  - Dauerlauf 30× `static` mit 4 CPUs und `zehos.linuxsmp=1`.
  - Kleinster Arbeitsspeicher mit 3/3 (Stufen 2 GiB, 1 GiB, 768 MiB).
  - Paketgrößen aus N6-B.
  - `memory-mib` des Pakets ist die gemessene Spitze plus 50 %.
- **Fertig:** Bericht mit allen Zahlen, Umgebung und Köpfen.

## Nebeneinander

| Gleichzeitig möglich | Berührte Bereiche |
| --- | --- |
| N6-A neben N5 und N3-F | nur `pkgs/ladybird*`, Bau auf dem PC |
| N6-C, N6-D nach N6-B | `scripts/test-linux-js.py` / `scripts/png-compare.py` |
| N6-E1 bis E4 nacheinander, daneben N6-C, N6-D, N6-F | je eine Patchdatei `pkgs/ladybird/patches/ui-zehos-<n>-*.patch` |
| N6-H Kernelteil jederzeit | `LinuxProcView.cs`, `LinuxProcFiles.cs` |

Engpass ist der Bau von N6-A. Jede Patchänderung in N6-E braucht einen inkrementellen Neubau auf dem PC. Zwei Agenten bauen Ladybird nicht gleichzeitig. N6-E baut, N6-F nutzt den zuletzt gebauten Stand.

## Tor N6-Z

- Die statische Seite ist im ZehOS-Fenster bedienbar: Link, Formular, Größe, Schließen.
- Das Bild hält N6-D.
- PSS auf `static.html` liegt unter 2 GiB.
- Kein Dienstabsturz reißt den Desktop mit.
- Gastläufe je Fall: 10 KVM und 3 TCG, jeweils 1 und 4 CPUs. VMware und echte Hardware werden als offen geführt, solange niemand dort testet.
- Entscheidung Peter.

## Offen, Entscheidung Peter

1. Ablage für Dateien über 100 MiB (N3, Punkt 1). N6-B arbeitet bis dahin mit dem lokalen Testrepo.
2. `--disable-sandbox` bleibt für N6 Pflicht, weil `seccomp`, `landlock` und `prctl(NO_NEW_PRIVS)` fehlen. Ob danach eine Sandbox-Stufe kommt, wird nach N6-Z entschieden.
3. Rhythmus für neue Ladybird-Stände nach dem ersten Bild im Fenster. Vorschlag: Stand alle sechs Wochen, nur wenn die Patchzahl nicht steigt.
4. NetSurf bleibt Standardbrowser (Umriss), bis Peter oder Lars anders entscheiden.
