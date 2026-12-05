# Ladybird-JIT-Paket: Bau auf dem PC und Übergabe

Stand 5. Dezember 2026. Arbeitstitel für Block [#866](https://github.com/peterzw98/ProjektZehOS/issues/866).
Dieses Runbook ist für den PC-Clerk `agent-nweh-clerk` (WSL, `~/zehos-team-pc/agent-nweh-clerk`). Es baut
das Fenster-Paket mit LibJS-JIT, prüft es im Gast und legt das Testrepo auf einem Wegwerf-Branch zur Übergabe ab.
Verbindlicher Story-Kopf des Leads: `story/ladybird` @`0dea708f71cb2053fb461502c4cde50aeb00d7d8`
(Stand 5. Dezember 2026). Das Runbook rechnet mit `$HEAD`.

## Ergebnis

- signiertes lokales Testrepo mit **zehn** Paketen: `ladybird 0.0.0-r2` (JIT, Fenster, gestrippt),
  `ladybird-libs`, `icu-data`, `fonts-dejavu`, `musl`, `libcxx`, `openssl`, `libcurl 8.23.0-r2`,
  `ca-certificates`, `libzehos`; Testschlüssel, nicht Produktionsschlüssel.
- Test-ISO vom selben Story-Kopf mit dem öffentlichen Testschlüssel.
- Gastbelege: Installation, Fensterstart mit `static.html`, `js`-Sortierprobe (Paketvorgabe JIT an), KVM 1 und 4;
  TCG 1 nur wenn die Zeit reicht.
- Wegwerf-Branch `transfer/lb-jit-<kopf-kurz>` mit Testrepo-Archiv und ISO; nach der Übernahme wird er gelöscht.
- Kein privater Produktionsschlüssel auf dem PC, keine Produktionssignatur.

## Eingaben und Grenzen

- Story-Kopf `$HEAD` (Lead). Rezept, Skripte und Patches kommen aus `$WORK/project` an genau diesem Kopf.
- Vorhandener A3-Arbeitsordner `$WORK` mit warmem Cache: `build/vcpkg_installed/x64-linux`,
  `vendor-bundle/.cargo`, `cache/`, `host-home/`, `source/`, `sysroot/`, `project/`.
  Der A3-Bau ist der JIT-Bau ohne Fenster; sein `build/zehos-js-jit-mode` steht auf `ON`.
- Kein Produktionsschlüssel. Der Testschlüssel wird neu erzeugt und bleibt lokal.
- Der Transfer läuft über einen Wegwerf-Branch, nicht über Discord oder eine Dateifreigabe.

## Phase 0: Bestandsaufnahme (nur lesen, dann melden)

```sh
cd ~/zehos-team-pc
ls -la ablage
find ablage -maxdepth 5 -type d -path '*/build/vcpkg_installed/x64-linux' 2>/dev/null
find ablage -maxdepth 4 -type d -name vendor-bundle 2>/dev/null
find ablage -maxdepth 4 -type f -name CMakeCache.txt 2>/dev/null
find ablage -maxdepth 3 -type f -name zehos-js-jit-mode 2>/dev/null
find ablage -maxdepth 4 -type d -name packages 2>/dev/null
podman images --format '{{.Repository}}:{{.Tag}} {{.Digest}}' | grep -i zehos
df -h ~
```

Gesucht ist der A3-Arbeitsordner mit **allen** Teilen: `source/`, `build/vcpkg_installed/x64-linux`,
`build/zehos-js-jit-mode` = `ON`, `vendor-bundle/.cargo`, `sysroot/`, `project/`, `packages/`.
Danach den gefundenen Pfad, `git -C "$WORK/project" log -1 --format=%H`, die Image-Namen und den freien Platz
an den Lead melden. **Noch nicht bauen.**

## Phase 1: Arbeitsordner auf den Story-Kopf bringen

Alle Pfade als Variablen setzen; `$WORK` ist der in Phase 0 gefundene A3-Ordner.

```sh
WORK=...                       # A3-Arbeitsordner
HEAD=0dea708f71cb2053fb461502c4cde50aeb00d7d8
test -f "$WORK/build/zehos-js-jit-mode"
test "$(cat "$WORK/build/zehos-js-jit-mode")" = ON
test -d "$WORK/build/vcpkg_installed/x64-linux"
test -d "$WORK/vendor-bundle/.cargo"
test -d "$WORK/sysroot"
test -d "$WORK/source"
test -d "$WORK/project"
test -d "$WORK/packages/musl"
test -d "$WORK/packages/musl-dev"
test -d "$WORK/packages/libcxx"
test -d "$WORK/packages/libcxx-dev"
test -d "$WORK/packages/toybox"
test -d "$WORK/packages/openssl"
test -d "$WORK/packages/libcurl"
test -d "$WORK/packages/ca-certificates"
```

Projektstand aktualisieren. Der Arbeitsordner ist ein Hilfsstand; fremde Änderungen nicht verwerfen.
Ist `project` nicht sauber, melden und anhalten.

```sh
git -C "$WORK/project" fetch origin story/ladybird
git -C "$WORK/project" status --short
git -C "$WORK/project" checkout --detach "$HEAD"
git -C "$WORK/project" log -1 --format='%H %s'
```

Quellbaum auf den unveränderten Ladybird-Stand zurücksetzen und **alle** Rezeptpatches neu anwenden.
Der Quellstand ist `6fba5b78a1043fe93b3451204e04dcc0e3bd983a`. Ist `source` ein Git-Baum mit diesem Kopf:

```sh
git -C "$WORK/source" status --short
git -C "$WORK/source" reset --hard 6fba5b78a1043fe93b3451204e04dcc0e3bd983a
git -C "$WORK/source" clean -fd          # ohne -x: Build/, vcpkg-distribution und Caches bleiben
for patch in "$WORK/project"/pkgs/ladybird/patches/*.patch; do
    git -C "$WORK/source" apply --check "$patch"
    git -C "$WORK/source" apply "$patch"
done
```

Ist `source` kein Git-Baum oder liegt der Kopf woanders, das Quellarchiv frisch entpacken; `source/Build`
(vcpkg-Verzeichnis und Caches) vorher beiseitelegen, danach zurücklegen:

```sh
cd "$WORK"
curl -L -o ladybird-6fba5b78.tar.gz \
  https://codeload.github.com/LadybirdBrowser/ladybird/tar.gz/6fba5b78a1043fe93b3451204e04dcc0e3bd983a
echo '28adad1c17dc31c0d1b7f6e95dc86e572c8863238a26f47823269498a688e4f5  ladybird-6fba5b78.tar.gz' | sha256sum -c
[ -d source/Build ] && mv source/Build source-Build
mv source source-vor-paket
tar -xzf ladybird-6fba5b78.tar.gz
mv ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a source
[ -d source-Build ] && mv source-Build source/Build
for patch in "$WORK/project"/pkgs/ladybird/patches/*.patch; do
    git -C "$WORK/source" apply --check "$patch"
    git -C "$WORK/source" apply "$patch"
done
```

Danach im Quellbaum prüfen: `git status --short` zeigt genau die Patchänderungen (nur im Git-Baum möglich).

## Phase 2: libcurl 8.23.0-r2 und Sysroot

Der Story-Kopf enthält #821 (libcurl mit mbedTLS 3.6.8, `libcurl 8.23.0-r2`). Der A3-Sysroot ist älter und
enthält noch libcurl r1. Deshalb libcurl neu bauen, die übrigen Sysroot-Pakete prüfen und den Sysroot neu
zusammensetzen.

```sh
cd "$WORK/project"
mkdir -p "$WORK/packages-neu"
test ! -e "$WORK/packages-neu/libcurl" || { echo 'Ausgabe existiert'; exit 1; }
python3 scripts/build-native-package.py pkgs/libcurl -o "$WORK/packages-neu/libcurl"
```

Der Bau braucht das lokale Basisimage aus `pkgs/libcurl/package.toml`
(`localhost/zehos-native-builder@sha256:82a05d23…`) und Netz für die beiden geprüften Quellarchive.
Fehlt das Image, mit `deploy/native-builder` und dem Digest aus dem Rezept bauen; weicht der lokale Digest ab,
Rezeptkopie mit lokalem Digest verwenden und den Digest an den Lead melden (keine Rezeptänderung im Story-Baum).

`musl-dev`, `libcxx-dev`, `toybox`, `libzehos` und `libzehos-dev` liegen aus dem N6-Fensterbau vor.
Fehlen sie, nachbauen:

```sh
for p in musl-dev libcxx-dev toybox libzehos libzehos-dev; do
    test -d "$WORK/packages/$p/files" && continue
    python3 scripts/build-native-package.py "pkgs/$p" -o "$WORK/packages-neu/$p"
done
```

Alte libcurl-Ausgabe beiseitelegen, neue übernehmen:

```sh
if [ -e "$WORK/packages/libcurl" ]; then
    mv "$WORK/packages/libcurl" "$WORK/packages/libcurl-r1-$(date +%Y%m%d%H%M)"
fi
mv "$WORK/packages-neu/libcurl" "$WORK/packages/libcurl"
for p in musl-dev libcxx-dev toybox libzehos libzehos-dev; do
    [ -e "$WORK/packages-neu/$p" ] && mv "$WORK/packages-neu/$p" "$WORK/packages/$p"
done
grep -E '^(id|version|release|depends)' "$WORK/packages/libcurl/manifest.toml"
```

Sysroot neu bauen (nicht den alten überschreiben):

```sh
test ! -e "$WORK/sysroot-neu"
python3 scripts/assemble-sysroot.py -o "$WORK/sysroot-neu" \
    "$WORK/packages/musl" "$WORK/packages/musl-dev" \
    "$WORK/packages/libcxx" "$WORK/packages/libcxx-dev" \
    "$WORK/packages/toybox" "$WORK/packages/libzehos" "$WORK/packages/libzehos-dev" \
    "$WORK/packages/openssl" "$WORK/packages/libcurl"
mv "$WORK/sysroot" "$WORK/sysroot-vor-paket"
mv "$WORK/sysroot-neu" "$WORK/sysroot"
readelf -d "$WORK/sysroot/usr/lib/libcurl.so.4" | grep NEEDED
```

`libcurl.so.4` darf nur `libc.musl-x86_64.so.1` als NEEDED nennen (mbedTLS ist statisch). Steht dort
`libssl.so.3` oder `libcrypto.so.3`, ist die alte r1 im Sysroot; anhalten und melden.

## Phase 3: Fenster + JIT bauen

DejaVu-Quelle und Testschlüssel bereitstellen (nur wenn nicht vorhanden):

```sh
cd "$WORK"
if [ ! -d dejavu-fonts-ttf-2.37 ]; then
    curl -L -o dejavu-fonts-ttf-2.37.tar.bz2 \
      https://github.com/dejavu-fonts/dejavu-fonts/releases/download/version_2_37/dejavu-fonts-ttf-2.37.tar.bz2
    echo 'fa9ca4d13871dd122f61258a80d01751d603b4d3ee14095d65453b4e846e17d7  dejavu-fonts-ttf-2.37.tar.bz2' | sha256sum -c
    tar -xjf dejavu-fonts-ttf-2.37.tar.bz2
fi
[ -d "$WORK/test-key" ] || python3 "$WORK/project/scripts/build-package.py" keygen "$WORK/test-key"
```

Der Testschlüssel bleibt in `$WORK/test-key`; `private.pem` niemals in den Transferbranch oder in einen Commit.

Bild prüfen. Der A3-Bau hat `localhost/zehos-ladybird-builder`; sonst aus `pkgs/ladybird` bauen:

```sh
podman image exists localhost/zehos-ladybird-builder || \
podman build --pull=never --build-arg "ZEHOS_BUILDER_IMAGE=localhost/zehos-native-builder@sha256:82a05d23dad14d9fbd8d9b8a805a372053b14598b12b24586f872dbaf10bc353" \
    -t localhost/zehos-ladybird-builder pkgs/ladybird
```

Bauen. Der Lauf ist lang; mit `run-bg.sh` starten und den Exitcode abwarten.

```sh
cd "$WORK/project"
podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
    --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$WORK:/work:rw" \
    --volume "$WORK/project/pkgs/ladybird/build-headless.sh:/build-headless.sh:ro" \
    --env N6_WITH_ZEHOS_FRONTEND=1 --env ZEHOS_JS_JIT=1 \
    --entrypoint /bin/bash localhost/zehos-ladybird-builder /build-headless.sh /work 4
test "$(cat "$WORK/build/zehos-js-jit-mode")" = ON
grep -E 'ENABLE_JS_JIT:BOOL=ON|ENABLE_ZEHOS_FRONTEND:BOOL=ON' "$WORK/build/CMakeCache.txt"
ls -l "$WORK/build/bin/ladybird-zehos" "$WORK/build/bin/WebContent" "$WORK/build/bin/js"
```

Der Build bricht selbst ab, wenn die RequestServer-Linkzeile nicht die gemeinsame Sysroot-libcurl nennt oder
Gold/ICF/`--gc-sections` auf der WebContent-Linkzeile fehlen.

## Phase 4: Testrepo und Test-ISO

```sh
cd "$WORK/project"
test ! -e "$WORK/repo-jit-frontend"
python3 scripts/build-ladybird-test-repo.py \
    --work "$WORK" --dejavu "$WORK/dejavu-fonts-ttf-2.37" \
    --key "$WORK/test-key/private.pem" --repo "$WORK/repo-jit-frontend" \
    --with-frontend --jit --strip --debug-dir "$WORK/debug"
```

Ausgabe prüfen: zehn Pakete, `ladybird 0.0.0-r2`, `libcurl 8.23.0-r2`, `WebContent` unter 100 MiB,
Debugdateien außerhalb des Repos, `catalog2`/`catalog2.sig` vorhanden.

Test-ISO vom selben Kopf. Cosmos ist auf dem PC nicht global installiert: `~/cosmos-build` auf `$HEAD`
bringen, `scripts/build-cosmos.sh` ausführen; den Wrapper `~/cosmospc.sh` danach wie `cosmos` verwenden.

```sh
cd "$WORK/project"
COSMOS=$HOME/cosmospc.sh
test -x "$COSMOS"
rm -rf bin obj output-x64
ZehOSWasm=true ZehOSLinuxRun=true ZehOSPackageKeyPath="$WORK/test-key/public.b64" \
    "$COSMOS" build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release
cp ProjektZeh/output-x64/ProjektZeh.iso "$WORK/ProjektZeh-$HEAD.iso"
sha256sum "$WORK/ProjektZeh-$HEAD.iso"
```

## Phase 5: Gastproben

Fenstertest P3 (Story-Kopf hat Tabs, Lesezeichen und Downloads). Linux-Referenz derselben Seite mit
demselben Bau erzeugen:

```sh
podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
    --tmpfs /tmp:rw,exec --volume "$WORK:/work:rw" --workdir /work/source \
    --env HOME=/work/host-home --env LADYBIRD_SOURCE_DIR=/work/source \
    --entrypoint /work/build/bin/Hub localhost/zehos-ladybird-builder \
    --headless=screenshot --disable-sandbox --window-width=798 --window-height=519 \
    --screenshot-path=/work/referenz-static.png \
    file:///work/project/experiments/Ladybird.Probe/pages/static.html
```

Dann je eine frische Probe. Jede Probe bekommt ein neues Arbeitsverzeichnis.

```sh
cd "$WORK/project"
ZEHOS_QEMU_SMP=1 python3 scripts/test-ladybird-window-guest.py \
    --iso "$WORK/ProjektZeh-$HEAD.iso" --repo "$WORK/repo-jit-frontend" \
    --reference "$WORK/referenz-static.png" --chrome P3 --page static --runs 1 \
    --work "$WORK/run-fenster-smp1" --accel kvm
ZEHOS_QEMU_SMP=4 python3 scripts/test-ladybird-window-guest.py \
    --iso "$WORK/ProjektZeh-$HEAD.iso" --repo "$WORK/repo-jit-frontend" \
    --reference "$WORK/referenz-static.png" --chrome P3 --page static --runs 1 \
    --work "$WORK/run-fenster-smp4" --accel kvm
```

`js` aus dem Paket (Sortierprobe, REPL, Exit 0; das Paket hat JIT als Vorgabe):

```sh
ZEHOS_QEMU_SMP=1 python3 scripts/test-linux-js.py --from-package --accel kvm \
    "$WORK/ProjektZeh-$HEAD.iso" "$WORK/repo-jit-frontend" "$WORK/run-js-smp1" 1
ZEHOS_QEMU_SMP=4 python3 scripts/test-linux-js.py --from-package --accel kvm \
    "$WORK/ProjektZeh-$HEAD.iso" "$WORK/repo-jit-frontend" "$WORK/run-js-smp4" 4
```

Wenn die Zeit reicht, TCG 1 für `js`; TCG für das Fenster nur, wenn der Lead es verlangt.

Das Paket-Skript `test-ladybird-package-guest.py` **nicht** auf diesem Repo starten: Es erwartet die neun
Pakete ohne `libzehos` und prüft die Paketmenge exakt. Installation und Abhängigkeitskette prüft der
Fenstertest (zehn Pakete), die `js`-Probe ebenfalls zehn. Die Entfernung bleibt in diesem Lauf offen und
gehört als Grenze in den Bericht.

## Phase 6: Übergabe über einen Wegwerf-Branch

Zuerst Testrepo und ISO archivieren, dann den Branch im ZehOS-Klon des Clerks anlegen. Keine Schlüssel,
keine Debugdateien und keine Buildbäume in den Branch.

```sh
cd "$WORK"
tar -czf "repo-jit-frontend-${HEAD:0:9}.tar.gz" repo-jit-frontend
sha256sum "repo-jit-frontend-${HEAD:0:9}.tar.gz" "ProjektZeh-$HEAD.iso" > "transfer-${HEAD:0:9}.sha256"
mkdir -p "transfer-${HEAD:0:9}"
split -b 90M -d -a 2 "repo-jit-frontend-${HEAD:0:9}.tar.gz" "transfer-${HEAD:0:9}/repo.tar.gz.part-"
cp "ProjektZeh-$HEAD.iso" "transfer-${HEAD:0:9}/"
cp "transfer-${HEAD:0:9}.sha256" "transfer-${HEAD:0:9}/"
(cd "transfer-${HEAD:0:9}" && sha256sum repo.tar.gz.part-* "ProjektZeh-$HEAD.iso" > SHA256SUMS)
ls -lh "transfer-${HEAD:0:9}"
```

Im Klon (nicht im Arbeitsordner des Baus) den Wegwerf-Branch ohne Vorgeschichte anlegen und pushen:

```sh
cd ~/zehos-team-pc/agent-nweh-clerk/ProjektZehOS    # Klon des Clerks
git fetch origin
BRANCH="transfer/lb-jit-${HEAD:0:9}"
DIR="transfer-lb-jit-${HEAD:0:9}"
git switch --orphan "$BRANCH"
git rm -rf --cached . >/dev/null 2>&1 || true
rm -rf "$DIR"
mkdir -p "$DIR"
cp -a "$WORK/transfer-${HEAD:0:9}/." "$DIR/"
git add "$DIR"
git -c user.name=agent-nweh-clerk -c user.email=clerk@zehos.invalid commit -m "Transfer Ladybird-JIT-Testrepo $HEAD"
git push origin "HEAD:refs/heads/$BRANCH"
git rev-parse HEAD
```

Keine Datei darf 100 MiB erreichen; die Teile liegen bei 90 MiB, die ISO bei etwa 25–40 MB. Meldet GitHub
eine zu große Datei, die betroffene Datei weiter teilen (60 MiB) und den Branch neu aufbauen, nicht die
Historie des Hauptbranches anfassen. Danach dem Lead melden: Branchname, Commit, Teileliste, SHA-256 des
Gesamtarchivs und der ISO, Ergebnisse der Gastproben mit Zahlen.

Der Empfänger holt den Branch, prüft die SHA-256 und löscht den Branch. Der Clerk löscht erst nach dessen
Bestätigung die lokalen Testartefakte; der A3-Arbeitsordner und die Caches bleiben bis zur Entscheidung
des Leads stehen.

## Offen / Grenzen

- Kein Produktionsschlüssel und keine Produktionssignatur auf dem PC.
- Kein Paket-Entfernen-Test für das Zehn-Paket-Repo (Skript erwartet neun).
- TCG, VMware, WHPX und echte Hardware sind nicht Teil dieses Laufs, solange der Lead sie nicht fordert.
- Der JIT bleibt Paketvorgabe; `LIBJS_JIT=off` schaltet zur Laufzeit ab. Sicherheitsgrenzen: N7-A5.
