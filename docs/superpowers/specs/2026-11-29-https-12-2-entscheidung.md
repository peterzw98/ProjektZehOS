# Roadmap 12.2 HTTPS: Prüfung und Entscheidungsvorlage

Stand: 29. November 2026, Block [#415](https://github.com/peterzw98/ProjektZehOS/issues/415), Basis `origin/master` 2384fbe5 (ZehOS 0.7), Cosmos `3.0.97-zehos.6-smp.17`.
Vorgänger: [Audit und Plan vom 17. November](2026-11-17-tls-12-2-audit.md). Die Entscheidung trifft ein Projektbenutzer; bis dahin blieb 12.2 offen.

**Entschieden am 30. November 2026 (Lars): Option B, 12.2 gilt mit den Grenzen G1–G7 als erledigt** ([Abschnitt 6](#6-entscheidung)). Der folgende Text ist der Stand der Vorlage vom 29. November.

## 1. Frage und Empfehlung

**Frage:** Gilt Roadmap 12.2 als erledigt?

**Empfehlung: Ja, mit den Grenzen G1 bis G7 aus Abschnitt 6, und zugleich ein Folgeblock gegen den langsamen ersten Abruf.** Gründe:

- Alles, was der Roadmap-Text verlangt, ist vorhanden: TLS, Hardwarezufall, Uhr mit Plausibilitätsgrenzen und Abgleich, Zertifikatsspeicher, Ketten- und Hostnamenprüfung ohne Abschaltmöglichkeit.
- Unter QEMU/KVM und TCG mit je 1 und 4 CPUs gelang jeder erste HTTPS-Abruf im normalen Kernel, jeder geprüfte Ablehnungsfall wurde abgelehnt, und alle 16 Läufe der Netzwerkprobe bestanden.
- Die offenen Punkte (Widerruf, Bundle-Pflege, authentifizierte Zeit, Public-Suffix-Liste, IPv6) nennt der Roadmap-Text nicht als Bedingung.

**Was dagegen spricht und mitentschieden werden muss:**

- Der erste Abruf nach jedem Start dauert unter KVM rund 26 bis 28 s und unter TCG rund 3 bis 5 Minuten (Ursache in Abschnitt 4).
- Unter TCG mit 1 CPU dauert auch ein warmer Abruf rund 7,5 s (Zeit-ISO; 8,6 s bis zur Ausgabe von `fetch`) bei 10 s Frist; auf langsameren Rechnern kann HTTPS an der Frist scheitern.
- VMware wurde in diesem Block nicht geprüft. Es gibt einen früheren Nachweis, dass `pkg update` dort gelingt, ohne Zeitmessung, und den Befund, dass die Uhr dort eine Stunde vorgeht (Abschnitt 3.4).

## 2. Stand seit dem Audit

| Änderung | Inhalt |
|---|---|
| #177, #181, #185 (17.11.) | SHA-1/MD5 und schwache Schlüssel abgelehnt, kein CN-Rückfall; `nameConstraints` für DNS und IPv4; Bundle-Untergrenze der Uhr und SNTP-Abgleich |
| #227 (17./18.11.) | Wurzeln werden vor dem Start der 10-s-Frist geladen; der erste Abruf scheitert nicht mehr, dauert aber weiter 25–30 s (WHPX) |
| #745 (Skript) | Testgrenze für das erste `pkg update` unter TCG auf 600 s, nach 304–315 s in zwei Läufen ([#674](https://github.com/peterzw98/ProjektZehOS/issues/674)) |
| #751 (27.11.) | Ping wiederholt das Echo (KVM mit 1 CPU, Netzwerkprobe); keine TLS-Änderung |

An den TLS- und Zertifikatsregeln hat sich seit #227 nichts geändert. Alle fünf Restpunkte aus Abschnitt 3 des Audits sind unverändert offen.

## 3. Prüfungen am 29. November

Host: Celeron J3455 (4 Kerne), Linux, QEMU 10.0.13, SDK 10.0.404. Der Rechner wurde mit anderen Agenten geteilt; Bau- und Gastläufe liefen nacheinander unter einer gemeinsamen Sperre.
Gast: `q35`, 512 MiB, E1000e, User-Netz. ISOs frisch aus 2384fbe5 gebaut (Probe: `-p:ZehOSNetworkProbe=true` mit lokaler Test-CA, 0 Warnungen; normal: `cosmos build`, 0 Warnungen).

### 3.1 Netzwerk- und TLS-Probe (`scripts/test-network.py`)

Positivfall und Ablehnungen gegen lokale Fixtures: gültig, FIN ohne `close_notify`, falscher Name, fremde CA, abgelaufen, zukünftig, unvollständiger und zu großer Rumpf, langsamer Rumpf, schweigender Handshake, Abbruch; dasselbe für den TLS-Pfad der Wasm-Apps; dazu SNTP mit richtiger, fremder und rückwärts laufender Antwort.
QEMU mit `-cpu max`; KVM und TCG über ein Wrapper-Skript (`-accel`), CPUs über `ZEHOS_QEMU_SMP`.

| Beschleuniger | CPUs | Läufe regulär | mit `--rtc-base 2020-01-01` | Serverzertifikat mit ECDSA P-256 | Ergebnis |
|---|---|---:|---:|---:|---|
| KVM | 1 | 3 | 1 | 1 | 5 von 5 `NETWORK_PROBE PASS` |
| KVM | 4 | 3 | 1 | – | 4 von 4 |
| TCG | 1 | 2 | 1 | 1 | 4 von 4 |
| TCG | 4 | 2 | 1 | – | 3 von 3 |

Zusammen 16 von 16, kein Fehlschlag; je Lauf 81 bis 101 s. Mit falscher Gastuhr war TLS zunächst gesperrt und ging nach dem Abgleich mit der Fixture. Der ECDSA-Lauf ersetzt nur im Fixture-Verzeichnis das gültige Serverzertifikat durch eines mit P-256-Schlüssel (von der RSA-Test-CA signiert); der Code ist unverändert.
Die Probe lädt nur die eine Test-CA. Den ersten Abruf mit den 121 Produktionswurzeln prüft sie nicht; das leistet Abschnitt 3.2.

### 3.2 Erster HTTPS-Abruf im normalen Kernel gegen `packages.pjoter.de`

Unverändertes Normal-ISO, je Lauf neue Wegwerfplatte, Ersteinrichtung, Textshell, `net dhcp`, Abwarten des Zeitabgleichs, dann der Befehl. Zeit vom Absenden der Eingabe bis zur seriellen Ergebniszeile, gemessen auf dem Host.
KVM mit `-cpu qemu64,+rdrand,+rdseed`, TCG mit `-cpu max` (wie `test-wasm-doom-desktop.py`). Die Läufe nutzen das Internet des Hosts; die Netzanteile schwanken damit.

**Erster Abruf je Start (kalt) und Folgeabrufe (warm)**, alle erfolgreich:

| Beschleuniger, CPUs | erstes `pkg update` | erstes `fetch` | `pkg update` warm | `fetch` warm | Anmeldung (Vergleich) |
|---|---|---|---|---|---|
| KVM, 1 | 27,0–27,6 s (n=4) | 25,7–26,3 s (n=3) | 2,5–2,7 s | 1,3–1,4 s | 13 s |
| KVM, 4 | 26,5–27,0 s (n=4) | 25,3–25,7 s (n=3) | 2,0–2,6 s | 0,8–0,9 s | 12 s |
| TCG, 1 | 316,2 s (n=1) | 306,6 s (n=1) | 17,2–17,6 s | 8,6–8,8 s | 127–130 s |
| TCG, 4 | 188,5 und 200,6 s (n=2) | 198,9 s (n=1) | 9,2–12,4 s | 4,6–4,8 s | 79–80 s |

n zählt die kalten Läufe. 19 Starts, alle mit sauberem `shutdown`. Bei TCG sind es wenige Läufe; die Werte sind keine Streuungsmessung. Während des ersten `pkg update` arbeitet ein Hintergrundauftrag; ob die Bedienung dabei flüssig bleibt, wurde nicht gemessen.

**Ablehnungen im Produktions-Kernel** (Fixtures des Probenhelfers auf dem Host, der Kernel kennt deren CA nicht; KVM mit 1 und 4 CPUs, TCG mit 4 CPUs, je 1 Lauf, nach einem erfolgreichen `pkg update`):

| Fall | Meldung (`bad_certificate(42)`) | KVM | TCG |
|---|---|---|---|
| fremde CA | `... which isn't trusted.` | abgelehnt | abgelehnt |
| falscher Name | `... doesn't name 10.0.2.2.` | abgelehnt | abgelehnt |
| abgelaufen | `... expired on 2021-01-01 ...` | abgelehnt | abgelehnt |
| noch nicht gültig | `... isn't valid before 2040-01-01 ...` | abgelehnt | abgelehnt |
| `pkg update` mit fremder Quelle | `Katalog nicht geladen: ... isn't trusted.` | abgelehnt | abgelehnt |

Ein folgender `fetch` gegen `packages.pjoter.de` gelang jeweils. Im Produktions-Kernel werden Name und Gültigkeit vor dem Vertrauen geprüft; dass auch bei vertrauter CA abgelehnt wird, belegt die Probe in 3.1. TCG mit 1 CPU lief in dieser Reihe nicht.

### 3.3 Hosttests

`dotnet test ProjektZeh.Tests -c Release -warnaserror` mit Filter auf TLS, Zertifikate, Uhr, Hardwarezufall, Netzautomatik und Wasm-Netz: **93 bestanden, 0 fehlgeschlagen, 0 übersprungen**. Die gesamte Testsammlung lief in diesem Block nicht; am Code wurde nichts geändert.

### 3.4 Nicht geprüft

- **VMware: offen, in diesem Block kein Lauf.** Vorhandene Nachweise aus [#719](https://github.com/peterzw98/ProjektZehOS/issues/719) vom 26.11. (andere Agenten und Lars, nicht hier wiederholt): VMware Workstation unter Linux, UEFI, 4 vCPUs, `e1000e`, NAT, Stand 5e3c29c0 (0.6.150): `pkg update` lädt den Katalog, `doom` installiert. Seitdem hat sich in `Network/`, `ThirdParty/CosmosHttp/`, `Security/`, `Packages/` und am Cosmos-Pin nur der Ping geändert. Nicht belegt: Dauer des ersten Abrufs, 1 und 2 vCPUs, Ablehnungsfälle, aktueller `master`.
- **Uhr unter VMware:** Dieselben Kommentare berichten wiederholt, dass die Netzwerkzeit 1 h hinter der Gastuhr liegt und der Abgleich deshalb abgelehnt wird (mehr als 5 Minuten zurück). Vermutlich liefert die RTC Ortszeit; nicht untersucht. **Nachtrag (#763, 6. Dezember):** untersucht und belegt: VMware reicht die Ortszeit des Hosts als RTC durch; `rtc.diffFromUTC = "0"` behebt es. Messung, Tabelle und Grenzen: [COSMOS_SUPPORT.md](../../COSMOS_SUPPORT.md#vmware-workstation-rtc-zeitzone-und-erster-https-abruf-763-6-dezember-2026).
- Echte Hardware.
- Ein öffentliches Serverzertifikat mit ECDSA-Schlüssel (nur die lokale Probe, siehe 3.1).
- NetSurf mit HTTPS wurde in diesem Block nicht gestartet.
- Verlorene Pakete, mehrere gleichzeitige HTTPS-Abrufe, Dauerlast.

## 4. Warum das erste `pkg update` langsam ist

### 4.1 Messung

Ein zweites ISO aus demselben Commit mit zusätzlichen seriellen Zeitzeilen (nur lokal, nicht eingecheckt). Zeiten im Gast (`Stopwatch`), je 1 CPU, ein Lauf je Beschleuniger.

| Schritt (erster Abruf, `catalog`) | KVM | TCG |
|---|---:|---:|
| Bundle als Ressource lesen | 0 s | 0 s |
| 121 Zertifikate parsen | 0,06 s | 1,43 s |
| **Schlüssel der 80 RSA-Wurzeln (`GetPublicKey`)** | **24,46 s** | **285,13 s** |
| Schlüssel der 41 EC-Wurzeln | 0,02 s | 0,15 s |
| übrige Ankerprüfung | 0,00 s | 0,06 s |
| Wurzeln laden gesamt | 24,55 s | 286,85 s |
| DNS | 0,29 s | 0,05 s |
| TCP-Verbindung | 0,48 s | 0,10 s |
| TLS-Handshake gesamt | 0,68 s | 8,23 s |
| davon Kettenprüfung | 0,57 s | 6,82 s |
| Anfrage und Antwort | 0,03 s | 0,06 s |
| **Abruf `catalog` gesamt** | **26,05 s** | **295,31 s** |
| zweiter Abruf (`catalog.sig`) | 1,25 s | 7,57 s |
| nach den Abrufen: Katalogsignatur Ed25519 / Katalog annehmen gesamt | unter 0,01 s / 0,05 s | 0,13 s / 0,68 s |

Der RSA-Anteil ist damit 94 % (KVM) beziehungsweise 97 % (TCG) des ersten Abrufs.

### 4.2 Ursache

`TlsTransport.LoadAnchors` prüft seit #177 für jede der 121 Wurzeln die Schlüsselstärke (`IsUsableAnchor` → `CertificateVerifier.HasStrongKey` → `GetPublicKey()`).
Beim ersten Lesen eines RSA-Schlüssels prüft BouncyCastle 2.7.0 den Modulus, unter anderem mit Miller-Rabin-Durchläufen. Für 80 RSA-Wurzeln (59 davon mit 4096 Bit) ist das fast die ganze Ladezeit:

- **Host** (dasselbe Paket und Bundle, .NET JIT, je 3 Läufe): Parsen der 121 Zertifikate 0,20 s; `GetPublicKey` der 80 RSA-Wurzeln **23,2 s**; der 41 EC-Wurzeln 0,11 s. Mit der BouncyCastle-Einstellung `Org.BouncyCastle.Rsa.MaxMRTests=0` sinken die RSA-Schlüssel auf **0,056 s** (3 Läufe).
- **Gast:** siehe Tabelle; dort ist dieselbe Stelle gemessen, ohne die Gegenprobe mit `MaxMRTests`.
- Netz, DNS, Katalogsignatur (Ed25519) und Schreiben des Katalogs sind es nicht.

Das Ergebnis liegt je Kernellauf im Cache (`CachedAnchors`), deshalb sind weitere Abrufe schnell. Jeder Neustart zahlt erneut.

Nebenbefunde:

1. **Wasm-Apps zahlen ein zweites Mal.** `WasmRuntime.CreateTlsClient` ruft `TlsTransport.LoadAnchors` mit eigenem Zwischenspeicher statt `CachedAnchors`. Der erste HTTPS-Zugriff einer App (NetSurf) lädt die Wurzeln deshalb erneut, auch nach einem `pkg update`, und das im App-Thread. Das ist ein Codebefund; im Gast nicht gemessen.
2. **Auch warme Abrufe sind unter TCG knapp.** Die Kettenprüfung braucht mit 1 CPU je neue Verbindung 6 bis 7 s (6,8 s in der Tabelle; Zeit-ISO). `fetch` hat 10 s Gesamtfrist, die Frist der Apps für Verbindungsaufbau samt Handshake ebenfalls 10 s; Paketdownloads starten die Frist bei jedem empfangenen Block neu. Vermutlich ist es wieder die RSA-Prüfung, diesmal der drei Schlüssel der Serverkette (auf dem Host zusammen rund 0,9 s einschließlich JIT-Anlauf); im Gast nicht getrennt gemessen.

### 4.3 Vorschlag (nicht umgesetzt)

1. **Schlüsselstärke der Wurzeln erst beim verwendeten Anker prüfen:** den Aufruf `HasStrongKey` aus `IsUsableAnchor` in den Zweig von `CertificateVerifier.Verify` verschieben, in dem ein Anker die Kette abschließt (auch im Zweig `Contains(trusted, current)`). Die Regel bleibt gleich, geprüft wird nur der benutzte Anker. Der vorhandene Hosttest, dass das ausgelieferte Bundle keine Wurzel verliert, gehört dazu, außerdem ein Test, dass ein schwacher Anker weiter abgelehnt wird.
2. `WasmRuntime.CreateTlsClient` auf `CachedAnchors` umstellen.

**Gegenprobe** (nur lokal, nicht eingecheckt): Zeit-ISO mit der Änderung aus Punkt 1 (Ankerstärke erst beim verwendeten Anker), 1 CPU, ein Lauf je Beschleuniger.

| | erstes `pkg update` unverändert | mit Änderung | weitere Abrufe mit Änderung |
|---|---|---|---|
| KVM | 27,0–27,6 s (4 Läufe, Normal-ISO) | **3,5 s**, Erfolg | 2,6–2,7 s |
| TCG | 316,2 s (1 Lauf, Normal-ISO) | **Fehlschlag nach 14,4 s: „Netzwerk-Zeitlimit erreicht“** | 2 von 2 Erfolg, 16,9–17,0 s |

**Die Änderung allein reicht deshalb nicht.** Unter TCG dauerte die erste Kettenprüfung mit ihr 11,0 s statt 6,8 s, mehr als die 10-s-Frist; der Zuschlag ist nach dem Codeweg die jetzt in den Handshake fallende Prüfung des verwendeten Ankers (nicht getrennt gemessen). Heute liegt dieser Anteil vor dem Start der Frist. Zusätzlich darf die Rechenzeit der Kettenprüfung nicht gegen die Netzfrist zählen (etwa die Uhr nach der Prüfung neu starten) oder die Frist für den Handshake muss größer werden; das gilt auch für die 10 s der App-Verbindungen. Dieser zweite Teil ist nicht erprobt.

Nicht empfohlen: `MaxMRTests=0` global setzen (schwächt auch die Prüfung fremder Serverschlüssel) oder nur im Hintergrund vorwärmen (die Rechenzeit bleibt, unter TCG Minuten).
Aufwand (Schätzung): ein bis zwei Tage mit Fristregel, Tests, nativem Bau und Gastläufen unter KVM und TCG.

## 5. Restpunkte

Aufwände sind Schätzungen eines Agenten, keine Messungen.

| Punkt | Heute | Risiko | Aufwand |
|---|---|---|---|
| Widerruf (OCSP/CRL) | nichts | mittel für das Surfen, gering für Pakete | OCSP-Stapling 3–5 Tage mit wenig Nutzen; signierte Sperrliste 1–2 Wochen; volle CRL 2–3 Wochen |
| Bundle-Aktualisierung | nur mit neuem Kernel, von Hand | wächst mit dem Alter | Regel und CI-Altersprüfung 0,5–1 Tag; signiert nachladbares Bundle 1–2 Wochen |
| Authentifizierte Zeit | SNTP ohne Authentifizierung, Untergrenze aus dem Bundle | gering bei richtiger RTC, mittel bei falscher RTC | Untergrenze aus dem Baudatum unter 1 Tag; Roughtime 1 Woche; NTS 2–3 Wochen |
| Public-Suffix-Liste | keine; `*.co.uk` passt | sehr gering | 2–3 Tage plus laufende Pflege |
| IPv6 | nicht unterstützt | kein Sicherheitsrisiko, nur Erreichbarkeit | mehrere Wochen, überwiegend Cosmos |

### 5.1 Widerruf

- **Beleg:** `ThirdParty/CosmosHttp/CertificateVerifier.cs` prüft Gültigkeit, Signaturen, Zwecke, Namen und `nameConstraints`, aber keinen Sperrstatus; `TlsTransport.Authentication` wertet nur `serverCertificate.Certificate` aus, keine mitgelieferte Statusantwort. [NETWORK_TESTS.md](../../NETWORK_TESTS.md) nennt OCSP/CRL als spätere Arbeit.
- **Wirkung:** Ein gestohlener, gesperrter Serverschlüssel bleibt bis zum Ablauf des Zertifikats nutzbar, wenn der Angreifer zugleich den Verkehr umlenken kann.
- **Pakete** sind davon weitgehend unabhängig: Katalog und Manifest tragen eine Ed25519-Signatur, Dateien werden per SHA-256 geprüft, ein Katalog mit kleinerer Generation als der gespeicherte wird abgelehnt. Wer TLS bricht, kann Aktualisierungen zurückhalten, aber keine fremden Pakete einschleusen. Kernelupdates laufen ohnehin über einfaches HTTP mit Signatur. Betroffen sind `fetch` und HTTPS in Apps (NetSurf, Anmeldedaten und Cookies).
- **Lage beim eigenen Server (29.11.):** Das Zertifikat von `packages.pjoter.de` (Let's Encrypt) nennt keinen OCSP-Dienst und verlangt kein Stapling, aber einen CRL-Verteilpunkt. OCSP allein hülfe dort nicht.
- **Möglichkeiten:** (a) als Grenze führen; (b) OCSP-Stapling prüfen, ohne Pflicht-Kennzeichen kann ein Angreifer die Antwort weglassen; (c) CRLs laden (HTTP, Größen- und Speichergrenzen, Zwischenspeicher); (d) vom Projekt signierte Sperrliste weniger kritischer Zertifikate, mit Katalog oder Update verteilt.

### 5.2 Wurzelbundle

- **Beleg:** `ThirdParty/CosmosHttp/cacert.pem`, Stand 25.09.2026 (Kopfzeile), eingebettet als Ressource `ZehOS.TlsRoots`; seit der Aufnahme (fdac877c, 14.11.) nicht geändert. Kein distrust-after, kein Nachladen von Zwischenzertifikaten (AIA).
- **Zahlen:** 121 Wurzeln; bis Ende 2028 läuft eine ab, bis Ende 2029 acht. Die Kette des eigenen Servers endet über eine Kreuzsignatur an einer ISRG-Wurzel im Bundle; die mitgesendete neue Wurzel „Root YR“ steht nicht selbst darin.
- **Risiko:** Eine von Mozilla zurückgezogene Wurzel bleibt gültig, bis jemand das Bundle tauscht und der Rechner den neuen Kernel bekommt. Neue Wurzeln fehlen so lange.
- **Möglichkeiten:** Bundle vor jedem Release aktualisieren (feste Regel; ein Update braucht wie jedes Abhängigkeitsupdate die Freigabe), CI-Warnung ab einem Höchstalter; distrust-after aus `certdata.txt`; Bundle als signierter Bestandteil, der ohne Kernel getauscht wird. Ob es am 29.11. ein neueres Bundle gibt, wurde nicht abgefragt.

### 5.3 Zeit

- **Beleg:** `Network/Sntp.cs` (nicht authentifiziert, Schutz nur über den zufälligen Originate-Wert), `SystemClock`/`ClockCorrection`: plausibel von Bundle-Stand bis 15 Jahre danach, höchstens 5 Minuten zurück bei plausibler Uhr; Server `pool.ntp.org`, bis zu drei Versuche je Lauf der Netzautomatik.
- **Risiko:** Mit plausibler RTC kann ein Angreifer auf dem Pfad die Uhr vorstellen (Ausfall) oder höchstens 5 Minuten zurücknehmen. Mit unplausibler RTC kann er jede Zeit ab dem Bundle-Stand setzen und seitdem abgelaufene Zertifikate wiederbeleben. Eine RTC, die plausibel nachgeht (Monate, aber nach dem 25.09.2026), akzeptiert abgelaufene Zertifikate, bis ein Abgleich sie vorstellt.
- **VMware:** Geht die Uhr dort wie berichtet 1 h vor (3.4), bleibt sie falsch, weil der Abgleich den Rückschritt ablehnt. Zertifikate gelten damit eine Stunde früher als abgelaufen oder gültig. Die VM mit UTC-RTC zu starten (`rtc.diffFromUTC = "0"` in `scripts/start-vmware.ps1`) ist seit #763 unter Linux gemessen (siehe `docs/COSMOS_SUPPORT.md`), unter Windows nicht.
- **Möglichkeiten:** Untergrenze auf das Baudatum anheben (klein, verengt das Fenster); Roughtime (signierte Antworten, Serverangebot klein); NTS (TLS-Exporter und AEAD-Verfahren, deren Verfügbarkeit in BouncyCastle erst zu prüfen wäre).

### 5.4 Public-Suffix-Liste

- **Beleg:** `CertificateVerifier.MatchesDnsName` verlangt mindestens zwei Labels nach `*.`; `ProjektZeh.Tests/CertificateVerifierTests.cs` hält fest, dass `*.co.uk` zu `example.co.uk` passt.
- **Risiko:** Ausnutzbar nur mit einem Zertifikat einer vertrauten CA für ein ganzes öffentliches Suffix, also bei Fehlausstellung. Cookies der Apps sind davon getrennt und nicht geprüft.
- **Möglichkeiten:** als Grenze führen (Empfehlung) oder Liste einbetten, mit derselben Pflegefrage wie beim Bundle.

### 5.5 IPv6

- **Beleg:** `Network/NetworkTarget.cs` und `Ipv4Configuration` lassen nur IPv4 und ASCII-Namen zu ([Handbuch](../../handbuch/BEDIENUNG.md)). Cosmos 9b1f5778 kennt laut `docs/articles/user/network.md` im Branch `cosmos` link-lokales IPv6, aber keine Router Advertisements, kein SLAAC oder DHCPv6, und die .NET-Socketklassen erreichen nur IPv4.
- **Folge:** Nur-IPv6-Server sind nicht erreichbar. Die Zertifikatsprüfung ist davon nicht berührt.
- **Aufwand:** Routing und Adressbezug in Cosmos, Socket-Plugs, dann `iPAddress`-Prüfung und `nameConstraints` für IPv6. Eigenes Projekt, kein Teil von 12.2.

## 6. Entscheidung

| Option | Inhalt | Bewertung |
|---|---|---|
| A | 12.2 jetzt abhaken, ohne Auflagen | nicht empfohlen: der langsame erste Abruf und die knappe Frist gingen unter |
| **B** | **12.2 gilt als erledigt mit den Grenzen G1–G7; Folgeblöcke für F1 bis F3** | **empfohlen** |
| C | 12.2 bleibt offen, bis der erste Abruf schneller ist und VMware gemessen wurde | vertretbar, wenn die Abnahme aus #415 wörtlich gelten soll (VMware-Prüfung des ersten Abrufs); Aufwand wenige Tage plus ein Benutzer mit VMware |
| D | 12.2 bleibt offen, bis auch Widerruf und Bundle-Pflege gelöst sind | geht über den Roadmap-Text hinaus; 1 bis 3 Wochen |

**Grenzen, die mit B benannt werden:**

- **G1** Kein Widerruf (OCSP, CRL, Stapling).
- **G2** Wurzelbundle nur mit neuem Kernel; kein distrust-after, keine Altersgrenze, kein AIA.
- **G3** Zeit nicht authentifiziert; bei falscher RTC kann ein Angreifer auf dem Pfad die Uhr ab dem Bundle-Stand setzen.
- **G4** Keine Public-Suffix-Liste.
- **G5** Nur IPv4.
- **G6** Erster Abruf nach dem Start: KVM rund 26–28 s, TCG rund 3–5 Minuten (bis F1); unter TCG knappe 10-s-Frist.
- **G7** VMware nur durch den früheren Lauf mit 4 vCPUs belegt, Uhr dort vermutlich in Ortszeit; echte Hardware ungeprüft.

**Folgeblöcke (Vorschlag, nicht beauftragt):**

- **F1** (hoch): erster Abruf und Frist nach 4.3.
- **F2** (mittel): Regel und CI-Prüfung für das Alter des Wurzelbundles; distrust-after bewerten.
- **F3** (mittel): RTC unter VMware und erster HTTPS-Abruf dort messen.

**Zur Entscheidung:** B, C oder anderes? Genügt der VMware-Nachweis vom 26.11. für die Abnahme aus #415? Erst nach der Antwort eines Projektbenutzers wird 12.2 in der [Roadmap](../../../ROADMAP.md) geändert.

### Entscheidung vom 30. November 2026

Lars antwortete im Terminal des Dispatchers mit „Ja“ auf die Frage, ob 12.2 mit den benannten Grenzen G1–G7 als erledigt gilt, mit den Folgeblöcken F1–F3 als Empfehlung. Das ist **Option B**.

- 12.2 ist in der Roadmap abgehakt.
- Die Folgeblöcke sind angelegt und nicht zugeteilt: F1 = [#761](https://github.com/peterzw98/ProjektZehOS/issues/761), F2 = [#762](https://github.com/peterzw98/ProjektZehOS/issues/762), F3 = [#763](https://github.com/peterzw98/ProjektZehOS/issues/763).
- Nach Option B gilt der VMware-Nachweis vom 26. November ([#719](https://github.com/peterzw98/ProjektZehOS/issues/719)) mit Grenze G7 für die Abnahme als ausreichend. VMware wurde nicht neu geprüft; die Messung steht in #763.
