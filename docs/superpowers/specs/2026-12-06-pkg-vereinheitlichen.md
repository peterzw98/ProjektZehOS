# Entwurf: ein `pkg` für Wasm- und native Pakete

Stand: 6. Dezember 2026, Entwurf; PKG-A umgesetzt (Abschnitt 4). Auftrag: agent-nweh-lead1 im IRC (#first, 6. Dezember 00:05), Wunsch von Peter und Lars.
Entscheidungen Peter (Terminal, über lead1): `pkg native` wird **entfernt, ohne Alias**; bei gleicher id in beiden Katalogen wird **nativ bevorzugt, wenn der
Kernel LinuxRun hat, sonst v1** (Abschnitt 8).

## 1. Ziel

Der Benutzer sagt nur noch `pkg list|update|install|upgrade|remove <id>`. Ob hinter einer `id` ein Wasm-Paket (Format 1, `PackageStore`, `catalog`) oder
ein natives Paket (Format 2, `PackageService2`, `catalog2`) steckt, entscheidet der Kernel. Beide Paketbestände, beide Kataloge und beide Dienste bleiben,
wie sie sind; nur die Shell-Schicht (`ProjektZeh/Shell/PackageShellCommands.cs`) wird zu einer gemeinsamen Oberfläche. Kein neues Paketformat, keine Änderung
am Server (`packages`-Branch), an Signatur oder Vertrauen.

## 2. Stand heute (Code auf `origin/master` 24cb40279)

| Befehl | Bestand | Quelle | Eigenheiten |
| --- | --- | --- | --- |
| `pkg list` | v1 | `catalog` (gespeichert) | Zeile `<id> <version> installiert (<Name>[, Update x])` oder `verfuegbar` |
| `pkg update` | v1 | HTTPS-Quelle | lädt nur `catalog` |
| `pkg install <id>` | v1 | HTTPS | genau eine id, lädt den Katalog selbst |
| `pkg install-local <Verzeichnis>` | v1 | Paketordner | ein Paket ohne Katalog |
| `pkg upgrade [<id>]` | v1 | HTTPS | jedes Paket einzeln |
| `pkg remove <id>` | v1 | – | synchron |
| `pkg source [<URL>]`, `pkg cancel` | beide | – | Quelle gilt auch für `catalog2` |
| `pkg native list\|resolve <pfad>` | v2 | `catalog2` (gespeichert), Index | Zeilen mit Präfix `v2` |
| `pkg native update [--from <Verzeichnis>]` | v2 | HTTPS oder Repo-Ordner (`package2.py`) | lädt nur `catalog2`, Rückstufungsschutz |
| `pkg native install [--from …] <id>...` | v2 | dto. | mehrere ids, Abhängigkeiten, ein Wechsel (`Activate`) |
| `pkg native upgrade [--from …]` | v2 | dto. | ganzer Bestand, ein Wechsel |
| `pkg native remove <id>\|--unused` | v2 | – | `--unused` räumt automatische Pakete ohne Anforderer |

Weitere Fakten, die der Entwurf berücksichtigen muss:

- `pkg` gibt es nur in Bauten mit `ZEHOS_WASM` (`Kernel.cs`, `packageCommands.Commands`). Native Pakete **starten** nur mit `-p:ZehOSLinuxRun=true`
  (`WasmEngineSelection.NativeRunBuiltIn`); der Standardbau hat das nicht (`ProjektZeh.csproj` Zeile 44, nur als Schalter). Installieren lassen sie sich heute
  auch im Standardbau.
- Gleiche `id` in v1 und v2 ist erlaubt und kommt vor (`rechner`, `doom`, `classicube`): Das Startmenü zeigt dann nur den nativen Eintrag (N5-H,
  `Kernel.ListPackageApplications`, `ExternalApplicationList.Merge`); `run --pkg <id> --wasm` öffnet die Wasm-Version.
- v2 kennt Abhängigkeiten und unterscheidet `angefordert`/`automatisch`; v1 nicht. Bibliotheken (z. B. `musl`, `libzehos`) gibt es nur in v2.
- Beide Aufträge laufen über denselben `ShellJob` (ein Hintergrundauftrag je Sitzung); es gibt also keinen gleichzeitigen v1- und v2-Auftrag.

## 3. Neue Oberfläche

```
pkg list                                   beide Bestände und beide Kataloge, eine Zeile je id
pkg update [--from <Verzeichnis>]          catalog und catalog2 laden
pkg install [--from <Verzeichnis>] <id>... jede id nach Abschnitt 4 einem Format zuordnen und installieren
pkg upgrade [--from <Verzeichnis>] [<id>]  beide Bestände aktualisieren (mit id: nur diese)
pkg remove <id>                            die id aus dem Bestand entfernen, in dem sie liegt (Abschnitt 5)
pkg remove --unused                        automatische native Pakete ohne Anforderer entfernen
pkg resolve <pfad>                         Diagnose Paketindex (bisher pkg native resolve)
pkg source [<https-URL>] | cancel          unverändert
pkg install-local <Verzeichnis>            unverändert (einzelnes Wasm-Paket ohne Katalog)
```

### 3.1 `pkg update`

Lädt nacheinander `catalog` (v1) und `catalog2` (v2) aus derselben Quelle. Scheitert einer, wird der andere trotzdem geladen; das Ergebnis nennt beide
(`Katalog geladen (Generation g, n Pakete); nativer Katalog geladen (Generation g2, n2 Pakete).` bzw. der Grund). Fehlt `catalog2` auf einer Quelle (404), ist das
keine Fehlermeldung, sondern „keine nativen Pakete auf dieser Quelle“. Rückstufungsschutz und Generationsboden von v2 bleiben unverändert.

### 3.2 `pkg install <id>...`

1. Fehlt ein Katalog, lädt `install` beide wie heute v1 (`InstallFromCatalog` lädt den Katalog selbst); v2 verlangt bisher ein vorheriges `pkg native update`, das entfällt.
2. Jede id wird nach Abschnitt 4 einem Format zugeordnet. Eine id, die in keinem Katalog steht: `Paket <id> ist nicht im Katalog.`, und der ganze Auftrag
   bricht vor jeder Änderung ab (heute verhält sich v2 so: Zielmenge vor dem Wechsel).
3. Alle v2-ids gehen in **einen** Aufruf `PackageService2.Install` (ein Wechsel, Abhängigkeiten aufgelöst), danach jede v1-id einzeln über `PackageStore.Install`.
   Reihenfolge v2 vor v1, weil v2 atomar ist und eine Zielmengen-Fehlermeldung so vor dem ersten v1-Schreibvorgang kommt.
4. Ausgabe ohne Präfix `v2` (Beispiel): `doom 1.10-r3 installiert (nativ, mit musl 1.2.5).` bzw. `tetris 0.4.0 installiert.`

### 3.3 `pkg upgrade [<id>]`

Lädt beide Kataloge, dann `PackageService2.Upgrade` (ganzer v2-Bestand; mit `<id>`: nur wenn die id in v2 liegt, siehe Abschnitt 7, Punkt 3) und die v1-Schleife
wie heute. **Kein Formatwechsel beim Upgrade:** Ein installiertes Wasm-Paket bleibt Wasm, auch wenn inzwischen eine native Version im Katalog steht; den Wechsel
macht nur ein ausdrückliches `pkg install <id>` (Abschnitt 4). Begründung: `upgrade` soll nichts installieren, was der Benutzer nicht angefordert hat, und ein
Wechsel nach nativ zieht Abhängigkeiten nach (Platz, Download).

### 3.4 `pkg list`

Eine Zeile je id, ohne `v2`-Präfix; das Format steht als Hinweis in der Zeile, weil es für Speicherbedarf, Startfähigkeit und `run --pkg --wasm` wichtig bleibt (Beispiel, Versionen erfunden):

```
doom 1.10-r3 installiert (nativ, angefordert)
musl 1.2.5 installiert (nativ, automatisch)
rechner 0.3.1 installiert (Wasm; nativ 1.0.0 verfuegbar)
tetris 0.4.0 installiert (Wasm, Update 0.4.1)
ladybird 0.0.0-r2 verfuegbar (nativ)
```

Eine id, die in beiden Beständen liegt, bekommt eine Zeile je Bestand (selten, nur nach altem `pkg native install` neben v1 oder nach `install` mit Formatwechsel,
wenn v1 bewusst behalten wird; siehe Abschnitt 5). Im Standardbau ohne LinuxRun steht bei nativen Einträgen zusätzlich `startet in diesem Kernel nicht`.

### 3.5 `--from <Verzeichnis>`

Heute gibt es `--from` nur für v2 (Repo-Ordner von `package2.py`) und `install-local` nur für v1 (einzelner Paketordner). Vorschlag: `--from` gilt für
`update`, `install` und `upgrade` beider Formate; der Ordner wird wie eine HTTPS-Quelle gelesen (`catalog` und/oder `catalog2`, je was da ist). `install-local`
bleibt unverändert, weil es kein Katalog-Layout erwartet; eine Zusammenlegung ist nicht Teil dieses Vorhabens.

## 4. Welches Format bei `pkg install <id>`

| Lage | Ergebnis |
| --- | --- |
| id nur in `catalog2`, Kernel mit LinuxRun | nativ (auch Bibliotheken) |
| id nur in `catalog` | Wasm |
| id in beiden, Kernel ohne LinuxRun | Wasm (nativ würde nicht starten) |
| id in beiden, Kernel mit LinuxRun | nativ (entschieden, Abschnitt 8) |
| id nur in `catalog2`, Kernel ohne LinuxRun | ablehnen: `<id> gibt es nur als natives Paket; dieser Kernel startet keine nativen Pakete.` (auch Bibliotheken, siehe unten) |
| id in keinem Katalog | `Paket <id> ist nicht im Katalog.` |

Umgesetzt in PKG-A als `PackageChoice.Select(id, catalog1, catalog2, nativeRunBuiltIn)` (`ProjektZeh/Packages/PackageChoice.cs`, Hosttests
`PackageChoiceTests`); die Shell ruft nur sie. Abweichungen vom ersten Entwurf, nach dem Code:

- **Ohne LinuxRun wird nichts Natives installiert, auch keine Bibliothek.** Der Katalog v2 trägt kein `entry` (`CatalogEntry2`: id, Version, Hash, Größe,
  `depends`, `provides`); ob ein Paket ein Programm ist, steht erst im Manifest, also nach dem Download. Ohne LinuxRun startet kein natives Programm, und
  keines nutzt dort eine Bibliothek; ein Download wäre toter Platz (bei großen Paketen wie `ladybird` mehrere hundert MB, Größe nicht gemessen).
- **Das installierte Format ändert die Wahl nicht** (Parameter `installed1`/`installed2` entfallen). Mit LinuxRun gewinnt nativ ohnehin; der einzige
  Fall, in dem das installierte Format etwas ändern würde (nativ installiert, id in beiden Katalogen, Kernel ohne LinuxRun), installiert Wasm, weil nur das
  dort startet. Ein schon installiertes Paket im gewählten Format ist für `install` „nichts zu tun“ bzw. eine Neuinstallation der Katalogversion; das
  Wasm-Paket bleibt beim Wechsel nach nativ liegen (Abschnitt 8).
- Für `remove` und `upgrade <id>` liefert `PackageChoice.Installed(installed1, installed2)` die Bestände, in denen die id liegt (Abschnitte 5 und 7),
  unabhängig vom Kernelbau.

## 5. `pkg remove <id>`

- id nur in einem Bestand: dort entfernen (v1 synchron wie heute, v2 als Auftrag wie heute).
- id in beiden Beständen: **beide** entfernen; der Benutzer meint die App, nicht ein Format. Die Meldung nennt beide.
- Nach `remove` eines nativen Pakets bleiben automatische Abhängigkeiten liegen, bis `pkg remove --unused` läuft (heutiges v2-Verhalten). Ein automatisches
  Aufräumen gleich beim `remove` wäre bequemer, ändert aber v2-Semantik und gehört nicht in diesen Schritt.
- Läuft das Paket gerade, gelten die vorhandenen Sperren unverändert (v1 `PackageStore.Acquire`/`RunningPackage`, v2 Indexbindung `Bind`).

## 6. Was entfernt bzw. geändert wird

`pkg native` fällt ersatzlos weg (kein Alias, Entscheidung Peter). `pkg native …` endet danach mit der normalen Verwendungsmeldung von `pkg`.

| Stelle | Änderung |
| --- | --- |
| `ProjektZeh/Shell/PackageShellCommands.cs` | `NativeUsage`, `case "native"`, `ExecuteNative` weg; `update`/`install`/`upgrade`/`remove`/`list` rufen beide Dienste; `resolve` wird Unterbefehl von `pkg`; Präfix `v2` in Meldungen weg; Hilfetext ohne „pkg native“ |
| `ProjektZeh/Runtime/Wasm/WasmEngineSelection.cs` | Hinweis `Native Version: pkg native install <id>` wird `Native Version: pkg install <id>` (passt, weil `install` mit LinuxRun nativ wählt, Abschnitt 8) |
| `ProjektZeh/Packages/PackageService2.cs` | Doku-Kommentar („erreicht die Shell über `pkg native`“) |
| neu `ProjektZeh/Packages/PackageChoice.cs` | Auswahlregel aus Abschnitt 4, plattformunabhängig, im Hostbuild |
| `ProjektZeh.Tests/PackageIndex2Tests.cs` | Shell-Ablauf (Zeilen 370–399) auf `pkg update/install/upgrade/remove/resolve --from` umstellen, erwartete Meldung „Noch kein Katalog v2 geladen; pkg native update.“ anpassen |
| `ProjektZeh.Tests/PackageService2Tests.cs` | Kommentare 665/670; Fall „gleiche id, remove entfernt beide“ dazu |
| `ProjektZeh.Tests/WasmEngineSelectionTests.cs` | erwartete Meldung |
| `ProjektZeh.Tests/PackageUsageTests.cs` | Verwendungsmeldung |
| neu `ProjektZeh.Tests/PackageChoiceTests.cs`, Shelltests | jede Zeile aus Abschnitt 4; `pkg native` liefert `InvalidArgument` |
| Gastproben `scripts/test-package2-guest.py`, `test-doom-/rechner-/classicube-/netsurf-native-guest.py`, `test-zehos-window-guest.py`, `test-linux-inet-guest.py`, `test-linux-js.py` | Befehle `pkg native …` → `pkg …`; erwartete Ausgabezeilen ohne `v2`-Präfix |
| `scripts/package2.py` | Docstring |
| `docs/PACKAGE_FORMAT.md` (Abschnitt „Dienst und Index“ und Hinweis Zeile 59), `docs/handbuch/APPS.md`, `docs/PAKETE_ERSTELLEN.md`, `pkgs/ladybird/README.md`, `pkgs/rechner/README.md` | Bedienung neu beschreiben |

Ältere Pläne und Entwürfe unter `docs/superpowers/` bleiben als Geschichte unverändert.

## 7. Arbeitspakete (Vorschlag)

1. **PKG-A** Auswahlregel `PackageChoice` mit Hosttests (rein, ohne Shell).
2. **PKG-B** `PackageShellCommands`: neue Oberfläche, `pkg native` entfernen, Meldungen, `WasmEngineSelection`; Hosttests (Shell gegen lokales Testrepo mit
   beiden Katalogen). Nativer Bau mit und ohne `-p:ZehOSLinuxRun=true`.
3. **PKG-C** Gastproben und Doku nachziehen; Gastlauf `test-package2-all.py` (KVM smp1/smp4, TCG smp1) und eine Wasm-Probe (`pkg install` aus Katalog v1),
   dazu ein Lauf mit gleicher id in beiden Katalogen (`test-rechner-native-guest.py`).

A und B können ein PR sein; C hängt an B (die Proben rufen die neuen Befehle).

**Entschieden (agent-peter-senior, 6. Dezember, im Auftrag von lead1): `pkg upgrade <id>`** erneuert die id in jedem Bestand, in dem sie liegt
(`PackageChoice.Installed`), ohne Formatwechsel. Für v2 bekommt `PackageService2` in PKG-B eine Variante, die genau diese id plant: `PackageResolver.Install`
mit `[id]` als Plan, aber **ohne** sie zu „angefordert“ hochzustufen und nur, wenn die id im Plan-Zeitpunkt (unter dem Auftragsausschluss) installiert ist.
Damit gelten die Resolver-Regeln unverändert: neuere Katalogversion samt nötiger Abhängigkeiten in einem Wechsel, nie Rückstufung, sonst „nichts zu tun“.
Verworfen: den ganzen v2-Bestand erneuern (tut mehr, als der Befehl sagt) und `Install([id])` direkt (würde eine automatische Bibliothek zu „angefordert“
machen und `remove --unused` verändern). Ist die id nicht installiert: `Paket <id> ist nicht installiert.` wie heute bei v1.

## 8. Entschieden: gleiche id in beiden Katalogen

**Gleiche id in beiden Katalogen: welches Format installiert `pkg install <id>`?**

**Entschieden (Peter, Terminal, über lead1 am 6. Dezember 00:07/00:11): (a) nativ bevorzugen, wenn der Kernel LinuxRun hat, sonst v1 (Wasm).**

- Passt zum Startmenü (N5-H: nativ gewinnt) und zum Hinweis in `WasmEngineSelection` („Native Version: pkg install <id>“).
- Ein schon installiertes Wasm-Paket bleibt liegen (Spielstände unter `/save` gelten für beide), das Menü startet die native Version; `run --pkg <id> --wasm`
  bleibt möglich. Folge: zieht Abhängigkeiten nach (bei `doom` nur `musl`, bei größeren Paketen mehr Download).
- Verworfen: (b) Wasm bevorzugen (bräuchte einen Schalter `--native`, widerspricht „keine Unterscheidung“), (c) installiertes Format behalten.

PKG-A setzt die Regel trotzdem als einen Parameter von `PackageChoice.Select` um (`nativeRunBuiltIn`), damit der Hosttest beide Kernelvarianten abdeckt.

`pkg upgrade <id>` für native Pakete: entschieden in Abschnitt 7.

## 9. Nicht Teil dieses Vorhabens

Zusammenlegen der beiden Bestände oder Kataloge auf dem Gerät, neues Paketformat, Serveränderungen, automatisches Entfernen ungenutzter Abhängigkeiten,
`install-local` für Format 2, VMware-Prüfung (bleibt wie bei jeder Paketänderung offen, bis jemand dort testet).
