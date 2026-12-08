#!/usr/bin/env python3
"""Erstellt aus dem N6-Bau ein signiertes, lokales Format-2-Testrepo."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

import package2


ROOT = Path(__file__).resolve().parents[1]
APP = "usr/lib/ladybird"
PROGRAMS = (
    "AudioServer", "Compositor", "Hub", "ImageDecoder", "MediaServer", "RequestServer",
    "SystemProbe", "VideoDecoderServer", "WebContent", "WebDriver", "WebRTCClient", "js",
)
LADYBIRD_VERSION = "0.0.0"
# N6-H2 (Entscheidung Lead 3.12., im Gast mit 450 MiB RAM 3/3): vorsichtige Obergrenze 300 MiB Frame-Verbrauch x 1,5. Die 300 MiB sind ungepaart
# (Startwert 1920 minus frei nachher 1620 im Dauerlauf, driftanfaellig); der groesste gepaart gemessene Wert ist 276 MiB (gaebe 414).
# Die PSS-Spitze (168 MiB) enthaelt Seitentabellen, Kernelstacks und Puffer nicht und taugt allein nicht. Der Kernel wertet
# memory-mib bei nativen Paketen derzeit nicht aus; Messung in docs/superpowers/plans/2026-12-02-ladybird-n6-h2-kennzahlen.md.
# N7-B Paket 3c (Lead 6.12.): Manifest-Wert 1536: Cosmos nutzte bis #995 nur den groessten Speicherblock (VM 4096 MiB = 2048 nutzbar, ~1994 frei);
# mit 2048 kaeme die Warnung #966 immer.
MEMORY_MIB = 1536
LADYBIRD_COMMIT = "6fba5b78a1043fe93b3451204e04dcc0e3bd983a"  # pkgs/ladybird/README.md, Quelle und Patches
# N7-B2b: deutsche Fehlerseiten; ui-zehos-6-seiten.patch waehlt sie in GeneratedPagesLoader.cpp nach Fehlerart.
# Seiten und Bild der K5-Bildprobe; css.html lädt die Schriften aus fonts/, img.html das Bild probe.png.
IMAGE_PAGES = ("css.html", "js.html", "img.html", "probe.png", "link.html", "fs.html")
ERROR_PAGES = ("fehler-ungueltig.html", "fehler-zertifikat.html", "fehler-nicht-erreichbar.html")
RUNTIME_PACKAGES = ("musl", "libcxx", "openssl", "libcurl", "ca-certificates")


def ladybird_programs(work: Path) -> dict[str, Path]:
    return {f"{APP}/bin/{name}": work / "build/bin" / name for name in PROGRAMS}


def strip_programs(programs: dict[str, Path], output: Path, debug: Path | None) -> dict[str, Path]:
    """Strippt Kopien der ELF-Programme (--strip-unneeded); Debuginfo landet in <debug>/<Name>.debug, nicht im Paket.

    Die Bauausgabe bleibt unveraendert. Jede Kopie traegt eine .gnu_debuglink-Verknuepfung, sofern debug gesetzt ist.
    """
    output.mkdir(parents=True, exist_ok=True)
    result = {}
    for destination, source in programs.items():
        copy = output / Path(destination).name
        if debug is not None:
            debug.mkdir(parents=True, exist_ok=True)
            subprocess.run(["objcopy", "--only-keep-debug", str(source), str(debug / f"{copy.name}.debug")], check=True)
        subprocess.run(["strip", "--strip-unneeded", "-o", str(copy), str(source)], check=True)
        if debug is not None:
            subprocess.run(["objcopy", f"--add-gnu-debuglink={debug / f'{copy.name}.debug'}", str(copy)], check=True)
        result[destination] = copy
    return result


MAX_FILE = 100 * 1024 * 1024  # GitHub weist Dateien ab 100 MiB im Git zurueck


def check_size_limit(files: dict[str, Path]) -> None:
    """Meldet Groesse und SHA-256 jeder Datei ab 50 MiB und bricht bei Dateien ab 100 MiB ab."""
    too_big = []
    for destination, source in files.items():
        size = source.stat().st_size
        if size >= 50 * 1024 * 1024:
            digest = hashlib.sha256(source.read_bytes()).hexdigest()
            print(f"{destination}: {size} B ({size / 1048576:.1f} MiB) sha256={digest}", file=sys.stderr)
        if size >= MAX_FILE:
            too_big.append(destination)
    if too_big:
        raise SystemExit(f"Datei(en) ab 100 MiB: {', '.join(too_big)}")


def files_below(source: Path, destination: str) -> dict[str, Path]:
    if not source.is_dir():
        raise ValueError(f"Quellverzeichnis fehlt: {source}")
    return {
        (Path(destination) / path.relative_to(source)).as_posix(): path
        for path in sorted(source.rglob("*")) if path.is_file()
    }


def zehos_pages(pages: Path, temporary: Path) -> dict[str, Path]:
    """Fehlerseiten als templates/zehos-*.html, start.html als about:newtab mit eingesetztem Ladybird-Commit."""
    lagom = f"{APP}/share/Lagom/ladybird"
    result = {f"{lagom}/templates/zehos-{name}": pages / name for name in ERROR_PAGES}
    text = (pages / "start.html").read_text(encoding="utf-8")
    if "@LADYBIRD_COMMIT@" not in text:
        raise ValueError("start.html ohne @LADYBIRD_COMMIT@")
    newtab = temporary / "newtab.html"
    newtab.write_text(text.replace("@LADYBIRD_COMMIT@", LADYBIRD_COMMIT[:8]), encoding="utf-8", newline="")
    result[f"{lagom}/about-pages/newtab.html"] = newtab
    # N7-B Paket 3: eigene Einstellungsseite, als about:einstellungen vom Frontend (ApplicationWebUI) beantwortet.
    result[f"{lagom}/about-pages/einstellungen.html"] = pages / "einstellungen.html"
    # ui-zehos-13: about:absturz, vom Frontend nach einem WebContent-Absturz geladen.
    result[f"{lagom}/about-pages/absturz.html"] = pages / "absturz.html"
    # ui-zehos-14: deutscher Verlauf; ersetzt Ladybirds history.html, die Gegenseite ist das Frontend (ChromeHistoryPage.h).
    result[f"{lagom}/about-pages/history.html"] = pages / "verlauf.html"
    # ui-zehos-16: about:suche, Suchfeld von "Neuer Tab" mit der eingestellten Suchmaschine (Frontend baut das Ziel).
    result[f"{lagom}/about-pages/suche.html"] = pages / "suche.html"
    return result


def manifest(directory: Path, package: str, version: str, license_id: str, extra: dict,
             links: dict[str, str] | None = None, *, release: int = 1) -> Path:
    fields = {
        "id": package, "version": version, "release": release,
        "runtime": "linux-x64-v1", "license": license_id, **extra,
    }
    spec = directory / f"{package}.toml"
    contents = "".join(f"{key} = {json.dumps(value)}\n" for key, value in fields.items())
    if links:
        contents += "\n[link]\n"
        contents += "".join(f"{json.dumps(path)} = {json.dumps(target)}\n" for path, target in links.items())
    spec.write_text(contents, encoding="utf-8")
    return spec


def add_package(key: Path, repo: Path, spec: Path, files: dict[str, Path]) -> None:
    if not files:
        raise ValueError(f"Keine Dateien für {spec.stem}")
    sizes = {name: path.stat().st_size for name, path in files.items()}
    biggest = max(sizes, key=sizes.get)
    print(f"{spec.stem}: {len(sizes)} Dateien, {sum(sizes.values())} Byte, größte {biggest} ({sizes[biggest]} Byte)",
          flush=True)
    subprocess.run(
        [sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key),
         "--repo", str(repo), "--spec", str(spec), *(f"{source}={dest}" for dest, source in sorted(files.items()))],
        check=True,
    )


def package_set(work: Path, dejavu: Path, temporary: Path, *, with_frontend: bool = False,
                input_fixture: bool = False, navigation_fixture: bool = False,
                strip: bool = False, debug: Path | None = None, jit: bool = False):
    cache = work / "build/CMakeCache.txt"
    built_with_jit = cache.is_file() and "ENABLE_JS_JIT:BOOL=ON" in cache.read_text(encoding="utf-8").splitlines()
    if jit != built_with_jit:
        raise ValueError("Ein Bau mit ENABLE_JS_JIT=ON braucht --jit und umgekehrt.")
    mode = work / "build/zehos-js-jit-mode"
    if (jit or mode.exists()) and (
        not mode.is_file() or mode.read_text(encoding="utf-8").strip() != ("ON" if jit else "OFF")
    ):
        raise ValueError("Für diesen JIT-Modus fehlt ein erfolgreich abgeschlossener Bau.")
    source = work / "source"
    share = work / "build/vcpkg_installed/x64-linux/share"
    programs = ladybird_programs(work)
    dependencies = ["ladybird-libs>=0.0.0-r1", "icu-data>=78.3.0-r1", "fonts-dejavu>=2.37.0-r1",
                    "musl>=1.2.6-r3", "libcxx>=15.2.0-r5", "libcurl>=8.23.0-r1",
                    "openssl>=3.5.9-r2", "ca-certificates>=2026.10.20-r1"]
    entry = f"{APP}/bin/Hub"
    links = {}
    if with_frontend:
        entry = f"{APP}/bin/ladybird-zehos"
        programs[entry] = work / "build/bin/ladybird-zehos"
        dependencies.append("libzehos>=1.1.0-r1")
        links["usr/bin/ladybird"] = "../lib/ladybird/bin/ladybird-zehos"
    if strip:
        programs = strip_programs(programs, temporary / "stripped", debug)
    app_spec = manifest(temporary, "ladybird", LADYBIRD_VERSION, "BSD-2-Clause", {
        "entry": entry, "capability": ["net", "files"], "memory-mib": MEMORY_MIB, "exec": list(programs), "depends": dependencies,
        **({"name": "Ladybird"} if with_frontend else {}),
    }, links, release=2 if jit else 1)
    yield app_spec, {**programs, "usr/share/licenses/ladybird/LICENSE": source / "LICENSE"}

    lib_spec = manifest(temporary, "ladybird-libs", LADYBIRD_VERSION, "BSD-2-Clause", {})
    licenses = {
        f"usr/share/licenses/ladybird-libs/{path.parent.name}/copyright": path
        for path in sorted(share.glob("*/copyright"))
    }
    resources = files_below(source / "Base/res", f"{APP}/share/Lagom")
    resources.update(zehos_pages(ROOT / "pkgs/ladybird/zehos-seiten", temporary))
    if with_frontend:
        pages = ROOT / "experiments/Ladybird.Probe/pages"
        start_page = "form.html" if input_fixture else "static.html"
        resources[f"{APP}/share/Lagom/ladybird/zehos-start.html"] = pages / start_page
        # Seiten der K5-Bildprobe (N6-D): immer im Testrepo mit Fenster, damit die Fensterprobe sie per Adresszeile öffnet.
        resources[f"{APP}/share/Lagom/ladybird/static.html"] = pages / "static.html"
        for page in IMAGE_PAGES:
            resources[f"{APP}/share/Lagom/ladybird/{page}"] = pages / page
        for font in ("DejaVuSans.ttf", "DejaVuSerif.ttf", "LICENSE-DejaVu.txt"):
            resources[f"{APP}/share/Lagom/ladybird/fonts/{font}"] = pages / "fonts" / font
        if navigation_fixture:
            resources[f"{APP}/share/Lagom/ladybird/nav.html"] = pages / "nav.html"
            # Klickprobe N7-B7: zeigt, ob ein Klick in Fensterzeile 44 als Seitenzeile 0 ankommt.
            resources[f"{APP}/share/Lagom/ladybird/klick.html"] = pages / "klick.html"
    pdfjs_destination = f"{APP}/share/Lagom/ladybird/pdfjs"
    transport = resources.pop(f"{pdfjs_destination}/pdfjs-ladybird-transport.mjs")
    resources[f"{pdfjs_destination}/web/pdfjs-ladybird-transport.mjs"] = transport
    for subdir in ("build", "web"):
        resources.update(files_below(share / "pdfjs" / subdir, f"{pdfjs_destination}/{subdir}"))
    yield lib_spec, {**resources, **licenses}

    icu_spec = manifest(temporary, "icu-data", "78.3.0", "Unicode-3.0", {})
    yield icu_spec, {
        f"{APP}/share/Lagom/icu/icudt78l.dat": share / "icu/icudt78l.dat",
        "usr/share/licenses/icu-data/copyright": share / "icu/copyright",
    }

    font_spec = manifest(temporary, "fonts-dejavu", "2.37.0", "Bitstream-Vera", {})
    fonts = files_below(dejavu / "ttf", "usr/share/fonts/truetype/dejavu")
    yield font_spec, {
        **fonts,
        "etc/fonts/fonts.conf": ROOT / "pkgs/ladybird/fonts.conf",
        "usr/share/licenses/fonts-dejavu/LICENSE": dejavu / "LICENSE",
        "usr/share/licenses/fonts-dejavu/fontconfig": share / "fontconfig/copyright",
    }

    for package in RUNTIME_PACKAGES + (("libzehos",) if with_frontend else ()):
        root = work / "packages" / package
        yield root / "manifest.toml", files_below(root / "files", "")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, required=True, help="N6-Bau mit den Ausgaben der fünf Laufzeitpakete")
    parser.add_argument("--dejavu", type=Path, required=True, help="Entpacktes DejaVu-2.37-TTF-Quellarchiv")
    parser.add_argument("--key", type=Path, required=True, help="Privater Schlüssel für dieses lokale Testrepo")
    parser.add_argument("--repo", type=Path, required=True, help="Neues Verzeichnis für das signierte Testrepo")
    parser.add_argument("--strip", action="store_true", help="Programme strippen (--strip-unneeded) statt Rohausgabe zu paketieren")
    parser.add_argument("--debug-dir", type=Path, help="Mit --strip: Ordner ausserhalb des Pakets fuer die .debug-Dateien")
    parser.add_argument("--with-frontend", action="store_true", help="ZehOS-Fenster, Menüeintrag und lokale Teststartseite")
    parser.add_argument("--jit", action="store_true", help="Bau mit JIT als Ladybird 0.0.0-r2 im isolierten Testrepo")
    fixture = parser.add_mutually_exclusive_group()
    fixture.add_argument("--input-fixture", action="store_true", help="Formular als Startseite für die Eingabeprobe")
    fixture.add_argument("--navigation-fixture", action="store_true", help="Zweite lokale Seite für die Navigationsprobe")
    fixture.add_argument("--full-fixture", action="store_true", help="Formular und Navigationsseiten für die E1–E4-Gesamtprobe")
    args = parser.parse_args()
    if (args.input_fixture or args.navigation_fixture or args.full_fixture) and not args.with_frontend:
        parser.error("Die gewählte Gastprobe setzt --with-frontend voraus")
    if args.debug_dir and not args.strip:
        parser.error("--debug-dir setzt --strip voraus")
    if args.repo.exists():
        parser.error("--repo muss ein neues Verzeichnis sein")
    args.repo.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".ladybird-testrepo-", dir=args.repo.parent) as scratch:
        temporary = Path(scratch)
        repo = temporary / "repo"
        repo.mkdir()
        for spec, files in package_set(args.work, args.dejavu, temporary, with_frontend=args.with_frontend,
                                       input_fixture=args.input_fixture or args.full_fixture,
                                       navigation_fixture=args.navigation_fixture or args.full_fixture,
                                       strip=args.strip, debug=args.debug_dir, jit=args.jit):
            if args.strip:
                check_size_limit(files)
            add_package(args.key, repo, spec, files)
        subprocess.run(
            [sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(args.key),
             "--repo", str(repo), "--generation", "1"],
            check=True,
        )
        package2.rename_no_replace(repo, args.repo)
    return 0


if __name__ == "__main__":
    sys.exit(main())
