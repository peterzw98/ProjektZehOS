#!/usr/bin/env python3
"""AUD-4: Gastprobe Audio unter QEMU (Intel HDA, WAV-Aufnahme des Gasttons).

Das ISO braucht -p:ZehOSLinuxRun=true (Standard) und das oeffentliche Gegenstueck von --key in -p:ZehOSPackageKeyPath.
--build ist optional: Ordner mit der Bauausgabe von scripts/build-native-package.py fuer pkgs/audio-test (audio-test/files);
ohne ihn wird pkgs/audio-test/dsptone.c mit musl-gcc statisch uebersetzt (gleicher Aufruf wie pkgs/audio-test/build.sh).
Schritte im Gast (WAV-Abschnitte ueber die Dateigroesse zwischen den Schritten, geprueft mit audio_wav_check.check):
  1. audio test                            -> 440 Hz, 0,8 s
  2. audio volume 0, audio test            -> Abschnitt mindestens 0,8 s lang und ohne Spitze ueber 1000 (leer = Fehlschlag)
  3. audio volume 80, audio-test installieren, dsptone -> 660 Hz, 0,8 s
  4. dsptone 2 (Eltern und Kind spielen gleichzeitig) -> Lauf endet (exit 0), Kernel bedienbar (pkg antwortet), 660 Hz
  5. shutdown endet sauber (QEMU beendet sich selbst)
ZEHOS_QEMU_SMP setzt die CPU-Zahl. Temporaere Dateien unter .tools/audio-guest/, am Ende geloescht (bei Fehlschlag bleiben sie).
"""
import argparse
import array
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import time
import uuid
import wave

sys.path.insert(0, str(Path(__file__).resolve().parent))
import audio_wav_check
import sysroot_guest

ROOT = Path(__file__).resolve().parents[1]
HEADER = 44  # Das WAV-Backend von QEMU schreibt einen 44-Byte-Kopf und haengt PCM an.
SETTLE = 3.0  # Sekunden, bis ein Ton (1 s) samt Puffer in der Datei steht.


def raw_wav(path: Path) -> tuple[bytes, int, int]:
    """PCM-Rest (ohne Kopf) samt Kanalzahl und Rate; der Kopf ist waehrend des Laufs noch nicht fertig, die Zahlen stehen aber."""
    data = path.read_bytes()
    channels, rate = struct.unpack_from("<HI", data, 22)
    return data[HEADER:], channels, rate


def section(path: Path, start: int, end: int) -> tuple[bytes, int, int]:
    pcm, channels, rate = raw_wav(path)
    return pcm[start:end], channels, rate


def tone_in(path: Path, start: int, end: int, hz: float, seconds: float, work: Path) -> bool:
    pcm, channels, rate = section(path, start, end)
    cut = work / "abschnitt.wav"
    with wave.open(str(cut), "wb") as out:
        out.setnchannels(channels)
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(pcm[:len(pcm) // (2 * channels) * 2 * channels])
    return audio_wav_check.check(str(cut), hz, seconds)


def peak_in(path: Path, start: int, end: int) -> int:
    pcm, _, _ = section(path, start, end)
    samples = array.array("h")
    samples.frombytes(pcm[:len(pcm) // 2 * 2])
    return max(map(abs, samples), default=0)


def muted_ok(path: Path, start: int, end: int, seconds: float) -> bool:
    """Stumm UND gespielt: Der Abschnitt muss mindestens `seconds` Stille enthalten, sonst hat audio test nichts getan."""
    pcm, channels, rate = section(path, start, end)
    # Das Tonende von Schritt 1 kann im QEMU-WAV-Puffer (<=4 KB) noch in diesen Abschnitt rutschen: Spitze erst ab 0,1 s pruefen.
    skip = int(0.1 * rate) * channels * 2
    return len(pcm) >= seconds * rate * channels * 2 and peak_in(path, start + skip, end) <= audio_wav_check.SPITZE


def build_dsptone(work: Path, build: Path | None) -> Path:
    if build is not None:
        return build / "audio-test/files/usr/bin/dsptone"
    out = work / "dsptone"
    subprocess.run(["musl-gcc", "-static", "-O2", "-Wall", "-Wextra", "-Werror", str(ROOT / "pkgs/audio-test/dsptone.c"), "-lm",
                    "-o", str(out)], check=True)
    return out


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", required=True, type=Path)
    parser.add_argument("--key", required=True, type=Path, help="privater Testschluessel (PEM)")
    parser.add_argument("--build", type=Path)
    parser.add_argument("--accel", choices=("tcg", "kvm", "whpx"), default="tcg")
    args = parser.parse_args()
    tools = sysroot_guest.load("audio_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/audio-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    key = args.key.resolve()
    binary = build_dsptone(work, args.build)
    repo = work / "seed/repo1"
    repo.mkdir(parents=True)
    spec = work / "audio-test.toml"
    shutil.copy(ROOT / "pkgs/audio-test/manifest.toml", spec)
    sysroot_guest.add(key, repo, spec, {"usr/bin/dsptone": binary,
                                      "usr/share/licenses/audio-test/COPYING": ROOT / "pkgs/audio-test/COPYING"})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    wav = work / "gast.wav"
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None,
                          extra=["-audiodev", f"wav,id=a0,path={wav}", "-device", "intel-hda", "-device", "hda-duplex,audiodev=a0"])
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    failed = None

    def size() -> int:
        return max(wav.stat().st_size - HEADER, 0) if wav.exists() else 0

    def run(line: str, expected: str | None = None) -> None:
        mark = guest.mark()
        guest.qmp.line(line)
        if expected:
            guest.wait(expected, 30, mark)  # Beleg, dass der Befehl lief; sonst RuntimeError/TimeoutError = FAIL
        time.sleep(SETTLE)

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        marks = [size()]
        run("audio test", "Testton gespielt.")  # 1
        marks.append(size())
        run("audio volume 0")
        marks.append(size())
        run("audio test", "Testton gespielt.")  # 2
        marks.append(size())
        run("audio volume 80")
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1,", 300)
        guest.pkg("install --from /data/repo1 audio-test", "audio-test ", 600)
        marks.append(size())
        sysroot_guest.ran(guest, "run --pkg /usr/bin/dsptone")   # 3
        time.sleep(SETTLE)
        marks.append(size())
        sysroot_guest.ran(guest, "run --pkg /usr/bin/dsptone 2")  # 4
        time.sleep(SETTLE)
        marks.append(size())
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1,", 300)  # Kernel bedienbar
        guest.qmp.line("shutdown")              # 5
        vm.wait(timeout=120)
        guest.log("Gast beendet")
        # Nach dem Ende ist der WAV-Kopf fertig; die Abschnitte kommen aus den Groessen zwischen den Schritten.
        steps = [("1 Testton 440 Hz", lambda: tone_in(wav, marks[0], marks[1], 440, 0.8, work)),
                 ("2 volume 0 stumm", lambda: muted_ok(wav, marks[2], marks[3], 0.8)),
                 ("3 dsptone 660 Hz", lambda: tone_in(wav, marks[4], marks[5], 660, 0.8, work)),
                 ("4 zwei dsptone 660 Hz", lambda: tone_in(wav, marks[5], marks[6], 660, 0.8, work))]
        for name, check in steps:
            if not check():
                raise RuntimeError(f"Schritt {name}: Aufnahme passt nicht ({wav})")
            print(f"audio {name}: ok", flush=True)
        print(f"AUDIO_GUEST PASS {args.accel} smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}")
    except (RuntimeError, TimeoutError, subprocess.TimeoutExpired) as error:
        failed = error
        print(f"AUDIO_GUEST FAIL {error}; {work}", file=sys.stderr)
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
    if failed is None:
        shutil.rmtree(work, ignore_errors=True)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
