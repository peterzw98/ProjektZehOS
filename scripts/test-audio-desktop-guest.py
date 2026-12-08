#!/usr/bin/env python3
"""AUD-6/7: Gastprobe Lautstaerke in Taskleiste und Einstellungen "Ton" (QEMU, Intel HDA, WAV-Aufnahme), 1920x1080.

Ablauf (Fotos und serial.log unter .tools/audio-desktop-guest/<Kennung>/vm/): Konto zweite anlegen; Tonfeld oeffnen, Regler anklicken
(Wert aus zehos-desktop.conf); Stumm; Rechtsklick auf das Symbol -> Seite Ton; reboot -> Werte erhalten; Testton hoerbar nur ungemutet
und bei 30 leiser als bei 80 (zweite); Benutzerwechsel -> eigene Werte je Konto. Koordinaten gelten fuer 1920x1080 (Symbol 1745,1052).
"""
import array, argparse, shutil, struct, sys, time, uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import sysroot_guest

W, H = 1920, 1080
SPEAKER, SLIDER_30, MUTE = (1745, 1052), (1570, 956), (1621, 992)


def peak(path: Path, start: int) -> int:
    data = path.read_bytes()[44 + start:]
    samples = array.array("h"); samples.frombytes(data[:len(data) // 2 * 2])
    return max(map(abs, samples), default=0)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", default="kvm")
    args = parser.parse_args()
    tools = sysroot_guest.load("audio_desktop_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/audio-desktop-guest" / uuid.uuid4().hex[:8]
    (work / "seed").mkdir(parents=True); vm_dir = work / "vm"; vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    wav, port = work / "gast.wav", tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None,
                          extra=["-audiodev", f"wav,id=a0,path={wav}", "-device", "intel-hda", "-device", "hda-duplex,audiodev=a0"])
    g = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    print(work, flush=True)
    try:
        g.wait("Desktop ist bereit", 240); g.connect(); q = g.qmp
        g.login(first=True)

        def right(x, y):
            q.move(x, y, W, H); time.sleep(.2)
            for d in (True, False):
                q.command("input-send-event", {"events": [{"type": "btn", "data": {"down": d, "button": "right"}}]}); time.sleep(.1)

        def conf(tag: str) -> str:
            # Die Shell-Ausgabe steht nur auf dem Bildschirm: Foto, Werte lese ich dort ab.
            g.shell(); q.line("cat .config/zehos/desktop.conf"); q.line("cat zehos-desktop.conf"); time.sleep(2)
            path = g.shot("conf-" + tag); g.desktop(); return path.name

        def tone() -> int:
            g.shell(); start = max(wav.stat().st_size - 44, 0); mark = g.mark(); q.line("audio test"); g.wait("Testton gespielt.", 30, mark)
            time.sleep(3); value = peak(wav, start); g.desktop(); return value

        g.shell(); mark = g.mark(); q.line("user add zweite user"); time.sleep(2); q.line("zweitekennwort1"); time.sleep(6); g.desktop()
        q.click(*SPEAKER, W, H); time.sleep(1); g.shot("feld-80")
        q.click(*SLIDER_30, W, H); time.sleep(1); g.shot("feld-30")
        q.click(*SPEAKER, W, H); time.sleep(1)  # Klick aufs Symbol schliesst
        print("nach Regler:", conf("regler"), flush=True)
        q.click(*SPEAKER, W, H); time.sleep(1); q.click(*MUTE, W, H); time.sleep(1); g.shot("feld-stumm")
        q.click(*SPEAKER, W, H); time.sleep(1); g.shot("symbol-stumm")
        print("nach Stumm:", conf("stumm"), flush=True)
        right(*SPEAKER); time.sleep(2); g.shot("seite-ton-stumm-30")
        print("Spitze stumm:", tone(), flush=True)
        mark = g.mark(); g.shell(); q.line("reboot"); g.wait("Desktop ist bereit", 120, mark); time.sleep(8); g.shot("nach-reboot-login")
        mark = g.mark(); q.line("testkennwort1"); g.wait("Benutzer angemeldet.", 60, mark); time.sleep(3); g.shot("nach-neustart")
        print("nach Neustart:", conf("neustart"), flush=True)
        q.click(*SPEAKER, W, H); time.sleep(1); g.shot("feld-nach-neustart"); q.click(*MUTE, W, H); time.sleep(1); q.click(*SPEAKER, W, H); time.sleep(1)
        print("nach Entstummen:", conf("entstummt"), "Spitze bei 30:", tone(), flush=True)
        mark = g.mark(); g.shell(); q.line("logout"); g.wait("Benutzer abgemeldet.", 30, mark); time.sleep(1)
        mark = g.mark(); q.line("zweite"); time.sleep(.5); q.line("zweitekennwort1"); g.wait("Benutzer angemeldet.", 60, mark); time.sleep(2)
        g.desktop(); g.shot("zweite-desktop"); q.click(*SPEAKER, W, H); time.sleep(1); g.shot("zweite-feld")
        q.click(*SPEAKER, W, H); time.sleep(1)
        right(*SPEAKER); time.sleep(2); g.shot("zweite-seite-ton")
        print("Spitze bei 80 (zweite):", tone(), flush=True)
    finally:
        if vm.poll() is None: vm.terminate()
    return 0


if __name__ == "__main__":
    sys.exit(main())
