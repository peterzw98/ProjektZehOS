# Rechner nativ (N5-D)

Native Fassung des Rechners (`rechner` 2.0.0-r1, `runtime=linux-x64-v1`, `entry=usr/bin/rechner`, Name „Rechner“, `memory-mib=8`). Gleiche `id` wie das Wasm-Paket im
Katalog v1 (1.0.0); die Kataloge sind getrennt. Oberfläche und Rechenlogik sind unverändert (`calc.c`); `app_native.c` ersetzt `app.c` und nutzt `libzehos`
(`/dev/zehos`) statt `zehos_v1`. `libzehos.c` ist in das Programm eingebunden (statisch); zur Laufzeit wird nur musl dynamisch geladen (`depends musl`).
`memory-mib=8` ist geschätzt (Bild 1,6 MiB, zweimal durch `libzehos`-memfd), nicht gemessen.

Lizenz: Rechner-Code GPL-3.0-or-later; `libzehos` (eingebunden) LGPL-2.1-or-later, das Programm steht damit insgesamt unter GPL-3.0-or-later.

Quellen sind Kopien (`scripts/tests/test_rechner_pkg.py` prüft Gleichheit mit `experiments/Rechner.Wasi/src`, `tests/calc_test.c` und `pkgs/libzehos`).
Der Bau führt `calc_test.c` im Builder aus. Bauen wie in `pkgs/README.md` (Builder-Image, Digest in `package.toml` eintragen, zweimal bauen und vergleichen); Gastprobe:

```sh
python3 scripts/test-rechner-native-guest.py --iso <iso> --key <private.pem> --build <ordner mit rechner/ und musl/> --accel kvm
```

Mit `--wasm-package experiments/Rechner.Wasi/bin/package` (vorher `python3 experiments/Rechner.Wasi/build.py`) prüft dieselbe Probe das Upgrade
vom Wasm-Paket v1 auf die native Version im laufenden Desktop (N5-H): erst startet das Menü v1, nach `pkg install rechner` (wählt mit LinuxRun nativ) die native
Version, und `run --pkg rechner --wasm` öffnet weiter v1.
