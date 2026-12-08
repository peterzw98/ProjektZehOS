#!/usr/bin/env python3
"""Erzeugt die freien ClassiCube-Geraeusche (audio/dig_*.wav, audio/step_*.wav) aus Minetest Game.

Quelle (vor dem Aufruf selbst holen; jede verwendete Datei wird per SHA-256 geprueft):
  - minetest_game, Commit 9e895af6e9feb98332fa1a778001442f5669bc20, Ordner mods/default/sounds
      git clone https://github.com/minetest/minetest_game.git && git -C minetest_game checkout 9e895af6...

Aufruf: python3 build_sounds.py <minetest_game> [<ausgabeordner>]   (Standard: audio/ neben diesem Skript)

Dekodiert wird mit dem System-libvorbisfile (libvorbisfile.so.3) ueber ctypes; sonst nur Python-Standardbibliothek.
Ausgabe: PCM s16 LE, Mono, 44100 Hz, hoechstens 1 s je Datei, zusammen hoechstens 3 MiB. Umrechnung der Abtastrate
und Ausblenden rechnen ganzzahlig, damit ein zweiter Lauf bytegleiche Dateien liefert. Vorbis selbst dekodiert in
Gleitkomma: Bytegleichheit gilt fuer dieselbe libvorbis-Version (gebaut mit 1.3.7, Debian 13).
Lizenzen und Urheber: SOUNDS.txt neben diesem Skript.
"""
import array
import ctypes
import ctypes.util
import hashlib
import re
import sys
import wave
from pathlib import Path

RATE = 44100
MAX_FRAMES = RATE            # hoechstens 1 s
FADE_FRAMES = RATE // 100    # 10 ms Ausblenden, nur wenn gekuerzt wurde
MAX_TOTAL = 3 * 1024 * 1024  # alle WAVs zusammen
SOUND_DIR = "mods/default/sounds"

HERE = Path(__file__).resolve().parent
PINNED_FILE = HERE / "audio" / "sources.sha256"
SOUNDS_TXT = HERE / "SOUNDS.txt"

# Zieldatei -> Original in mods/default/sounds. Je Gruppe 2 dig + 2 step (Auswahl: Issue #1016).
# cloth hat in Minetest Game keine eigenen Geraeusche: dug_node (Abbau von Wolle) und Schnee-Schritte .4/.5.
# glass hat nur einen Glas-Schritt: zweiter Schritt ist ice_footstep.1.
SOUNDS: list[tuple[str, str]] = [
    ("dig_wood1.wav", "default_dig_choppy.1.ogg"),
    ("dig_wood2.wav", "default_dig_choppy.2.ogg"),
    ("step_wood1.wav", "default_wood_footstep.1.ogg"),
    ("step_wood2.wav", "default_wood_footstep.2.ogg"),
    ("dig_gravel1.wav", "default_gravel_dug.1.ogg"),
    ("dig_gravel2.wav", "default_gravel_dug.2.ogg"),
    ("step_gravel1.wav", "default_gravel_footstep.1.ogg"),
    ("step_gravel2.wav", "default_gravel_footstep.2.ogg"),
    ("dig_grass1.wav", "default_dig_crumbly.ogg"),
    ("dig_grass2.wav", "default_dirt_footstep.1.ogg"),
    ("step_grass1.wav", "default_grass_footstep.1.ogg"),
    ("step_grass2.wav", "default_grass_footstep.2.ogg"),
    ("dig_stone1.wav", "default_dig_cracky.1.ogg"),
    ("dig_stone2.wav", "default_dig_cracky.2.ogg"),
    ("step_stone1.wav", "default_hard_footstep.1.ogg"),
    ("step_stone2.wav", "default_hard_footstep.2.ogg"),
    ("dig_metal1.wav", "default_dug_metal.1.ogg"),
    ("dig_metal2.wav", "default_dug_metal.2.ogg"),
    ("step_metal1.wav", "default_metal_footstep.1.ogg"),
    ("step_metal2.wav", "default_metal_footstep.2.ogg"),
    ("dig_glass1.wav", "default_break_glass.1.ogg"),
    ("dig_glass2.wav", "default_break_glass.2.ogg"),
    ("step_glass1.wav", "default_glass_footstep.ogg"),
    ("step_glass2.wav", "default_ice_footstep.1.ogg"),
    ("dig_cloth1.wav", "default_dug_node.1.ogg"),
    ("dig_cloth2.wav", "default_dug_node.2.ogg"),
    ("step_cloth1.wav", "default_snow_footstep.4.ogg"),
    ("step_cloth2.wav", "default_snow_footstep.5.ogg"),
    ("dig_sand1.wav", "default_sand_footstep.1.ogg"),
    ("dig_sand2.wav", "default_sand_footstep.2.ogg"),
    ("step_sand1.wav", "default_sand_footstep.3.ogg"),
    ("step_sand2.wav", "default_sand_footstep.1.ogg"),
    ("dig_snow1.wav", "default_snow_footstep.1.ogg"),
    ("dig_snow2.wav", "default_snow_footstep.2.ogg"),
    ("step_snow1.wav", "default_snow_footstep.3.ogg"),
    ("step_snow2.wav", "default_snow_footstep.4.ogg"),
]


class VorbisInfo(ctypes.Structure):
    # Anfang von vorbis_info (codec.h); mehr Felder werden nicht gelesen.
    _fields_ = [("version", ctypes.c_int), ("channels", ctypes.c_int), ("rate", ctypes.c_long)]


def load_vorbisfile() -> ctypes.CDLL:
    name = ctypes.util.find_library("vorbisfile") or "libvorbisfile.so.3"
    try:
        lib = ctypes.CDLL(name)
    except OSError as exc:
        sys.exit(f"libvorbisfile nicht gefunden ({exc}); wird zum Dekodieren der Ogg-Originale gebraucht")
    lib.ov_fopen.argtypes = [ctypes.c_char_p, ctypes.c_void_p]
    lib.ov_fopen.restype = ctypes.c_int
    lib.ov_info.argtypes = [ctypes.c_void_p, ctypes.c_int]
    lib.ov_info.restype = ctypes.POINTER(VorbisInfo)
    lib.ov_read.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                            ctypes.c_int, ctypes.POINTER(ctypes.c_int)]
    lib.ov_read.restype = ctypes.c_long
    lib.ov_clear.argtypes = [ctypes.c_void_p]
    lib.ov_clear.restype = ctypes.c_int
    return lib


def decode_ogg(lib: ctypes.CDLL, path: Path) -> tuple[list[int], int]:
    """Liefert (Mono-Samples als int16, Abtastrate). Mehrkanalige Originale werden ganzzahlig gemittelt."""
    # OggVorbis_File ist auf x86_64 rund 950 Byte gross; 8 KiB Puffer sind reichlich und versionsunabhaengig.
    vf = ctypes.create_string_buffer(8192)
    if lib.ov_fopen(str(path).encode(), vf) != 0:
        sys.exit(f"{path}: kein gueltiges Ogg Vorbis")
    try:
        info = lib.ov_info(vf, -1).contents
        channels, rate = info.channels, info.rate
        buf = ctypes.create_string_buffer(65536)
        section = ctypes.c_int(0)
        raw = bytearray()
        while True:
            # little endian (0), 16 Bit (2), vorzeichenbehaftet (1)
            n = lib.ov_read(vf, buf, len(buf), 0, 2, 1, ctypes.byref(section))
            if n == 0:
                break
            if n < 0:
                sys.exit(f"{path}: Dekodierfehler {n}")
            raw += buf.raw[:n]
    finally:
        lib.ov_clear(vf)
    samples = memoryview(bytes(raw)).cast("h").tolist()
    if channels > 1:
        samples = [int(sum(samples[i:i + channels]) / channels) for i in range(0, len(samples), channels)]
    return samples, rate


def resample(samples: list[int], rate: int) -> list[int]:
    """Lineare Interpolation auf RATE, nur ganze Zahlen (gerundet zur naechsten Zahl, halbe nach oben)."""
    if rate == RATE or not samples:
        return samples
    count = (len(samples) * RATE + rate - 1) // rate
    last = len(samples) - 1
    out = []
    for i in range(count):
        pos = i * rate
        idx, frac = divmod(pos, RATE)
        a = samples[min(idx, last)]
        b = samples[min(idx + 1, last)]
        out.append((a * (RATE - frac) + b * frac + RATE // 2) // RATE)
    return out


def shorten(samples: list[int]) -> tuple[list[int], bool]:
    """Kuerzt auf MAX_FRAMES und blendet die letzten FADE_FRAMES linear aus (vermeidet einen Knack am Schnitt)."""
    if len(samples) <= MAX_FRAMES:
        return samples, False
    out = samples[:MAX_FRAMES]
    for k in range(FADE_FRAMES):
        i = MAX_FRAMES - FADE_FRAMES + k
        out[i] = out[i] * (FADE_FRAMES - 1 - k) // (FADE_FRAMES - 1) if out[i] >= 0 else \
            -((-out[i]) * (FADE_FRAMES - 1 - k) // (FADE_FRAMES - 1))
    return out, True


def write_wav(path: Path, samples: list[int]) -> None:
    data = array.array("h", (max(-32768, min(32767, s)) for s in samples))
    if sys.byteorder != "little":
        data.byteswap()
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(data.tobytes())


def check_wav(path: Path) -> int:
    """Prueft das Zielformat mit dem Modul wave; liefert die Dateigroesse."""
    with wave.open(str(path), "rb") as w:
        fmt = (w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getcomptype())
        if fmt != (1, 2, RATE, "NONE"):
            sys.exit(f"{path.name}: Format {fmt}, erwartet Mono, 16 Bit, {RATE} Hz, PCM")
        if not 0 < w.getnframes() <= MAX_FRAMES:
            sys.exit(f"{path.name}: {w.getnframes()} Frames, erlaubt 1..{MAX_FRAMES}")
    return path.stat().st_size


def main() -> None:
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    mtg = Path(sys.argv[1])
    out = Path(sys.argv[2]) if len(sys.argv) == 3 else HERE / "audio"
    out.mkdir(parents=True, exist_ok=True)

    pinned = {}
    for line in PINNED_FILE.read_text().splitlines():
        digest, name = line.split()
        pinned[name] = digest
    documented = set(re.findall(r"^((?:dig|step)_[a-z]+\d+\.wav)\b", SOUNDS_TXT.read_text(), re.M))

    lib = load_vorbisfile()
    total = 0
    for target, source in SOUNDS:
        src = mtg / SOUND_DIR / source
        digest = hashlib.sha256(src.read_bytes()).hexdigest()
        if pinned.get(source) != digest:
            sys.exit(f"{source}: SHA-256 {digest} passt nicht zu sources.sha256")
        if target not in documented:
            sys.exit(f"{target}: fehlt in SOUNDS.txt")
        samples, rate = decode_ogg(lib, src)
        samples, cut = shorten(resample(samples, rate))
        write_wav(out / target, samples)
        size = check_wav(out / target)
        total += size
        print(f"{target:18} <- {source:30} {rate:5} Hz  {len(samples) / RATE:5.3f} s"
              f"{'  gekuerzt' if cut else ''}  {size} Byte")
    if set(pinned) != {s for _, s in SOUNDS}:
        sys.exit("sources.sha256 nennt andere Originale als die Tabelle SOUNDS")
    extra = sorted(p.name for p in out.glob("*.wav") if p.name not in {t for t, _ in SOUNDS})
    if extra:
        sys.exit(f"unerwartete WAV-Dateien in {out}: {extra}")
    if documented != {t for t, _ in SOUNDS}:
        sys.exit(f"SOUNDS.txt nennt Dateien, die nicht erzeugt werden: {sorted(documented - {t for t, _ in SOUNDS})}")
    if total > MAX_TOTAL:
        sys.exit(f"zusammen {total} Byte, erlaubt {MAX_TOTAL}")
    print(f"{len(SOUNDS)} Dateien, zusammen {total} Byte")


if __name__ == "__main__":
    main()
