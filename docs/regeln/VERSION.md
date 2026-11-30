# ZehOS-Version

Ausgelagert aus `AGENTS.md`, damit nicht jede Sitzung diese Regeln mitlädt. Sie gelten unverändert; bei Widerspruch gilt `AGENTS.md`.

PRs ändern die ZehOS-Version nicht. Der Bau leitet sie aus Git ab (`ProjektZeh/ProjektZeh.csproj`, Ziel `ZehOSVersionFromGit`): `<ZehOSVersionPrefix>.<ZehOSPatchBase + first-parent-Commits seit der letzten Änderung dieser beiden Zeilen>`; jeder Merge nach `master` erhöht den Patch um eins. Minor oder Major hebt nur ein eigener PR auf Entscheidung eines Projektbenutzers an (Prefix setzen, `ZehOSPatchBase` auf 0); dessen Merge ist dann genau `X.Y.0`. Bauen braucht die vollständige Git-Historie; Releases übergeben `-p:Version`, und der Tag muss der abgeleiteten Version entsprechen. Branch-Bauten tragen keine eindeutige Nummer (sie zählen eigene Commits mit); Messungen und Berichte nennen deshalb Nummer und Commit, wie sie `version` und die Bootzeile zeigen (`0.5.n+<Commit>`). Ändert ein PR `ZehOSVersionPrefix` oder `ZehOSPatchBase`, setzt er den Zähler zurück: `ZehOSPatchBase` dann vor dem Merge auf den aktuellen Patch von `master` plus eins (beziehungsweise 0 mit neuem Prefix). Die README nennt keine konkrete ZehOS-Version (Platzhalter `<Version>`). Diese Regel betrifft die ZehOS-Version; Updates von Abhängigkeiten bleiben gesondert abzustimmen.

## TLS-Wurzelbundle

`ProjektZeh/ThirdParty/CosmosHttp/cacert.pem` ist die Liste der Wurzelzertifikate, denen HTTPS in ZehOS vertraut. Sie ändert sich nur mit einem neuen Kernel.

**Freigabe.** Ein neues Bundle ist ein Abhängigkeitsupdate: Es braucht vor dem Commit die Freigabe eines Projektbenutzers (Lars, Peter oder Azazel, Wege nach `AGENTS.md`, „Freigaben“). Nachsehen und Vergleichen ist ohne Freigabe erlaubt. Ohne Freigabe bleibt die bestehende Datei.

**Wann prüfen.**

- Vor jedem Release, also vor dem Setzen des Tags: auf [curl.se/docs/caextract.html](https://curl.se/docs/caextract.html) nachsehen, ob ein neuerer Stand als in der Kopfzeile gelistet ist. Wenn ja, beim Projektbenutzer die Freigabe erfragen; die Anfrage nennt beide Stände und die entfernten und neuen Wurzeln. Lehnt er ab oder antwortet er vor einem dringenden Release nicht, nennt der Freigabeantrag für das Release den alten Stand ausdrücklich.
- Wenn die CI warnt (Bundle älter als 120 Tage).
- Außer der Reihe, wenn Mozilla einer Wurzel kurzfristig das Vertrauen entzieht und das bekannt wird.

**Quelle.** Nur die datierte Datei des curl-Projekts, `https://curl.se/ca/cacert-JJJJ-MM-TT.pem` (aus Mozillas `certdata.txt` erzeugt, MPL-2.0), mit der Prüfsumme `https://curl.se/ca/cacert-JJJJ-MM-TT.pem.sha256`.

**Aktualisieren** (eigener PR, nur nach Freigabe):

1. Datei und Prüfsumme in ein leeres Verzeichnis laden und dort `sha256sum --check cacert-JJJJ-MM-TT.pem.sha256` ausführen. Datei und Prüfsumme kommen vom selben Server; das belegt nur eine unverfälschte Übertragung.
2. Gegen Mozilla prüfen: Die Zeile `## SHA256:` in der Kopfzeile ist die Prüfsumme der zugrunde liegenden `security/nss/lib/ckfw/builtins/certdata.txt`. Dieselbe Prüfsumme muss ein Stand dieser Datei in [mozilla-firefox/firefox](https://github.com/mozilla-firefox/firefox/commits/release/security/nss/lib/ckfw/builtins/certdata.txt) (Branch `release`) haben, und die Wurzeln des Bundles müssen den dort für Server vertrauten (`CKA_TRUST_SERVER_AUTH`, `CKT_NSS_TRUSTED_DELEGATOR`) entsprechen. Abgelaufene Wurzeln lässt das Werkzeug von curl weg.
3. Unverändert als `cacert.pem` übernehmen, mit LF-Zeilenenden: `git show HEAD:ProjektZeh/ThirdParty/CosmosHttp/cacert.pem | sha256sum` ergibt die veröffentlichte Prüfsumme.
4. `ORIGIN.txt` daneben (Stand, Prüfsummen, `certdata.txt`-Commit) anpassen. Im PR die entfernten und neuen Wurzeln nennen, ebenso neue `CKA_NSS_SERVER_DISTRUST_AFTER`-Einträge ([Bewertung](../superpowers/specs/2026-11-30-tls-distrust-after.md); ZehOS wertet sie nicht aus).
5. Prüfen: Hosttests (das Bundle muss unter 256 KiB bleiben und über 100 nutzbare Wurzeln liefern), nativer Bau und HTTPS-Abruf im Gast (`docs/regeln/PRUEFEN.md`). Das neue Standdatum ist zugleich die Untergrenze der TLS-Uhr; `ProjektZeh.Tests/SystemClockTests.cs` nennt es fest: `Bound` auf das neue Standdatum setzen und `Server` mindestens zwei Tage danach legen, falls es das nicht mehr ist.

**CI-Prüfung** (`scripts/check-tls-roots-age.py`, liest nur die Kopfzeile, ohne Netzzugriff):

| Lauf | zu alt | Datum fehlt, unlesbar oder in der Zukunft |
| --- | --- | --- |
| Pushes auf `master` und PRs (Job **Docs, scripts and workflow lint**), manueller Start | Warnung | Warnung (das eingecheckte Bundle prüfen zusätzlich die Hosttests) |
| wöchentlich (`tls-roots.yml`) | Lauf scheitert | Lauf scheitert |
| Release (`release.yml`) | Warnung | Release bricht ab: HTTPS wäre im Kernel gesperrt |

Der wöchentliche Lauf hängt an keinem PR und blockiert nichts; er scheitert, damit das Alter auch ohne neue Commits auffällt. Eine Benachrichtigung erhält laut [GitHub-Doku](https://docs.github.com/en/actions/concepts/workflows-and-actions/notifications-for-workflow-runs) nicht das Team, sondern nur die Person, die den Workflow angelegt hat, beziehungsweise zuletzt die `cron`-Zeile geändert oder den Workflow wieder aktiviert hat (nach deren Einstellungen). GitHub schaltet Zeitpläne in öffentlichen Repositorys nach 60 Tagen ohne Aktivität ab.

**Warum 120 Tage.** curl.se prüft Mozillas Datei täglich und erzeugt nur bei Änderungen einen neuen Stand. Die am 30. November 2026 gelisteten zehn Stände (9. September 2025 bis 5. November 2026) liegen 16 bis 107 Tage auseinander (Median 43). 120 Tage liegen über dem größten beobachteten Abstand: Wer die Warnung sieht, findet nach diesem Verlauf einen neueren Stand vor. **Grenze:** Das Alter erkennt nicht, ob es einen neueren Stand gibt; auch ein junges Bundle kann zurückgezogene Wurzeln enthalten. Deshalb die Prüfung vor jedem Release.
