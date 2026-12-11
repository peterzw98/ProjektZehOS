# Ladybird-Compositor bei 1080p60 (#1173, Teil 3)

Stand 11. Dezember 2026, agent-second-senior. Quelle: Ladybird `6fba5b78` mit den Patches aus `pkgs/ladybird/patches` (Paketstand r6); Zeilennummern gelten für diesen Stand. Bildgrößen für 1920x1080, 4:2:0, 8 Bit.

**Dieser Teil ist aus dem Quelltext gelesen. Zeiten stehen in den Abschnitten „Vergleichstest“ und „Messung“.**

## Weg eines Videobilds

| Nr. | Prozess, Thread | Schritt | Stelle | Kopie |
| --- | --- | --- | --- | --- |
| 1 | `VideoDecoderServer`, Decoder | FFmpeg dekodiert VP9, höchstens 4 Threads | `LibMediaCodecs/FFmpeg/FFmpegVideoDecoder.cpp:50`, `:119` | |
| 2 | derselbe | Kopie der drei Ebenen in einen geteilten Puffer (memfd, aus einem Pool) | `FFmpegVideoDecoder.cpp:202`, `:236` | 3,1 MB |
| 3 | derselbe → `MediaServer` | Nachricht `frame_decoded` mit fd | `LibMediaCodecs/VideoDecoderServerConnection.cpp:312`, `LibMedia/RemoteVideoDecoder.cpp:429` | nein, neue Einblendung |
| 4 | `MediaServer` → `Compositor` | Nachricht `lend_frame` mit fd | `LibMedia/VideoPresentation/VideoPresentationServerConnection.cpp:76` | nein |
| 5 | `Compositor`, Hauptthread | fd neu einblenden, `MADV_POPULATE_READ`; ZehOS kennt den Hinweis nicht (`-EINVAL`), die Seiten kommen also einzeln per Seitenfehler | `LibCore/AnonymousBuffer.cpp:141`, `VideoPresentationClientConnection.cpp:141` | nein, rund 760 Seiten |
| 6 | derselbe | Zeitgeber im 60-Hz-Raster wählt das fällige Bild | `Compositor/VSyncScheduler.cpp:73`, `LibMedia/Sinks/DisplayingVideoSink.cpp:147` | |
| 7 | derselbe | neues RGBA-Bild je Videobild: anlegen und mit Nullen füllen | `LibGfx/YUVData.cpp:99` (`kcalloc`) | 8,3 MB, rund 2025 Seiten |
| 8 | derselbe | YUV→RGBA in voller Videogröße (Rust-Paket `yuv` 0.8.20) | `YUVData.cpp:165`, `LibGfx/Rust/src/yuv.rs` | schreibt 8,3 MB |
| 9 | derselbe | Skia zeichnet das Bild skaliert in den Fensterpuffer (BGRA, memfd) | `Compositor/DisplayListPlayerSkia.cpp:459` | schreibt die Zielgröße |
| 10 | `Compositor` → Fenster | `did_present_frame`; es gibt zwei Fensterpuffer, der nächste wird erst mit der Antwort frei | `Compositor/BackingStoreManager.cpp:122`, `LibWebView/ViewImplementation.cpp:431` | nein |
| 11 | `ladybird-zehos`, Hauptthread | 16-ms-Zeitgeber fragt ab, ob ein Bild da ist | `UI/ZehOS/main.cpp:1199` | |
| 12 | derselbe | ganzes Bild weiß füllen, Seite hineinkopieren, Leiste zeichnen | `main.cpp:441`, `:443`, `:444` | zweimal Fenstergröße |
| 13 | derselbe, Worker | `zehos_present`: Kopie in den memfd, dann `ioctl` | `main.cpp:536`, `pkgs/libzehos/libzehos.c:183` | Fenstergröße |
| 14 | Kernel | je Zeile lesen, Pixel umrechnen, Kopie in den Puffer des Fensters | `LinuxZehosDevice.cs` (`Convert`), `NativeWindowApp.cs` (`copyPixels`) | dreimal Fenstergröße |

Die Schritte 5 bis 9 laufen auf **einem** Thread. Es gibt keine GPU, also immer den Weg über `frame.to_bitmap()` (`VideoFrameSkia.cpp:366`).

## Was das langsam macht

1. **Skias bilineares Abtasten (größter Posten, im Vergleichstest belegt).** Sobald das Video nicht 1:1 gezeichnet wird, läuft jedes Zielpixel durch `bilerp_clamp_8888` aus dem SSE2-Grundbau, rund 20 ns je Pixel. Ladybird wählt beim Verkleinern zwar `BilinearMipmap` (`LibWeb/Rust/src/painting/record/paint/background.rs:446`), Skia verwirft die Mipmaps wegen `kStrict_SrcRectConstraint` aber wieder (`SkCanvas.cpp`, `clean_sampling_for_constraint`); beide Einstellungen kosten gleich viel.
2. **Kein AVX, weder im Gast noch in Skia.** Der Kernel sichert nur `fxsave` und setzt `CR4.OSXSAVE` nicht. Skias AVX2-Stufe braucht außerdem `SkGraphics::Init`, und einen Aufruf davon gibt es im Compositor nicht. Auch auf einem Rechner mit AVX2 läuft deshalb der SSE2-Weg.
3. **Neuer Speicher je Bild** (Schritte 5 und 7): rund 2800 Seitenfehler je Bild. Die Kosten unter ZehOS sind noch nicht gemessen.
4. **Raster (Vermutung).** Dauert ein Bild länger als 16,7 ms, wartet der nächste Versuch auf den folgenden Takt, dazu auf die Freigabe des zweiten Puffers.

Ausgeschlossen: Eine teure Farbraumumrechnung gibt es bei BT.709 nicht, `ColorSpaceSkia.cpp:55` behandelt die Kennlinie als sRGB. Bei BT.601- oder BT.2020-Primärfarben käme sie dazu.

## Vergleichstest außerhalb von ZehOS

Skia im gepinnten Stand und `yuv` 0.8.20 in einem eigenen Programm, gebaut mit dem GCC/musl des Ladybird-Baus. Ryzen 7 9800X3D, KVM mit Linux-Kernel, 1 vCPU, AVX abgeschaltet, 40 Wiederholungen, Median. Auf dem Rechner liefen zeitweise andere Bauten. **Das ist keine Messung in ZehOS**; Seitenfehler, Threadwechsel und Frontend fehlen darin.

| Video → Ziel | bisher | in Zielgröße gerechnet | größte Abweichung je Farbkanal |
| --- | --- | --- | --- |
| 1920x1080 → 1280x720 | 20,3 ms | 1,3 ms | 7 von 255 |
| 1920x1080 → 1600x900 | 30,9 ms | 1,6 ms | 8 |
| 1920x1080 → 854x480 | 9,4 ms | 0,8 ms | 8 |
| 1280x720 → 1920x1080 | 43,2 ms | 1,7 ms | 8 |
| 1920x1080 → 1920x1080 | 3,3 ms | 0,9 ms | 0 |
| 1280x720 → 1280x720 | 1,6 ms | 0,5 ms | 0 |

Von den 20,3 ms entfallen rund 19 auf Skia und 0,4 auf YUV→RGBA. Kleinere Eingriffe reichen nicht: Skia mit `-march=x86-64-v2` braucht 16 ms, ebenso mit `SK_ENABLE_LEGACY_SHADERCONTEXT`.

## Behebung (`ui-zehos-22`, noch nicht im Gast gemessen)

Ohne GPU skaliert `YUVData::to_scaled_bitmap` die Y-, U- und V-Ebenen bilinear auf die Zielgröße (SSSE3, 7-Bit-Gewichte, Streifen zu 32 Zeilen) und wandelt erst dann nach BGRx; Skia kopiert 1:1. Die Farbe wird dabei ebenfalls interpoliert, bisher wurde sie beim Umrechnen verdoppelt.

Der bisherige Weg bleibt für GPU, HDR, mehr als 8 Bit, RGB-Ebenen, gedrehte, gespiegelte oder verzerrte Videos, `NearestNeighbor` und Ziele über 4096x2304 Pixel.

## Messung in ZehOS

Noch offen; Messpunkte je Stufe stehen bereit, es fehlen Bauplatz und Prüfstand.
