# ZehOS-Paketrepository als Docker-Container

Ein nginx-Container liefert das mit `scripts/build-package.py` erzeugte Repository statisch über HTTPS aus. Der Server muss keinem Paket vertrauen: ZehOS prüft Katalog- und Manifestsignatur sowie jede Datei per SHA-256. Format: [docs/PACKAGE_FORMAT.md](../../docs/PACKAGE_FORMAT.md).

## Anforderungen von ZehOS an den Server

- HTTPS (TLS 1.2/1.3) mit einem Zertifikat, dem der Kernel vertraut. Das ist entweder ein öffentliches Zertifikat (Mozilla-Wurzeln, z. B. Let's Encrypt für eine Domain) oder eine eigene CA, die beim Kernelbuild eingebettet wird.
- Der Kernelclient ist bisher nur mit RSA-Serverzertifikaten im Gast geprüft. Bei certbot deshalb `--key-type rsa` verwenden.
- Antworten mit Status 200 und `Content-Length`, ohne Kompression, ohne `chunked` und ohne Umleitungen. Die mitgelieferte `nginx.conf` erfüllt das. Liegt ein Reverse-Proxy davor, darf auch er nicht komprimieren oder umleiten.
- Erreichbar über IPv4.

## Einrichten

```sh
cd deploy/package-repo
mkdir -p repo tls certbot-www
# Zertifikat: tls/fullchain.pem und tls/privkey.pem ablegen (siehe unten)
docker compose up -d --build
```

Zertifikat mit Let's Encrypt (Domain zeigt öffentlich auf den Server, Port 80 erreichbar):

```sh
docker compose up -d
docker run --rm -v "$PWD/certbot-www:/var/www/certbot" -v "$PWD/letsencrypt:/etc/letsencrypt" certbot/certbot \
  certonly --webroot -w /var/www/certbot -d <domain> --key-type rsa
cp -L letsencrypt/live/<domain>/fullchain.pem letsencrypt/live/<domain>/privkey.pem tls/
docker compose restart
```

## Pakete veröffentlichen

Auf dem Entwicklungsrechner mit dem privaten Herausgeberschlüssel bauen und signieren (`scripts/package2.py package …` und `catalog …`). Katalog, Manifeste und Signaturen kommen per Pull Request in den Branch `packages`; der `updater` übernimmt sie. **Große Inhaltsdateien** (ab 50 MiB, GitHub lehnt Dateien über 100 MB ab) gehen stattdessen direkt auf den Server, siehe „Upload großer Dateien“. Der Updater ergänzt sie beim Veröffentlichen aus `blobs/<sha256>` und schaltet `current` nur um, wenn **alle** Dateien aller Manifeste vorhanden sind und ihre Größe stimmt; sonst bleibt der bisherige Stand.

In ZehOS als Administrator:

```text
net dhcp
pkg source https://<server>/
pkg update
pkg install doom
```

Der Kernel muss mit dem öffentlichen Herausgeberschlüssel gebaut sein (`ProjektZeh/Packages/package-key.pub` oder `-p:ZehOSPackageKeyPath`).

## Upload großer Dateien

Entscheidung (Peter, 10.12.2026): HTTPS-Upload mit Clientzertifikat, kein SSH von außen. Auch ein vollständig übernommener Upload-Weg kann nichts veröffentlichen: Der private Herausgeberschlüssel liegt nie auf dem Server, ZehOS prüft Signaturen und jede Datei per SHA-256, und der Updater veröffentlicht nur Stände, deren Dateien zu den signierten Manifesten passen. Der Upload kann höchstens Müll ablegen; die Anforderungen S1 bis S11 des Pakets begrenzen auch den.

```text
publish.sh ──PUT /blobs/<sha256> (TLS 1.3, mTLS)──> upload (nginx) ──> Volume "incoming"
                                                                         │ ingest.sh: Name = SHA-256? Größe? mv/ln ohne Überschreiben
                                                                         ▼
updater.sh  <── blobs/<sha256> (harter Link in releases/<commit>/…) ──  Volume "packages"
```

- **Container** (`docker compose --profile upload up -d`): `upload` (nginx, `upload-nginx.conf`) schreibt nur ins Volume `incoming` (RAM-gestützt, Standard 8 GiB) und sieht das Paketvolume nur lesend; `ingest` prüft und übernimmt Dateien nach `blobs/<sha256>` und hat keinen Netzzugang. Beide laufen ohne Root-nginx, mit schreibgeschütztem Wurzeldateisystem und `cap_drop: ALL` (`ingest` zusätzlich `DAC_OVERRIDE`, um Dateien des nginx-Benutzers zu lesen und zu löschen). Der öffentliche Block (`nginx.conf`) kennt weiter nur `GET` und `HEAD`.
- **Einrichtung auf dem Produktionsserver nur durch Peter oder Lars.** Sie umfasst: eigenen Namen `upload.<domain>` mit öffentlichem Serverzertifikat (Let's Encrypt, `--key-type rsa` ist hier nicht nötig) als `upload-tls/server.crt` und `server.key`; öffentliches CA-Zertifikat und Sperrliste als `upload-tls/upload-ca.crt` und `upload-ca.crl`; Port 443 für diesen Namen an den Container weiterreichen (zum Beispiel per `stream`/`ssl_preread` im Host-nginx nach SNI, damit der Container die Clientzertifikate selbst prüft; nicht per `proxy_pass`, das würde die Prüfung auf den Host verlegen). Ohne diese Schritte ist der Upload-Zugang aus.
- **Erst einschalten**, wenn `test-upload.sh --docker` auf einem Testserver bestanden ist und ein zweiter Reviewer die Sicherheit durchgesehen hat.
- **Zertifikate** (`upload-certs.sh`, nur lokal bei Peter oder Lars, nie auf dem Server): `ca-init` legt die Upload-CA an (Standard 10 Jahre, Schlüssel passwortgeschützt, nie auf den Server, nie ins Repository), `issue <name>` stellt ein Clientzertifikat aus (höchstens 90 Tage, neuer Schlüssel), `revoke <name>` sperrt und erzeugt `ca.crl` neu, `list` zeigt Name, Seriennummer, Ablauf und Restlaufzeit. Der Server vertraut der CA, nicht dem einzelnen Zertifikat: Erneuern heißt neu ausstellen und beim Hochladenden ablegen, ohne Änderung am Server. Eine neue Sperrliste wird nach `upload-tls/upload-ca.crl` kopiert und mit `docker compose exec upload nginx -s reload` geladen. Vor Ablauf der CA kommt eine neue CA dazu; beide Zertifikate liegen gemeinsam in `upload-ca.crt`, bis alle Clientzertifikate erneuert sind.
- **Wer ein Zertifikat hat (S8):** Agenten bekommen nur nach Entscheidung von Peter oder Lars eines, und nur für einen Rechner, der dafür ausgewiesen ist. Die Liste (Name, Seriennummer, Ablauf) pflegen Peter und Lars hier:

  | Name | Seriennummer | Ablauf |
  | --- | --- | --- |
  | (noch keiner) | | |

- **Hochladen:**

  ```sh
  deploy/package-repo/publish.sh <lokales-repo> https://upload.<domain> --cert client.crt --key client.key --cacert upload-server-ca.pem
  ```

  `--cacert` ist die CA, die das **Serverzertifikat** des Upload-Namens ausgestellt hat (öffentliche Kette: die Systemwurzeln als Datei, zum Beispiel `/etc/ssl/certs/ca-certificates.crt`). `publish.sh` verlangt `https://` und TLS 1.3, bricht bei abgelaufenem Zertifikat ab und warnt ab 14 Tagen Restlaufzeit. Die hochgeladenen Pfade stehen danach in `<repo>/.uploaded`; diese Dateien **nicht** in den Branch `packages` committen (`git rm --cached`). Für Quellen unter `sources/<name>/` ergänzt `publish.sh` `sources/<name>/BLOBS` (Zeilen `<sha256> <bytes> <pfad>`); diese Liste gehört in den Branch. Ist der Schlüssel passwortgeschützt, fragt curl am Terminal; für Automatisierung liest `publish.sh` die Passphrase aus `UPLOAD_KEY_PASSFILE`.
- **Grenzen:** Ein abgebrochener Upload beginnt von vorn (`PUT` kennt keine Wiederaufnahme). Blobs werden nicht automatisch gelöscht. Die Git-Geschichte des Branches `packages` schrumpft nicht.
- **Prüfung ohne Server:** `python3 -m unittest scripts/tests/test_package_repo_updater.py` und `deploy/package-repo/test-upload.sh` (lokaler nginx mit Test-CAs, nie gegen `packages.pjoter.de`).
