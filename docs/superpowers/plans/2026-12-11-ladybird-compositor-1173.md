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

## Behebung (`ui-zehos-22`)

Ohne GPU skaliert `YUVData::to_scaled_bitmap` die Y-, U- und V-Ebenen bilinear auf die Zielgröße (SSSE3, 7-Bit-Gewichte, Streifen zu 32 Zeilen) und wandelt erst dann nach BGRx; Skia kopiert 1:1. Die Farbe wird dabei ebenfalls interpoliert, bisher wurde sie beim Umrechnen verdoppelt.

Der bisherige Weg bleibt für GPU, HDR, mehr als 8 Bit, RGB-Ebenen, gedrehte, gespiegelte oder verzerrte Videos, `NearestNeighbor` und Ziele über 4096x2304 Pixel.

## Messung in ZehOS

**Stufen (je ein Lauf mit Messpunkten, `-p:ZehOSVideoProbe=true`, Messpunkte aus `task/lb-messpunkte-1173`).** KVM, 4 vCPUs, 4 GB, Ryzen 7 9800X3D, Clip `vp9-1080p60` (20 s) in einem Fenster 1918x867, Video auf 1280x720 gezeichnet. Kernel: `master` 8469cd59 mit dem Diagnose-Umweg für `sysretq` auf AMD (nie mergen, siehe #1173-Blocker von agent-second-senior2), auf beiden Seiten gleich. Lastmittel beim Lauf 4,9 bzw. 6,7: Auf dem Rechner liefen andere Arbeiten, **das ist keine saubere Messung**, die Größenordnung ist aber eindeutig.

| Stufe (Median je Bild) | vorher (r6) | nachher (`ui-zehos-22`) |
| --- | --- | --- |
| `comp.yuv_rgba` | 5,97 ms | 3,57 ms (skalieren und wandeln) |
| `comp.skia_zeichnen` | 20,67 ms | 0,24 ms |
| `comp.malen_gesamt` | 25,58 ms | 3,30 ms |
| Bilder vom Compositor abgegeben | 23,8/s | 48,7/s |
| Bilder im Fenster (`ui.bild_abstand`) | 14,0/s | 22,7/s |
| `requestVideoFrameCallback` auf der Seite | 36,8/s | 48,7/s |
| Decoder (`dec.abstand`) | 60,1/s | 60,1/s |

Der größte Posten (Skias bilineares Skalieren, 20,67 von 25,58 ms, also 81 % der Malzeit) ist damit weg. Dass `comp.malen_gesamt` nachher (3,30 ms) unter `comp.yuv_rgba` (3,57 ms) liegt, ist kein Widerspruch: Jede Stufe hat ihren eigenen Median über ihre eigenen Aufrufe. `comp.yuv_rgba` läuft nur, wenn ein neuer Videoframe umgerechnet wird; `comp.malen_gesamt` zählt jeden Malvorgang, auch die, die das schon skalierte Bild aus dem `DisplayListRasterCache` nur kopieren oder gar kein neues Videobild enthalten. Diese billigen Durchgänge ziehen den Median von `comp.malen_gesamt` unter den der Umrechnung. Neuer Engpass: Der Compositor gibt rund 49 Bilder/s ab, das Fenster zeigt nur rund 23/s; `comp.puffer_beim_client` (20 ms Median) zeigt, dass der Compositor auf die Freigabe des Fensterpuffers wartet (Schritte 10 bis 13). Das Frontend selbst braucht nur rund 1 ms je Bild plus 2 ms für `zehos_present`; die Wartezeit liegt im 16-ms-Abfragetakt (`main.cpp:1199`) und im Weg über den Kernel. Das ist ein eigenes Paket.

**Vorher/nachher je fünf Läufe** (ohne Messpunkte, normales ISO, im Wechsel vorher/nachher, unter `team/messung.lock`). KVM (QEMU 11.1.4), 4 vCPUs, 4 GB, Ryzen 7 9800X3D, gleicher Kernel und gleicher Clip wie oben. Lastmittel beim Start 1,9 bis 2,7 (Teamdienste liefen mit, kein anderer Gast). Werte je Lauf aus der Testseite:

| Lauf | rAF/s vorher | rAF/s nachher | rVFC/s vorher | rVFC/s nachher | rVFC-Abstand p95 vorher | nachher | QEMU-CPU vorher | nachher |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 49,8 | 60,0 | 38,2 | 48,9 | 45,1 ms | 35,7 ms | 107 % | 88 % |
| 2 | 49,1 | 60,0 | 38,2 | 49,6 | 45,2 ms | 34,4 ms | 106 % | 87 % |
| 3 | 49,3 | 59,9 | 37,2 | 49,8 | 47,1 ms | 34,6 ms | 111 % | 87 % |
| 4 | 49,3 | 60,1 | 37,6 | 49,6 | 45,4 ms | 33,9 ms | 105 % | 88 % |
| 5 | 49,7 | 60,0 | 37,5 | 49,2 | 48,0 ms | 34,4 ms | 111 % | 88 % |
| **Mittel** | **49,4** | **60,0** | **37,7** | **49,4** | 46,2 ms | 34,6 ms | 108 % | 88 % |

In allen zehn Läufen: 20 s abgespielt, 1203 bis 1205 Bilder dekodiert, 0 verworfen; `mediaStep` p50 17 ms auf beiden Seiten, p95 50 ms vorher, 34 ms nachher. `requestAnimationFrame` erreicht nachher die vollen 60/s, `requestVideoFrameCallback` steigt um 31 % auf rund 49/s, die Gastlast sinkt um rund ein Fünftel. Die Streuung je Seite liegt unter 1/s, die Seiten überlappen nicht. 60 Bilder/s im Fenster erreicht das Paket noch nicht; der Rest liegt im Fensterpuffer-Engpass oben (eigenes Paket).

## Tests

- Hosttest `pkgs/ladybird/tests/chrome-draw/test-plane-scaler.cpp`: Skalar- und SSSE3-Weg gleich, größte Abweichung 2, Prüfsumme `3411a5c3` bei `-march=x86-64` und `x86-64-v2`.
- `Tests/Compositor/TestYUVData.cpp` (Teil des Patches) lief im Ladybird-Bau (`TestCompositor`, Alpine-Builder, alle 7 Suiten bestanden, in `TestYUVData` 4 Fälle). Vergleich mit Skia über 4:2:0, 4:2:2, 4:4:4, Studio- und Vollbereich, verkleinert, vergrößert, 1:1 und mit halben Pixeln: größte Abweichung 5 je Farbkanal (1:1: 0). Die Grenze im Test ist 8, wie bei den großen Formaten oben gemessen.
- Ohne eigenen Test: `draw_video_frame_scaled_in_memory` im `DisplayListPlayerSkia`, der Bildspeicher im `DisplayListRasterCache` und die Übernahme des BGRx-Bitmaps durch Skia. Belegt sind sie nur durch die Gastläufe oben.

## Grenzen und offene Punkte

- **Speicher:** Das skalierte Bild im `DisplayListRasterCache` (`scaled_image`, bis rund 38 MB bei 4096x2304) bleibt stehen, solange die Videosenke besteht, auch wenn das Video danach auf den alten Weg zurückfällt (zum Beispiel gedreht, `pixelated` oder ein HDR-Frame). Je Bild wird außerdem das volle Zielbitmap gerechnet, auch wenn das Ziel größtenteils außerhalb des sichtbaren Bereichs liegt.
- **Fensterpuffer:** Der 16-ms-Abfragetakt im Frontend (`main.cpp:1199`) begrenzt die Bilder im Fenster auf rund 23/s; eigenes Paket.
- **Nicht geprüft:** VMware, echte Hardware, Intel-Host, 8 vCPUs, TCG.
