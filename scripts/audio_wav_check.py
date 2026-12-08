"""AUD-0: prueft eine Gast-Aufnahme (PCM-WAV s16) auf einen Ton. Aufruf: audio_wav_check.py <wav> <hz> <min_sekunden>, Exit 0/1."""
import array
import sys
import wave

FENSTER_MS = 100
SPITZE = 1000


def check(path, frequency_hz, min_seconds):
    """Wahr, wenn mindestens min_seconds lang lueckenlos Fenster (100 ms) mit Spitze > 1000 und Frequenz +-10 Hz vorliegen.

    Abweichung vom Plantext ("laengster Abschnitt mit Spitze"): Das QEMU-WAV-Backend schreibt in Pausen nichts, die Toene
    440 und 880 Hz der Probe liegen also ohne Stille hintereinander; deshalb trennt die Frequenz die Abschnitte, nicht die Stille.
    """
    with wave.open(path, "rb") as w:
        if w.getsampwidth() != 2:
            return False
        channels, rate = w.getnchannels(), w.getframerate()
        samples = array.array("h")
        samples.frombytes(w.readframes(w.getnframes()))
    left = samples[::channels]
    step = rate * FENSTER_MS // 1000
    best = run = 0
    for i in range(0, len(left) - step + 1, step):
        win = left[i:i + step]
        # Vorzeichenwechsel zaehlen; ein Rechteck- oder Sinuston hat zwei je Periode.
        crossings = sum(1 for a, b in zip(win, win[1:]) if (a < 0) != (b < 0))
        ok = max(map(abs, win)) > SPITZE and abs(crossings / 2 / (step / rate) - frequency_hz) <= 10
        run = run + 1 if ok else 0
        best = max(best, run)
    return best * step / rate >= min_seconds


if __name__ == "__main__":
    sys.exit(0 if check(sys.argv[1], float(sys.argv[2]), float(sys.argv[3])) else 1)
