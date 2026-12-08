# Audio Phase 1: Kernel

Teil von [Audio-Plan](2026-12-08-audio-plan.md). Die Verträge „Mischer“ und „`/dev/dsp`“ dort sind verbindlich; hier stehen Dateien, Tests und Abnahme.
Hosttests: `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

## AUD-1 `AudioMixer`

**Rolle:** engineer. **Branch:** `task/audio-1-mixer`. **Braucht:** nichts.

**Dateien:** neu `ProjektZeh/Audio/AudioMixer.cs` (enthält `AudioMixer`, `AudioMixerStream`, `AudioStreamInfo`), neu `ProjektZeh.Tests/AudioMixerTests.cs`,
`ProjektZeh.Tests/ProjektZeh.Tests.csproj` (eine `Compile Include`-Zeile).

**Tests** (Frames als `short`-Paare links/rechts; Hilfsfunktion im Test wandelt nach Bytes):

| Test | Eingabe | Erwartung |
| --- | --- | --- |
| `Read_WithoutStreams_FillsSilence` | Puffer 16 Byte mit `0xFF` vorbelegt | alle 16 Byte 0 |
| `Read_PassesStereo48k` | ein Strom, Master 100, Frames (1000, −1000), (2000, −2000) | genau diese Frames, danach Stille |
| `Read_AppliesMasterVolume` | wie oben, Master 50 | (500, −500), (1000, −1000) |
| `Read_AppliesStreamVolume` | Master 100, `Volume` 25, Frame (1000, 1000) | (250, 250) |
| `Read_Muted_IsSilentAndDrains` | `Muted`, ein Frame geschrieben, 4 Byte gelesen | Nullen; `PendingBytes == 0` |
| `Read_ClampsSum` | zwei Ströme je (20000, −20000) | (32767, −32768) |
| `Read_MonoToStereo` | Strom 1 Kanal, 48000 Hz, Samples 100, 200 | (100, 100), (200, 200) |
| `Read_Resamples24kLinear` | Strom 1 Kanal, 24000 Hz, Samples 0, 1000, 2000 | erste vier Frames (0,0), (500,500), (1000,1000), (1500,1500) |
| `Write_FullRing_ReturnsZero` | 131072 Byte geschrieben, dann 4 weitere | zweites `Write` liefert 0 |
| `Write_TakesWholeFramesOnly` | Stereo, 6 Byte | liefert 4 |
| `TrySetFormat_RejectsOutOfRange` | (3, 48000), (2, 7999), (2, 48001) | jeweils `false`, Format unverändert |
| `TrySetFormat_RejectsWhilePending` | ein Frame im Ring, dann (1, 22050) | `false`; nach `Drop()` `true` |
| `Open_EnforcesLimits` | 16 Ströme für Besitzer 1, dann ein 17.; 32 Ströme über zwei Besitzer, dann ein 33. | jeweils `null` |
| `Close_FreesSlot` | Grenze erreicht, einer geschlossen | `Open` liefert wieder einen Strom |
| `MasterVolume_Clamps` | 150, −5 | 100, 0 |
| `CopyStreams_ReportsOwners` | zwei Ströme (7, "classicube"), (9, "doom") | Rückgabe 2, beide Einträge mit `Volume` 100 |

**Abnahme:** Hosttests grün. Kein `unsafe`, keine Allokation in `Read` und `Write` (Ringe werden bei `Open` angelegt).

## AUD-2 `AudioService` und Cosmos-Ausgabe

**Rolle:** senior. **Branch:** `task/audio-2-ausgabe`. **Braucht:** AUD-0 (Befund), AUD-1.

**Dateien:** neu `ProjektZeh/Audio/AudioService.cs`, neu `ProjektZeh/Audio/CosmosAudioOutput.cs` (nicht im Hostbuild), `ProjektZeh/Kernel.cs`,
neu `ProjektZeh.Tests/AudioServiceTests.cs`, `ProjektZeh.Tests/ProjektZeh.Tests.csproj`.

```csharp
internal interface IAudioOutputDevice          // Grenze zur Hardware; im Test ein Mock
{
    string? DeviceName { get; }          // null ohne Gerät
    bool Start(AudioMixer mixer);        // false, wenn das Gerät das Format ablehnt
}

internal sealed class AudioService(AudioMixer mixer, IAudioOutputDevice output)
{
    public AudioMixer Mixer { get; }
    public bool IsAvailable { get; }                 // nach erfolgreichem Start()
    public string DeviceName { get; }                // Gerätename oder "Kein Audiogerät"
    public ResultErr Start();                        // einmal beim Boot; ohne Gerät Fehler mit Ursache, kein Wurf
    public ResultErr PlayTestTone();                 // 440 Hz, 1 s, Amplitude 8000, über einen eigenen Mischerstrom (ownerId 0, "System")
    public void Apply(int volume, bool muted);       // setzt Mixer.MasterVolume und Mixer.Muted
}
```

`CosmosAudioOutput`: private `AudioStream`-Unterklasse (`Format = AudioFormat.Stereo16`, `SampleRate = 48000`, `Depleted = false`,
`Read` ruft `mixer.Read` und liefert `destination.Length`), gestartet mit `AudioManager.TryStartPlayback(stream, null, out _)`. Ohne
`AudioManager.Primary` liefert `DeviceName` null. Weicht der Befund aus AUD-0 ab (etwa: endloser Strom geht nicht), den dort belegten Weg nehmen und
im PR begründen.

`Kernel.cs`: `AudioService` nach den Treibern anlegen und `Start()` rufen; ein Fehler wird einmal protokolliert, der Boot läuft weiter. Der Dienst geht
an Desktop und Shell wie die anderen Dienste. Kein Start im Recovery-Build.

**Tests:** `Start_WithoutDevice_ReportsError` (Mock `DeviceName == null` → `!IsOK()`, `IsAvailable == false`, `DeviceName == "Kein Audiogerät"`),
`Start_WithDevice_IsAvailable`, `PlayTestTone_WritesOneSecond` (nach dem Aufruf liefert `Mixer.Read` in 48000 Frames Werte ungleich 0, Spitze
6400 ± 1 bei Master 80), `PlayTestTone_WithoutDevice_Fails`, `Apply_SetsMixer`.

**Abnahme:** Hosttests grün; nativer Build; Gastlauf mit dem QEMU-Aufruf aus Phase 0 (ohne Probe) startet, Protokoll nennt das Gerät genau einmal;
ohne `-device intel-hda` startet der Kernel mit einer Protokollzeile „Kein Audiogerät“.

## AUD-3 `/dev/dsp`

**Rolle:** senior. **Branch:** `task/audio-3-dsp`. **Braucht:** AUD-1 (läuft parallel zu AUD-2; der Mischer genügt).

**Dateien:** neu `ProjektZeh/Processes/Syscalls/DspProtocol.cs` (Nummern, `audio_buf_info`, Klemmen; plattformunabhängig),
neu `ProjektZeh/Processes/Syscalls/LinuxDspDevice.cs`, `ProjektZeh/Processes/Syscalls/LinuxFileSyscalls.cs` (open, Muster `OpenZehos`),
`ProjektZeh/Processes/Syscalls/LinuxSyscallsTerminal.cs` (ioctl, Muster `DoZehosIoctl`), `ProjektZeh/Processes/Vfs/LinuxFileSystem.cs` (Pfad `/dev/dsp`,
Gerätenummer makedev(14, 3), Eigenschaft `AudioMixer? Audio`), `ProjektZeh/Runtime/CosmosLinuxRun.cs` (Mischer an den Lauf geben),
neu `ProjektZeh.Tests/DspProtocolTests.cs`, `ProjektZeh.Tests/LinuxDspDeviceTests.cs`.

```csharp
internal static class DspProtocol
{
    public const uint Reset = 0x00005000, Sync = 0x00005001, Speed = 0xC0045002, SetFmt = 0xC0045005, Channels = 0xC0045006,
        SetFragment = 0xC004500A, GetFmts = 0x8004500B, GetOSpace = 0x8010500C, GetODelay = 0x80045017;
    public const int FormatS16Le = 0x10, FragmentSize = 4096, BufInfoSize = 16;
    public static bool KnownRequest(ulong request);
    public static int ClampRate(int rate);            // 8000..48000
    public static int ClampChannels(int channels);    // 1 bleibt 1, alles andere 2
    public static void WriteBufInfo(Span<byte> dest, int writableBytes);  // fragments = bytes / 4096, fragstotal = 32, fragsize = 4096, bytes
}

internal sealed class LinuxDspDevice : ILinuxPollable, ILinuxStatusFlags   // Schnittstellen wie LinuxZehosDevice, soweit nötig
{
    internal LinuxDspDevice(AudioMixer mixer, AudioMixerStream stream, bool nonBlocking);
    public long Ioctl(uint request, Span<byte> arg, ILinuxAbort? abort);
    public long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort);
    public long ReadAs(Span<byte> dst, ILinuxAbort? abort);   // -EINVAL
    public short PollEvents(short events);
    public void Close();                                       // mixer.Close(stream), genau einmal
}
```

**Tests:**

- `DspProtocolTests`: `KnownRequest` wahr für die neun Nummern, falsch für `0x80045018` und für `ZehosDeviceProtocol.IocCreate`;
  `ClampRate(4000) == 8000`, `ClampRate(44100) == 44100`, `ClampRate(96000) == 48000`; `ClampChannels(1) == 1`, `(2) == 2`, `(6) == 2`, `(0) == 2`;
  `WriteBufInfo` mit 10000 → `2, 32, 4096, 10000` als vier Little-Endian-`int`.
- `LinuxDspDeviceTests`: `Speed_WritesBackClampedRate` (Argument 96000 → Rückgabe 0, Argument enthält 48000, `stream.Rate == 48000`);
  `SetFmt_AlwaysS16` (Argument 8 → `0x10`); `Channels_Mono`; `Write_NonBlocking_FullRing_ReturnsEagain`;
  `Write_NonBlocking_PartialWrite_ReturnsCount`; `Write_Blocking_AbortReturnsEintr` (Mock `ILinuxAbort`);
  `Poll_ReportsPollOutWhenRoom`; `Reset_DropsPending`; `GetODelay_ReportsPending`; `UnknownIoctl_ReturnsEnotty`; `Read_ReturnsEinval`;
  `Close_Twice_ClosesStreamOnce`; `Speed_WithPendingData_DropsFirst`.
- In den vorhandenen Syscall-Tests (Muster der `/dev/zehos`-Tests): `open("/dev/dsp", O_WRONLY)` ohne Mischer → `-ENODEV`; `O_RDONLY` → `-EACCES`;
  17. open eines Prozesses → `-EMFILE`; Prozessende schließt alle Ströme (`CopyStreams` liefert danach 0).

**Sicherheit:** Jede Länge und jeder Zeiger des Programms wird an der Syscall-Grenze geprüft (vorhandene `IUserMemory`-Wege benutzen); ein Programm kann
nur seine eigenen Ströme erreichen; `ownerName` ist die Paket-`id` des Laufs.

**Abnahme:** Hosttests grün; nativer Build. Gastnachweis in AUD-4.

## AUD-4 Shellbefehl `audio` und Gasttest

**Rolle:** engineer, Läufe: Clerk. **Branch:** `task/audio-4-shell-test`. **Braucht:** AUD-2 (Gasttest Teil 2 zusätzlich AUD-3).

**Dateien:** neu `ProjektZeh/Shell/AudioShellCommands.cs` (Muster `PowerShellCommands.cs`: `Commands`-Eigenschaft, Ausgabe über `ITextOutput`), Anmeldung
in der Befehlstabelle wie die anderen `*ShellCommands`, neu `ProjektZeh.Tests/AudioShellCommandsTests.cs`, neu `scripts/test-audio-guest.py`,
neu `pkgs/audio-test/` (C-Programm `dsptone.c`: öffnet `/dev/dsp`, 22050 Hz Mono, schreibt 1 s Sinus 660 Hz, `SNDCTL_DSP_SYNC`, Ende; Rezept nach `pkgs/README.md`).

| Eingabe | Ausgabe |
| --- | --- |
| `audio` oder `audio status` | `Gerät: hda`, `Lautstärke: 80`, `Stumm: nein`, `Ströme: 0` (ohne Gerät: `Gerät: Kein Audiogerät`) |
| `audio volume 35` | setzt und meldet `Lautstärke: 35`; `audio volume 101`, `audio volume x` → Verwendungshinweis, Wert unverändert |
| `audio mute on` / `off` | `Stumm: ja` / `nein` |
| `audio test` | spielt den Testton, `Testton gespielt.`; ohne Gerät die Fehlermeldung des Dienstes |

Die Shell ändert nur den laufenden Wert; gespeichert wird über die Einstellungen (AUD-6).

**Tests:** je Tabellenzeile ein Test mit Mock-`IAudioOutputDevice`, dazu `Help_ListsAudio`.

**`scripts/test-audio-guest.py`** (`--iso`, `--key`, `--build`, `--accel`; Muster `scripts/test-classicube-native-guest.py`): startet QEMU mit
`-audiodev wav,id=a0,path=<temp>.wav -device intel-hda -device hda-duplex,audiodev=a0` und Wegwerfplatte, dann
(1) `audio test` → `audio_wav_check` 440 Hz, 0,8 s; (2) `audio volume 0`, `audio test` → kein weiterer Abschnitt über Spitze 1000;
(3) `audio volume 80`, Paket `audio-test` installieren und starten → 660 Hz, 0,8 s; (4) zwei `dsptone` gleichzeitig → Lauf endet, Kernel bedienbar;
(5) `shutdown` endet sauber. Temporäre Dateien unter `.tools/`, am Ende gelöscht.

**Abnahme:** Hosttests grün; `test-audio-guest.py` grün mit 1 und 4 CPUs (TCG oder WHPX/KVM); Recovery-Build startet.
