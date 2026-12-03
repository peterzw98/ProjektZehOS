# Trägt der Paketserver 9 Ladybird-Pakete mit etwa 600 MB? (3. Dezember 2026)

Auftrag von lead1 (#605). Nur gelesen und gerechnet (Stand `origin/master` e06b8724a), nichts gebaut, kein Gastlauf, nichts veröffentlicht.
Kennzeichnung: **BELEGT** = im Code, in der Konfiguration oder in der Doku nachgelesen; **GERECHNET** = aus Belegtem abgeleitet; **OFFEN** = nicht geprüft.

## Urteil

Das Format trägt die Menge, der Server trägt sie mit Auflagen. Zwei Dinge verdienen Aufmerksamkeit: die **Quelle `packages` auf GitHub** (100-MB-Grenze je Datei, wachsende Historie) und die **Bedienung** (kein Byte-Fortschritt bei `pkg install` für v2, Dauer unter TCG in Ddutzenden Minuten). Kein Blocker im Format selbst.

## 1. Paketformat v2 (`docs/PACKAGE_FORMAT.md`, `PackageManifest2.cs`, `PackageCatalog2.cs`)

| Grenze | Wert | Folgerung für 600 MB / 9 Pakete |
|---|---|---|
| Inhalt je Paket | Summe aller `exec`/`file` ≤ 1 GiB (Manifest, `PackageManifest2.cs:319`) | **BELEGT.** Auch ein einzelnes Paket mit 600 MB passt. 9 Pakete haben Luft. |
| Dateien und Links je Paket | je höchstens 4096 | **BELEGT.** Pro Paket zu prüfen, nicht je Satz. |
| Einzeldatei | nur durch das Ziffernformat (≤ 10 Stellen) und die 1-GiB-Summe begrenzt; auf FAT32 zusätzlich 4 GiB − 1 | **BELEGT.** Keine eigene Obergrenze je Datei. |
| Katalog | ≤ 4 MiB, ≤ 4096 Einträge | **BELEGT.** 9 Einträge sind nichts. |
| Abhängigkeiten | 0–64 `depends`, 0–64 `provides` je Paket | **BELEGT.** |
| Pakete im Bestand und je Auftrag | ≤ 4096 | **BELEGT.** |
| Paketgröße im Katalog | `Summe der Inhaltsbytes`, ≤ 1 GiB; Manifest und Katalog müssen übereinstimmen | **BELEGT.** |

## 2. Server (`deploy/package-repo/`)

- **nginx.conf:** `gzip off`, `sendfile on`, `send_timeout 120s`, kein Größenlimit für GET, `limit_except GET HEAD`. Große Dateien werden mit `Content-Length` ausgeliefert, wie ZehOS es verlangt. **BELEGT.** Kommentar dort nennt schon „Grosse Dateien (WAD)“; 600 MB ändern daran nichts.
- **Dockerfile:** nur Konfiguration, Inhalt kommt über das Volume `packages`. Kein Platzlimit im Image. **BELEGT.**
- **host-nginx.conf (TLS-Proxy, `packages.pjoter.de`):** `client_max_body_size 0` (nur Uploads betroffen), `proxy_read_timeout/send_timeout 120s`. Der Proxy puffert Antworten standardmäßig (`proxy_buffering on`, temporäre Datei bis `proxy_max_temp_file_size` = 1024m) und liest dann vom Upstream schneller, als der Gast abnimmt. Für eine einzelne Datei ≤ 1 GiB unkritisch; ein ausgeliefertes 600-MB-Paket bei langsamem Gast hängt an `send_timeout`, der die Zeit **zwischen zwei Schreibvorgängen** misst, nicht die Gesamtzeit. **BELEGT** (Konfiguration), Wirkung **GERECHNET**, nicht gegen den Live-Server geprüft. Empfehlung, falls es Abbrüche gibt: `proxy_buffering off` und `proxy_request_buffering off` im Host-Block.
- **Datenplatte des Servers:** `updater.sh` hält je Stand: Klon `.git-clone` (Flachklon `--depth 1`, also der Blob-Satz des Stands, ≈ 1 × 600 MB komprimiert kaum, Binärdateien), `git archive`-Tar (1 ×), ausgepackte `releases/<commit>` (1 ×) und den **vorigen** Stand (1 ×, bleibt laut Skript liegen). **GERECHNET:** Spitze beim Wechsel etwa 4 × 600 MB ≈ **2,4 GB**, im Ruhestand etwa 1,8 GB. Bei Platz knapp unter 3 GB auf dem Docker-Volume schlägt der Wechsel fehl (der alte Stand bleibt dann ausgeliefert, `current` wird erst nach vollständigem Auspacken umgeschaltet). Empfehlung: ≥ 5 GB freien Platz planen.
- **Quelle `packages` auf GitHub (`PACKAGES_GIT_URL=https://github.com/peterzw98/ProjektZehOS.git`):** Heute 171 Dateien, 80,8 MiB, größte Datei 28,8 MB (WAD). GitHub lehnt Einzeldateien über **100 MiB** beim Push ab (Warnung ab 50 MiB). **GERECHNET:** Ladybird-Binaries, Bibliotheken (Skia, ICU-Daten) und Schriftdaten können einzeln darüber liegen. Das ist die wahrscheinlichste harte Grenze; die Paketaufteilung (9 Pakete) sollte so geschnitten werden, dass **keine Datei über 100 MiB** liegt, oder die Quelle wechselt auf einen eigenen Git-Server/ein `rsync`-Verzeichnis (`publish.sh` existiert). Dazu wächst die Historie mit jedem veröffentlichten Stand um die geänderten Blobs (Binärdateien deltifizieren schlecht); 600 MB je Release ergeben nach wenigen Veröffentlichungen mehrere GB. GitHub empfiehlt Repositorys unter etwa 5 GB (sanft 1 GB). **Nicht geprüft:** Nutzungsbedingungen/Kulanz für Binärverteilung; ob ein eigener Git-Host sinnvoller ist, entscheidet Peter.

## 3. Client: Download, Platz, Fortschritt, Abbruch

- **Streaming:** `CosmosHttpsPackageSource.Copy` liest in 64-KiB-Blöcken und schreibt sofort; der Hash läuft im selben Durchgang. Kein Paket liegt im RAM. **BELEGT** (`CosmosHttpsPackageSource.cs:31-50`, `PackageStore2.cs:195-225`).
- **Zeitlimit:** je Datenblock 10 s Leerlauf, kein Gesamtlimit (`CosmosNetworkService.cs`, Kommentar „Frist … beginnt nach jedem empfangenen Block neu“; `PACKAGE_FORMAT.md` Z. 216). Ein 600-MB-Download scheitert also nicht an seiner Dauer, nur an einer Pause > 10 s. **BELEGT.**
- **Platz:** `PackageService2.CheckSpace` rechnet vorab `Σ ContentBytes + 256 KiB je Paket` gegen den freien Platz und lädt bei zu wenig **nichts**; zusätzlich prüft `Stage` die gespeicherte Länge je Datei (Cosmos kürzt bei vollem Datenträger still). **BELEGT.** Bei Upgrade liegen alte und neue Version bis zum Aufräumen nebeneinander: **GERECHNET** ≈ 2 × 600 MB = 1,2 GB nötig. Die Standard-Testplatte (`data-fat32.img`) hat **64 MiB** und reicht nicht; der Gasttest braucht ein größeres Image (ab 2 GiB). Das Handbuch erlaubt Platten bis 128 GiB, ab 4 GiB nur mit `--yes-large`.
- **Fortschritt:** Im v2-Pfad meldet `PackageService2.RunBegun` je Paket nur `("Paket laden", "<id> <version>", 0, 0)` und `("Bestand wechseln", …, 0, 0)`; Bytefortschritt gibt es nicht (`TotalBytes = 0`, die Shell zeigt dann nur `:: Paket laden ladybird 1.0`, `PackageShellCommands.cs:44-52`). Die Dateischritte (`FileStep`, `Datei schreiben <pfad>`) sind ein Testhaken, kein Bedienweg. **BELEGT.** Bei 9 Paketen sieht der Nutzer 9 Zeilen, aber keinen Balken innerhalb eines Pakets; bei einem 300-MB-Paket minutenlang keine Bewegung. Der Balken aus dem v1-Pfad (`%` und `n/m B`) ist vorhanden, wird aber von v2 nicht gefüttert. Kleine Änderung (Summe der Datei-Bytes aus Katalog/Manifest als `TotalBytes`, Zähler im `HashingStream`), **nicht umgesetzt**, da der Auftrag nur Prüfen verlangt.
- **Abbruch:** `pkg cancel` setzt das `CancellationToken`; es wird je Datei (`PackageStore2.cs:197`), je Paket (`PackageService2.cs:500`) und im Netzlesen (`PollingStream` mit Token) geprüft. Ergebnis „Paketauftrag abgebrochen; der bisherige Bestand gilt.“; Aktivierung ist ein einzelner Wechsel am Ende, ein Abbruch lässt den alten Bestand heil. **BELEGT.** Ein Abbruch mitten in einem Paket verwirft die bisher geladenen Dateien des Pakets (kein Fortsetzen, keine Range-Anfragen). **GERECHNET:** Eine unterbrochene 600-MB-Installation beginnt von vorn.
- **Netzsperre:** Während des Downloads hält der Kernel die Netzwerksperre (`PACKAGE_FORMAT.md` Z. 216); `pkg cancel` löst sie. Andere Netznutzer (Browser, `ping`) warten. **BELEGT** (Doku).

## 4. Downloadzeit (Rechnung, nicht gemessen)

Belegt sind nur Messungen vom 15. November: 28 MB über HTTPS mit Schreiben und SHA-256 in **90–120 s unter TCG** (`COSMOS_SUPPORT.md:422`, `PACKAGE_FORMAT.md:172`), also etwa 0,25–0,3 MB/s. Für KVM gibt es keine Download-Messung (die 121 MB/s in `COSMOS_SUPPORT.md:526` sind eine ext2-Schreibrate, nicht TLS).

| Annahme | 600 MB |
|---|---|
| TCG (0,25–0,3 MB/s, linear hochgerechnet) | **GERECHNET** 33–40 Minuten |
| KVM | **OFFEN.** Der Engpass ist dann TLS (mbedTLS/AES, SHA-256 in C#) und die TCP-Implementierung im Gast; ohne Messung keine Zahl. Obergrenze der Leitung: 100 Mbit/s ≈ 12 MB/s → ≥ 50 s |
| Wiederholung nach Abbruch | wie oben, ohne Fortsetzen |

Zusätzlich: Nach einem Download hielt Cosmos in früheren Messungen große Teile des Heaps (netsurf: 330 von 506 MB belegt, `COSMOS_SUPPORT.md:383`). Ob 600 MB Netzverkehr den Gast mit 2 GiB (Ladybird-Gasttest) an die Grenze bringen, ist **OFFEN**; nur ein Gastlauf klärt das.

## 5. Empfehlungen (nach Wichtigkeit)

1. Paketschnitt so wählen, dass **keine Datei ≥ 100 MiB** (GitHub-Push) und kein Paket zu groß für einen Fortsetzungs-losen Download ist (Richtwert ≤ 100 MB je Paket, mehr Pakete statt weniger; 4096 sind erlaubt).
2. Entscheidung Peter: `packages`-Branch auf GitHub weiterverwenden (Historie wächst um 600 MB je Release) oder eigene Quelle für große Releases.
3. Servervolume ≥ 5 GB; `proxy_buffering off` im Host-nginx, falls Gäste bei großen Dateien abbrechen.
4. Vor dem Veröffentlichen: ein Gastlauf `pkg install ladybird` unter KVM (Zeit, `free` danach) und `pkg cancel` mitten im Paket mit einem 300-MB-Teststand auf einem lokalen Testserver (Mess- und Abnahmelauf, kein Live-Server).
5. Optional kleine Codeänderung: Bytefortschritt für v2 (`PackageService2`/`HashingStream`), eigener Auftrag.

## 6. Nicht geprüft

Live-Server und GitHub-Limits (nur aus Kenntnis der Plattformregeln, nicht ausprobiert), Gastläufe, echte Ladybird-Paketgrößen (die Rezepte unter `pkgs/ladybird` wurden nicht ausgewertet; 600 MB und 9 Pakete stammen aus dem Auftrag), VMware, Windows.
