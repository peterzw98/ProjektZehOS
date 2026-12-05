#!/usr/bin/env python3
"""Gastprobe SDL-2 (SDL3-Plan): Ereignisse des Videotreibers zehos, per QMP ausgeloest und als SDL3-Ereignisse geprueft.

Das Probeprogramm sdl3-events (unten, PROBE) oeffnet ein Fenster mit Texteingabe, fuellt es einfarbig und gibt jedes
SDL-Ereignis als Zeile "sdl3-events ..." auf stderr aus (beim Menuestart hexkodiert in "LINUXRUN OUT"). Bau und Paket wie
test-sdl3-video-guest.py (netzlos gegen ein Sysroot aus den Bauausgaben, signiertes v2-Paket mit entry "SDL3 Ereignisse").
Ablauf im Desktop, jeder Schritt mit genau erwarteter Folge der Ereignisse Taste, Text, Knopf, Rad, Groesse, Schliessen
(Zeigerbewegungen und Fensterereignisse wie FOCUS/ENTER/EXPOSED zaehlen nicht zur Folge, sie werden einzeln geprueft):
  1. erstes Bild: Groesse 798x519 (Ereignis 10 beim ersten Zeichnen), danach Bild 1:1 in Fenstergroesse;
  2. Umschalt + A, Pfeil rechts; 3. Taste ae (deutsche Belegung, Text mit Umlaut);
  4. Bewegen, Klick links, Klick rechts, Rad hoch und runter an bekannten Bildpunkten;
  5. Zeigerfang: R schaltet SDL_SetWindowRelativeMouseMode um (zehos_pointer_capture), relative PS/2-Bewegung kommt als
     xrel/yrel; R schaltet ab; R wieder an, Esc beendet den Fang im Kernel und der Treiber verlaesst den relativen Modus;
     danach wieder absolute Bewegung;
  6. Fenstergroesse ueber die rechte untere Ecke auf 958x615 ziehen; 7. Schliessen ueber X (CLOSE_REQUESTED, QUIT, exit 0).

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
COLOR = (0x57, 0x2E, 0x8B)
FRAME = (798, 519)  # Inhalt eines Paketfensters beim Start (wie test-ladybird-window-guest.py)
GROWN = (958, 615)
# Diese Ereignisse bilden die genau erwartete Folge; Bewegungen und Fensterereignisse prueft das Skript gesondert.
SEQUENCE = ("key_down", "key_up", "text", "button_down", "button_up", "wheel", "resized", "close_requested", "quit")

PROBE = r"""#include <SDL3/SDL.h>
#include <stdio.h>

/* stderr ist ungepuffert: jede Zeile erreicht das serielle Protokoll in Ereignisreihenfolge. */
#define OUT(...) fprintf(stderr, "sdl3-events " __VA_ARGS__)

int main(void)
{
    if (!SDL_Init(SDL_INIT_VIDEO)) {
        OUT("SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    SDL_Window *window = SDL_CreateWindow("SDL3 Ereignisse", 320, 200, 0);
    if (!window) {
        OUT("Fenster: %s\n", SDL_GetError());
        SDL_Quit();
        return 3;
    }
    if (!SDL_StartTextInput(window)) {
        OUT("Texteingabe: %s\n", SDL_GetError());
        return 5;
    }
    OUT("start treiber %s tastatur %d maus %d\n", SDL_GetCurrentVideoDriver(), SDL_HasKeyboard(), SDL_HasMouse());
    bool draw = true, relative = false;
    for (;;) {
        SDL_Event e;
        while (SDL_PollEvent(&e)) {
            switch (e.type) {
            case SDL_EVENT_KEY_DOWN:
            case SDL_EVENT_KEY_UP:
                OUT("%s %d %s%s\n", e.type == SDL_EVENT_KEY_DOWN ? "key_down" : "key_up", (int)e.key.scancode,
                    SDL_GetScancodeName(e.key.scancode), e.key.repeat ? " repeat" : "");
                if (e.type == SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_SCANCODE_R && !e.key.repeat
                    && !SDL_SetWindowRelativeMouseMode(window, !SDL_GetWindowRelativeMouseMode(window))) {
                    OUT("relativ fehler %s\n", SDL_GetError());
                }
                break;
            case SDL_EVENT_TEXT_INPUT:
                OUT("text %s\n", e.text.text);
                break;
            case SDL_EVENT_MOUSE_MOTION:
                OUT("motion %.0f %.0f %.0f %.0f\n", e.motion.x, e.motion.y, e.motion.xrel, e.motion.yrel);
                break;
            case SDL_EVENT_MOUSE_BUTTON_DOWN:
            case SDL_EVENT_MOUSE_BUTTON_UP:
                OUT("%s %d %.0f %.0f\n", e.type == SDL_EVENT_MOUSE_BUTTON_DOWN ? "button_down" : "button_up",
                    e.button.button, e.button.x, e.button.y);
                break;
            case SDL_EVENT_MOUSE_WHEEL:
                OUT("wheel %.0f %.0f\n", e.wheel.x, e.wheel.y);
                break;
            case SDL_EVENT_WINDOW_RESIZED:
                OUT("resized %d %d\n", e.window.data1, e.window.data2);
                draw = true;
                break;
            case SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                OUT("close_requested\n");
                break;
            case SDL_EVENT_QUIT:
                OUT("quit\n");
                SDL_DestroyWindow(window);
                SDL_Quit();
                return 0;
            default:
                OUT("sonst 0x%x\n", (unsigned)e.type);
                break;
            }
        }
        if (SDL_GetWindowRelativeMouseMode(window) != relative) {
            relative = !relative;
            OUT("relativ %d\n", relative);
        }
        if (draw) {
            SDL_Surface *surface = SDL_GetWindowSurface(window);
            if (!surface || !SDL_FillSurfaceRect(surface, NULL, SDL_MapSurfaceRGB(surface, 0x57, 0x2E, 0x8B))
                || !SDL_UpdateWindowSurface(window)) {
                OUT("Bild: %s\n", SDL_GetError());
                return 4;
            }
            OUT("bild %dx%d\n", surface->w, surface->h);
            draw = false;
        }
        SDL_Delay(10);
    }
}
"""


def lines_since(video, guest, mark: int) -> list[str]:
    """Vollstaendige Zeilen der Probe seit mark, ohne Praefix; UTF-8 (Text mit Umlaut), anders als video.output_since."""
    log = video.serial_since(guest, mark)
    text = b"".join(bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip()) for line in log.splitlines()
                    if "LINUXRUN OUT " in line).decode("utf-8", errors="replace")
    done = text[:text.rfind("\n") + 1]
    return [line[len("sdl3-events "):] for line in done.splitlines() if line.startswith("sdl3-events ")]


def sequence(lines: list[str]) -> list[str]:
    return [line for line in lines if line.split(" ", 1)[0] in SEQUENCE]


def matches(got: str, want: str) -> bool:
    """Gleich bis auf Knopfkoordinaten (+-1: QMP rechnet absolute Positionen in 0..32767 um)."""
    a, b = got.split(), want.split()
    if len(a) != len(b) or a[0] != b[0]:
        return False
    if a[0] in ("button_down", "button_up"):
        return a[1] == b[1] and all(abs(int(x) - int(y)) <= 1 for x, y in zip(a[2:], b[2:]))
    return a == b


def has_motion(lines: list[str], x: int, y: int) -> bool:
    return any(line.startswith("motion ") and abs(int(line.split()[1]) - x) <= 1 and abs(int(line.split()[2]) - y) <= 1
               for line in lines)


def step(video, guest, name: str, action, expected: list[str], timeout: float = 30) -> list[str]:
    """Fuehrt action aus und verlangt genau expected als Folge (SEQUENCE); Rueckgabe: alle Zeilen des Schritts."""
    mark = guest.mark()
    action()
    deadline = time.monotonic() + timeout
    while len(sequence(lines_since(video, guest, mark))) < len(expected) and time.monotonic() < deadline:
        time.sleep(0.2)
    time.sleep(1.0)  # spaetere, unerwartete Ereignisse noch mitnehmen
    lines = lines_since(video, guest, mark)
    got = sequence(lines)
    if len(got) != len(expected) or not all(matches(g, w) for g, w in zip(got, expected)):
        raise RuntimeError(f"{name}: erwartet {expected}, erhalten {got}; alle Zeilen {lines}")
    guest.log(f"{name}: {got}")
    return lines


def content(guest, picture_type, name: str, size: tuple) -> tuple:
    """Lage des Fensterinhalts (x0, y0) aus der Farbflaeche; verlangt genau size (1:1 gezeichnet)."""
    deadline = time.monotonic() + 20
    while True:
        box = picture_type(guest.shot(name)).bbox(COLOR)
        if box is not None and (box[2] - box[0] + 1, box[3] - box[1] + 1) == size:
            return box[0], box[1]
        if time.monotonic() > deadline:
            raise RuntimeError(f"{name}: Farbflaeche {box}, erwartet {size[0]}x{size[1]}")
        time.sleep(0.5)


def relative(qmp, dx: int, dy: int) -> None:
    """Relative Bewegung; QEMU leitet sie an die PS/2-Maus (das USB-Tablet nimmt nur absolute)."""
    qmp.command("input-send-event", {"events": [{"type": "rel", "data": {"axis": "x", "value": dx}},
                                                {"type": "rel", "data": {"axis": "y", "value": dy}}]})


def button(qmp, name: str) -> None:
    for down in (True, False):
        qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": name}}]})
        time.sleep(0.1)


def rel_sum(lines: list[str], start: str, end: str) -> tuple:
    """Summe xrel/yrel der Bewegungen zwischen den Zeilen start und end."""
    begin = lines.index(start)
    stop = lines.index(end, begin)
    moves = [line.split() for line in lines[begin:stop] if line.startswith("motion ")]
    return sum(int(m[3]) for m in moves), sum(int(m[4]) for m in moves)


def run_events(guest, video, picture_type) -> str:
    q = guest.qmp
    mark = guest.mark()
    guest.launch("SDL3 Ereignisse")
    guest.wait("LINUXRUN BEGIN /usr/bin/sdl3-events", 60, mark)
    deadline = time.monotonic() + 60
    while f"bild {FRAME[0]}x{FRAME[1]}" not in lines_since(video, guest, mark):
        if time.monotonic() > deadline:
            raise TimeoutError(f"Bild {FRAME} fehlt: {lines_since(video, guest, mark)}")
        time.sleep(0.2)
    start = lines_since(video, guest, mark)
    if "start treiber zehos tastatur 1 maus 1" not in start or sequence(start) != [f"resized {FRAME[0]} {FRAME[1]}"]:
        raise RuntimeError(f"Start: {start}")
    time.sleep(1.5)  # das 1:1-Bild muss gezeigt sein, sonst gelten Zeigerkoordinaten noch fuer 320x200
    x0, y0 = content(guest, picture_type, "erstes-bild", FRAME)
    guest.log(f"Inhalt bei ({x0},{y0}) {FRAME[0]}x{FRAME[1]}")
    screen = guest.size

    step(video, guest, "Umschalt+A, Pfeil", lambda: (q.tap("shift", "a"), q.tap("right")),
         ["key_down 225 Left Shift", "key_down 4 A", "text A", "key_up 4 A", "key_up 225 Left Shift",
          "key_down 79 Right", "key_up 79 Right"])
    step(video, guest, "Umlaut", lambda: q.tap("apostrophe"), ["key_down 52 '", "text ä", "key_up 52 '"])

    lines = step(video, guest, "Klick links", lambda: (q.move(x0 + 100, y0 + 50, *screen), time.sleep(0.3), button(q, "left")),
                 ["button_down 1 100 50", "button_up 1 100 50"])
    if not has_motion(lines, 100, 50):
        raise RuntimeError(f"Bewegung auf 100,50 fehlt: {lines}")
    lines = step(video, guest, "Klick rechts", lambda: (q.move(x0 + 200, y0 + 80, *screen), time.sleep(0.3), button(q, "right")),
                 ["button_down 3 200 80", "button_up 3 200 80"])
    if not has_motion(lines, 200, 80):
        raise RuntimeError(f"Bewegung auf 200,80 fehlt: {lines}")
    step(video, guest, "Rad", lambda: (button(q, "wheel-up"), time.sleep(0.3), button(q, "wheel-down")), ["wheel 0 1", "wheel 0 -1"])

    lines = step(video, guest, "Zeigerfang an/aus", lambda: (q.tap("r"), time.sleep(0.5), relative(q, 30, 20), time.sleep(0.5), q.tap("r")),
                 ["key_down 21 R", "text r", "key_up 21 R", "key_down 21 R", "text r", "key_up 21 R"])
    if "relativ 1" not in lines or "relativ 0" not in lines or rel_sum(lines, "relativ 1", "relativ 0") != (30, 20):
        raise RuntimeError(f"Zeigerfang an/aus: {lines}")
    lines = step(video, guest, "Zeigerfang, Esc", lambda: (q.tap("r"), time.sleep(0.5), relative(q, -12, 8), time.sleep(0.5), q.tap("esc")),
                 ["key_down 21 R", "text r", "key_up 21 R", "key_down 41 Escape", "key_up 41 Escape"])
    if ("relativ 1" not in lines or "relativ 0" not in lines or rel_sum(lines, "relativ 1", "relativ 0") != (-12, 8)
            or lines.index("relativ 0") < lines.index("key_down 41 Escape")):
        raise RuntimeError(f"Zeigerfang, Esc: {lines}")
    lines = step(video, guest, "absolut nach dem Fang", lambda: (q.move(x0 + 150, y0 + 60, *screen), time.sleep(0.5)), [])
    if not has_motion(lines, 150, 60):
        raise RuntimeError(f"absolute Bewegung nach dem Fang fehlt: {lines}")

    step(video, guest, "Groesse", lambda: q.drag(x0 + FRAME[0] - 1, y0 + FRAME[1] - 1, x0 + GROWN[0] - 1, y0 + GROWN[1] - 1, *screen),
         [f"resized {GROWN[0]} {GROWN[1]}"])
    q.move(8, 8, *screen)
    time.sleep(1.5)
    x0, y0 = content(guest, picture_type, "vergroessert", GROWN)
    if f"bild {GROWN[0]}x{GROWN[1]}" not in lines_since(video, guest, mark):
        raise RuntimeError("Bild in neuer Groesse fehlt")

    # X der Titelleiste: 19 Punkte vor dem rechten Inhaltsrand, 20 ueber dem Inhalt (wie test-sdl3-video-guest.py).
    closed = guest.mark()
    step(video, guest, "Schliessen", lambda: q.click(x0 + GROWN[0] - 19, y0 - 20, *screen), ["close_requested", "quit"])
    video.wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    if "LINUXRUN WINDOW SIG" in video.serial_since(guest, closed):
        raise RuntimeError("Signal nach dem Schliessen")
    return "\n".join(lines_since(video, guest, mark))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM)")
    parser.add_argument("--out", type=Path, required=True, help="Bauausgaben musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev")
    parser.add_argument("--image", required=True, help="Builder-Image (name@sha256:...)")
    parser.add_argument("--runtime", choices=("podman", "docker"), default="podman")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = sysroot_guest.load("sdl3_events_guest_tools", "test-wasm-doom-desktop.py")
    sdl0 = sysroot_guest.load("sdl3_native_guest", "test-sdl3-native-guest.py")
    video = sysroot_guest.load("sdl3_video_guest", "test-sdl3-video-guest.py")
    picture_type = sysroot_guest.load("sdl3_rechner_guest", "test-rechner-native-guest.py").Picture
    work = ROOT / ".tools/sdl3-guest" / f"events-{uuid.uuid4().hex[:12]}"
    out, key = args.out.resolve(), args.key.resolve()
    work.mkdir(parents=True)
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / pid) for pid in sdl0.SYSROOT), "-o", str(sysroot)], check=True)
    binary = sdl0.build_probe(args.runtime, args.image, sysroot, work, "sdl3-events", PROBE)

    repo = work / "seed" / "repo1"
    repo.mkdir(parents=True)
    for pid in sdl0.RUNTIME:
        sysroot_guest.add(key, repo, out / pid / "manifest.toml", sysroot_guest.files_of(out / pid / "files"))
    spec = work / "sdl3-events.toml"
    spec.write_text('id = "sdl3-events"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                    'name = "SDL3 Ereignisse"\nentry = "usr/bin/sdl3-events"\nmemory-mib = 16\n'
                    'depends = ["musl>=1.2.6-r3", "sdl3>=3.4.22-r1"]\nexec = ["usr/bin/sdl3-events"]\n', encoding="utf-8")
    sysroot_guest.add(key, repo, spec, {"usr/bin/sdl3-events": binary})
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
        guest.pkg("native update --from /data/repo1", "Katalog v2 geladen (Generation 1, 4 Pakete).", 300)
        guest.pkg("native install --from /data/repo1 sdl3-events", "v2 installiert: ", 600)
        guest.desktop()
        log = run_events(guest, video, picture_type)
        (work / "ereignisse.txt").write_text(log + "\n", encoding="utf-8")
        print(f"SDL3_EVENTS_GUEST PASS ({args.accel}, smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}); Protokolle: {work}",
              flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL3_EVENTS_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
