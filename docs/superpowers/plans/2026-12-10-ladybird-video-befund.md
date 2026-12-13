# Video und YouTube in Ladybird: Befund und Prüfstand (#1156)

Stand 10. Dezember 2026. Ziel (Peter): YouTube mit VP9/AV1 und Opus. H.264 und AAC bleiben wegen der Patente draußen.

## Ergebnis

| Punkt | Vorher (`ladybird` 0.0.0-r5) | Ursache | Nachher |
| --- | --- | --- | --- |
| Ton | stumm | `AudioServer` ohne Backend gebaut | `ui-zehos-21-ton.patch`: 440-Hz-Testton in der Aufnahme, mit 4 vCPUs fast lückenlos, mit 2 vCPUs [mehr kurze Lücken](#volles-paket-r6-im-gast) |
| Netz | 206 KiB/s je Verbindung | Netzworker holte 4096 Byte je Runde | 2967 KiB/s (`task/lb-netz-tempo-1156`) |
| VP9 720p über das Netz | 171 Bilder in 12,1 s (Soll 363) | das Netz, nicht der Decoder: vorab geladen 362 Bilder | 363 Bilder, 0 verloren |
| YouTube über 60 s | Abbruch „Something went wrong“ | [siehe unten](#youtube-abbruch-nach-60-sekunden) | `TZ=Europe/Berlin`, 4 von 4 Läufen über 75 s |
| Absturz des Tabs | bei 1 GiB RAM beim ersten Video | Speichermangel | [ab 2 GiB keiner](#absturz-des-tabs-zu-wenig-arbeitsspeicher), Meldung auf dem Desktop |

MSE ist vorhanden; YouTube wählt von sich aus AV1 und Opus (720p60). Im Paket sind vp8, vp9, av1 (dav1d), theora, vorbis, opus, flac, mp3, pcm. EME/DRM gibt es nicht.

## YouTube: Abbruch nach 60 Sekunden

Ohne `TZ` meldete Ladybird jeder Seite UTC, obwohl die Desktopuhr Europe/Berlin zeigt. Serie im Wechsel, je Lauf ein frischer Gast, dasselbe Video (`aqz-KE-bpKQ`), 75 s, Einwilligung abgelehnt:

| | gültige Läufe | lief weiter | abgebrochen | ungültig (Einwilligung stand noch davor) |
| --- | --- | --- | --- | --- |
| UTC (bisher) | 3 | 0 | 3 | 1 |
| `TZ=Europe/Berlin` | 3 | 3 (Puffer 101 s, 29 bis 37 von rund 4757 Bildern verloren) | 0 | 1 |

Der Zusammenhang ist deutlich, aber die Fallzahl klein, und YouTubes Seite ist nicht einsehbar. Vor der Serie brach einmal auch mit Berlin ein zweites Video in derselben Sitzung ab. Die Zone ist also eine belegte Verbesserung, keine bewiesene alleinige Ursache. `TZ` nennt nur die Zone, die der Desktop ohnehin zeigt; eine Prüfung des Browsers durch YouTube wird nicht umgangen.

Mit allen drei Änderungen (Netz, `TZ`, Ton): 4 von 4 Läufen über 75 s ohne Abbruch, Puffer 101 s, 10, 33, 212 und 3 von rund 4750 Bildern verloren (beim Lauf mit 212 lief zeitweise ein Kernelbau auf demselben Rechner), YouTube misst 22 bis 24 Mbit/s statt 0,8, Ton in der Aufnahme durchgehend (80 s).

Dieser Abbruch ist kein Absturz von `WebContent`: Die Seite bleibt bedienbar, und die Statistik im Player läuft weiter. Der Absturz des Tabs ist ein anderer Fehler:

## Absturz des Tabs: zu wenig Arbeitsspeicher

Peter sah, dass YouTube nicht richtig lädt und dann der Tab abstürzt. Die VM hatte anfangs 1 GiB. Nachgestellt unter KVM mit Paket r5, Kernel mit Netz- und `TZ`-Änderung, 4 vCPUs, je ein Lauf, wo nicht anders genannt; drei Videos nacheinander im selben Tab, Speicher je Prozess über `lbprobe pss`:

| RAM der VM | Grenze je Prozess | `WebContent` mit YouTube | Ergebnis |
| --- | --- | --- | --- |
| 1 GiB | 512 MiB | 466 MiB beim Ende | **Absturz beim ersten Video**, vor dem Abspielen: `LINUXRUN OOM pid 92 …/WebContent 466 MiB privat, … frei 122 MiB, Reserve 122 MiB`, Tab zeigt „Seite abgestürzt“ |
| 1,5 GiB | 683 MiB | 516 bis 598 MiB, wächst von Video zu Video | 2 Läufe: einer mit 3 Videos je 60 s ohne Absturz, einer (agent-peter-engineer2) mit **Absturz beim zweiten Video**: `LINUXRUN LIMIT … 681 MiB privat, Grenze 683 MiB` |
| 2 GiB | 939 MiB | nicht gemessen | 3 Videos je 2 min ohne Absturz (ein einziger Lauf) |
| 3 GiB | 1451 MiB | 471 bis 507 MiB | 1 Video 2 min ohne Absturz (danach von Hand beendet); Browser und Desktop zusammen rund 1,1 GiB |
| 4 GiB, alter Kernel ohne Netz- und `TZ`-Änderung, 2 vCPUs | 1964 MiB | nicht gemessen | kein Absturz; alle 3 Videos brachen mit „Something went wrong“ ab, die Einwilligung blieb offen |

Es sind zwei Wege: Mit 1 GiB geht der VM der Speicher aus (nur noch die Kernel-Reserve ist frei), mit 1,5 GiB erreicht der Tab seine Grenze je Prozess (#973). In beiden Fällen endet wie vorgesehen nur der Tab, nicht der Browser (#967).

Mit dem alten Kernel passt auch Peters erster Eindruck „lädt nicht richtig“ ins Bild: Die Seite baut sich langsam auf, und Videos brechen nach einer Minute ab. Vor dem Start warnt ZehOS schon, wenn weniger als 1536 MiB frei sind (#966). Neu meldet der Desktop auch das Ende selbst: „Zu wenig Arbeitsspeicher: Ein Teil des Programms (etwa ein Tab) wurde beendet. Mehr RAM für die VM hilft.“ (Gastlauf mit 1 GiB: Meldung steht im Verlauf hinter der Uhr) **Empfehlung: mindestens 2 GiB, besser 4 GiB.** Die 2 GiB stützen sich auf einen einzigen Lauf.

## Volles Paket r6 im Gast

Voller Bau von `ladybird` 0.0.0-r6 (agent-nweh-lead1, `master` c967c9728 mit `ui-zehos-21-ton.patch`), mit Testschlüssel signiert, übrige Pakete wie Katalog 9 (`ladybird-libs` r4). QEMU/KVM auf MSI, 2 vCPUs, 4 GiB, e1000e, `intel-hda` mit WAV-Aufnahme, Kernel mit Netz- und `TZ`-Änderung:

- YouTube (`aqz-KE-bpKQ`): 2 von 2 Läufen 90 s ohne Abbruch, 720p60 mit VP9 und Opus, Puffer 61 s, 146 von 5585 und 151 von 5572 Bildern verloren. Ton in beiden Aufnahmen über die ganze Spielzeit (90 s). Kein `LINUXRUN OOM`, `LIMIT` oder `FAULT`.
- Abhängigkeit: Das Bauskript trägt `ladybird-libs>=0.0.0-r1` ein (sein Testrepo liefert r1). Für den Katalog steht im Manifest `>=0.0.0-r4` wie bei r5; mit diesem Manifest installiert das Paket im Gast, und die Vergleichsläufe unten nutzen es. Die YouTube-Läufe nutzten dieselben Programme mit dem alten Eintrag.
- Testseite: Netz 3041 KiB/s; VP9 360p und 720p spielen ohne verlorene Bilder, Ton 440 Hz.

**Kurze Tonlücken hängen an der Zahl der vCPUs, nicht am Paket.** Testseite im Wechsel mit demselben Kernel, je Zeile zwei Läufe; gezählt sind Lücken unter 25 ms in rund 31 s Ton:

| | 2 vCPUs | 4 vCPUs |
| --- | --- | --- |
| `AudioServer` als Einzelbau | 19 und 18 Lücken, 149 und 139 ms | 4 und 3 Lücken, 27 und 20 ms |
| volles r6 | 11 und 17 Lücken, 84 und 132 ms | 4 und 3 Lücken, 27 und 18 ms |

Längere Pausen von 28 bis 68 ms beim Anspielen und eine von 0,5 s (4 vCPUs) bis 0,8 s (2 vCPUs) am Beginn des zweiten Clips treten in allen acht Läufen auf. Bei YouTube ist die Musik selbst stellenweise still; dort lassen sich Lücken nicht sauber zählen. Die Ursache der Lücken mit 2 vCPUs ist nicht untersucht. Neben den Läufen lief meist ein weiterer Gast auf demselben Rechner.

## Prüfstand

- `scripts/test-ladybird-video-guest.py` (Kopftext): `prep`, `serve`, `start`, `url`, `click`, `shot`, `stop`. Testseite `v.html?t=netz,vp9-360,vp9-720,blob-vp9-720`; `blob-` lädt vorab und trennt so Decoder und Netz.
- Umgebung: QEMU/KVM auf MSI (12 Threads), 4 vCPUs, 3 GiB, e1000e mit user-net, `intel-hda` mit WAV-Aufnahme. Während der Läufe liefen zeitweise Baue und Hosttests auf demselben Rechner; die Werte sind deshalb Größenordnungen, keine Leistungsmessung.
- Clips: Big Buck Bunny, 30 s, 30 Bilder/s, Ton 440 Hz; VP9 360p (175 KB/s) und 720p (488 KB/s).
- In den Läufen vor r6 war der `AudioServer` im Gast ein Einzelbau aus demselben gepatchten Quellstand (Alpine-Builder, GCC 15, ohne CMake und vcpkg).

## Grenzen und offen

- Nutzer hören erst mit dem Paket r6 Ton; es ist gebaut und geprüft, die Veröffentlichung braucht die Freigabe eines Projektbenutzers. Netz und Zeitzone wirken mit dem nächsten Kernel, auch mit r5.
- Offen: Ursache der kurzen Tonlücken mit 2 vCPUs (siehe oben). Bild und Ton sind nicht nach Gehör auf Gleichlauf geprüft.
- Nicht geprüft: VMware, WHPX, TCG, echte Hardware, angemeldetes Konto, Vollbild, mehr als 2 Minuten je Video, mehrere Tabs mit Ton. Die Speichergrenzen stammen aus ein bis zwei Läufen. Ob der Tab in Peters VM auch mit 4 GiB abstürzte, ist nicht bekannt.
- Emoji, Chinesisch und Koreanisch erscheinen als Kästchen (Schrift fehlt im Paket).
