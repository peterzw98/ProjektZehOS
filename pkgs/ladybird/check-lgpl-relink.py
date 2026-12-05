#!/usr/bin/env python3
"""Reproduziert die Ladybird-Linkschritte mit Ersatzarchiven aus FFmpeg, libidn2 und libunistring."""

import argparse
from pathlib import Path
import re
import shlex
import shutil
import subprocess


TARGETS = (
    "AudioServer", "Compositor", "Hub", "ImageDecoder", "MediaServer", "RequestServer",
    "SystemProbe", "VideoDecoderServer", "WebContent", "WebDriver", "WebRTCClient", "js",
)
LIBRARIES = {
    "ffmpeg": re.compile(r"lib(?:avcodec|avdevice|avfilter|avformat|avutil|swresample|swscale)-ladybird\.a"),
    "libidn2": re.compile(r"libidn2\.a"),
    "libunistring": re.compile(r"libunistring\.a"),
}


def link_command(build: Path, target: str) -> list[str]:
    lines = subprocess.check_output(["ninja", "-C", str(build), "-t", "commands", f"bin/{target}"], text=True).splitlines()
    command = shlex.split(lines[-1])
    if command[:2] != [":", "&&"] or command[-2:] != ["&&", ":"] or "-o" not in command:
        raise ValueError(f"{target}: unerwartete Ninja-Linkzeile")
    return [word for word in command[2:-2] if not word.startswith("-Wl,--dependency-file=")]


def make_replacement(source: Path, replacements: Path) -> tuple[Path, str]:
    marker = f"zehos_relink_{source.stem.replace('-', '_')}"
    archive = replacements / source.name
    member = replacements / f"{marker}.o"
    shutil.copyfile(source, archive)
    subprocess.run(["cc", "-x", "c", "-c", "-o", str(member), "-"],
                   input=f"void {marker}(void) {{}}\n", text=True, check=True)
    subprocess.run(["ar", "r", str(archive), str(member)], check=True)
    return archive, marker


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path)
    parser.add_argument("output", type=Path, help="Neues Verzeichnis für Relink-Testdateien")
    args = parser.parse_args()
    build = args.build.resolve()
    output = args.output.resolve()
    output.mkdir()
    vcpkg = build / "vcpkg_installed/x64-linux"
    replacements = {}
    seen = set()
    # Das Fenster-Frontend entsteht nur mit N6_WITH_ZEHOS_FRONTEND=1 und linkt dieselben LGPL-Archive mit.
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8")
    frontend = ("ladybird-zehos",) if re.search(r"^ENABLE_ZEHOS_FRONTEND:[A-Z]+=ON$", cache, re.M) else ()
    for target in TARGETS + frontend:
        command = link_command(build, target)
        used = set()
        markers = set()
        for index, value in enumerate(command):
            candidate = (build / value).resolve()
            if not candidate.is_relative_to(vcpkg):
                continue
            group = next((name for name, pattern in LIBRARIES.items() if pattern.fullmatch(candidate.name)), None)
            if group is None:
                continue
            if candidate not in replacements:
                replacements[candidate] = make_replacement(candidate, output)
            archive, marker = replacements[candidate]
            command[index] = str(archive)
            markers.add(marker)
            used.add(group)
        if not markers:
            continue
        elf = output / target
        command[command.index("-o") + 1] = str(elf)
        # --undefined statt --require-defined: gold kennt nur --undefined; ob der Marker definiert ist, prüft nm unten.
        command[1:1] = [f"-Wl,--undefined={name}" for name in sorted(markers)]
        subprocess.run(command, cwd=build, check=True)
        symbols = subprocess.check_output(["nm", "--defined-only", str(elf)], text=True)
        found = {line.split()[-1] for line in symbols.splitlines() if line}
        if not markers.issubset(found):
            raise RuntimeError(f"{target}: Ersatzarchive im ELF nicht nachgewiesen")
        print(f"{target}: relink und Symbole geprüft ({', '.join(sorted(used))})", flush=True)
        seen.update(used)
    if seen != set(LIBRARIES):
        raise RuntimeError(f"Statische LGPL-Gruppen fehlen im Linkgraph: {sorted(set(LIBRARIES) - seen)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
