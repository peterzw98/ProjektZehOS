import io
import math
import os
import struct
import sys
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import wave

from audio_wav_check import check

RATE = 48000


def sine_wav(hz, seconds, amplitude=8000):
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(RATE)
        data = bytearray()
        for n in range(int(RATE * seconds)):
            s = int(amplitude * math.sin(2 * math.pi * hz * n / RATE))
            data += struct.pack("<hh", s, s)
        w.writeframes(bytes(data))
    buffer.seek(0)
    return buffer


class AudioWavCheckTests(unittest.TestCase):
    def test_sine_440_passes(self):
        self.assertTrue(check(sine_wav(440, 1), 440, 0.8))

    def test_silence_fails(self):
        self.assertFalse(check(sine_wav(440, 1, 0), 440, 0.8))

    def test_wrong_frequency_fails(self):
        self.assertFalse(check(sine_wav(880, 1), 440, 0.8))

    def test_short_tone_fails(self):
        self.assertFalse(check(sine_wav(440, 0.3), 440, 0.8))


if __name__ == "__main__":
    unittest.main()
