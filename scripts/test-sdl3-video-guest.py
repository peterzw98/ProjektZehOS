#!/usr/bin/env python3
"""Gastprobe SDL-1 (SDL3-Plan): Videotreiber zehos, Fenster, Bild und Schliessen ueber das X.

Ein SDL3-Programm (unten, FARBE) faerbt die Fensterflaeche mit der Farbe aus argv[1] (hex RRGGBB, ohne Argument STANDARD)
und zeigt sie ueber SDL_GetWindowSurface/SDL_UpdateWindowSurface. Es wird wie test-sdl3-native-guest.py netzlos gegen ein
Sysroot aus den Bauausgaben gebaut und kommt als signiertes v2-Paket mit entry (Startmenue "SDL3 Farbe") zusammen mit musl,
libzehos und sdl3 auf eine frische Datenplatte. Im Gast:
  1. Textshell: "ld-musl --list" laedt libSDL3.so.0 und libzehos.so.1 aus den Paketen. Gegenprobe mit Argument ff0000: Ohne
     Desktopfenster (Textshell) waehlt SDL den Treiber zehos, zehos_open scheitert mit ENODEV (19), das Programm endet mit 3.
  2. Startmenue: Ausgabe "treiber zehos anzeige 1920x1200" (SDL_GetDisplayBounds), "bild 320x200" (Wunschgroesse, optional) und danach
     "bild 798x519": Der Desktop bestimmt die Groesse (Plan SetWindowSize/Ereignis 10, Desktop.OpenApplication klemmt auf
     800x560), meldet sie mit ZEHOS_EV_RESIZE, SDL legt die Surface in Inhaltsgroesse neu an (SDL-2, Patch 0002). Das
     Bildschirmfoto zeigt die Standardfarbe als Flaeche von genau 798x519, ohne Skalierung und schwarze Raender.
  3. Schliessen ueber X: SDL meldet WINDOW_CLOSE_REQUESTED und QUIT, "LINUXRUN END exit 0" hoechstens 1 s nach
     "LINUXRUN WINDOW CLOSED", kein Signal.
  4. Wiederstart aus dem Menue: wieder Bild und Schliessen wie in 2 und 3.

ISO und Argumente wie test-sdl3-native-guest.py (-p:ZehOSWasm=true -p:ZehOSLinuxRun=true, oeffentlicher Testschluessel in
-p:ZehOSPackageKeyPath). CPU-Zahl ueber ZEHOS_QEMU_SMP. Protokolle und Bildschirmfotos unter .tools/sdl3-guest/.
"""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
STANDARD = (0x2E, 0x8B, 0x57)
MIN_CONTENT = (798, 519)  # kleinster Fensterinhalt des Desktops (wie FRAME in test-rechner-native-guest.py)
CLOSE_LIMIT = 1.0  # Abnahme SDL-1: Ende innerhalb 1 s nach dem Schliessen

FARBE = r"""#include <SDL3/SDL.h>
#include <stdio.h>
#include <stdlib.h>

/* stdout geht beim Menuestart ins serielle Protokoll (LINUXRUN OUT); sofort leeren, damit die Reihenfolge stimmt. */
#define OUT(...) do { printf(__VA_ARGS__); fflush(stdout); } while (0)

int main(int argc, char **argv)
{
    Uint32 rgb = argc > 1 ? (Uint32)strtoul(argv[1], NULL, 16) & 0xFFFFFFu : 0x2E8B57u;
    OUT("sdl3-farbe start %06x\n", (unsigned)rgb);
    if (!SDL_Init(SDL_INIT_VIDEO)) {
        OUT("sdl3-farbe SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    SDL_Rect bounds = { 0, 0, 0, 0 };
    SDL_GetDisplayBounds(SDL_GetPrimaryDisplay(), &bounds);
    OUT("sdl3-farbe treiber %s anzeige %dx%d\n", SDL_GetCurrentVideoDriver(), bounds.w, bounds.h);
    SDL_Window *window = SDL_CreateWindow("SDL3 Farbe", 320, 200, 0);
    if (!window) {
        OUT("sdl3-farbe Fenster: %s\n", SDL_GetError());
        SDL_Quit();
        return 3;
    }
    bool draw = true;
    int shown_w = 0, shown_h = 0;
    for (;;) {
        SDL_Event event;
        while (SDL_PollEvent(&event)) {
            if (event.type == SDL_EVENT_WINDOW_CLOSE_REQUESTED) {
                OUT("sdl3-farbe close_requested\n");
            } else if (event.type == SDL_EVENT_QUIT) {
                OUT("sdl3-farbe quit\n");
                SDL_DestroyWindow(window);
                SDL_Quit();
                return 0;
            } else if (event.type == SDL_EVENT_WINDOW_RESIZED || event.type == SDL_EVENT_WINDOW_EXPOSED) {
                draw = true;
            }
        }
        if (draw) {
            SDL_Surface *surface = SDL_GetWindowSurface(window);
            if (!surface || !SDL_FillSurfaceRect(surface, NULL, SDL_MapSurfaceRGB(surface, rgb >> 16, (rgb >> 8) & 0xFF, rgb & 0xFF))
                || !SDL_UpdateWindowSurface(window)) {
                OUT("sdl3-farbe Bild: %s\n", SDL_GetError());
                return 4;
            }
            /* Jede neue Surface-Groesse melden: erst die Wunschgroesse, nach ZEHOS_EV_RESIZE die Inhaltsgroesse. */
            if (surface->w != shown_w || surface->h != shown_h) {
                OUT("sdl3-farbe bild %dx%d\n", surface->w, surface->h);
                shown_w = surface->w;
                shown_h = surface->h;
            }
            draw = false;
        }
        SDL_Delay(10);
    }
}
"""


def output_since(guest, mark: int) -> str:
    log = (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
    return b"".join(bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip()) for line in log.splitlines()
                    if "LINUXRUN OUT " in line).decode("ascii", errors="replace")


def serial_since(guest, mark: int) -> str:
    return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]


def wait_at(guest, text: str, timeout: float, mark: int) -> float:
    begun = time.monotonic()
    while time.monotonic() - begun < timeout:
        if text in serial_since(guest, mark):
            return time.monotonic()
        time.sleep(0.05)
    raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")


def wait_output(guest, text: str, timeout: float, mark: int) -> None:
    begun = time.monotonic()
    while time.monotonic() - begun < timeout:
        if text in output_since(guest, mark):
            return
        time.sleep(0.2)
    raise TimeoutError(f"Ausgabe {text!r} fehlt nach {timeout:.0f} s: {output_since(guest, mark)!r}")


def menu_round(guest, picture_type, name: str) -> float:
    """Start aus dem Menue, Farbe im Foto, Schliessen ueber X; Rueckgabe: Sekunden von WINDOW CLOSED bis END."""
    mark = guest.mark()
    guest.launch("SDL3 Farbe")
    guest.wait("LINUXRUN BEGIN /usr/bin/sdl3-farbe", 60, mark)
    # Die Wunschgroesse ist nur Hinweis: Kommt ZEHOS_EV_RESIZE vor dem ersten Zeichnen, erscheint "bild 320x200" nie.
    wait_output(guest, f"sdl3-farbe bild {MIN_CONTENT[0]}x{MIN_CONTENT[1]}", 60, mark)
    text = output_since(guest, mark)
    if "sdl3-farbe treiber zehos anzeige 1920x1200" not in text:
        raise RuntimeError(f"{name}: Treiber/Anzeige falsch: {text!r}")
    time.sleep(2)  # das Fenster erscheint im naechsten Durchlauf der Desktopschleife
    picture = picture_type(guest.shot(f"{name}-bild"))
    box = picture.bbox(STANDARD)
    if box is None:
        raise RuntimeError(f"{name}: Farbe {bytes(STANDARD).hex()} nicht im Foto")
    x0, y0, x1, y1 = box
    width, height = x1 - x0 + 1, y1 - y0 + 1
    # SDL zeichnet nach ZEHOS_EV_RESIZE in Inhaltsgroesse, der Desktop zeigt das Bild 1:1. Ein Rueckfall auf Skalieren
    # (320:200 in 798x499 mit schwarzen Raendern) muss hier scheitern, deshalb genaue Groesse und Farbe in allen Ecken.
    points = [((x0 + x1) // 2, (y0 + y1) // 2)] + [(x + dx, y + dy) for x, dx in ((x0, 2), (x1, -2)) for y, dy in ((y0, 2), (y1, -2))]
    if (abs(width - MIN_CONTENT[0]) > 1 or abs(height - MIN_CONTENT[1]) > 1
            or any(picture.at(x, y) != STANDARD for x, y in points)):
        raise RuntimeError(f"{name}: Flaeche {width}x{height} bei ({x0},{y0}), erwartet {MIN_CONTENT[0]}x{MIN_CONTENT[1]} einfarbig")
    guest.log(f"{name}: Flaeche {width}x{height} bei ({x0},{y0}) in {bytes(STANDARD).hex()}")

    # X der Titelleiste: 19 Punkte vor dem rechten Inhaltsrand, 20 ueber dem Inhalt (wie test-rechner-native-guest.py).
    closed = guest.mark()
    guest.qmp.click(x1 + 1 - 19, y0 - 20, *guest.size)
    t_closed = wait_at(guest, "LINUXRUN WINDOW CLOSED", 30, closed)
    t_end = wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    after = serial_since(guest, closed)
    if "LINUXRUN WINDOW SIG" in after:
        raise RuntimeError(f"{name}: Signal nach dem Schliessen")
    text = output_since(guest, closed)
    if "sdl3-farbe close_requested" not in text or "sdl3-farbe quit" not in text:
        raise RuntimeError(f"{name}: CLOSE_REQUESTED/QUIT fehlen: {text!r}")
    seconds = t_end - t_closed
    if seconds > CLOSE_LIMIT:
        raise RuntimeError(f"{name}: Ende erst {seconds:.2f} s nach dem Schliessen (Grenze {CLOSE_LIMIT} s)")
    guest.log(f"{name}: ueber X beendet, exit 0, {seconds:.2f} s")
    return seconds


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM)")
    parser.add_argument("--out", type=Path, required=True, help="Bauausgaben musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev")
    parser.add_argument("--image", required=True, help="Builder-Image (name@sha256:...)")
    parser.add_argument("--runtime", choices=("podman", "docker"), default="podman")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = sysroot_guest.load("sdl3_video_guest_tools", "test-wasm-doom-desktop.py")
    sdl0 = sysroot_guest.load("sdl3_native_guest", "test-sdl3-native-guest.py")
    picture_type = sysroot_guest.load("sdl3_rechner_guest", "test-rechner-native-guest.py").Picture
    work = ROOT / ".tools/sdl3-guest" / f"video-{uuid.uuid4().hex[:12]}"
    out, key = args.out.resolve(), args.key.resolve()
    work.mkdir(parents=True)
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / pid) for pid in sdl0.SYSROOT), "-o", str(sysroot)], check=True)
    binary = sdl0.build_probe(args.runtime, args.image, sysroot, work, "sdl3-farbe", FARBE)

    repo = work / "seed" / "repo1"
    repo.mkdir(parents=True)
    for pid in sdl0.RUNTIME:
        sysroot_guest.add(key, repo, out / pid / "manifest.toml", sysroot_guest.files_of(out / pid / "files"))
    spec = work / "sdl3-farbe.toml"
    spec.write_text('id = "sdl3-farbe"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                    'name = "SDL3 Farbe"\nentry = "usr/bin/sdl3-farbe"\nmemory-mib = 16\n'
                    'depends = ["musl>=1.2.6-r3", "sdl3>=3.4.22-r1"]\nexec = ["usr/bin/sdl3-farbe"]\n', encoding="utf-8")
    sysroot_guest.add(key, repo, spec, {"usr/bin/sdl3-farbe": binary})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)

    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 4 Pakete).", 300)
        guest.pkg("install --from /data/repo1 sdl3-farbe", "sdl3-farbe ", 600)
        listing = sysroot_guest.ran(guest, f"run --pkg {sysroot_guest.LD} --list /usr/bin/sdl3-farbe")
        for lib in ("libSDL3.so.0", "libzehos.so.1"):
            if f"{lib} => /usr/lib/{lib}" not in listing:
                raise RuntimeError(f"{lib} nicht aus dem Paket geladen: {listing!r}")
        # Gegenprobe: Argument wird gelesen, ohne Desktopfenster scheitert zehos_open mit ENODEV (19), kein Absturz.
        refused = sysroot_guest.ran(guest, "run --pkg /usr/bin/sdl3-farbe ff0000", "exit 3")
        for expected in ("sdl3-farbe start ff0000", "sdl3-farbe treiber zehos", "zehos_open: Fehler 19"):
            if expected not in refused:
                raise RuntimeError(f"Textshell-Gegenprobe: {expected!r} fehlt in {refused!r}")
        guest.desktop()
        first = menu_round(guest, picture_type, "erster-start")
        again = menu_round(guest, picture_type, "wiederstart")
        (work / "laufzeit.txt").write_text(f"== ld-musl --list\n{listing}\n== Textshell\n{refused}\n"
                                           f"== Schliessen\n{first:.2f} s, {again:.2f} s\n", encoding="utf-8")
        print(f"SDL3_VIDEO_GUEST PASS ({args.accel}, smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}, "
              f"Schliessen {first:.2f}/{again:.2f} s); Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL3_VIDEO_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
