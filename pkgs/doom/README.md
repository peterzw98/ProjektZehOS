# Doom nativ (N5-E)

Native Fassung von Doom (`doom` 2.0.0-r1, `runtime=linux-x64-v1`, `entry=usr/bin/doom`, Name „Doom“, `memory-mib=48`). Gleiche `id` wie das Wasm-Paket im Katalog v1 (1.1.0); die Kataloge sind getrennt.
doomgeneric (Commit `e257a09`, wie `experiments/Wasm.DoomProbe/build.py`) mit der Plattformschicht `doomgeneric_native.c` auf `libzehos` (`/dev/zehos`) statt `zehos_v1`;
Bedienung (Tasten, Zeigerfang, Esc/Rückschritt) unverändert. `libzehos.c` ist in das Programm eingebunden; zur Laufzeit wird nur musl dynamisch geladen (`depends musl`).
Die Freedoom-WAD (0.13.0) kommt als Quellarchiv in den Bau und liegt im Paket unter `/usr/share/doom/freedoom1.wad`; die Lizenztexte (doomgeneric GPL-2.0-or-later, Freedoom BSD) unter `/usr/share/licenses/doom/`.
`memory-mib=48` ist aus der gemessenen Wasm-Zahl (rund 30 MiB je Start) plus 50 % geschätzt, nicht nativ gemessen. Das Paket ist rund 29 MB groß (die WAD).
Die Plattformschicht selbst schreibt keine Speicherstände und keine Konfiguration (`I_Quit` wird umgeleitet, keine Exitfunktionen). Das Doom-Menü (Speichern) kann dagegen über die Engine in den Arbeitsordner schreiben; das Verhalten im Gast ist nicht geprüft.

Bildzeit: Die Plattformschicht schreibt je 60-s-Fenster eine Zeile `Bildzeit n=.. min=.. median=.. p95=.. max=.. ms pausen=0` auf stdout (im Kernel seriell); `pausen` ist fest 0. Ob sie im Gast ankommt, ist nicht geprüft.

Quellen sind Kopien (`scripts/tests/test_doom_pkg.py` prüft Gleichheit mit `experiments/Wasm.DoomProbe/platform/doomgeneric_native.c` und `pkgs/libzehos` sowie die Quellliste gegen `build.py`).
Bauen wie in `pkgs/README.md` (Builder-Image, Digest in `package.toml` eintragen, zweimal bauen und vergleichen; beide Quellen werden vor dem Bau geladen und per SHA-256 geprüft); Gastprobe:

```sh
python3 scripts/test-doom-native-guest.py --iso <iso> --key <private.pem> --build <ordner mit doom/ und musl/> --accel kvm
```
