# Paketformat 3: Festlegung (Block P0)

Stand 9. Dezember 2026. Ergebnis von Block P0 des Plans [Pakete, Stufen 0 bis 3](../plans/2026-12-09-pakete-stufen-plan.md). Entschieden von
Peter (E12): alle Formatänderungen in **einer** neuen Version. Diese Datei ist die verbindliche Vorgabe für P0b (Parser), P3 (Komprimierung),
K3 (Kernelpaket), L2c, L3a, L4d (Fähigkeiten) und S2 (Dienste). Umgesetzt ist davon nichts.

Grundlage: `docs/PACKAGE_FORMAT.md`, Abschnitt „Format 2“, und `ProjektZeh/Packages/PackageManifest2.cs` auf `master` @ `96ac5bc6e`.

## 1. Grundsatz

Format 3 ist Format 2 mit vier Zusätzen. Alles, was hier nicht steht, gilt unverändert wie in Format 2 (Kodierung, Reihenfolge, Grenzen, Pfade,
Links, Signatur).

- Kopfzeile: `zehos-package 3`.
- Ein Kernel ab P0b liest `zehos-package 2` **und** `zehos-package 3`. Ältere Kernel lehnen Format 3 an der Kopfzeile ab („unbekanntes Format“).
- **Ein Paket, das keinen der vier Zusätze benutzt, bleibt Format 2.** Die Werkzeuge schreiben `zehos-package 3` nur, wenn ein Zusatz vorkommt.
  So bleiben alle heutigen Pakete für alte Kernel installierbar.
- In einem Manifest mit Kopf `zehos-package 2` sind alle Zusätze ungültig.
- Ein Manifest im Format 3 **muss** `min-kernel` tragen. Der Wert ist mindestens die ZehOS-Version, die den benutzten Zusatz umsetzt. Der Parser
  prüft nur, dass das Feld da ist; welche Version nötig ist, weiß der Herausgeber.

## 2. Feldreihenfolge in Format 3

Neue Zeilen sind mit `+` markiert:

```text
zehos-package 3
id=…
version=…
release=…
runtime=linux-x64-v1 | zehos-kernel-v1          + zweiter Wert
license=…
name=…
entry=…
start=boot | login                              + neu, höchstens einmal
capability=net
capability=storage
capability=files
capability=userfiles                            + neu
capability=system                               + neu
capability=compositor                           + neu
memory-mib=…
min-kernel=…                                    Pflicht in Format 3
depends=…
provides=…
exec=… / file=…
link=…
packed=zstd <sha256 klein> <bytes> <pfad>       + neu, 0 bis 4096 Zeilen
end
```

## 3. Zusatz A: Kernelpaket (`runtime=zehos-kernel-v1`)

Ein Kernelpaket trägt genau einen Kernel. Es wird nie in den Paketbestand (`PackageStore2`) gestuft oder aktiviert; nur das Kernelupdate (K3)
verarbeitet es.

| Regel | Wert |
| --- | --- |
| `runtime` | `zehos-kernel-v1` |
| `id` | genau `zehos-kernel` |
| `version` | die ZehOS-Version des Kernels (`Major.Minor.Patch`) |
| Inhalt | genau eine Zeile `file=<sha256> <bytes> boot/kernel.elf`; keine `exec`-, `link`-, `packed`-Zeile |
| Größe | höchstens 64 MiB (`UpdateManifest.MaximumKernelBytes`) |
| verboten | `name`, `entry`, `start`, `capability`, `memory-mib`, `depends`, `provides` |
| `min-kernel` | Pflicht wie überall in Format 3: die älteste Version, die auf diesen Kernel aktualisieren darf |

`boot/kernel.elf` ist nur für `runtime=zehos-kernel-v1` ein gültiger Pfad. Für `runtime=linux-x64-v1` bleiben Pfade auf `usr/`, `lib/`, `etc/`
beschränkt.

Signatur: Ein Kernelpaket trägt **zwei** Signaturen über dieselben Manifestbytes. `manifest.sig` ist wie bei jedem Paket mit dem
Paketschlüssel erzeugt, damit Katalog und Repository einheitlich bleiben. `update.sig` ist mit dem **Kernelupdate-Schlüssel** erzeugt
(`ManifestSignature`, Entscheidung E2); nur sie entscheidet, ob der Kernel installiert wird. Ein gestohlener Paketschlüssel kann damit einen
Kernel anbieten, aber keinen gültigen liefern.

Verhalten im Bestand: `PackageStore2.Stage` und `Activate` lehnen `runtime=zehos-kernel-v1` ab, Text
`Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.`

## 4. Zusatz B: Dienstkennzeichen (`start=`)

| Wert | Bedeutung |
| --- | --- |
| `start=boot` | der Kernel startet `entry` selbst, sobald der Paketbestand eingebunden ist |
| `start=login` | der Kernel startet `entry` nach jeder Anmeldung mit der Identität des Kontos |

Nur zusammen mit `entry`, nur mit `runtime=linux-x64-v1`. Der Parser liest das Feld; den Start selbst liefern L5 und S2. Ein Kernel, der das Feld
liest, aber noch nicht startet, installiert das Paket und startet es nicht von selbst. Dienstpakete setzen deshalb `min-kernel` auf die Version
mit L5.

## 5. Zusatz C: Fähigkeiten

Die Reihenfolge der `capability`-Zeilen ist fest: `net`, `storage`, `files`, `userfiles`, `system`, `compositor`. Jede höchstens einmal.

| Wert | Bedeutung | Umsetzung |
| --- | --- | --- |
| `userfiles` | Dateizugriff auf alles, was das Konto des Starters laut `FileAccessControl` darf (ganzes Home und freigegebene Orte), geprüft je Zugriff | L2c |
| `system` | Zugriff auf die Systemdienst-Schnittstelle (Konten, Pakete, Energie und weitere), geprüft je Aufruf | L3a |
| `compositor` | darf die Bildfläche und die Eingabe übernehmen; höchstens ein Prozess zur Zeit | L4d |

`userfiles` schließt `files` ein; beide zusammen sind ungültig (`Faehigkeit files ist in userfiles enthalten.`).

Alle drei sind dem Herausgeber vorbehalten (Entscheidung E13). Technisch folgt das schon daraus, dass nur der Herausgeber Manifeste signiert;
`docs/PAKETE_ERSTELLEN.md` nennt sie als „nicht für fremde Pakete“.

Ein Kernel ab P0b liest diese Fähigkeiten, wertet sie aber erst aus, wenn der jeweilige Block (L2c, L3a, L4d) gemergt ist; bis dahin
startet ein solches Programm wie ohne die Fähigkeit. Der Schutz davor ist `min-kernel`: Ein Paket, das eine der Fähigkeiten braucht, nennt die
Version, die sie umsetzt. Der Block, der eine Fähigkeit umsetzt, ergänzt zugleich die Startsperre für Kernel-Bauten, in denen sie abgeschaltet
ist (Text: `<id> braucht die Faehigkeit <name>, die dieser Kernel nicht kann.`).

## 6. Zusatz D: Komprimierung je Datei (`packed=`)

```text
exec=<sha256 des entpackten Inhalts> <entpackte bytes> usr/bin/programm
packed=zstd <sha256 der übertragenen Datei> <übertragene bytes> usr/bin/programm
```

- Die `exec`- oder `file`-Zeile beschreibt weiter den **entpackten** Inhalt. Sie allein bestimmt, was auf der Platte liegt und geprüft wird.
- Eine `packed`-Zeile sagt: Diese Datei liegt auf dem Server komprimiert unter `files/<pfad>.zst`. Ihr Pfad muss der Pfad einer `exec`- oder
  `file`-Zeile desselben Manifests sein.
- `packed`-Zeilen stehen nach allen `link`-Zeilen, ordinal nach Pfad, kein Pfad doppelt, höchstens 4096.
- Algorithmus: nur `zstd`. Übertragene Größe: 1 bis entpackte Größe (eine Datei, die komprimiert nicht kleiner wird, bleibt unkomprimiert).
- Grenze gegen Entpackbomben: Der Entpacker schreibt nie mehr als die entpackte Größe aus der `exec`/`file`-Zeile und bricht sonst ab; die Summe
  aller entpackten Größen bleibt bei höchstens 1 GiB.
- Der Katalog nennt weiter die Summe der **entpackten** Inhaltsbytes (sie ist für die Platzprüfung maßgeblich).
- Ein Kernel ab P0b ohne P3 lehnt beim Stufen jedes Manifest mit `packed`-Zeilen ab: `Komprimierte Pakete kann dieser Kernel noch nicht laden.`
- HTTP bleibt ohne `Content-Encoding`; komprimiert ist die Datei selbst.

## 7. Katalog

`zehos-catalog 2` bleibt unverändert. Ein Kernelpaket steht darin als gewöhnliche `package=`-Zeile mit `id` `zehos-kernel`.

- Alte Kernel: `pkg install zehos-kernel` scheitert beim Stufen an der Kopfzeile des Manifests, bevor etwas geschrieben wird. `pkg upgrade`
  berührt nur installierte Pakete und damit nie `zehos-kernel`.
- Kernel ab P0b: `pkg install zehos-kernel` scheitert mit dem Text aus Abschnitt 3; `pkg list` zeigt den Eintrag als
  `zehos-kernel <version> verfuegbar (Kernel; update install)`.

## 8. Schutz beim Rückfall auf einen älteren Kernel

Problem: Ein Kernel vor P0b sperrt den **ganzen** Paketbestand, sobald ein aktives Manifest ein unbekanntes Format hat (`ReadActive`: „jede
Abweichung im Format … sperrt den ganzen Bestand“). Fällt das System nach einem Kernelupdate auf einen solchen Kernel zurück, während ein
Format-3-Paket aktiv ist, wären alle Pakete weg.

Regeln:

1. `PackageStore2` bekommt eine Abfrage `Func<UpdateVersion?> oldestBootableKernel` (liefert die kleinste Kernelversion, die in einem der
   Startplätze liegt; `null`, wenn unbekannt). `Activate` lehnt eine Menge mit einem Format-3-Manifest ab, wenn dieser Wert kleiner ist als
   `PackageManifest2.FirstFormat3Kernel` (die ZehOS-Version, in der P0b erscheint):
   `<id> <version> braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS <version>, das dieses Format nicht lesen kann. Nach dem naechsten Kernelupdate erneut versuchen.`
2. Ist der Wert `null` (kein A/B, Zustand unbekannt), gilt die Regel als erfüllt. Bis K1b sie verdrahtet, bleibt die Abfrage `null`.
3. Betrieb: Das erste Format-3-Paket wird erst veröffentlicht, wenn ein Release mit P0b in beiden Startplätzen der Nutzer liegen kann, also
   frühestens nach dem zweiten Kernelrelease ab P0b. Das steht als Hinweis in `docs/PAKETE_ERSTELLEN.md`.
4. Kernel ab P0b sperren bei einem **einzelnen** aktiven Manifest mit unbekannter Kopfzeile (`zehos-package 4` und später) nicht mehr den ganzen
   Bestand, sondern lassen dieses Paket aus dem Index und melden es in `pkg list` als `nicht lesbar (neueres Format)`. Signatur und Hash gegen
   `active2` werden weiter geprüft; nur das Parsen des Inhalts entfällt. So wiederholt sich das Problem bei Format 4 nicht.

## 9. Werkzeuge

`scripts/package2.py` und `scripts/build-native-package.py`:

- schreiben `zehos-package 3` genau dann, wenn `runtime=zehos-kernel-v1`, `start`, eine der drei neuen Fähigkeiten oder eine `packed`-Zeile
  vorkommt; sonst `zehos-package 2` wie bisher, Byte für Byte unverändert
- verlangen in diesem Fall `min-kernel`
- prüfen dieselben Regeln wie der Parser (Abschnitte 3 bis 6)

## 10. Was diese Festlegung nicht regelt

- den Entpacker und seine Bibliothek (N5, P3)
- wann genau ein Dienst startet und neu gestartet wird (L5, S2)
- die Operationen hinter `system` (L3-0) und die Rolle `compositor` (L4d)
- den Ablauf des Kernelupdates aus dem Katalog (K3) und die Startplätze (K1)
