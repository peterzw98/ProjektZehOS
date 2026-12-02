# ClassiCube nativ (N5-F)

Native Fassung von ClassiCube (`classicube` 2.0.0-r1, `runtime=linux-x64-v1`, `entry=usr/bin/classicube`, Name „ClassiCube“,
`capability=net` und `storage`, `memory-mib=192`). Gleiche `id` wie das Wasm-Paket im Katalog v1 (1.1.0); die Kataloge sind getrennt.

- Quellen: ClassiCube am selben Commit wie die Wasm-Fassung (`2b01bee8`, Archiv von GitHub mit SHA-256 im Rezept), dazu die Patches
  0001, 0002 und 0004 aus `experiments/ClassiCube.Wasi/patches`. Patch 0003 (Rasterizer als Hostfunktion) fehlt absichtlich:
  SoftGPU rechnet im Prozess (Ring 3). Nur nativ kommt Patch 0005 dazu: `Gfx_DeleteTexture` von SoftGPU ließ den Zeiger
  einer gebundenen Textur nach dem Löschen stehen; der Trennbildschirm nach einem Serverausfall las dann freigegebenen
  Speicher (unter Wasm lesbar, nativ nach `munmap` durch musl ein Seitenfehler, SIGSEGV). Wie `glDeleteTextures` fällt die
  Bindung jetzt auf die Standardtextur zurück.
- `Platform_ZehOS.c` und `Window_ZehOS.c` sind von den Wasm-Dateien abgeleitet: Dateien, Zeit und Sockets über POSIX (musl),
  Fenster, Bild und Eingabe über `libzehos` (`/dev/zehos`) statt `zehos_v1`. Ereignisse, Tastencodes, Zeigerfang und
  Fokusverhalten sind dieselben. Netz über `socket`/`connect` mit `O_NONBLOCK` und `getaddrinfo` (N5-A); ein gescheitertes
  `connect` meldet `Socket_Poll` mit dem Grund aus `SO_ERROR`, EOF zählt sofort als Abbruch, `send` mit `MSG_NOSIGNAL`.
- Paketordner `/usr/share/classicube` (Arbeitsordner, `texpacks/default.zip`), nur lesbar. `maps/` und `options.txt` bildet die
  Plattformschicht wie die Wasm-Fassung auf `/save` ab, sofern `/save` ein Ordner ist (N5-B hängt dort denselben App-Speicher
  ein wie bei Wasm). Ohne `/save` scheitert Speichern mit einer Meldung im Chat.
- `default.zip` baut `mkzip.c` im Builder (ungepackte Einträge, feste Zeitstempel), weil der Builder weder `zip` noch Python hat.
- Lizenz: ClassiCube BSD-3-Clause, Texturpaket CC BY-SA 3.0 (Herkunft in `TEXTURES.txt`), `libzehos` GPL-2.0-or-later; das
  gebundene Programm steht unter GPL-2.0-or-later. Texte unter `/usr/share/licenses/classicube/`.
- `memory-mib=192` ist geschätzt (Wasm-Grenze 256 MiB linearer Speicher, nativ ohne Wasm-Overhead), nicht gemessen.

Kopien (`zehos.h`, `libzehos.c`, Patches, Texturen, `Measure_ZehOS.c`) prüft `scripts/tests/test_classicube_pkg.py`.
Bauen wie in `pkgs/README.md` (Builder-Image, Digest in `package.toml` eintragen, zweimal bauen und vergleichen).

Für Gastprüfung und Messung (N5-I) eine Rezeptkopie mit `TEST=1` in `build.sh` bauen: Sie bindet `Measure_ZehOS.c`
(Bilder/s und Anteile im Chat) und die feste Welt (Seed 1) ein. Gastprobe:

```sh
python3 scripts/test-classicube-native-guest.py --iso <iso> --key <private.pem> --build <ordner mit classicube/ und musl/> --accel kvm
```

Die Probe verbindet zuletzt mit `scripts/classic-test-server.py` (Host 127.0.0.1, im Gast 10.0.2.2): Login, Bewegung, Block
setzen und entfernen am Server, Schließen bei offener Verbindung, Serverausfall, Start gegen den geschlossenen Port.
`--no-multiplayer` lässt das aus.
