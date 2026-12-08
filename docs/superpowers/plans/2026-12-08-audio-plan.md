# Audio für ZehOS und ClassiCube: Plan mit Arbeitspaketen

Stand 8. Dezember 2026, gelesen auf `master` 48db76a7e. Auftrag Peter (Terminal, 8.12.): ClassiCube soll Ton bekommen, dazu ein Audio-Interface mit
Einstellungen. Status: Plan von Peter am 8.12. im Terminal bestätigt; die Umsetzung ist nicht beauftragt, Blöcke sind noch nicht angelegt.

Phasen: [0 Nachweis](2026-12-08-audio-phase0-nachweis.md), [1 Kernel](2026-12-08-audio-phase1-kernel.md),
[2 Oberfläche, ClassiCube, SDL3](2026-12-08-audio-phase2-oberflaeche-apps.md).

## Ziel

1. ZehOS gibt Ton über das HD-Audio-Gerät der VM aus (QEMU, VMware), mit systemweiter Lautstärke und Stummschaltung.
2. Native Programme (Paket v2) spielen PCM über `/dev/dsp` (OSS-Teilmenge); mehrere Programme gleichzeitig, der Kernel mischt.
3. Einstellungen: Seite „Ton“ (Lautstärke, Stumm, Testton, Gerät, Lautstärke je Programm), Lautsprecher in der Taskleiste, Shellbefehl `audio`.
4. ClassiCube nativ (`classicube` 2.1.0) spielt Abbau- und Schrittgeräusche aus frei lizenzierten Dateien; die Regler im Spielmenü wirken.
5. SDL3 bekommt Audio über denselben Weg (`sdl3` r2), damit spätere Ports (Doom) nichts Eigenes brauchen.

**Nicht-Ziele:** Aufnahme (Mikrofon), Musik in ClassiCube (`CC_BUILD_NOMUSIC` bleibt), Doom-Sound, AC97/USB-Audio,
Lautstärketasten der Tastatur, echte Hardware.

## Belegte Fakten

| Punkt | Stand | Quelle |
| --- | --- | --- |
| Ton in ZehOS | keiner: kein Kernelcode, `/dev/zehos` ohne Audio, SDL3 mit `-DSDL_AUDIO=OFF` | `git grep -i audio` auf master; `pkgs/sdl3/build.sh:40` |
| ClassiCube | Commit `2b01bee8` (15.11.2026); Upstream 53 Commits weiter, Release 1.4.0 vom 18.11. Ton per `CC_BUILD_NOSOUNDS`/`NOMUSIC` und `Audio_Null` aus | `pkgs/classicube/build.sh`, `patches/0001`, GitHub-Vergleich 8.12. |
| Survival | gibt es in ClassiCube nicht (Klon von Minecraft **Classic**, nur Bauen); im Quelltext nur ein Kommentar zu „survival test maps“ | `grep -ri survival src/` am Commit |
| Cosmos-Audio | Fork 3.0.97-zehos.6-smp.22 enthält `HdAudioDriver` (Intel HDA, PCI 04/03), `AudioManager`, `AudioPlayer`, `AudioStream`, `ToneAudioStream`; `CosmosEnableAudio` ist im SDK standardmäßig `true` | Branch `cosmos` @ 4b740657, `src/Cosmos.Kernel.System/Audio/`, `Sdk.props:48` |
| Gerätemodell | ein Player je Ausgabe (`AudioDevice.TryClaim`), kein Mischer; `AudioStream` darf endlos sein; Ring 4 × 4096 Byte; Standard 48 kHz Stereo s16; 8–192 kHz kodierbar | `AudioDevice.cs`, `HdAudioState.cs`, `HdAudioStreamFormat.cs` |
| QEMU | Cosmos startet mit `-device intel-hda -device hda-duplex[,audiodev=…]`; Backend `wav` schreibt eine Datei, `none` verwirft | `QemuLauncher.cs:1041` |
| VMware | `sound.present = "FALSE"` | `scripts/start-vmware.ps1:64` |
| ClassiCube-Sounds | lädt `audio/default.zip`, sonst `audio/classicube.zip`; Dateien `dig_<gruppe><n>.wav`, `step_<gruppe><n>.wav`, Gruppen wood gravel grass stone metal glass cloth sand snow, höchstens 10 je Gruppe | `src/Audio.c:23,32,120,248` |
| Sound-Lizenz | Upstream-Sounds (`misc/cc_audio.zip`, Download) sind Mojang bzw. ungeklärt: nicht verwenden | `docs/superpowers/specs/2026-11-16-classicube-lizenz.md` |
| SDL3 OSS | Treiber `src/audio/dsp/` öffnet `/dev/dsp`, nutzt `GETFMTS`, `SETFMT`, `CHANNELS`, `SPEED`, `SETFRAGMENT`, `GETOSPACE`, `write`; CMake `SDL_OSS` | SDL `release-3.4.0`, `SDL_dspaudio.c`, `CMakeLists.txt:326` |

Im Gast ist bisher **nichts** davon belegt; das klärt Phase 0 vor allem anderen.

## Ansätze

| Ansatz | Bewertung |
| --- | --- |
| A: eigene ioctls an `/dev/zehos` plus `libzehos`-Funktionen | bindet Ton an ein Fenster, SDL bräuchte einen eigenen Audiotreiber als Patch |
| **B: `/dev/dsp` mit OSS-Teilmenge, Mischer im Kernel (gewählt)** | SDL3 und fertige Programme laufen ohne Patch, Header kommt aus musl (`sys/soundcard.h`), kein `libzehos`-Release nötig |
| C: Mischen im Programm, ein exklusiver Strom | zwei Programme könnten nie gleichzeitig tönen; keine Lautstärke je Programm |

## Aufbau

```
Programm (ClassiCube, SDL3)  --write/ioctl-->  /dev/dsp (LinuxDspDevice, je open ein Strom)
                                                    |
Einstellungen, Taskleiste, Shell  ---->  AudioService --> AudioMixer (48 kHz Stereo s16, Lautstärke, Stumm)
                                                    |
                                    CosmosAudioOutput: endloser AudioStream --> AudioManager.Primary (hda)
```

Plattformunabhängig (Hosttests): `ProjektZeh/Audio/AudioMixer.cs`, `AudioService.cs`, `ProjektZeh/Processes/Syscalls/DspProtocol.cs`.
Cosmos-Adapter (kein Hostbuild): `ProjektZeh/Audio/CosmosAudioOutput.cs`.

## Vertrag Mischer (verbindlich für alle Pakete)

```csharp
namespace ProjektZeh.Audio;

internal sealed class AudioMixer
{
    public const int OutputRate = 48000, OutputChannels = 2, StreamRingBytes = 131072, MaxStreams = 32, MaxStreamsPerOwner = 16;
    public int MasterVolume { get; set; }            // 0..100, Werte außerhalb werden geklemmt; Standard 80
    public bool Muted { get; set; }
    public AudioMixerStream? Open(int ownerId, string ownerName);   // null über einer Grenze
    public void Close(AudioMixerStream stream);
    public void Read(Span<byte> destination);        // füllt immer ganz (Stille ohne Daten); Länge durch 4 teilbar
    public int CopyStreams(Span<AudioStreamInfo> destination);      // Zahl der offenen Ströme, für die Oberfläche
}

internal sealed class AudioMixerStream
{
    public int OwnerId { get; }
    public string OwnerName { get; }
    public int Volume { get; set; }                  // 0..100, Standard 100
    public int Channels { get; }                     // 1 oder 2, Standard 2
    public int Rate { get; }                         // 8000..48000, Standard 48000
    public bool TrySetFormat(int channels, int rate);  // false außerhalb der Grenzen oder bei nicht leerem Ring
    public int Write(ReadOnlySpan<byte> frames);     // nimmt ganze Frames, 0 bei vollem Ring, wartet nie
    public int WritableBytes { get; }
    public int PendingBytes { get; }
    public void Drop();                              // verwirft den Ring
}

internal readonly record struct AudioStreamInfo(int OwnerId, string OwnerName, int Volume);
```

Samples immer s16 Little Endian. Mischen: Mono wird auf beide Kanäle gelegt, andere Raten linear interpoliert (Position 16.16 Festkomma),
Summe in `int`, mal `Volume/100` je Strom, mal `MasterVolume/100`, auf `short` geklemmt. `Muted` liefert Nullen, die Ringe laufen trotzdem leer.
Alle Zugriffe unter einem `lock` (Schreiber: Syscall-Threads auf mehreren CPUs; Leser: Wiedergabe-Thread).

## Vertrag `/dev/dsp` (verbindlich für AUD-3, AUD-9, AUD-11)

Zeichengerät, nur Ausgabe. Je `open` ein `AudioMixerStream` des Prozesses; `close` gibt ihn frei. `open` zum Lesen: `-EACCES`; ohne Audiogerät:
`-ENODEV`; über `MaxStreamsPerOwner`: `-EMFILE`; über `MaxStreams`: `-EBUSY`. Keine `capability` nötig (wie `/dev/zehos`).

| ioctl (`sys/soundcard.h`) | Nummer x86-64 | Verhalten |
| --- | --- | --- |
| `SNDCTL_DSP_RESET` | `0x00005000` | `Drop()` |
| `SNDCTL_DSP_SYNC` | `0x00005001` | wartet, bis `PendingBytes == 0` (abbrechbar, `-EINTR`) |
| `SNDCTL_DSP_SPEED` | `0xC0045002` | Rate auf 8000..48000 klemmen, setzen, tatsächlichen Wert zurückschreiben |
| `SNDCTL_DSP_SETFMT` | `0xC0045005` | schreibt immer `AFMT_S16_LE` (`0x10`) zurück |
| `SNDCTL_DSP_CHANNELS` | `0xC0045006` | 1 oder 2 (sonst 2), tatsächlichen Wert zurückschreiben |
| `SNDCTL_DSP_SETFRAGMENT` | `0xC004500A` | angenommen, ohne Wirkung |
| `SNDCTL_DSP_GETFMTS` | `0x8004500B` | `AFMT_S16_LE` |
| `SNDCTL_DSP_GETOSPACE` | `0x8010500C` | `audio_buf_info {fragments, fragstotal, fragsize, bytes}` mit `fragsize = 4096`, `bytes = WritableBytes` |
| `SNDCTL_DSP_GETODELAY` | `0x80045017` | `PendingBytes` |

Andere Nummern: `-ENOTTY`, geprüft vor dem Lesen des Arguments. Die Nummern vor der Umsetzung gegen `sys/soundcard.h` aus `musl-dev` prüfen; bei
Abweichung gilt der Header, und diese Tabelle wird korrigiert. `SPEED`/`CHANNELS` bei nicht leerem Ring: erst `Drop()`, dann setzen.

`write`: nimmt ganze Frames. Blockierend wartet es, bis alles geschrieben ist (abbrechbar); mit `O_NONBLOCK` liefert es die geschriebene Zahl oder
`-EAGAIN`. `poll` meldet `POLLOUT` ab einem freien Frame. `read`: `-EINVAL`.

## Arbeitspakete

| ID | Inhalt | Rolle | Branch | Braucht |
| --- | --- | --- | --- | --- |
| AUD-0 | Nachweis: Testton im Gast (QEMU, VMware), Startkonfiguration | engineer, Läufe: Clerk | `task/audio-0-nachweis` | – |
| AUD-1 | `AudioMixer` mit Hosttests | engineer | `task/audio-1-mixer` | – |
| AUD-2 | `AudioService`, `CosmosAudioOutput`, Start in `Kernel.cs` | senior | `task/audio-2-ausgabe` | AUD-0, AUD-1 |
| AUD-3 | `/dev/dsp`: `DspProtocol`, `LinuxDspDevice`, open/ioctl/poll | senior | `task/audio-3-dsp` | AUD-1 |
| AUD-4 | Shellbefehl `audio`, Gasttest `scripts/test-audio-guest.py` | engineer, Läufe: Clerk | `task/audio-4-shell-test` | AUD-2 |
| AUD-5 | `UiSlider` | junior | `task/audio-5-slider` | – |
| AUD-6 | Einstellungen: `DesktopSettings` (`volume`, `muted`), Seite „Ton“ | engineer | `task/audio-6-einstellungen` | AUD-2, AUD-5 |
| AUD-7 | Lautsprecher in der Taskleiste mit Regler | engineer | `task/audio-7-taskleiste` | AUD-6 |
| AUD-8 | freie Sounds für ClassiCube: Auswahl, Lizenznachweis, WAV-Dateien | scientist | `task/audio-8-sounds` | – |
| AUD-9 | ClassiCube: `Audio_ZehOS.c`, Patch 0006, Paket 2.1.0 | engineer, Läufe: Clerk | `task/audio-9-classicube` | AUD-3, AUD-8 |
| AUD-10 | Doku: `PAKETE_ERSTELLEN.md`, `LINUX_ABI.md`, `COSMOS_SUPPORT.md`, `README.md`, `ROADMAP.md` | junior | `docs/audio-doku` | AUD-4, AUD-9 |
| AUD-11 | SDL3 mit Audio (`SDL_OSS`), `sdl3` r2, Beispiel mit Ton | engineer, Läufe: Clerk | `task/audio-11-sdl3` | AUD-3 |

## Nebeneinander

| Welle | Gleichzeitig | Warum es nicht kollidiert |
| --- | --- | --- |
| 1 | AUD-0, AUD-1, AUD-5, AUD-8 | getrennte Dateien: Skripte/Probe, `ProjektZeh/Audio/AudioMixer.cs`, `ProjektZeh/UI/UiSlider.cs`, `pkgs/classicube/audio/` |
| 2 | AUD-2, AUD-3 | AUD-2: `Audio/`, `Kernel.cs`; AUD-3: `Processes/Syscalls/`, `Processes/Vfs/`. Beide ergänzen `ProjektZeh.Tests.csproj` (je eine Zeile, Konflikt trivial) |
| 3 | AUD-4, AUD-6, AUD-9, AUD-11 | `Shell/` und `scripts/`; `Graphics/DesktopSettings.cs` und `Apps/Settings/`; `pkgs/classicube/`; `pkgs/sdl3*/` |
| 4 | AUD-7, AUD-10 | `Graphics/Desktop.cs`; nur Doku |

Höchstens drei bauende Läufe gleichzeitig auf einem Rechner; der Reviewer baut nicht. Gastläufe macht der Clerk bzw. der Engineer selbst.

## Tor

Audio gilt als fertig, wenn `scripts/test-audio-guest.py` in QEMU grün ist (Testton und `/dev/dsp`-Programm in der WAV-Aufnahme), ClassiCube 2.1.0 im
Gast hörbar bzw. in der Aufnahme nachweisbar Geräusche spielt, die Seite „Ton“ Lautstärke und Stumm über einen Neustart behält und die
Recovery-Textshell unverändert startet. VMware ist geprüft oder ausdrücklich als offen geführt.

## Offen, Entscheidung Peter

| Frage | Vorschlag | Blockiert |
| --- | --- | --- |
| ClassiCube auf den Upstream-Stand (53 Commits, 1.4.0) heben? | getrennt und später; ist ein Abhängigkeitsupdate und für Ton nicht nötig | nichts |
| Survival-Modus | nicht in diesem Plan: ClassiCube hat keinen. Wege wären ein eigener Patch (Leben, Inventar, Gegner: großes Projekt) oder ein anderes Spiel wie Luanti (braucht OpenGL) | nichts |
| Veröffentlichung `classicube` 2.1.0 und `sdl3` r2 im Branch `packages` | nach dem Tor, je eigener Auftrag (Merge veröffentlicht sofort) | Auslieferung |
| Ändert AUD-0 etwas am Cosmos-Fork (falls der Treiber im Gast nicht spielt)? | nur nach `docs/regeln/COSMOS_PATCHES.md` und mit Freigabe | AUD-2 |
