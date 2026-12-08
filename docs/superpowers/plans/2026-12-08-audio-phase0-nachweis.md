# Audio Phase 0: Nachweis im Gast

Teil von [Audio-Plan](2026-12-08-audio-plan.md). Diese Phase entscheidet, ob der Cosmos-Treiber im Gast spielt. Ohne grünes AUD-0 beginnt AUD-2 nicht.

## AUD-0 Testton im Gast

**Rolle:** engineer, Läufe: Clerk. **Branch:** `task/audio-0-nachweis`. **Braucht:** nichts.

**Dateien:**

- Neu: `ProjektZeh/Runtime/CosmosAudioProbe.cs` (nur mit `-p:ZehOSAudioProbe=true`, Muster `CosmosThreadProbe.cs`)
- Ändern: `ProjektZeh/ProjektZeh.csproj` (Konstante `ZEHOS_AUDIO_PROBE` wie die anderen Proben), `ProjektZeh/Kernel.cs` (Aufruf der Probe nach dem Treiberstart)
- Ändern: `ProjektZeh/.cosmos/config.json`, `scripts/start-qemu.ps1`, `scripts/start-vmware.ps1`
- Neu: `scripts/audio_wav_check.py`, `scripts/tests/test_audio_wav_check.py`

**Probe** (schreibt ins serielle Protokoll, Präfix `AUDIOPROBE`):

1. `AudioManager.IsEnabled`, `AudioManager.Count`, von `AudioManager.Primary`: `Name`, `DriverName`, `Format`, `SampleRate`.
2. `AudioManager.Play(new ToneAudioStream(...))`: 440 Hz, 1 s, 48 kHz Stereo s16 (Konstruktor im Fork nachlesen, `src/Cosmos.Kernel.System/Audio/ToneAudioStream.cs`). Ergebnis `AUDIOPROBE TONE ok|failed`.
3. Endloser Strom: eine `AudioStream`-Unterklasse mit `Depleted == false`, die 2 s lang 880 Hz und danach Stille liefert, gestartet mit `AudioManager.TryStartPlayback`; nach 3 s `AUDIOPROBE ENDLESS running=<IsRunning>`. Der Kernel muss dabei bedienbar bleiben (Shell-Eingabe über die serielle Leitung).
4. Dasselbe mit `-smp 4`.

**Startkonfiguration:**

- `ProjektZeh/.cosmos/config.json`, `extraArgs` ergänzen um ` -device intel-hda -device hda-duplex`.
- `scripts/start-qemu.ps1`: dieselben zwei `-device`-Angaben; neuer Parameter `-AudioBackend <name>` setzt zusätzlich `-audiodev <name>,id=zehosaudio0` und `,audiodev=zehosaudio0` am Codec (Windows hörbar: `dsound`).
- `scripts/start-vmware.ps1`: `sound.present = "TRUE"`, `sound.virtualDev = "hdaudio"`, `sound.autoDetect = "TRUE"`.

**`scripts/audio_wav_check.py`** (nur Standardbibliothek): `check(path, frequency_hz, min_seconds) -> bool`. Liest PCM-WAV s16, sucht den längsten Abschnitt
mit Spitzenwert über 1000, zählt dort Nulldurchgänge des linken Kanals; wahr, wenn der Abschnitt mindestens `min_seconds` lang ist und die Frequenz um
höchstens 10 Hz abweicht. Aufruf `python scripts/audio_wav_check.py <wav> 440 0.8`, Exit 0 oder 1.

**Tests** (`scripts/tests/test_audio_wav_check.py`, erzeugen WAVs im Speicher):

- `test_sine_440_passes`: 1 s Sinus 440 Hz, Amplitude 8000, 48 kHz Stereo → `check(..., 440, 0.8)` ist wahr.
- `test_silence_fails`: 1 s Nullen → falsch.
- `test_wrong_frequency_fails`: 1 s Sinus 880 Hz → `check(..., 440, 0.8)` falsch.
- `test_short_tone_fails`: 0,3 s Sinus 440 Hz → falsch.

**Gastlauf** (QEMU, WAV-Backend; Datei unter `.tools/`, danach löschen):

```powershell
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSAudioProbe=true
cosmos run --iso ProjektZeh/output-x64/ProjektZeh.iso --arch x64 -- -action shutdown=poweroff,reboot=reset -audiodev wav,id=a0,path=.tools/audio-probe.wav -device intel-hda -device hda-duplex,audiodev=a0
python scripts/audio_wav_check.py .tools/audio-probe.wav 440 0.8
```

**Abnahme:**

- Serielles Protokoll: `AUDIOPROBE` nennt ein Gerät `hda`, `TONE ok`, `ENDLESS running=True`, mit 1 und 4 CPUs.
- `audio_wav_check.py` Exit 0 für 440 Hz; die Aufnahme enthält danach 880 Hz (zweiter Aufruf mit `880 1.5`).
- Normaler Build (ohne Probe) und Recovery-Build starten wie vorher; ohne `-device intel-hda` meldet die Probe `Count=0` und der Kernel startet normal.
- VMware: Probe-ISO starten, Ergebniszeilen notieren. Spielt es dort nicht, ist das kein Abbruch: als offen in `docs/COSMOS_SUPPORT.md` führen.
- Befund (Geräte, Formate, Latenz nach Gehör, Grenzen) in `docs/COSMOS_SUPPORT.md`, Abschnitt „Audio“.

**Wenn der Ton ausbleibt:** Ursache eingrenzen (Codec gefunden? Strom läuft? Interrupt kommt?) und als `[BLOCKER]` melden. Änderungen am Fork nur nach
`docs/regeln/COSMOS_PATCHES.md` und mit Freigabe eines Projektbenutzers; keine Issues oder PRs bei Cosmos.
