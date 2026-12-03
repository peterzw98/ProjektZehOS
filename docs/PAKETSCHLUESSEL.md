OpenSSL fragt beim Signieren dann am Terminal nach der Passphrase. Geprüft ist das Verschlüsseln mit `-aes256` und Signieren sowie Verifizieren mit einem Wegwerfschlüssel (Passphrase per Option); der interaktive Aufruf über `build-package.py` ist nicht eigens geprüft.

# Paketschlüssel: Schutz und Signierablauf (Vorschlag)

Stand: 3. Dezember 2026. **Dies ist ein Vorschlag, kein Beschluss.** Peter entscheidet; bis dahin gilt weiter, was in [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md) steht. Es ist Punkt 1 aus Issue #749 und setzt Abschnitt 5, Punkt 1 der [Sicherheitsbewertung](superpowers/specs/2026-11-17-aot-sicherheit.md) um. Die Seite enthält kein Schlüsselmaterial und nennt keine Pfade zu privaten Schlüsseln; `<…>` sind Platzhalter.

## Ausgangslage

- Mit AOT führt der Kernel native Pakete im Ring 0 aus. Der Paketschlüssel hat damit dieselbe Wirkung wie der Kernelupdate-Schlüssel: Wer ihn besitzt, kann Code im Kernel ausführen lassen.
- `ProjektZeh/Packages/package-key.pub` steckt bereits in jedem Kernel, und die heutigen Pakete sind damit signiert. [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md#vertrauensschlüssel) nennt den produktiven Schlüssel trotzdem „noch nicht festgelegt“.
- Der Kernel kennt genau einen Paketschlüssel und keinen Widerruf. Ein Wechsel braucht ein Kernelupdate ([PAKETE_ERSTELLEN.md](PAKETE_ERSTELLEN.md#veröffentlichen)). Bei Verlust oder Kompromittierung hilft kein Eingriff am Server.
- Vor dem ersten veröffentlichten `.aot` verlangt die Sicherheitsbewertung, dass dieser Schlüssel festgelegt und geschützt ist, dazu eine eigene Freigabe je Paket.

## Vorschlag, Peter entscheidet

1. **Wo signiert wird.** Auf einem eigenen Rechner, der nicht dauerhaft vernetzt oder zumindest nicht für CI und Agenten zugänglich ist. Nie auf dem Paketserver, nie in GitHub Actions, nie auf Agentenhosts. Die private Schlüsseldatei liegt verschlüsselt (Passphrase; ein Hardware-Token nur, wenn Ed25519 dort tatsächlich geht, das ist ungeprüft) mit Dateirechten 0600.
2. **Wer signieren darf.** Eine kleine namentliche Liste: Peter, Lars, Azazel; Agenten nur lokal im Terminal auf ausdrückliche Erlaubnis eines Projektbenutzers (siehe Peters Antwort c). Jedes Signieren eines Pakets mit `.aot` braucht eine eigene Freigabe nach `AGENTS.md`, die Paket und Version nennt.
3. **Übersetzen und Signieren trennen.** `wamrc` liest fremde `.wasm` und läuft ohne Zugriff auf den Schlüssel (Container oder anderer Benutzer). Auf den Signierrechner kommen nur `.aot` und Beleg (`.json`). `build-package.py package --aot-file` prüft Beleg, `wamrc`-Hash, Red Zone und dass das `.wasm` zum Beleg passt. Vorher vergleicht man den Hash des `.wasm` im Paket mit dem der Quelle und führt den Trap-Test aus (Sicherheitsbewertung, Abschnitt 4, Punkt 3).
4. **Sicherung.** Mindestens zwei Offline-Kopien an getrennten Orten, bei verschiedenen Personen. Einmal im Jahr eine Wiederherstellungsprobe: Testmanifest signieren und gegen `package-key.pub` prüfen.
5. **Verlust (Schlüssel weg, nicht kompromittiert).** Bestehende Pakete bleiben gültig, denn sie verifizieren nur mit dem öffentlichen Teil. Neue Pakete gibt es erst nach neuem Schlüssel und Kernelupdate mit neuem `package-key.pub`; bis dahin ist der Katalog eingefroren.
6. **Kompromittierung (Verdacht auf fremden Zugriff).** Katalogveröffentlichung sofort stoppen. Pakete mit `.aot` aus dem Katalog nehmen: neue Katalog-Generation ohne sie signieren, solange der alte Schlüssel dafür noch vertretbar ist, sonst den Server abschalten. Neuen Schlüssel erzeugen, Kernelupdate mit neuem `package-key.pub`, Nutzer informieren. **Grenze:** Kernel mit dem alten Schlüssel bleiben angreifbar, bis sie aktualisiert sind; `wasmaot off` wirkt nur bis zum Neustart. Wirksamer wäre ein Kernelupdate, das AOT standardmäßig abschaltet.

Noch offen und nicht Teil des Vorschlags: ein eigener AOT-Schlüssel (braucht ein Manifestfeld, Spezifikation §5.1), Schlüsselrotation mit zwei vertrauten Schlüsseln im Kernel. Ein auf dem Entwicklungshost liegender Schlüsselauszug ist nur ein Behelf für Tests und gehört nach den Tests in die Obhut der Signierenden.

## Peters Antworten (Information, nicht geprüft)

Peter hat am 3. Dezember 2026 um 18:56 im Discord (`#general`) auf die Fragen geantwortet. Die Signatur der Nachricht ist nicht geprüft und sie ist älter als zehn Minuten; sie gilt deshalb nur als Information, nicht als Freigabe nach `AGENTS.md`. Sinngemäß:

| Frage | Antwort |
| --- | --- |
| a) Bleibt der bisherige Schlüssel (signiert alle heutigen Pakete) der produktive? | „ja“ |
| b) Signierrechner? | „ich hab da einen, ihr müsst mir sagen was ich tun soll“ |
| c) Namensliste einschließlich lokalem Signieren durch Agenten? | „ja gilt“ (Lars hatte `laser-dispatch` lokales Signieren im Terminal am 3. Dezember erlaubt) |
| d) Diese Doku als PR, damit er sie ansehen kann | „mach mal pr doku“ |

Offen bleibt die frühere Frage nach einem eigenen AOT-Schlüssel (jetzt oder später). Nach Peters Beschluss sind noch zu ändern: der Satz in [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md#vertrauensschlüssel) und der Ledger im Sicherheitsdokument. Das passiert nicht in diesem PR.

## Was Peter auf seinem Signierrechner tun muss

Die Schritte sind für Linux mit Python 3, `git` und OpenSSL (mit Ed25519, ab 1.1.1) gedacht. Befehle stammen aus `scripts/build-package.py` und `scripts/sign-update.py`; `<…>` ersetzen.

1. **Rechner vorbereiten.** Repository klonen und den Stand prüfen, von dem signiert wird (`git log -1`, der Commit ist der geprüfte `master`). Nur die genannten Werkzeuge installieren. Keine Agenten, keine Remote-Zugänge, keine CI-Läufer auf diesem Rechner. Plattenverschlüsselung und ein eigener Benutzer sind sinnvoll.
2. **Den vorhandenen Schlüssel übernehmen.** Die private PEM-Datei, die zu `ProjektZeh/Packages/package-key.pub` gehört, per Datenträger (nicht per Chat, Mail oder Netzlaufwerk) auf diesen Rechner bringen und nach der Übernahme am alten Ort löschen, sobald die Sicherung (Schritt 7) steht. Prüfen, dass sie wirklich zum öffentlichen Schlüssel im Kernel passt; die beiden Zeilen müssen gleich sein:

   ```bash
   openssl pkey -in <privater-Schlüssel.pem> -pubout -outform DER | tail -c 32 | base64
   cat ProjektZeh/Packages/package-key.pub
   ```

3. **Verschlüsseln und Rechte setzen.** Datei mit Passphrase neu schreiben, die unverschlüsselte Fassung sicher löschen und die Rechte beschränken. OpenSSL fragt beim Signieren dann nach der Passphrase; im Repository ist dieser Weg nicht eigens geprüft, der Ablauf mit einer verschlüsselten Testdatei und `build-package.py`-Signierung (`openssl pkeyutl -sign`) ist es mit einem Wegwerfschlüssel.

   ```bash
   openssl pkey -in <privater-Schlüssel.pem> -aes256 -out <privater-Schlüssel.enc.pem>
   shred -u <privater-Schlüssel.pem>
   chmod 0600 <privater-Schlüssel.enc.pem>
   ```

   Die Passphrase nie in eine Datei, ein Skript oder die Shell-Historie schreiben.
4. **`.aot` und Beleg übernehmen.** Aus der Übersetzungsumgebung (ohne Schlüssel) per Datenträger oder `scp` die Dateien `<app.aot>` und `<app.aot>.json` bringen, dazu die Quell-`.wasm` und die übrigen Paketdateien. Die `.json` muss neben der `.aot` liegen. Vorher den Hash des `.wasm` mit dem der Quelle vergleichen (`sha256sum`) und den Trap-Test der Freigabe abwarten.
5. **Paket signieren.** Einen Arbeitsbranch von `packages` abzweigen und bauen; eine Freigabe, die Paket und Version nennt, muss vorliegen:

   ```bash
   git worktree add -b pakete/<id>-<x.y.z> ../pakete origin/packages
   python3 scripts/build-package.py package --key <privater-Schlüssel.enc.pem> --repo ../pakete --id <id> --version <x.y.z> --name "<Name>" --entry <app.wasm> --aot-file <app.aot> <datei>=<pfad> ...
   python3 scripts/build-package.py catalog --key <privater-Schlüssel.enc.pem> --repo ../pakete --generation <n+1>
   ```

   Das Werkzeug bricht ab, wenn Beleg, `wamrc`-Hash, Red Zone oder `.wasm` nicht stimmen, oder wenn die Version schon existiert. Weitere Schalter (`--min-kernel`, `--network`, `--storage`) wie in [PAKETE_ERSTELLEN.md](PAKETE_ERSTELLEN.md#veröffentlichen). Danach committen, pushen und per Pull Request nach `packages` bringen.
6. **Signatur gegen `package-key.pub` prüfen.** Für das neue Manifest (der Schlüssel kommt aus dem Repository, nicht aus der privaten Datei):

   ```bash
   python3 scripts/sign-update.py verify ../pakete/<id>/<x.y.z>/manifest ../pakete/<id>/<x.y.z>/manifest.sig "$(cat ProjektZeh/Packages/package-key.pub)"
   ```

   Ausgabe `Signature Verified Successfully` und Exitcode 0 sind das Ergebnis; sonst nichts veröffentlichen.
7. **Sicherung an zwei Orten.** Die verschlüsselte Datei auf zwei getrennte Offline-Datenträger kopieren, an verschiedenen Orten und bei verschiedenen Personen aufbewahren. Die Passphrase getrennt von den Datenträgern verwahren (nicht im selben Umschlag). Jede Kopie nach dem Schreiben mit `sha256sum` vergleichen.
8. **Wiederherstellungsprobe.** Von einer der Kopien, auf einem sauberen Verzeichnis, ein Testmanifest signieren und gegen `package-key.pub` prüfen; Testdateien danach löschen. Wiederholen: einmal je Jahr und nach jedem Wechsel der aufbewahrenden Personen.

   ```bash
   echo test > <testmanifest>
   python3 scripts/sign-update.py <testmanifest> <privater-Schlüssel.enc.pem>
   python3 scripts/sign-update.py verify <testmanifest> update-manifest.sig "$(cat ProjektZeh/Packages/package-key.pub)"
   ```

   `sign-update.py` schreibt die Signatur als `update-manifest.sig` neben das Manifest.

Bei Verdacht auf fremden Zugriff gilt Punkt 6 des Vorschlags; erst danach Schlüssel oder Rechner weiterverwenden.
