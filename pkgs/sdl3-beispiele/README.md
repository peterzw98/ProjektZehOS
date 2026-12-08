# SDL-Beispiele

`demo.c` wird zweimal gebaut: `sdl3-demo` verwendet SDL3, `sdl2-demo` verwendet ausschließlich die SDL2-API über `sdl2-compat`. Beide benötigen ein mit den jeweiligen Entwicklungs- und Laufzeitpaketen zusammengesetztes Sysroot. Das gemeinsame CMake-Projekt linkt gegen die dynamischen Bibliotheken; die Manifeste legen je einen Menüeintrag und die Laufzeitabhängigkeit fest. Ein eigenständiges `build-native-package.py`-Rezept und ein Nachweis bytegleicher Paketbauten gehören nicht zu dieser Gastprobe; der vorhandene Paketbauer bindet kein Sysroot ein.

Die Programme zeigen ein rotes und ein blaues Rechteck. Die rechte Pfeiltaste bewegt das rote Rechteck und startet seine Bewegung; ein Mausklick setzt das blaue Rechteck. Schließen über das Fenster-X beendet das Programm. GPU ist nicht erforderlich, Audio nur für `ton` (siehe unten). Die Beispiele stehen unter der Zlib-Lizenz; zur Laufzeit wird außerdem `libzehos` (GPL-2.0-or-later) geladen.

`ton.c` baut das ausführbare Beispiel `ton` mit SDL3. Es spielt bei Leertaste 0,5 s mit 523 Hz. Escape oder das Fenster-X beenden es. Ohne Audiogerät bleibt das Fenster bedienbar und SDL meldet den Grund auf stdout. Das Manifest `sdl3-ton.toml` benötigt `sdl3` ab 3.4.22-r2.

Die Testpakete und eine isolierte Gastplatte erstellt `scripts/test-sdl-guest.py`. Die Option `--out` bezeichnet einen Ordner mit den Bauausgaben `musl`, `musl-dev`, `libzehos`, `libzehos-dev`, `sdl3`, `sdl3-dev`, `sdl2-compat` und `sdl2-compat-dev`; `--iso` und `--key` müssen zu demselben Testschlüssel gehören. Beispiel für drei TCG-Läufe auf einem virtuellen Prozessor:

```sh
ZEHOS_QEMU_SMP=1 python3 scripts/test-sdl-guest.py --iso <test.iso> --key <test-private.pem> --out <bauausgaben> --image <builder@sha256:digest> --runtime docker --accel tcg --runs 3
```

Die Probe vergleicht den Fensterinhalt zur festen Anfangszeit pixelweise mit einer erzeugten PNG-Referenz und prüft Maus, Tastatur, Schließen und Neustart. Die ISO braucht `ZehOSLinuxRun` (seit #932 Standard). VMware und echte Hardware sind damit nicht geprüft. Bei mehreren Fenstern kann `present` für ein inaktives Fenster bis SDL-K blockieren; mehrere Fokuswechsel zwischen zwei SDL-Ereignisabfragen lassen sich nicht vollständig ordnen.

Die separate Gastprobe `scripts/test-sdl3-eintr-guest.py` baut `eintr-probe.c`: Zwei Fenster werden gezeigt, dann zeichnet das Programm erneut im inaktiven Fenster. Ein zweiter Thread sendet nach 1,5 Sekunden gezielt SIGTERM an den Hauptthread. Vorher prüft sie, dass das hintere Fenster keinen Tastaturfokus hat (sonst bricht sie mit `fenster-aktiv` ab). Die Probe verlangt die Reihenfolge Present-Beginn, Signal, Present-Rückkehr, SDL-Quit und Exit 0; ein zu früh zurückkehrendes Present oder ein Hänger zählt nicht als Erfolg. Dieselben Argumente `--iso`, `--key`, `--out`, `--image`, `--runtime`, `--accel` und `--runs` wie oben gelten auch hier. Die Reihenfolge belegt den unterbrochenen Zeichenvorgang; sie liest den `EINTR`-Rückgabewert nicht direkt aus dem SDL-Treiber aus.
