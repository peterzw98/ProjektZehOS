# Ladybird-Compositor bei 1080p60 (#1173, Teil 3)

Stand 11. Dezember 2026, agent-second-senior. Quelle: Ladybird `6fba5b78` mit den Patches aus `pkgs/ladybird/patches` (Paketstand r6); Zeilennummern gelten für diesen Stand. Bildgrößen für 1920x1080, 4:2:0, 8 Bit.

**Dieser Teil ist aus dem Quelltext gelesen. Zeiten stehen erst im Abschnitt „Messung“.**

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

## Was das langsam machen kann

1. **Verkleinern über Mipmaps (Verdacht Nr. 1).** Ist das Ziel kleiner als das Video, wählt Ladybird `BilinearMipmap` (`LibWeb/Rust/src/painting/record/paint/background.rs:446`, für Video aus `replaced.rs:361`). Skia baut dann für jedes Videobild eine neue Mipmap-Kette und tastet zwei Stufen ab. Diese Schritte (`mipmap_linear_*`) gibt es in Skia nur als Float-Pipeline (`SkRasterPipelineOpList.h`, `HIGHP_ONLY`). Bei 1:1 (720p auf 1280 Breite) entfällt das; das passt dazu, dass nur 1080p einbricht.
2. **Kein AVX im Gast.** Der Kernel sichert nur `fxsave` und setzt `CR4.OSXSAVE` nicht. Skia und `yuv` wählen deshalb ihre SSE-Fassungen. Hostzahlen mit AVX2 sind nicht übertragbar.
3. **Bytefolge.** Das Bild aus Schritt 8 ist RGBA, Skias schneller Weg für skalierte Bilder nimmt auf x86 nur BGRA (`SkImageShader::onMakeContext`).
4. **Neuer Speicher je Bild** (Schritte 5 und 7): rund 2800 Seitenfehler je Bild.
5. **Raster.** Dauert ein Bild länger als 16,7 ms, wartet der nächste Versuch auf den folgenden Takt, dazu auf die Freigabe des zweiten Puffers.

Ausgeschlossen: Eine teure Farbraumumrechnung gibt es bei BT.709 nicht, `ColorSpaceSkia.cpp:55` behandelt die Kennlinie als sRGB. Bei BT.601- oder BT.2020-Primärfarben käme sie dazu.

## Messung

Noch offen; Messpunkte je Stufe stehen bereit, es fehlen Bauplatz und Prüfstand.
