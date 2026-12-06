#!/usr/bin/env python3
"""Gastprobe SDL-2 (SDL3-Plan): Ereignisse des Videotreibers zehos, per QMP ausgeloest und als SDL3-Ereignisse geprueft.

Das Probeprogramm (unten, PROBE) oeffnet ein Fenster (Paket sdl3-events, Menue "SDL3 Ereignisse") oder zwei Fenster
(dieselbe Datei als sdl3-events2, Menue "SDL3 Zwei Fenster"; erkannt an argv[0]) mit Texteingabe, fuellt sie einfarbig und
gibt jedes SDL-Ereignis als Zeile "sdl3-events ... w<n>" auf stderr aus (n = Fenster des Ereignisses, 0 ohne Fenster; beim
Menuestart hexkodiert in "LINUXRUN OUT"). Bau und Pakete wie test-sdl3-video-guest.py (netzlos gegen ein Sysroot aus den
Bauausgaben, signierte v2-Pakete). Jeder Schritt verlangt genau die erwartete Folge der Ereignisse Taste (Scancode, Name,
Keycode), Text, Knopf, Rad, Groesse, Schliessen und, wo angegeben, Fokus; Zeigerbewegungen prueft das Skript einzeln.

Ein Fenster:
  1. erstes Bild: Groesse 798x519 (Ereignis 10 beim ersten Zeichnen), danach Bild 1:1 in Fenstergroesse;
  2. Umschalt + A, Pfeil rechts; 3. Taste ae (Text mit Umlaut, Keycode 0xE4);
  4. deutsche Belegung: Tasten Z und Y der Tastatur (Scancodes Y/Z, Keycodes z/y) und sz (Keycode 0xDF);
  5. Bewegen, Klick links, Klick rechts, Rad hoch und runter an bekannten Bildpunkten;
  6. Zeigerfang: R schaltet SDL_SetWindowRelativeMouseMode um (zehos_pointer_capture), relative PS/2-Bewegung kommt als
     xrel/yrel; R schaltet ab; R wieder an, Esc beendet den Fang im Kernel und der Treiber verlaesst den relativen Modus;
     danach wieder absolute Bewegung;
  7. Fenstergroesse ueber die rechte untere Ecke auf 958x615 ziehen; 8. Schliessen ueber X (CLOSE_REQUESTED, QUIT, exit 0).
Zwei Fenster: Klick und Taste in Fenster 1, dann 2, dann wieder 1; Fokus, windowID und Text folgen dem geklickten Fenster.
Umschalt+A in Fenster 1 halten, waehrend das Programm 5 s nicht pumpt, Klick in Fenster 2 und A dort: Fenster 1 gibt beim Wechsel
frei, SDL haelt danach nichts mehr. Zeigerfang in Fenster 2 (der Kernel faengt nur fuer das aktive Fenster). Schliessen beider
Fenster ueber X. AltGr (Ein-Fenster-Lauf): SDL_GetKeyFromScancode mit SDL_GetModState() liefert @, Euro und {.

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
COLORS = {1: (0x57, 0x2E, 0x8B), 2: (0x8B, 0x57, 0x2E)}
FRAME = (798, 519)  # Inhalt eines Paketfensters beim Start (wie test-ladybird-window-guest.py)
GROWN = (958, 615)
# Diese Ereignisse bilden die genau erwartete Folge; Bewegungen und uebrige Fensterereignisse prueft das Skript gesondert.
SEQUENCE = ("key_down", "key_up", "text", "button_down", "button_up", "wheel", "resized", "close_requested", "quit", "altgr",
            "gehalten")
FOCUS = SEQUENCE + ("focus_gained", "focus_lost")

PROBE = r"""#include <SDL3/SDL.h>
#include <stdio.h>
#include <string.h>

/* stderr ist ungepuffert: jede Zeile erreicht das serielle Protokoll in Ereignisreihenfolge. */
#define OUT(...) fprintf(stderr, "sdl3-events " __VA_ARGS__)

static SDL_Window *win[3];
static const Uint8 color[3][3] = { { 0, 0, 0 }, { 0x57, 0x2E, 0x8B }, { 0x8B, 0x57, 0x2E } };

static int index_of(SDL_WindowID id)
{
    for (int i = 1; i <= 2; ++i) {
        if (win[i] && SDL_GetWindowID(win[i]) == id) {
            return i;
        }
    }
    return 0;
}

int main(int argc, char **argv)
{
    int count = argc > 0 && argv[0][strlen(argv[0]) - 1] == '2' ? 2 : 1;
    bool draw[3] = { false, true, true }, relative[3] = { false, false, false };
    if (!SDL_Init(SDL_INIT_VIDEO)) {
        OUT("SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    for (int i = 1; i <= count; ++i) {
        /* Zwei Fenster gleich in Inhaltsgroesse 798x519: Ereignis 10 aendert dann nichts, und das Programm zeichnet nur
         * einmal. zehos_present wartet bei einem inaktiven Fenster, bis es wieder aktiv ist; ein Neuzeichnen des hinteren
         * Fensters wuerde diesen einen Thread anhalten (Befund an den Lead, Geraet). */
        win[i] = count == 2 ? SDL_CreateWindow(i == 1 ? "SDL3 Fenster 1" : "SDL3 Fenster 2", 798, 519, 0)
                            : SDL_CreateWindow("SDL3 Ereignisse", 320, 200, 0);
        if (!win[i] || !SDL_StartTextInput(win[i])) {
            OUT("Fenster %d: %s\n", i, SDL_GetError());
            return 3;
        }
    }
    OUT("start treiber %s tastatur %d maus %d fenster %d\n", SDL_GetCurrentVideoDriver(), SDL_HasKeyboard(), SDL_HasMouse(), count);
    for (;;) {
        SDL_Event e;
        while (SDL_PollEvent(&e)) {
            switch (e.type) {
            case SDL_EVENT_KEY_DOWN:
            case SDL_EVENT_KEY_UP: {
                int w = index_of(e.key.windowID);
                OUT("%s %d %s 0x%x w%d%s\n", e.type == SDL_EVENT_KEY_DOWN ? "key_down" : "key_up", (int)e.key.scancode,
                    SDL_GetScancodeName(e.key.scancode), (unsigned)e.key.key, w, e.key.repeat ? " repeat" : "");
                if (e.type == SDL_EVENT_KEY_DOWN && (SDL_GetModState() & SDL_KMOD_MODE)) {
                    /* AltGr gehalten: die AltGr-Ebene der Keymap ueber den echten Modifikatorzustand. */
                    SDL_Keymod mod = SDL_GetModState();
                    OUT("altgr q 0x%x e 0x%x 7 0x%x w%d\n", (unsigned)SDL_GetKeyFromScancode(SDL_SCANCODE_Q, mod, false),
                        (unsigned)SDL_GetKeyFromScancode(SDL_SCANCODE_E, mod, false), (unsigned)SDL_GetKeyFromScancode(SDL_SCANCODE_7, mod, false), w);
                }
                if (e.type == SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_SCANCODE_O) {
                    /* Tastenzustand von SDL (global) ohne O selbst. */
                    int n = 0, any = 0;
                    const bool *state = SDL_GetKeyboardState(&n);
                    fprintf(stderr, "sdl3-events gehalten");
                    for (int k = 0; k < n; ++k) {
                        if (state[k] && k != SDL_SCANCODE_O) {
                            fprintf(stderr, " %d", k);
                            any = 1;
                        }
                    }
                    fprintf(stderr, "%s mod 0x%x w%d\n", any ? "" : " -", (unsigned)SDL_GetModState(), w);
                }
                if (e.type == SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_SCANCODE_P && count == 2) {
                    /* Kein PumpEvents fuer 5 s: Eingaben in beiden Fenstern sammeln sich in den Warteschlangen des Geraets. */
                    OUT("pause w%d\n", w);
                    SDL_Delay(5000);
                }
                if (e.type == SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_SCANCODE_R && !e.key.repeat && w
                    && !SDL_SetWindowRelativeMouseMode(win[w], !SDL_GetWindowRelativeMouseMode(win[w]))) {
                    OUT("relativ fehler %s w%d\n", SDL_GetError(), w);
                }
                break;
            }
            case SDL_EVENT_TEXT_INPUT:
                OUT("text %s w%d\n", e.text.text, index_of(e.text.windowID));
                break;
            case SDL_EVENT_MOUSE_MOTION:
                OUT("motion %.0f %.0f %.0f %.0f w%d\n", e.motion.x, e.motion.y, e.motion.xrel, e.motion.yrel, index_of(e.motion.windowID));
                break;
            case SDL_EVENT_MOUSE_BUTTON_DOWN:
            case SDL_EVENT_MOUSE_BUTTON_UP:
                OUT("%s %d %.0f %.0f w%d\n", e.type == SDL_EVENT_MOUSE_BUTTON_DOWN ? "button_down" : "button_up",
                    e.button.button, e.button.x, e.button.y, index_of(e.button.windowID));
                break;
            case SDL_EVENT_MOUSE_WHEEL:
                OUT("wheel %.0f %.0f w%d\n", e.wheel.x, e.wheel.y, index_of(e.wheel.windowID));
                break;
            case SDL_EVENT_WINDOW_RESIZED:
                OUT("resized %d %d w%d\n", e.window.data1, e.window.data2, index_of(e.window.windowID));
                draw[index_of(e.window.windowID)] = true;
                break;
            case SDL_EVENT_WINDOW_FOCUS_GAINED:
            case SDL_EVENT_WINDOW_FOCUS_LOST:
                OUT("%s w%d\n", e.type == SDL_EVENT_WINDOW_FOCUS_GAINED ? "focus_gained" : "focus_lost", index_of(e.window.windowID));
                break;
            case SDL_EVENT_WINDOW_CLOSE_REQUESTED: {
                int w = index_of(e.window.windowID);
                OUT("close_requested w%d\n", w);
                if (w) {
                    SDL_DestroyWindow(win[w]);
                    win[w] = NULL;
                }
                break;
            }
            case SDL_EVENT_QUIT:
                OUT("quit\n");
                SDL_Quit();
                return 0;
            default:
                OUT("sonst 0x%x\n", (unsigned)e.type);
                break;
            }
        }
        for (int i = 1; i <= 2; ++i) {
            if (!win[i]) {
                continue;
            }
            if (SDL_GetWindowRelativeMouseMode(win[i]) != relative[i]) {
                relative[i] = !relative[i];
                OUT("relativ %d w%d\n", relative[i], i);
            }
            if (draw[i]) {
                SDL_Surface *surface = SDL_GetWindowSurface(win[i]);
                if (!surface || !SDL_FillSurfaceRect(surface, NULL, SDL_MapSurfaceRGB(surface, color[i][0], color[i][1], color[i][2]))
                    || !SDL_UpdateWindowSurface(win[i])) {
                    OUT("Bild: %s\n", SDL_GetError());
                    return 4;
                }
                OUT("bild %dx%d w%d\n", surface->w, surface->h, i);
                draw[i] = false;
            }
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


def sequence(lines: list[str], kinds=SEQUENCE) -> list[str]:
    return [line for line in lines if line.split(" ", 1)[0] in kinds]


def matches(got: str, want: str) -> bool:
    """Gleich bis auf Knopfkoordinaten (+-1: QMP rechnet absolute Positionen in 0..32767 um)."""
    a, b = got.split(), want.split()
    if len(a) != len(b) or a[0] != b[0]:
        return False
    if a[0] in ("button_down", "button_up"):
        return a[1] == b[1] and a[4] == b[4] and all(abs(int(x) - int(y)) <= 1 for x, y in zip(a[2:4], b[2:4]))
    return a == b


def has_motion(lines: list[str], x: int, y: int, window: str = "w1") -> bool:
    return any(line.startswith("motion ") and line.endswith(" " + window) and abs(int(line.split()[1]) - x) <= 1
               and abs(int(line.split()[2]) - y) <= 1 for line in lines)


def step(video, guest, name: str, action, expected: list[str], kinds=SEQUENCE, timeout: float = 30) -> list[str]:
    """Fuehrt action aus und verlangt genau expected als Folge (kinds); Rueckgabe: alle Zeilen des Schritts."""
    mark = guest.mark()
    action()
    deadline = time.monotonic() + timeout
    while len(sequence(lines_since(video, guest, mark), kinds)) < len(expected) and time.monotonic() < deadline:
        time.sleep(0.2)
    time.sleep(1.0)  # spaetere, unerwartete Ereignisse noch mitnehmen
    lines = lines_since(video, guest, mark)
    got = sequence(lines, kinds)
    if len(got) != len(expected) or not all(matches(g, w) for g, w in zip(got, expected)):
        raise RuntimeError(f"{name}: erwartet {expected}, erhalten {got}; alle Zeilen {lines}")
    guest.log(f"{name}: {got}")
    return lines


def content(guest, picture_type, name: str, color: tuple, size: tuple | None) -> tuple:
    """Lage des Fensterinhalts (x0, y0) aus der Farbflaeche; mit size genau diese Groesse (1:1 gezeichnet, ganz sichtbar)."""
    deadline = time.monotonic() + 20
    while True:
        box = picture_type(guest.shot(name)).bbox(color)
        if box is not None and (size is None or (box[2] - box[0] + 1, box[3] - box[1] + 1) == size):
            return box[0], box[1]
        if time.monotonic() > deadline:
            raise RuntimeError(f"{name}: Farbflaeche {box}, erwartet {size}")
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


def key(scancode: int, name: str, keycode: int, window: str = "w1", text: str | None = None) -> list[str]:
    """Erwartete Zeilen fuer einen Tastendruck: Druecken, Text (falls die Taste Text erzeugt), Loslassen."""
    lines = [f"key_down {scancode} {name} {keycode:#x} {window}"]
    if text is not None:
        lines.append(f"text {text} {window}")
    return lines + [f"key_up {scancode} {name} {keycode:#x} {window}"]


def wait_lines(video, guest, mark: int, wanted: list[str], timeout: float = 60) -> list[str]:
    deadline = time.monotonic() + timeout
    while not all(w in lines_since(video, guest, mark) for w in wanted):
        if time.monotonic() > deadline:
            raise TimeoutError(f"{wanted} fehlt: {lines_since(video, guest, mark)}")
        time.sleep(0.2)
    return lines_since(video, guest, mark)


def finish(video, guest, closed: int) -> None:
    video.wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    if "LINUXRUN WINDOW SIG" in video.serial_since(guest, closed):
        raise RuntimeError("Signal nach dem Schliessen")


def run_events(guest, video, picture_type) -> str:
    q = guest.qmp
    mark = guest.mark()
    guest.launch("SDL3 Ereignisse")
    guest.wait("LINUXRUN BEGIN /usr/bin/sdl3-events", 60, mark)
    start = wait_lines(video, guest, mark, [f"bild {FRAME[0]}x{FRAME[1]} w1"])
    if ("start treiber zehos tastatur 1 maus 1 fenster 1" not in start
            or sequence(start, FOCUS) != ["focus_gained w1", f"resized {FRAME[0]} {FRAME[1]} w1"]):
        raise RuntimeError(f"Start: {start}")
    time.sleep(1.5)  # das 1:1-Bild muss gezeigt sein, sonst gelten Zeigerkoordinaten noch fuer 320x200
    x0, y0 = content(guest, picture_type, "erstes-bild", COLORS[1], FRAME)
    guest.log(f"Inhalt bei ({x0},{y0}) {FRAME[0]}x{FRAME[1]}")
    screen = guest.size

    step(video, guest, "Umschalt+A, Pfeil", lambda: (q.tap("shift", "a"), q.tap("right")),
         ["key_down 225 Left Shift 0x400000e1 w1", *key(4, "A", 0x61, text="A")[:2], "key_up 4 A 0x61 w1",
          "key_up 225 Left Shift 0x400000e1 w1", *key(79, "Right", 0x4000004F)], FOCUS)
    step(video, guest, "Umlaut", lambda: q.tap("apostrophe"), key(52, "'", 0xE4, text="ä"), FOCUS)
    # QMP-qcodes sind US-Positionen: "y" ist die Taste rechts von T (Scancode Y, deutsch z), "z" links unten (deutsch y).
    step(video, guest, "Belegung Z, Y, sz", lambda: (q.tap("y"), q.tap("z"), q.tap("minus")),
         [*key(28, "Y", 0x7A, text="z"), *key(29, "Z", 0x79, text="y"), *key(45, "-", 0xDF, text="ß")], FOCUS)

    def altgr():
        q.key("alt_r", True)
        time.sleep(0.3)
        q.tap("q")
        time.sleep(0.3)
        q.key("alt_r", False)
    # AltGr wie unter X11 und Wayland: Scancode RALT, Keycode SDLK_MODE, Modifikator MODE; damit erreicht
    # SDL_GetKeyFromScancode mit SDL_GetModState() die AltGr-Ebene (Q -> @, E -> Euro, 7 -> {).
    step(video, guest, "AltGr", altgr,
         ["key_down 230 Right Alt 0x40000101 w1", "altgr q 0x40 e 0x20ac 7 0x7b w1", "key_down 20 Q 0x71 w1",
          "altgr q 0x40 e 0x20ac 7 0x7b w1", "text @ w1",
          "key_up 20 Q 0x71 w1", "key_up 230 Right Alt 0x40000101 w1"], FOCUS)

    lines = step(video, guest, "Klick links", lambda: (q.move(x0 + 100, y0 + 50, *screen), time.sleep(0.3), button(q, "left")),
                 ["button_down 1 100 50 w1", "button_up 1 100 50 w1"], FOCUS)
    if not has_motion(lines, 100, 50):
        raise RuntimeError(f"Bewegung auf 100,50 fehlt: {lines}")
    lines = step(video, guest, "Klick rechts", lambda: (q.move(x0 + 200, y0 + 80, *screen), time.sleep(0.3), button(q, "right")),
                 ["button_down 3 200 80 w1", "button_up 3 200 80 w1"], FOCUS)
    if not has_motion(lines, 200, 80):
        raise RuntimeError(f"Bewegung auf 200,80 fehlt: {lines}")
    step(video, guest, "Rad", lambda: (button(q, "wheel-up"), time.sleep(0.3), button(q, "wheel-down")), ["wheel 0 1 w1", "wheel 0 -1 w1"])

    r = key(21, "R", 0x72, text="r")
    lines = step(video, guest, "Zeigerfang an/aus", lambda: (q.tap("r"), time.sleep(0.5), relative(q, 30, 20), time.sleep(0.5), q.tap("r")),
                 [*r, *r], FOCUS)
    if "relativ 1 w1" not in lines or "relativ 0 w1" not in lines or rel_sum(lines, "relativ 1 w1", "relativ 0 w1") != (30, 20):
        raise RuntimeError(f"Zeigerfang an/aus: {lines}")
    lines = step(video, guest, "Zeigerfang, Esc", lambda: (q.tap("r"), time.sleep(0.5), relative(q, -12, 8), time.sleep(0.5), q.tap("esc")),
                 [*r, *key(41, "Escape", 0x1B)], FOCUS)
    if ("relativ 1 w1" not in lines or "relativ 0 w1" not in lines or rel_sum(lines, "relativ 1 w1", "relativ 0 w1") != (-12, 8)
            or lines.index("relativ 0 w1") < lines.index("key_down 41 Escape 0x1b w1")):
        raise RuntimeError(f"Zeigerfang, Esc: {lines}")
    lines = step(video, guest, "absolut nach dem Fang", lambda: (q.move(x0 + 150, y0 + 60, *screen), time.sleep(0.5)), [])
    if not has_motion(lines, 150, 60):
        raise RuntimeError(f"absolute Bewegung nach dem Fang fehlt: {lines}")

    step(video, guest, "Groesse", lambda: q.drag(x0 + FRAME[0] - 1, y0 + FRAME[1] - 1, x0 + GROWN[0] - 1, y0 + GROWN[1] - 1, *screen),
         [f"resized {GROWN[0]} {GROWN[1]} w1"], FOCUS)
    q.move(8, 8, *screen)
    time.sleep(1.5)
    x0, y0 = content(guest, picture_type, "vergroessert", COLORS[1], GROWN)
    if f"bild {GROWN[0]}x{GROWN[1]} w1" not in lines_since(video, guest, mark):
        raise RuntimeError("Bild in neuer Groesse fehlt")

    # X der Titelleiste: 19 Punkte vor dem rechten Inhaltsrand, 20 ueber dem Inhalt (wie test-sdl3-video-guest.py).
    closed = guest.mark()
    step(video, guest, "Schliessen", lambda: q.click(x0 + GROWN[0] - 19, y0 - 20, *screen), ["close_requested w1", "quit"])
    finish(video, guest, closed)
    return "\n".join(lines_since(video, guest, mark))


def run_two_windows(guest, video, picture_type) -> str:
    """Zwei Fenster eines Prozesses: Fokus, windowID und Text folgen dem Fenster, das Klick und Tasten bekommt."""
    q = guest.qmp
    mark = guest.mark()
    guest.launch("SDL3 Zwei Fenster")
    guest.wait("LINUXRUN BEGIN /usr/bin/sdl3-events2", 60, mark)
    start = wait_lines(video, guest, mark, [f"bild {FRAME[0]}x{FRAME[1]} w1", f"bild {FRAME[0]}x{FRAME[1]} w2"])
    if "start treiber zehos tastatur 1 maus 1 fenster 2" not in start:
        raise RuntimeError(f"Start: {start}")
    # SDL_ShowWindow gibt jedem neuen Fenster den Fokus; der Desktop aktiviert ebenso das zuletzt geoeffnete.
    if [line for line in sequence(start, FOCUS) if line.startswith("focus")] != ["focus_gained w1", "focus_lost w1", "focus_gained w2"]:
        raise RuntimeError(f"Start, Fokus: {start}")
    time.sleep(1.5)
    screen = guest.size
    # Fenster 2 liegt oben und ganz sichtbar; Fenster 1 darunter, versetzt nach links oben (Desktop.OpenApplication).
    x2, y2 = content(guest, picture_type, "zwei-fenster", COLORS[2], FRAME)
    x1, y1 = content(guest, picture_type, "zwei-fenster-1", COLORS[1], None)
    guest.log(f"Fenster 1 bei ({x1},{y1}), Fenster 2 bei ({x2},{y2})")
    # Punkte, die unabhaengig von der Stapelung nur zu einem Fenster gehoeren: links in Fenster 1, rechts in Fenster 2.
    p1, p2 = (10, 300), (FRAME[0] - 13, 300)
    if not (x1 + p1[0] < x2 - 2 and x2 + p2[0] > x1 + FRAME[0] + 2):
        raise RuntimeError(f"Fensterlage unerwartet: 1 bei ({x1},{y1}), 2 bei ({x2},{y2})")

    def click(window: int):
        x, y, p = (x1, y1, p1) if window == 1 else (x2, y2, p2)
        return lambda: (q.move(x + p[0], y + p[1], *screen), time.sleep(0.3), button(q, "left"), time.sleep(0.5))

    def into(window: int, other: int, letter: str, scancode: int):
        p = p1 if window == 1 else p2
        w = f"w{window}"
        return [f"focus_lost w{other}", f"focus_gained {w}", f"button_down 1 {p[0]} {p[1]} {w}", f"button_up 1 {p[0]} {p[1]} {w}",
                *key(scancode, letter.upper(), ord(letter), w, text=letter)]

    step(video, guest, "Fenster 1", lambda: (click(1)(), q.tap("k")), into(1, 2, "k", 14), FOCUS)
    step(video, guest, "Fenster 2", lambda: (click(2)(), q.tap("l")), into(2, 1, "l", 15), FOCUS)
    step(video, guest, "wieder Fenster 1", lambda: (click(1)(), q.tap("k")), into(1, 2, "k", 14), FOCUS)

    def hold_and_switch():
        q.tap("p")  # Programm pumpt 5 s nicht
        time.sleep(0.5)
        q.key("shift", True)
        q.key("a", True)
        time.sleep(0.2)
        click(2)()
        q.key("a", True)  # wie Tastenwiederholung, jetzt im aktiven Fenster 2
        time.sleep(0.1)
        q.key("a", False)
        q.key("shift", False)
        time.sleep(5)
        q.tap("o")  # Zustand nach dem Wechsel
    # Umschalt und A in Fenster 1 gehalten, Wechsel nach Fenster 2, A dort erneut: Was Fenster 1 hielt, gilt beim Wechsel als
    # losgelassen; das A in Fenster 2 ist ein neuer Druck. Danach haelt SDL nichts mehr (Umschalt-Loslassen in Fenster 2 faellt
    # weg, SDL hielt es nicht mehr).
    step(video, guest, "Halten und Wechsel", hold_and_switch,
         [*key(19, "P", 0x70, text="p"), "key_down 225 Left Shift 0x400000e1 w1", "key_down 4 A 0x61 w1", "text A w1",
          "key_up 4 A 0x61 w1", "key_up 225 Left Shift 0x400000e1 w1", "focus_lost w1", "focus_gained w2",
          f"button_down 1 {p2[0]} {p2[1]} w2", f"button_up 1 {p2[0]} {p2[1]} w2", *key(4, "A", 0x61, "w2", text="A"),
          "key_down 18 O 0x6f w2", "gehalten - mod 0x0 w2", "text o w2", "key_up 18 O 0x6f w2"], FOCUS, timeout=40)
    # Zurueck in Fenster 1 fuer den naechsten Schritt (Zeigerfang beginnt mit dem Wechsel nach Fenster 2).
    step(video, guest, "zurueck in Fenster 1", lambda: (click(1)(), q.tap("k")), into(1, 2, "k", 14), FOCUS)

    r2 = key(21, "R", 0x72, "w2", text="r")
    lines = step(video, guest, "Zeigerfang in Fenster 2",
                 lambda: (click(2)(), q.tap("r"), time.sleep(0.5), relative(q, 25, -15), time.sleep(0.5), q.tap("r")),
                 ["focus_lost w1", "focus_gained w2", f"button_down 1 {p2[0]} {p2[1]} w2", f"button_up 1 {p2[0]} {p2[1]} w2", *r2, *r2],
                 FOCUS)
    if any(line.startswith("relativ fehler") for line in lines) or rel_sum(lines, "relativ 1 w2", "relativ 0 w2") != (25, -15):
        raise RuntimeError(f"Zeigerfang in Fenster 2: {lines}")
    moves = [line for line in lines[lines.index("relativ 1 w2"):lines.index("relativ 0 w2")] if line.startswith("motion ")]
    if not moves or any(not line.endswith(" w2") for line in moves):
        raise RuntimeError(f"relative Bewegung nicht in Fenster 2: {lines}")

    closed = guest.mark()
    step(video, guest, "Schliessen 2", lambda: q.click(x2 + FRAME[0] - 19, y2 - 20, *screen), ["close_requested w2"])
    step(video, guest, "Schliessen 1", lambda: q.click(x1 + FRAME[0] - 19, y1 - 20, *screen), ["close_requested w1", "quit"])
    finish(video, guest, closed)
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
    out, key_path = args.out.resolve(), args.key.resolve()
    work.mkdir(parents=True)
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / pid) for pid in sdl0.SYSROOT), "-o", str(sysroot)], check=True)
    binary = sdl0.build_probe(args.runtime, args.image, sysroot, work, "sdl3-events", PROBE)

    repo = work / "seed" / "repo1"
    repo.mkdir(parents=True)
    for pid in sdl0.RUNTIME:
        sysroot_guest.add(key_path, repo, out / pid / "manifest.toml", sysroot_guest.files_of(out / pid / "files"))
    # Dieselbe Datei zweimal: Pakete nennen in exec nur Pfade, das Programm erkennt den Zwei-Fenster-Lauf an argv[0].
    for pid, name in (("sdl3-events", "SDL3 Ereignisse"), ("sdl3-events2", "SDL3 Zwei Fenster")):
        spec = work / f"{pid}.toml"
        spec.write_text(f'id = "{pid}"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                        f'name = "{name}"\nentry = "usr/bin/{pid}"\nmemory-mib = 16\n'
                        f'depends = ["musl>=1.2.6-r3", "sdl3>=3.4.22-r1"]\nexec = ["usr/bin/{pid}"]\n', encoding="utf-8")
        sysroot_guest.add(key_path, repo, spec, {f"usr/bin/{pid}": binary})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key_path), "--repo", str(repo),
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
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 5 Pakete).", 300)
        guest.pkg("install --from /data/repo1 sdl3-events", "sdl3-events ", 600)
        guest.pkg("install --from /data/repo1 sdl3-events2", "sdl3-events2 ", 600)
        guest.desktop()
        log = run_events(guest, video, picture_type)
        log += "\n== zwei Fenster\n" + run_two_windows(guest, video, picture_type)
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
