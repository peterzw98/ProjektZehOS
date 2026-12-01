# distrust-after für das TLS-Wurzelbundle: Bewertung

Stand: 30. November 2026, Block [#762](https://github.com/peterzw98/ProjektZehOS/issues/762) (Folgeblock F2 aus der [HTTPS-Entscheidungsvorlage](2026-11-29-https-12-2-entscheidung.md), Abschnitt 5.2). Nur Bewertung, nichts davon ist umgesetzt.

## Ergebnis

**Empfehlung: umsetzen, mit niedriger Priorität und als eigener Block; bis dahin als Grenze G2 führen.** Der Nutzen ist heute klein (eine betroffene Wurzel im eingebetteten Bundle), wächst aber, wenn der NSS-Entwicklungsstand vom 13. November so in ein Bundle gelangt, auf vier. Die Datei zu tauschen löst das nicht, weil das PEM-Format die Angabe nicht trägt. Die Entscheidung trifft ein Projektbenutzer.

## Was distrust-after bedeutet

Mozilla kann einer Wurzel ein Datum geben, ab dem **neu ausgestellte** Serverzertifikate nicht mehr gelten; ältere bleiben bis zu ihrem Ablauf oder Widerruf gültig ([Mozilla Wiki, Additional Trust Changes](https://wiki.mozilla.org/CA/Additional_Trust_Changes)). In `certdata.txt` steht dafür das Attribut `CKA_NSS_SERVER_DISTRUST_AFTER` an der Wurzel.

Firefox setzt es so um ([`NSSCertDBTrustDomain.cpp`, Stand 8c6023a9](https://github.com/mozilla-firefox/firefox/blob/8c6023a92c3a0dcd8dd64522562d9ffdc26cba51/security/certverifier/NSSCertDBTrustDomain.cpp), `IsDistrustedCertificateChain` und `IsChainValid`):

- Verglichen wird das `notBefore` des Serverzertifikats mit dem Datum der Wurzel, an der die gebaute Kette endet. Liegt es danach, meldet die Prüfung `ERROR_ISSUER_NO_LONGER_TRUSTED`.
- Es gilt nur für eingebaute Wurzeln, nicht, wenn dieselbe Wurzel zusätzlich vom Benutzer oder System eingetragen ist.
- Zusätzlich zählen für Certificate Transparency keine Zeitstempel (SCT) nach diesem Datum ([`MultiLogCTVerifier.cpp`](https://github.com/mozilla-firefox/firefox/blob/8c6023a92c3a0dcd8dd64522562d9ffdc26cba51/security/ct/MultiLogCTVerifier.cpp), `VerifySingleSCT`).

## Was ZehOS heute hat

- Das Bundle ist eine PEM-Datei. Das Werkzeug, das sie erzeugt ([`mk-ca-bundle.pl`](https://github.com/curl/curl/blob/master/scripts/mk-ca-bundle.pl), am 30. November Version 1.35; unser Bundle: 1.33), wählt Wurzeln nach der Vertrauensstufe und gibt Name, Fingerabdruck und Zertifikat aus. Die gelesene Version 1.35 enthält `DISTRUST_AFTER` nicht. Die [curl-Seite](https://curl.se/docs/caextract.html) weist selbst darauf hin, dass zusätzliche Beschränkungen aus Firefox fehlen (genannt werden Name-Constraints).
- `TlsTransport.LoadAnchors` (`ProjektZeh/Network/TlsTransport.cs`) lädt jede Wurzel mit starkem Schlüssel, verträglichen kritischen Erweiterungen und Serverzweck. Eine Datumsgrenze kennt es nicht.
- `CertificateVerifier.Verify` (`ProjektZeh/ThirdParty/CosmosHttp/CertificateVerifier.cs`) prüft die Gültigkeit jedes Zertifikats zum aktuellen Zeitpunkt (`CheckValidity`) und endet beim ersten passenden Anker (`Contains(trusted, current)` oder `FindIssuer(current, trusted, …)`). Das `notBefore` des Serverzertifikats wird mit nichts anderem verglichen.

## Betroffene Wurzeln

Verglichen wurden die Zertifikate im eingebetteten Bundle mit `certdata.txt` über den SHA-1 des Zertifikats.

| `certdata.txt` | SHA-256 der Datei | für Server vertraut | Bundle-Wurzeln mit Server-distrust-after |
|---|---|---:|---|
| Firefox [f6dd0159](https://github.com/mozilla-firefox/firefox/blob/f6dd0159931e/security/nss/lib/ckfw/builtins/certdata.txt) (Grundlage unseres Bundles, laut Kopfzeile) | `beb7e6df…63eb` | 121, genau die 121 im Bundle | Izenpe.com (15.04.2026) |
| Firefox [7ff62457](https://github.com/mozilla-firefox/firefox/blob/7ff62457dcf1/security/nss/lib/ckfw/builtins/certdata.txt) (Branch `release` am 30.11.) | `3ec2b4d2…e510` | 118 | Izenpe.com; entfernt: emSign Root CA - C1, ECC Root CA - C3, ECC Root CA - G3 |
| NSS [8c60e757](https://github.com/nss-dev/nss/blob/8c60e757c30b1b239bae46532b4f6d4ebb1e1cad/lib/ckfw/builtins/certdata.txt) (Entwicklung, 13.11.) | `6d177e33…7292` | 113 | Izenpe.com (15.04.2026), Firmaprofesional CIF A62634068 (06.08.2026), DigiCert Trusted Root G4 (14.09.2026), emSign Root CA - G1 (16.11.2026) |

Der NSS-Entwicklungsstand ist noch kein veröffentlichtes Bundle und kann sich ändern. Gegenüber unserem Bundle sind dort acht Wurzeln nicht mehr für Server vertraut.

## Risiko ohne Umsetzung

- ZehOS akzeptiert Serverzertifikate, die eine solche Wurzel nach ihrem Datum ausgestellt hat, Firefox nicht. Ob es solche Zertifikate gibt, wurde nicht geprüft.
- Für Izenpe sind rechtmäßige ältere Zertifikate bald abgelaufen: Die [Baseline Requirements](https://cabforum.org/working-groups/server/baseline-requirements/requirements/) erlauben vor dem 15. März 2026 ausgestellten Zertifikaten höchstens 398, danach 200 Tage. Zertifikate bis zum 15. April 2026 laufen damit spätestens im April 2027 ab.
- Pakete und Updates hängen nicht allein an TLS (Ed25519-Signaturen, Abschnitt 5.1 der Entscheidungsvorlage). Betroffen sind `fetch` und HTTPS in Apps.
- **Grenze des Verfahrens:** `notBefore` setzt die CA selbst. Gegen eine CA, die zurückdatiert, hilft distrust-after ohne CT-Prüfung nicht; ZehOS prüft keine SCT. Dagegen hilft nur, die Wurzel zu entfernen.

## Umsetzung (Skizze, nicht beauftragt)

1. **Daten:** Aus der `certdata.txt`, deren SHA-256 in der Kopfzeile des Bundles steht, eine kleine Tabelle „SHA-256 der Wurzel, Datum“ erzeugen und einchecken (Skript in `scripts/`, MPL-2.0-Hinweis). Sie gehört zum Bundle-Update und braucht dieselbe Freigabe; ein Test prüft, dass Tabelle und Bundle zum selben `certdata.txt` gehören. `cacert.pem` bleibt unverändert.
2. **Prüfung:** In `CertificateVerifier.Verify` beim Abschluss an einem Anker (beide Zweige) `chain[0].NotBefore` mit dessen Datum vergleichen.
3. **Wichtig:** Ein abgelehnter Anker darf die Suche nicht beenden. Heute nimmt der Verifizierer den ersten Anker; bei Kreuzsignaturen kann ein zweiter Weg zu einer anderen Wurzel gültig sein. Ohne diese Änderung drohen falsche Ablehnungen, besonders bei einer großen CA wie DigiCert.
4. **Tests:** Zertifikat vor, genau am und nach dem Datum; zweiter Weg über eine andere Wurzel; Wurzel ohne Eintrag; Shell- und App-Pfad. Dazu nativer Bau und HTTPS im Gast.

Aufwand (Schätzung eines Agenten): ein bis zwei Tage. Laufzeit und Speicher fallen bei wenigen Einträgen nicht ins Gewicht (nicht gemessen).

**Alternativen:** Betroffene Wurzeln ganz weglassen (strenger als Mozilla, bricht gültige ältere Zertifikate und verlangt ein vom Original abweichendes Bundle) oder bei der Grenze bleiben (Mozilla entfernt solche Wurzeln später ganz; bis dahin wirkt nur das nächste Bundle-Update).

## Nicht geprüft

Kein Code geändert oder im Gast ausgeführt. Nicht untersucht: ob heute Server Zertifikate vorlegen, die an distrust-after scheitern würden; weitere Beschränkungen außerhalb von `certdata.txt` (etwa Name-Constraints in Firefox); andere Programme als Firefox und curl.
