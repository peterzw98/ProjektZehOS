# Audio Phase 2: Oberfläche, ClassiCube, SDL3, Doku

Teil von [Audio-Plan](2026-12-08-audio-plan.md). Verträge und Dienst (`AudioService`, `AudioMixer`) stehen in der Übersicht und in Phase 1.

## AUD-5 `UiSlider`

**Rolle:** junior. **Branch:** `task/audio-5-slider`. **Braucht:** nichts.

**Dateien:** neu `ProjektZeh/UI/UiSlider.cs` (abgeleitet von `UiControl` wie `UiButton`), `ProjektZeh.Tests/UiTests.cs`, `ProjektZeh.Tests/ProjektZeh.Tests.csproj`.

```csharp
internal sealed class UiSlider : UiControl
{
    public int Value { get; set; }            // 0..100, geklemmt
    public Action<int>? Changed;              // nur bei tatsächlicher Änderung
}
```

Bedienung: Klick oder Ziehen auf der Spur setzt `Value` nach der x-Position (linker Rand 0, rechter Rand 100); Pfeil links/rechts ±5, Pos1 0, Ende 100
(nur mit Fokus). Deaktiviert: keine Reaktion. Zeichnen mit `UiPainter` und der Akzentfarbe; Fokusrahmen wie `UiButton`.

**Tests:** `Slider_ClickMiddle_Sets50`, `Slider_DragBeyondRight_Clamps100`, `Slider_ArrowRight_Adds5`, `Slider_ArrowLeftAtZero_StaysZero`,
`Slider_HomeEnd`, `Slider_Disabled_Ignores`, `Slider_SameValue_DoesNotRaiseChanged`.

**Abnahme:** Hosttests grün.

## AUD-6 Einstellungen „Ton“

**Rolle:** engineer. **Branch:** `task/audio-6-einstellungen`. **Braucht:** AUD-2, AUD-5.

**Dateien:** `ProjektZeh/Graphics/DesktopSettings.cs`, `ProjektZeh/Apps/Settings/SettingsApp.cs`, die Stelle, die `DesktopPreferences` beim Anmelden lädt
(dort `AudioService.Apply` rufen), `ProjektZeh.Tests/DesktopSettingsTests.cs`, `ProjektZeh.Tests/SettingsAppTests.cs`.

- `DesktopSettings`: `public int Volume { get; init; } = 80;` und `public bool Muted { get; init; }`. Textform `volume=<0..100>` und `muted=<bool>` nach dem
  vorhandenen Muster in `Parse` (ungültige Werte behalten den Standard).
- `SettingsApp`: `public const int SoundPage = 2;`, Seitentitel „Ton“. Inhalt von oben nach unten:

```
Ton
Ausgabegerät: hda                      (ohne Gerät: "Kein Audiogerät gefunden", Regler deaktiviert)
Lautstärke   [=========|------]  60
[ ] Stumm            [ Testton ]
Programme
  ClassiCube  [==============|-]  90
  (ohne Ströme: "Kein Programm spielt gerade Ton.")
```

  Lautstärke und Stumm wirken sofort (`AudioService.Apply`) und werden über `preferences.Apply` gespeichert. „Testton“ ruft `PlayTestTone`; ein Fehler
  erscheint als Statuszeile. Unter „Programme“ je `OwnerName` aus `CopyStreams` ein Regler (höchstens 6 Zeilen), der `Volume` aller Ströme dieses
  Besitzers setzt; diese Werte werden nicht gespeichert.

**Tests:** `Parse_ReadsVolumeAndMuted`, `Parse_InvalidVolume_KeepsDefault` (`volume=140`, `volume=x` → 80), `Serialize_RoundTripsSound`,
`SoundPage_SliderChangesMasterVolume`, `SoundPage_MuteTogglesMixer`, `SoundPage_WithoutDevice_DisablesControls`,
`SoundPage_ListsStreamOwnersOnce` (zwei Ströme desselben Besitzers → eine Zeile), `Login_AppliesSavedVolume`.

**Abnahme:** Hosttests grün; im Gast: Lautstärke 30 und Stumm setzen, neu starten, anmelden → Seite zeigt 30 und Stumm, `audio status` ebenso.

## AUD-7 Lautsprecher in der Taskleiste

**Rolle:** engineer. **Branch:** `task/audio-7-taskleiste`. **Braucht:** AUD-6.

**Dateien:** `ProjektZeh/Graphics/Desktop.cs`, `ProjektZeh/Graphics/AppIcons.cs` (Symbole Lautsprecher und Lautsprecher stumm), `ProjektZeh/Graphics/DesktopMetrics.cs`,
passende Desktop-Tests.

Symbol rechts in der Taskleiste neben der Uhr; nur sichtbar, wenn `AudioService.IsAvailable`. Linksklick öffnet darüber ein kleines Feld mit `UiSlider`
und Schaltfläche „Stumm“; Klick außerhalb oder Esc schließt es. Rechtsklick öffnet die Einstellungen auf `SoundPage`. Änderungen laufen über denselben
Weg wie in AUD-6 (wirken sofort, werden gespeichert).

**Tests:** `Taskbar_HidesSpeakerWithoutDevice`, `Taskbar_SpeakerClick_OpensVolumePopup`, `VolumePopup_SliderChangesVolumeAndSaves`,
`VolumePopup_ClickOutside_Closes`, `Taskbar_MutedShowsMutedIcon`.

**Abnahme:** Hosttests grün; im Gast Foto der Taskleiste mit Symbol und geöffnetem Feld; Wechsel zur Textshell (F4/Esc) und zurück lässt das Feld
geschlossen und den Wert erhalten.

## AUD-8 Freie Sounds für ClassiCube

**Rolle:** scientist. **Branch:** `task/audio-8-sounds`. **Braucht:** nichts.

**Dateien:** neu `pkgs/classicube/audio/*.wav`, neu `pkgs/classicube/SOUNDS.txt`, neu `pkgs/classicube/audio/sources.sha256`,
neu `pkgs/classicube/build_sounds.py` (Muster `experiments/ClassiCube.Wasi/texpack/build_texpack.py`).

Für jede der neun Gruppen (wood, gravel, grass, stone, metal, glass, cloth, sand, snow) je zwei bis vier Dateien `dig_<gruppe><n>.wav` und
`step_<gruppe><n>.wav`. Format: PCM s16 Little Endian, Mono, 44100 Hz, höchstens 1 s, zusammen höchstens 3 MiB.

- Lizenz nur CC0, CC BY oder CC BY-SA (3.0 oder 4.0), mit belegter Herkunft aus einer Primärquelle. Erste Quelle prüfen: die Sounds von Minetest Game
  (das Texturpaket nutzt es schon; Lizenz je Datei in dessen `README`/`license.txt`). Nichts von Mojang, nichts aus `misc/cc_audio.zip` oder vom
  ClassiCube-Ressourcenserver.
- `SOUNDS.txt`: je Datei Quelle (URL mit Commit oder Version), Originalname, Urheber, Lizenz, Bearbeitung (Umwandlung, Kürzen).
- `build_sounds.py` erzeugt die WAVs reproduzierbar aus den Originalen (Prüfsummen in `sources.sha256`); Originale werden nicht eingecheckt.

**Abnahme:** Jede WAV-Datei hat das Format oben (Prüfung mit dem Python-Modul `wave` im Skript); jede hat einen Eintrag in `SOUNDS.txt`; ein zweiter
Lauf von `build_sounds.py` liefert bytegleiche Dateien. Lizenztexte, die noch nicht im Paket liegen, sind benannt (AUD-9 legt sie ins Paket).

## AUD-9 ClassiCube mit Ton (Paket 2.1.0)

**Rolle:** engineer, Läufe: Clerk. **Branch:** `task/audio-9-classicube`. **Braucht:** AUD-3, AUD-8.

**Dateien:** neu `pkgs/classicube/Audio_ZehOS.c`, neu `pkgs/classicube/patches/0006-zehos-audio.patch` (nur nativ, wie 0005), `pkgs/classicube/build.sh`,
`pkgs/classicube/manifest.toml` (`version = "2.1.0"`, `release = 1`), `pkgs/classicube/package.toml`, `pkgs/classicube/README.md`,
`scripts/tests/test_classicube_pkg.py`, `scripts/test-classicube-native-guest.py`.

- **Patch 0006** (`src/Core.h`): im Block `__ZEHOS__` `CC_BUILD_NOSOUNDS` entfernen, `CC_BUILD_NOMUSIC` behalten, `#define CC_AUD_BACKEND_ZEHOS 6` neben
  den anderen Backends und `DEFAULT_AUD_BACKEND CC_AUD_BACKEND_ZEHOS`. Die Patches 0001 bis 0004 bleiben unverändert.
- **`Audio_ZehOS.c`** (Vorlage `src/Audio_Null.c` für die Funktionsliste, `src/Audio_WinMM.c` für `AUDIO_COMMON_VOLUME`):
  `struct AudioContext { int fd; int channels, sampleRate, volume; cc_int16* pending; cc_uint32 pendingSize, pendingOffset; };`
  - `AudioBackend_Init` liefert `true`; `Audio_Init` öffnet `/dev/dsp` mit `O_WRONLY | O_NONBLOCK | O_CLOEXEC`; Fehler → `errno` als `cc_result`.
  - `SoundContext_PlayData`: Format mit `SNDCTL_DSP_CHANNELS`/`SNDCTL_DSP_SPEED` setzen (Rate = `Audio_AdjustSampleRate`), Lautstärke über
    `ApplyVolume` auf eine Kopie anwenden, Kopie als `pending` merken, sofort so viel schreiben wie geht.
  - `SoundContext_PollBusy`: schreibt den Rest von `pending` weiter; `*isBusy` ist wahr, solange `pending` nicht leer ist oder `SNDCTL_DSP_GETODELAY` > 0.
  - `SoundContext_FastPlay` liefert immer `true`. `AudioBackend_Tick` ruft für alle offenen Kontexte das Weiterschreiben (das Spiel ist kooperativ
    und darf nie blockieren). `Audio_Close`: `SNDCTL_DSP_RESET`, `close`, `pending` freigeben.
  - Die `StreamContext_*`-Funktionen (Musik) liefern `ERR_NOT_SUPPORTED`. `-EAGAIN` ist kein Fehler; `-ENODEV` beim Öffnen führt zu einer einzigen
    Chatzeile „Kein Audiogerät“, das Spiel läuft stumm weiter.
- **`build.sh`:** `Audio_ZehOS.c` nach `src/` kopieren; `audio/default.zip` mit `mkzip` aus `/recipe/audio/*.wav` (sortiert) nach
  `/output/files/usr/share/classicube/audio/default.zip`; `SOUNDS.txt` und neue Lizenztexte nach `usr/share/licenses/classicube/`; `SOURCES.txt` ergänzen.
- **`test_classicube_pkg.py`:** prüft, dass 0006 nur unter `pkgs/classicube/patches` liegt und jede WAV in `SOUNDS.txt` steht.
- **Gastprobe** (`test-classicube-native-guest.py`, neuer Schritt, QEMU mit WAV-Backend wie `test-audio-guest.py`): Einzelspieler, Block abbauen →
  in der Aufnahme folgt innerhalb von 2 s ein Abschnitt mit Spitze über 1000; Options → Sounds-Lautstärke 0, erneut abbauen → kein solcher Abschnitt.

**Abnahme:** Paket baut zweimal bytegleich (`pkgs/README.md`); Gastprobe grün (KVM oder WHPX), auch ohne `-device intel-hda` (stumm, eine Chatzeile);
Bildrate mit Ton nicht schlechter als 10 % gegenüber `TEST=1` ohne Ton; `README.md` des Pakets nennt Ton, Grenzen und Lizenzen. Veröffentlichung im
Branch `packages` ist nicht Teil des Pakets.

## AUD-10 Dokumentation

**Rolle:** junior. **Branch:** `docs/audio-doku`. **Braucht:** AUD-4, AUD-9.

- `docs/PAKETE_ERSTELLEN.md`: Abschnitt „Ton“ mit dem Vertrag `/dev/dsp` (Tabelle aus der Übersicht, Grenzen, Beispiel `dsptone.c`); die Sätze
  „kein Audio“ bei SDL anpassen, sobald AUD-11 gemergt ist. `docs/LINUX_ABI.md`: Gerät und ioctls.
- `docs/COSMOS_SUPPORT.md`: Abschnitt „Audio“ aus dem Befund von AUD-0 vervollständigen (QEMU, VMware, offene Punkte).
- `README.md`: Bedienung (Seite „Ton“, Taskleiste, `audio`), QEMU-Angaben für hörbaren Ton, VMware-Hinweis.
- `ROADMAP.md`: Ton als erledigte bzw. offene Punkte nach tatsächlichem Prüfstand.

**Abnahme:** jede Aussage ist durch einen gemergten PR oder ein Prüfprotokoll gedeckt; Befehle wurden ausgeführt.

## AUD-11 SDL3 mit Audio

**Rolle:** engineer, Läufe: Clerk. **Branch:** `task/audio-11-sdl3`. **Braucht:** AUD-3.

**Dateien:** `pkgs/sdl3/build.sh` und `pkgs/sdl3-dev/build.sh` (`-DSDL_AUDIO=ON -DSDL_OSS=ON -DSDL_DUMMYAUDIO=ON -DSDL_DISKAUDIO=OFF`, alle übrigen
Audio-Backends ausdrücklich `OFF`), beide `manifest.toml` (`release` + 1), `pkgs/sdl3-beispiele/` (neues Beispiel `ton.c`: Fenster, Leertaste spielt
0,5 s Sinus 523 Hz über `SDL_OpenAudioDeviceStream`), `scripts/tests/test_sdl3_pkg.py`, `deploy/native-builder/README.md`.

SDL bleibt bei 3.4.22 (kein Versionswechsel). Prüfen, dass der Builder `sys/soundcard.h` aus `musl-dev` findet und `SDL_AUDIO_DRIVER_OSS` in
`SDL_build_config.h` gesetzt ist. `sdl2-compat` braucht keinen Neubau.

**Abnahme:** `readelf -d libSDL3.so` zeigt weiter nur musl und `libzehos`; Beispiel `ton` im Gast: Leertaste → 523 Hz in der WAV-Aufnahme
(`audio_wav_check.py <wav> 523 0.4`); ohne Audiogerät startet das Beispiel und meldet den Fehler von `SDL_GetError` auf stdout; die vorhandenen
SDL-Gasttests bleiben grün.
