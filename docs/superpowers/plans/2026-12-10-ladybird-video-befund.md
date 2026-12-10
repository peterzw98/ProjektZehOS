# Video und YouTube in Ladybird: Befund und Prüfstand (#1156)

Stand 10. Dezember 2026. Ziel (Peter): YouTube mit VP9/AV1 und Opus. H.264 und AAC bleiben wegen der Patente draußen.

## Ergebnis

| Punkt | Vorher (`ladybird` 0.0.0-r5) | Ursache | Nachher |
| --- | --- | --- | --- |
| Ton | stumm | `AudioServer` ohne Backend gebaut | `ui-zehos-21-ton.patch`: 440-Hz-Testton in der Aufnahme, im laufenden Abspielen (3 Abschnitte, 13 s, 13 s, 2 s) keine Lücke ab 2 ms |
| Netz | 206 KiB/s je Verbindung | Netzworker holte 4096 Byte je Runde | 2967 KiB/s (`task/lb-netz-tempo-1156`) |
| VP9 720p über das Netz | 171 Bilder in 12,1 s (Soll 363) | das Netz, nicht der Decoder: vorab geladen 362 Bilder | 363 Bilder, 0 verloren |
| YouTube über 60 s | Abbruch „Something went wrong“ | siehe unten | siehe unten |

MSE ist vorhanden; YouTube wählt von sich aus AV1 und Opus (720p60). Im Paket sind vp8, vp9, av1 (dav1d), theora, vorbis, opus, flac, mp3, pcm. EME/DRM gibt es nicht.

## YouTube: Abbruch nach 60 Sekunden

Ohne `TZ` meldete Ladybird jeder Seite UTC, obwohl die Desktopuhr Europe/Berlin zeigt. Serie im Wechsel, je Lauf ein frischer Gast, dasselbe Video (`aqz-KE-bpKQ`), 75 s, Einwilligung abgelehnt:

| | gültige Läufe | lief weiter | abgebrochen | ungültig (Einwilligung stand noch davor) |
| --- | --- | --- | --- | --- |
| UTC (bisher) | 3 | 0 | 3 | 1 |
| `TZ=Europe/Berlin` | 3 | 3 (Puffer 101 s, 29 bis 37 von rund 4757 Bildern verloren) | 0 | 1 |

Der Zusammenhang ist deutlich, aber die Fallzahl klein, und YouTubes Seite ist nicht einsehbar. Vor der Serie brach einmal auch mit Berlin ein zweites Video in derselben Sitzung ab. Die Zone ist also eine belegte Verbesserung, keine bewiesene alleinige Ursache. `TZ` nennt nur die Zone, die der Desktop ohnehin zeigt; eine Prüfung des Browsers durch YouTube wird nicht umgangen.

Mit allen drei Änderungen (Netz, `TZ`, Ton): bisher 2 von 2 Läufen über 75 s ohne Abbruch, Puffer 101 s, 10 und 33 von rund 4760 Bildern verloren, YouTube misst 22 bis 24 Mbit/s statt 0,8, Ton in der Aufnahme durchgehend (80 s). Weitere Läufe folgen.

Der Abbruch ist kein Absturz von `WebContent`: Die Seite bleibt bedienbar, und die Statistik im Player läuft weiter. Ein von Peter beobachteter Absturz des Tabs ist davon getrennt und noch nicht nachgestellt.

## Prüfstand

- `scripts/test-ladybird-video-guest.py` (Kopftext): `prep`, `serve`, `start`, `url`, `click`, `shot`, `stop`. Testseite `v.html?t=netz,vp9-360,vp9-720,blob-vp9-720`; `blob-` lädt vorab und trennt so Decoder und Netz.
- Umgebung: QEMU/KVM auf MSI (12 Threads), 4 vCPUs, 3 GiB, e1000e mit user-net, `intel-hda` mit WAV-Aufnahme. Während der Läufe liefen zeitweise Baue und Hosttests auf demselben Rechner; die Werte sind deshalb Größenordnungen, keine Leistungsmessung.
- Clips: Big Buck Bunny, 30 s, 30 Bilder/s, Ton 440 Hz; VP9 360p (175 KB/s) und 720p (488 KB/s).
- **Der `AudioServer` im Gast war ein Einzelbau** aus demselben gepatchten Quellstand (Alpine-Builder, GCC 15, ohne CMake und vcpkg), in ein mit Testschlüssel signiertes Testrepo gelegt. Der volle Bau nach `build-headless.sh` mit `ui-zehos-21` steht aus.

## Grenzen und offen

- Nutzer hören erst mit einem neuen Paket (r6) Ton; Bau und Veröffentlichung brauchen die Freigabe eines Projektbenutzers. Netz und Zeitzone wirken mit dem nächsten Kernel, auch mit r5.
- Direkt nach dem Anspielen fehlen einmal 28 bis 48 ms Ton. Bild und Ton sind nicht nach Gehör auf Gleichlauf geprüft.
- Nicht geprüft: VMware, WHPX, TCG, echte Hardware, angemeldetes Konto, Vollbild, Läufe über 2 Minuten, mehrere Tabs mit Ton.
- Emoji, Chinesisch und Koreanisch erscheinen als Kästchen (Schrift fehlt im Paket).
