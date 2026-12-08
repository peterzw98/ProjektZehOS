# ClassiCube nativ (N5-F)

Native Fassung von ClassiCube (`classicube` 2.1.0-r1, mit Geräuschen seit 2.1.0 (AUD-9), `runtime=linux-x64-v1`, `entry=usr/bin/classicube`, Name „ClassiCube“,
`capability=net` und `storage`, `memory-mib=64`). Gleiche `id` wie das Wasm-Paket im Katalog v1 (1.1.0); die Kataloge sind getrennt.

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
- Ton (AUD-9, Patch 0006 nur nativ): Geräusche (Abbauen, Schritte) über `/dev/dsp` mit `Audio_ZehOS.c`; Musik bleibt aus
  (`CC_BUILD_NOMUSIC`, die `StreamContext_*`-Funktionen melden „nicht unterstützt“). `/dev/dsp` ist nicht blockierend; was nicht in
  den Puffer passt, schreibt das Spiel in `PollBusy` und `AudioBackend_Tick` weiter, weil ClassiCube kooperativ läuft und nie
  warten darf. Lautstärke über „Sounds volume“ (Options, Misc options), 0 schaltet stumm. Ohne Audiogerät läuft das Spiel stumm
  mit einer Chatzeile „Kein Audiogerät“. Die Geräusche liegen als `audio/default.zip` im Paketordner (36 WAV aus Minetest Game,
  Herkunft je Datei in `SOUNDS.txt`, gebaut mit `build_sounds.py`, AUD-8).
- Lizenz: ClassiCube BSD-3-Clause, Texturpaket CC BY-SA 3.0 (Herkunft in `TEXTURES.txt`), `libzehos` seit 5.12. LGPL-2.1-or-later; das
  veröffentlichte Paket 2.0.0-r1 trägt noch GPL-2.0-or-later (Manifest, `COPYING`), bis zum nächsten Release des Pakets. Geräusche CC0 1.0, CC BY 3.0 und CC BY-SA 3.0 (`audio-SOUNDS.txt`; Volltexte CC0 und CC BY-SA im Paket, CC BY 3.0 nur als
  Verweis). Texte unter `/usr/share/licenses/classicube/`.
- `memory-mib=64`: bewusst großzügig. Gemessen sind nur kleine Welten: Die Testfassung meldete im Gast (KVM, 1 und 4 CPUs,
  Einzelspieler, Laden der Wasm-Welt, Mehrspieler mit 64x32x64-Testserver) höchstens 19 428 kB VmRSS und rund 28 MiB VmSize
  (Abtastung einmal je Sekunde). Große Serverwelten (bis 256x256x256, 16 MiB Blockdaten) sind nicht gemessen; 64 deckt
  diese Grundlast plus Blockdaten ab. Der Kernel setzt `memory-mib` noch nicht durch; vorher mit großer Welt nachmessen.

Kopien (`zehos.h`, `libzehos.c`, Patches, Texturen, `Measure_ZehOS.c`) prüft `scripts/tests/test_classicube_pkg.py`.
Bauen wie in `pkgs/README.md` (Builder-Image, Digest in `package.toml` eintragen, zweimal bauen und vergleichen).

Für Gastprüfung und Messung (N5-I) eine Rezeptkopie mit `TEST=1` in `build.sh` bauen: Sie bindet `Measure_ZehOS.c`
(Bilder/s und Anteile im Chat), die feste Welt (Seed 1) und die Speicherzeile `ZEHOS_MEM` ein (Höchstwerte von VmRSS und
VmSize aus `/proc/self/status`, beim Programmende auf stdout, bei Menüstarts als `LINUXRUN OUT` im seriellen Protokoll). Gastprobe:

```sh
python3 scripts/test-classicube-native-guest.py --iso <iso> --key <private.pem> --build <ordner mit classicube/ und musl/> \
    --accel kvm [--audio]
```

Mit `--audio` hängt QEMU `intel-hda` mit WAV-Aufnahme an: Block abbauen muss in der Aufnahme eine Spitze über 1000 ergeben,
nach „Sounds volume“ 0 nicht mehr. Ohne `--audio` prüft die Probe, dass das Spiel ohne Audiogerät stumm läuft und die Meldung
genau einmal kommt. `--wasm-package` entfällt seit N5-K Stufe 2 (Wasm-Pakete lassen sich nicht mehr installieren).

Die Probe verbindet zuletzt mit `scripts/classic-test-server.py` (Host 127.0.0.1, im Gast 10.0.2.2): Login, Bewegung, Block
setzen und entfernen am Server, Schließen bei offener Verbindung, Serverausfall, Start gegen den geschlossenen Port.
`--no-multiplayer` lässt das aus.
