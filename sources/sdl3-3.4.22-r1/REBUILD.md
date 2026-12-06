# SDL3 (sdl3, sdl3-dev, sdl2-compat, sdl2-compat-dev) mit geaenderter libzehos neu bauen

libzehos steht ab 1.0.0-r2 unter LGPL-2.1-or-later. libSDL3.so.0.4.22 linkt dynamisch gegen `libzehos.so.1`; wer libzehos aendert,
ersetzt nur die Bibliothek. `libSDL3.a` aus sdl3-dev enthaelt SDL ohne libzehos und wird mit `-lzehos` gelinkt, laesst sich also
ebenfalls mit einer eigenen libzehos neu linken. Dieser Ordner enthaelt dafuer die Quellarchive (`quellen/`), alle sieben Rezepte
samt Patches (`rezept/pkgs-453d38dd6.tar.gz`) und die Bauwerkzeuge samt Builder-Containerfile (`rezept/zehos-werkzeuge-453d38dd6.tar.gz`).
Der Quellcode von SDL3, sdl2-compat, musl und der Rezepte liegt in Quellform bei, nicht als Objektdateien.

Bau-Kopf: ZehOS `453d38dd69d6cad5bc49b7c70c4b241b9959e3c1` (https://github.com/peterzw98/ProjektZehOS).

## Plattform und Werkzeuge

- Linux x86_64 mit podman oder docker (`--runtime docker`). Netz braucht nur der Bau des Builder-Images (Schritt 1) und das Laden der
  Quellarchive durch `build-native-package.py` (Schritt 3); das Bauen im Container laeuft mit `--network=none`.
- Der gelieferte Bau lief im lokalen Image `localhost/zehos-native-builder` mit dem Digest
  `sha256:4f5a0b847b44e0f6c76c39c8250e99fd35c96618aa53a6282482f2513f334c49` (Image-ID, gebaut mit `docker build` ohne buildx).
  Dieses Image ist **nicht veroeffentlicht**; Schritt 1 baut es aus dem Containerfile nach. Der Digest eines Neubaus kann abweichen.
  Zwei Bauten desselben Rezepts mit demselben Image lieferten bytegleiche Pakete; bei einem anderen Image ist das nicht zugesichert.

## Schritte

Alle Befehle aus diesem Ordner; `zehos-453d38dd6` entsteht beim Auspacken.

1. Archive auspacken, Builder bauen (mit Netz), Digest festhalten und in die Rezepte eintragen (die Rezepte tragen den Platzhalter aus Nullen):

   ```sh
   tar -xzf rezept/zehos-werkzeuge-453d38dd6.tar.gz && tar -xzf rezept/pkgs-453d38dd6.tar.gz
   cd zehos-453d38dd6
   podman build -t localhost/zehos-native-builder deploy/native-builder     # docker: docker build -f deploy/native-builder/Containerfile -t localhost/zehos-native-builder deploy/native-builder
   image=localhost/zehos-native-builder@$(podman image inspect --format '{{.Digest}}' localhost/zehos-native-builder)   # docker: --format '{{.Id}}'
   sed -i "s|^image = .*|image = \"$image\"|" pkgs/*/package.toml
   ```

2. libzehos aendern: `zehos.h` und `libzehos.c` in `pkgs/libzehos` bearbeiten. Dieselben beiden Dateien liegen in `pkgs/libzehos-dev`,
   `pkgs/sdl3` und `pkgs/sdl3-dev` (ein Rezept sieht nur sich selbst); die Kopien muessen gleich bleiben:

   ```sh
   for p in libzehos-dev sdl3 sdl3-dev; do cp pkgs/libzehos/zehos.h pkgs/libzehos/libzehos.c pkgs/$p/; done
   ```

3. Pakete bauen (der Bau im Container ist netzlos; die Quellarchive aus `quellen/` laedt das Skript mit Pruefsumme von den URLs der
   `package.toml`, sie sind die unveraenderten Kopien davon). Bei docker `--runtime docker` anhaengen:

   ```sh
   for p in musl-dev libzehos libzehos-dev sdl3 sdl3-dev sdl2-compat sdl2-compat-dev; do
       python3 -I scripts/build-native-package.py pkgs/$p -o out/$p
   done
   ```

   `out/<paket>/files/` enthaelt je Paket den Dateibaum. `libzehos.so.1` mit der geaenderten Quelle liegt in `out/libzehos/files/usr/lib/`;
   `libSDL3.so.0.4.22` in `out/sdl3/files/usr/lib/` ist dagegen gelinkt und braucht zur Laufzeit genau diese `libzehos.so.1`
   (`NEEDED libzehos.so.1`, der Bau prueft das).

4. Nur die Bibliothek austauschen: die neue `libzehos.so.1` an die Stelle der installierten legen (im Gast `/usr/lib/libzehos.so.1`) (oder das eigene Paket libzehos
   installieren); libSDL3 muss dafuer nicht neu gebaut werden, solange die sieben `zehos_*`-Funktionen ihre Signaturen behalten.
   Ein eigenes Repo und ein passender Kernel: `scripts/build-package.py keygen <ordner>` erzeugt einen Schluessel; `scripts/package2.py`
   (`package`, `catalog`) baut daraus ein Format-2-Repo (`--help`, `PACKAGE_FORMAT.md` im Werkzeugarchiv); ein Kernel mit
   `ZehOSLinuxRun=true ZehOSWasm=true ZehOSPackageKeyPath=<eigener public.b64>` nimmt es an (`pkg source`, `pkg native update`).

5. `libSDL3.a` mit einer eigenen libzehos neu linken: libzehos als statische PIC-Bibliothek bauen (`out/libzehos-dev/files/usr/lib/libzehos.a`
   aus Schritt 3) und das Anwendungsprogramm so linken, dass sie nach `-lSDL3` steht:

   ```sh
   gcc -o app app.o -L/pfad/zu/sdl3-dev/usr/lib -L/pfad/zu/eigener/libzehos -lSDL3 -lzehos
   ```

   Ein bereits gelinktes Programm baut man aus seinen Objektdateien mit dem geaenderten `libzehos.a` neu.
   Wer libSDL3.so selbst neu bauen will: Schritt 3 mit den Kopien aus Schritt 2 (das Rezept `pkgs/sdl3/build.sh` baut libzehos aus den
   Kopien im Rezept und linkt libSDL3 dagegen).

Nicht geprueft in diesem Ordner: ein Lauf der Befehle ab Schritt 4 auf einem Gast (nur der Paketbau selbst wurde zweimal ausgefuehrt und verglichen).
