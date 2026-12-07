# Storage-Eignungsprüfung: Cosmos 3.0.97

Stand: 17. November 2026. Arbeitszweig `task/storage-ext2-qualification`, Ausgangspunkt `d443931` (ZehOS 0.5.6, Cosmos-Pakete 3.0.97).

Die folgenden Abschnitte bis einschließlich „Offene Arbeit und nächster Entscheidungspunkt“ dokumentieren die historische Erstprüfung des unveränderten Formatierers. Sie sind keine aktuelle Gesamtfreigabe. Spätere Treiber- und Speicherbefunde stehen im [E4.0-Nachtrag](#e40-spätere-laufzeitbefunde-17-november-2026).

## Entscheidung

**Keine Freigabe des Cosmos-3.0.97-ext2-Formatierers.** Die von ihm frisch erzeugten Dateisysteme bestehen die externe Konsistenzprüfung nicht. Weder ein erfolgreicher Formatter-Rückgabewert noch ein erfolgreicher Mount würde diese Fehler widerlegen. Bestehender FAT32-Betrieb, Bestandsimages und Kernel-Dateizugriffe wurden nicht verändert.

Die Root-Migration und die Aktivierung von ext2 aus dem [Plan](superpowers/plans/2026-11-17-storage-linux.md) bleiben gesperrt. Ein No-Go des Formatierers belegt nicht, dass jeder Lese-/Schreibzugriff des ext2-Treibers fehlerhaft ist; dieser Treiber ist dadurch aber auch nicht qualifiziert.

## Belege und Verantwortlichkeiten

- Der Hauptagent untersuchte das veröffentlichte NuGet-Paket und prüfte die Projektbasis unter Windows. `Cosmos.Kernel.System` 3.0.97 nennt Repository-Commit `efcf20cc62884b042a0adadffe9fc4540491fd89`, `net10.0`, BSD-3-Clause sowie Core/HAL-Abhängigkeiten 3.0.97. SHA-256 des untersuchten nupkg: `be38bc531185b5d00a91e1457a6c1adf70ba04d3d23756297d3cc1fa1484a70b`.
- Der über IRC hinzugezogene Linux-Helfer führte die Formatter-/`e2fsck`-Matrix aus. Seine Resultate werden als fremd ausgeführte Prüfungen ausgewiesen; sie ersetzen keinen QEMU-/VMware-Gasttest des Hauptagenten.
- Die lokale Gegenprobe ist unten dokumentiert. Der unabhängige Endreview erfolgt vor PR-Erstellung; sein Ergebnis gehört in die PR-Beschreibung.

## Ergebnis der Linux-Matrix

Gemeldeter Lauf: `Ext2Formatter.Format` aus dem unveränderten 3.0.97-Paket, frische rohe Sparse-Partitionsimages, anschließend **vor jeder Dateioperation** `e2fsck 1.47.4 -fn`. Keine automatische Reparatur. Formatiert wurden 4 MiB, 8 MiB, 64 MiB, 32 GiB, 64 GiB und 128 GiB, jeweils mit 1024/2048/4096 Byte großen Blöcken.

Reproducer, vollständige Matrix und Fehlerauszüge: [StorageProbe](../experiments/StorageProbe/README.md), [Linux-Ergebnisse](../experiments/StorageProbe/results-2026-11-17.md). Die Helfercommits wurden nach Diffprüfung übernommen; das anfänglich unsichere Cleanup des Matrixskripts wurde vor Übernahme korrigiert. Jeder Lauf verwendet nun ein eigenes frisches Verzeichnis; ein Formatfehler bricht ab, statt eine vorhandene Datei zu prüfen oder zu löschen.

| Größen | 1024 Byte | 2048 Byte | 4096 Byte |
| --- | --- | --- | --- |
| 4 MiB, 8 MiB, 64 MiB, 32 GiB, 64 GiB, 128 GiB | Exit 4 | Exit 4 | Exit 4 |

Damit sind **18 von 18 frisch formatierten Images inkonsistent** (Exit 4: Fehler bleiben unkorrigiert). Der Formatter selbst meldete Erfolg. Die Übereinstimmung mit den nachfolgenden Codebefunden begründet das No-Go; eine vollständige Reparatur oder ein alternativer Formatter wurde nicht implementiert.

`-f` erzwingt die Prüfung, `-n` öffnet nur lesend und lehnt Reparaturen ab; Exit 4 bedeutet verbleibende Dateisystemfehler. [e2fsck-Handbuch](https://man7.org/linux/man-pages/man8/e2fsck.8.html).

## Codebefunde am tatsächlichen Paket

1. **Superblock-/Gruppendeskriptorkopien:** Bei 4096-Byte-Blöcken verwendet der Formatter nur 2048 Blöcke pro Gruppe. Er schreibt im untersuchten Ablauf nur den primären Superblock und Gruppendeskriptortisch, setzt aber kein `sparse_super`. In Folgegruppen liegen Bitmaps an den Stellen erwarteter Backup-Metadaten. Bei 128 GiB ergeben sich 16384 Gruppen.
2. **1024-Byte-Gruppengeometrie:** Gruppenanfänge werden ohne den bei diesem Profil erforderlichen Versatz `first_data_block = 1` berechnet. Der Linux-Helfer berichtet dadurch Bitmapabweichungen bereits im kleinen Ein-Gruppen-Fall.
3. **Bitmap-Padding:** Nicht verwendbare Bits am Ende der Block-/Inode-Bitmaps bleiben im betrachteten Formatter-Ablauf frei. Dies erklärt Konsistenzmeldungen auch in kleinen Profilen, bei denen das Backup-Problem nicht allein ausschlaggebend ist.
4. **Featureprüfung fehlt:** `Ext2Superblock.TryCreate` liest `FeatureCompat`, `FeatureIncompat` und `FeatureRoCompat`, prüft die eingelesenen Bitmasken im betrachteten Mountpfad aber nicht auf unterstützte Funktionen. Auch ein vom Host korrekt erzeugtes ext2-Familien-Image ist deshalb ohne eigenen Featurevertrag nicht allgemein schreibbar freizugeben.
5. **Dateigrößen:** Der Schreibpfad setzt `SizeHigh`, ergänzt dort aber kein `large_file`-Flag. Über 2 GiB große Dateien bleiben gesondert zu qualifizieren. Das im Plan vorgesehene konservative Limit ist noch keine implementierte Schutzprüfung.
6. **Read-only bei direkten VFS-Handles:** `Ext2FileSystemType.TryMount` reicht `flags` nicht in den Superblock weiter; `VfsFileHandle.Write` und `TrySetAttr` delegieren ohne eigene Mountflag-Prüfung. Auch `Ext2FileOperations.Write` prüft den Mountstatus dort nicht. Dies ist zunächst ein Codebefund zum direkten VFS-Pfad. Eine mögliche zusätzliche Prüfung der `System.IO`-/Syscall-Grenze wurde damit nicht widerlegt. Ein Read-only-Mountflag allein gilt deshalb nicht als Nachweis für ein sicher schreibgeschütztes Testgerät.

Die Binärinspektion ist reproduzierbar mit `ilspycmd -t <vollständiger Typname> <Cosmos.Kernel.System.dll aus 3.0.97>`. Sie ist keine Behauptung von Gasttests oder einer vollständigen Treiberprüfung. [Paket](https://www.nuget.org/packages/Cosmos.Kernel.System/3.0.97), [exakter Cosmos-Quellstand](https://github.com/CosmosOS/Cosmos/tree/efcf20cc62884b042a0adadffe9fc4540491fd89).

## Lokale Prüfungen unter Windows

- SDK `10.0.404`; `cosmos check` findet die vorhandenen Werkzeuge. Die lokale Cosmos-CLI meldet jedoch `3.0.94`; es wurde kein Toolupdate vorgenommen. WSL ist nicht installiert.
- Host-Baseline: `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`: 607 erfolgreich, 1 übersprungen, 608 gesamt, 0 Fehler.
- Neuer Nur-Lese-Inspektor: `python scripts/test-storage-filesystems.py <rohes-Partitionsimage>` liest nur 1024 Byte ab Offset 1024 und gibt Blockzahl, Blockgröße und rohe Featuremasken aus. Er bewertet weder Konsistenz noch Mountsicherheit und verarbeitet keine GPT-/MBR-Gesamtimages. Die Signatur gehört zur ext2-Familie und unterscheidet allein nicht ext2, ext3 und ext4.
- Tests des Inspektors: 8 erfolgreich; Größenprofile, abgeschnittene Header, falsche Signatur, unzulässige Blockgröße, Null-Blockzahl, unveränderte Featurebits/Datei und CLI-Ergebnis geprüft. Zuerst fehlgeschlagener Testlauf wegen noch fehlendem Modul, anschließend erfolgreich nach Implementierung.
- Gesamte Python-Suite nach Reviewkorrekturen: 78 Tests, 2 übersprungen, keine Fehler. Darin vier deterministische Matrixrunner-Tests mit gestubbten Werkzeugen: saubere Matrix, verbleibende Konsistenzfehler, Formatfehler mit Bestandsschutz und fehlender/ungültiger Header. Exitcode-/Headerfehler wurden zuerst reproduziert, dann korrigiert. Der lokale Modellagent lieferte einen unbrauchbaren Testentwurf; dieser wurde vollständig verworfen. Die übernommenen Python-Tests wurden vom Hauptagenten geschrieben und ausgeführt.
- Übernommene Hostprobe selbst gebaut: `dotnet build experiments/StorageProbe --configuration Release -warnaserror`, 0 Warnungen/Fehler. `dotnet run --configuration Release --project experiments/StorageProbe -- selftest`: alle 13 Prüfungen erfolgreich.
- Eigene Formatierungsgegenprobe mit einem neuen 64-MiB-/4096-Byte-Partitionsimage: Formatter meldet Erfolg; Inspektor liest `block_count=16384`, `block_size=4096`, `feature_compat=0`, `feature_incompat=2`, `feature_ro_compat=0`. Damit stimmen Header und fehlendes `sparse_super` mit den Linux-Ergebnissen überein. `e2fsck` wurde unter Windows nicht ausgeführt.
- Tatsächliche CLI-Verweigerung zusätzlich geprüft: erneutes Formatieren desselben Zielpfads endet mit Exit 3 und unveränderter SHA-256; eine 32-GiB-Anforderung unter Windows endet vor Dateierzeugung mit Exit 2. Die Windows-Probe legt bewusst höchstens 64 MiB an, solange Sparse-Verhalten dort nicht nachgewiesen ist.

## Offene Arbeit und nächster Entscheidungspunkt

Keine ext2-Gastfreigabe für QEMU oder VMware, kein GPT-Installerwechsel, keine Root-Migration und keine `/proc`-/`/sys`-Implementierung. Diese Schritte werden nicht als erledigt abgehakt. Der Windows-CLI-Versionsunterschied ist für die reine Hostprobe kein Grund, ungefragt Werkzeuge zu ändern.

Empfehlung: die drei Formatterbefunde zunächst gegen den exakten Cosmos-Quellstand als reproduzierbaren Fehlerbericht/Fix vorbereiten und danach die Matrix erneut ausführen. Einen externen Issue oder PR nur nach Auftrag veröffentlichen. Bis zu einer geprüften Lösung FAT32 beibehalten. Eine eigene abweichende Formatterkopie im Kernel oder ein Wechsel zu exFAT/ext4 wäre eine neue Architekturentscheidung; der Formatiererfehler allein rechtfertigt keinen ungeprüften Port.

## E4.0: spätere Laufzeitbefunde (17. November 2026)

Dieser Nachtrag trennt den am versionsgebundenen Cosmos-Code geprüften Fehler von den durch andere Agenten ausgeführten und im Projekt-IRC gemeldeten Host-/Gastläufen. Für diesen Dokumentationsstand wurden die Dateisystem- und Speicherläufe nicht erneut ausgeführt. Die Rohdaten der genannten Läufe liegen bei den ausführenden Agenten; die unten genannten Ablageorte sind Belegpointer, keine eingecheckten Testartefakte. Einzelne PASS-Ergebnisse erteilen keine Gesamtfreigabe für ext2 oder die Root-Migration.

### Entfernen über ext2-Blockgrenzen

**Quellbefund:** `Ext2DirectoryHelper.RemoveEntry` in [Cosmos 3.0.97, Commit efcf20cc](https://github.com/CosmosOS/Cosmos/blob/efcf20cc62884b042a0adadffe9fc4540491fd89/src/Cosmos.Kernel.System/FileSystem/Ext2/Ext2Directory.cs) führt `prevPos` und `prevRecLen` über das gesamte Verzeichnis weiter. Beim Entfernen des ersten Records eines Folgeblocks vergrößert es damit den letzten Record des vorherigen Blocks; dessen `rec_len` überschreitet die Blockgrenze. Bei wiederholtem Verschmelzen ist außerdem ein Überlauf des 16-Bit-Längenfelds möglich. Die reine Auflistung durch Cosmos ist kein Konsistenznachweis.

**Gemeldete Belege:**

| Prüfung | Aufbau und Ergebnis | Herkunft |
| --- | --- | --- |
| E4.0 Lauf 10 | QEMU/KVM, 2-GiB-Dateisystem; 600 Dateien, erste 300 gelöscht. Cosmos listet die übrigen 300, aber `e2fsck -fn` endet mit Exit 12 und beschädigtem Verzeichnis (Inode 11, Block 0). | peter-senior, IRC 17.11.2026 20:58–20:59 UTC; `scripts/test-storage-ext2-root.py --size 2 --diagnose-run 10`, Ablage `.tools/e40-span/` auf seinem Rechner |
| Unabhängiger Hostbeweis | Echter unveränderter Cosmos-3.0.97-Treiber, 32-MiB-ext2, 4-KiB-Blöcke, 600 Dateien. `n0253` bei Offset 4072 hat `rec_len=24`; Entfernen von `n0254` am Blockanfang 4096 vergrößert die Länge auf 40: Ende 4112 statt höchstens 4096. `e2fsck -fn`: vorher 0, nachher 12. | codex-upper-test, Branch `task/ext2-boundary-test`, IRC 21:02 UTC; `/tmp/zehos-ext2-boundary-01/{before,after}.img`; Branch zum Dokuabgleich noch nicht auf origin verfügbar |
| Gegenprüfung des Hostbeweises | Eigener Parser, `e2fsck` und `debugfs` auf Kopien bestätigen denselben Grenzübertritt; erneuter Skriptlauf reproduziert ihn. Der Kontrollfall `n0255` innerhalb eines Blocks hält die Recordstruktur korrekt. | RED-ext2-review, IRC 21:14 UTC |

Der Hostlauf meldete zusätzlich fehlendes `dtime` bei freigegebenen Inodes (im Kontrollfall Exit 4); das ist ein separater bekannter Befund des ungeplugten Cosmos-Treibers. ZehOS hatte dafür damals `CosmosExt2FreeInodePlug`/`Ext2InodeRelease` (seit E2-Z1 entfallen, Patch `ext2-free-inode`). Die 4096 verwaisten Inodes aus Lauf 9 (`.tools/e40-limit4/`) sind nicht pauschal als Folge des Grenzfehlers belegt.

**Stand E2-Z1 (18. November 2026):** Die Plug-Umgehung ist entfernt; `RemoveEntry`, `Truncate`, `FreeInode` und `Rmdir` sind in der Cosmos-Quelle behoben (`PATCHES.md`). Der folgende Absatz beschreibt den historischen Stand.

**Produktfolgen und Stand der Umgehung:** Betroffen sind Löschungen sowie Umbenennungen, damit auch `rm`, `mv`, Austausch per temporärer Datei und Migration. Die Verzeichnisgrenze 8189 verhindert den Fehler nicht; schon ein Verzeichnis mit mehreren Blöcken reicht aus. Der Branch `fix/ext2-remove-entry-plug` (beim Abgleich `be097fe`) ersetzt die Operation durch blocklokales Verschmelzen (`Ext2DirectoryRemoval`). Am Blockanfang bleibt die Recordlänge erhalten, der Eintrag wird freigegeben. Eine Hostgegenprobe der reinen Ersatzlogik (`7407a48`) wurde für Blockanfang, Blockmitte, vollständiges Leeren und verschiedene Löschreihenfolgen mit `e2fsck` Exit 0 gemeldet (RED, IRC 21:23 UTC; freigegebene Inodes wurden dort gesondert per `debugfs` mit `dtime` versehen). Das ist kein Beleg für die native Plug-Bindung oder den Gastablauf.

Der erste Plug-Stand mit `object`-Parametern fand sein statisches Ziel mit internen Cosmos-Typen nicht, obwohl der Build erfolgreich endete. `be097fe` verwendet passende Typnamen; der Bindungsnachweis im nativen Buildlog und die erneuten Gastläufe 9/10 mit sauberer externer Konsistenzprüfung sind getrennt erforderlich. Das [CI-Gate aus PR #219](https://github.com/peterzw98/ProjektZehOS/pull/219) verlangt für jede ZehOS-Plugmethode einen erfolgreichen Bindungsversuch im ausführlichen Buildlog; Fehlversuche gegen andere Assemblies sind dabei zulässig. Es ersetzt keine Gastprüfung. Ein abgeschlossener Gastnachweis dieses Plug-Stands liegt diesem Nachtrag noch nicht vor.

Bereits beschädigte Verzeichnisse repariert die Umgehung nicht. Erkennt die Ersatzlogik ungültige Records, bricht sie ab; sie soll die Beschädigung nicht durch weitere Änderungen verdecken. Vor weiteren Schreibversuchen das Volume offline an einer gesicherten Kopie mit `e2fsck` prüfen und gegebenenfalls reparieren. Ein erfolgreiches `ls` oder ein erfolgreicher Kernelbuild reicht nicht.

### Speicherfehler und RAM-Aussagen

Gemeldet wurde für die E4.0-Reihe 10–12, insbesondere Lauf 12 mit `task/e40-probe-fix` `1a81ecc`: Bei **2 GiB RAM** bestehen `select` bis `d-state`, Phase `e` endet mit `ArgumentNullException` für `destinationArray`; ab Phase `d` erscheint `[GC] Mark stack overflow`. Bei **512 MiB RAM** scheitert der kumulierte Lauf bereits in Phase `d` mit einer Null-Allokation. Quelle: right-tester-Ergebnis, durch den Koordinator am 17.11.2026 20:44 UTC weitergegeben; Ablage `.tools/worktrees/e40-run12-work` beim ausführenden Agenten. Eine verlässlich fangbare `OutOfMemoryException` ist dadurch gerade nicht belegt.

Dem steht der isolierte **Lauf 11** von peter-senior gegenüber (IRC 21:09 UTC): frisches 2-GiB-Dateisystem, je 512 MiB und 2 GiB RAM, ein Verzeichnis bis 8190 Einträge ohne Fehler; 4 × 2048 Einträge mit je 100 Rename und 100 Delete bestanden, `e2fsck` Exit 0. Das Anlegen von 8190 Einträgen dauerte 215 beziehungsweise 152 Sekunden. Diese Einzelprüfung widerlegt eine allein durch die Eintragszahl erklärte Speichergrenze, garantiert aber keine Dauerlast nach vorangegangenen Phasen.

Quellbefunde zu wiederholtem Parsen/Allokieren und zum Inodecache sind Hinweise auf kumulierten Speicherdruck. Ob Lecks, Fragmentierung oder GC-Verhalten den Fehler jeweils verursachen, ist durch diese Läufe nicht abschließend getrennt. Große Produktpuffer sind ebenfalls relevant: `WasmSaveStore` erlaubt 16 MiB pro Datei, `WasmGameApp` und `WasmEngineSelection.ReadAot` Module bis 64 MiB, `WasmRuntime` bis 256 MiB linearen Speicher. Diese Grenzen sind keine Aussage über gleichzeitig verfügbaren oder zusammenhängenden Kernel-Heap. Ein erfolgreicher Hosttest der Fehlerbehandlung belegt das Verhalten des Cosmos-Allokators nicht.

**Kein sicherer Mindest-RAM ist abgeleitet.** 1 GiB ist eine vorgeschlagene vorläufige Testkonfiguration, keine Betriebszusage; selbst 2 GiB verhinderten den kumulierten Fehler nicht. Offen bleiben gezielte Low-Memory-, Fragmentierungs- und Wiederholungsläufe sowie Messungen von Spitzenbelegung und freiem zusammenhängendem Speicher. Die hier berichteten Gastläufe belegen weder VMware noch echte Hardware.

### Inode-Cache und GC-Fragmentierung

**Befund:** E4.0-Lauf 1 (peter-senior, Probe `2b080d4`, KVM, 512 MiB und 1 GiB RAM, mit RemoveEntry-Plug) scheitert in Schritt e beim Anlegen nach 7488 von 8000 Einträgen. Das Image zeigt 131072 − 113543 = 17529 belegte Inodes, davon 10 reserviert. Das sind genau die 17519 Einträge, bei denen Cosmos' `_inodeCache` (`Dictionary<uint, Ext2Inode>`, nur bei `Drop` geleert) auf 36353 Einträge wächst. Die nötige Allokation des Eintragsfelds (≈ 850 KiB) liefert null, `Array.Copy` meldet `ArgumentNullException` (`destinationArray`).

**Ursache:** Quellstand `efcf20cc`.
- `AllocObjectSlow` ruft bei gescheitertem Nachfüllen `Collect()` und versucht genau einmal erneut.
- Der GC verdichtet nicht.
- Objekte über der TLAB-Größe brauchen einen Freilistenblock oder einen neuen Seitenlauf aus `PageAllocator.AllocPages`. Dieser durchsucht die Seitentabelle nach zusammenhängenden freien Seiten.
- Langlebige kleine Objekte, die zwischen viel Müll entstehen, liegen über viele 64-KiB-Segmente verteilt. Leere Segmente gibt der Sweep zurück, belegte nicht. Ein großer zusammenhängender Lauf fehlt dann trotz reichlich freiem Speicher.

**Gastbeleg:** Diagnoselauf 12 (`08401d6`, `--diagnose-run 12`, KVM).

| RAM | wachsendes Dictionary | vorab dimensioniert (40000) | 16 MiB danach |
| --- | --- | --- | --- |
| 512 MiB | Fehler bei 17519 | ohne Fehler | gelingt |
| 1 GiB | Fehler bei 36353 | ohne Fehler | gelingt |

**Einschätzung für Nutzer:** Die Grenze zählt verschiedene Inodes, die seit dem Einhängen gelesen oder geschrieben wurden.
- Speichern per Temp-Datei und Umbenennen vergibt meist die gerade freigegebene Inode-Nummer wieder und füllt den Cache deshalb kaum.
- Kritisch sind Vorgänge, die viele verschiedene Dateien berühren: ein Verzeichnislisting (`ReadDir` liest jedes Kind), Suche über den Baum, die Migration nach `/` oder viele kleine Paketdateien.
- Ein Nutzerbaum mit einigen tausend Dateien bleibt unter der Grenze, ein vollständiger Durchlauf eines größeren Baums nicht.
- Weil die Grenze aus der Fragmentierung entsteht, verschiebt sie sich mit Speicher und Vorgeschichte. Eine feste Zahl ist keine Zusage.

**Bewertung eines Cache-Plugs (nur Bewertung, kein Code):** Ein begrenzter oder verdrängender Cache würde das Wachstum stoppen. Cosmos verlässt sich aber auf ein Objekt je Inode.
- `Rmdir` und `Unlink` ändern Link-Zähler am zwischengespeicherten Objekt und schreiben es.
- Die VFS-Schicht hält `IVfsInode`-Referenzen.

Zwei Objekte für dasselbe Inode könnten einander mit veralteten Werten überschreiben. Ein solcher Plug bräuchte eigene Gastnachweise und eine Entscheidung von Peter. Ein vorab dimensionierter Cache ist per `UnsafeAccessor` nicht erreichbar, weil der Zugriff auf das generische Dictionary mit internem Typargument im Gast `NotSupportedException` warf (vgl. `CosmosExt2FreeInodePlug`).

**Nachtrag 19. November 2026:** Cosmos #427 (Pin `3.0.97-zehos.6`) dimensioniert den Cache beim Mount vorab (etwa 75.000 Inodes je Mount); Belege und offener Befund (E4.0 Lauf 1, Schritt l2) in [COSMOS_SUPPORT.md](COSMOS_SUPPORT.md). Die Aussage "per `UnsafeAccessor` nicht erreichbar" oben bleibt für 3.0.97 ohne Patch richtig. **Nachtrag 25. November 2026:** Seit Pin smp.13 hält der Patch `ext2-inode-cache-evict` (#670) höchstens 1024 saubere Inodes je Mount; die 75.000 gelten für `zehos.6` bis smp.12. Die Wirkung im Gast auf smp.13 ist hier nicht belegt (offen; Analyse zum OOM mit Inode-Cache in #542; E4.0 mit 512 MiB auf smp.22 siehe [Abschnitt vom 7. Dezember 2026](#e40-mit-512-mib-auf-pin-smp22-7-dezember-2026-927)).

### Produktgrenze 8189

[PR #211](https://github.com/peterzw98/ProjektZehOS/pull/211) setzt `FileService.MaximumExt2DirectoryEntries` auf **8189 direkte Kinder** je beschreibbarem ext2-Verzeichnis. Cosmos `ParseDirectory` betrachtet höchstens 8192 Records einschließlich `.` und `..`; der verbleibende Platz ist nötig, weil Rename zunächst den neuen Namen anlegt. Lauf 9 meldete bei 8190 Kindern eine erfolgreiche Umbenennung, nach der Cosmos in derselben Sitzung weder alten noch neuen Namen sah, obwohl `debugfs` den korrekten Platteneintrag zeigte.

Versteckte und temporäre Einträge zählen mit. Die Migration berücksichtigt auch erzeugte Zielverzeichnisse und Marker-/Journalplatz vor dem Zielschreiben. Direkte interne `System.IO`-Schreibzugriffe sind von der FileService-Prüfung nicht vollständig erfasst. Die Grenze ist weder eine ext2-Formatgrenze noch ein Schutz vor dem `RemoveEntry`-Fehler oder Speichererschöpfung; fremd überfüllte oder beschädigte Verzeichnisse werden nicht repariert. Die Begründung ist im [Entwurf zur Verzeichnisgrenze](superpowers/specs/2026-11-17-ext2-directory-limit.md) beschrieben. Der Hostnachweis an der Produktgrenze und der kleine Gasttest mit Testgrenze 2 ersetzen keinen Gastgrenztest mit 8189/8190 Kindern; ein solcher Nachweis nach #211 liegt diesem Nachtrag noch nicht vor.

## E5-H: Wiederholung auf dem SMP-Cosmos-Stand 3.0.97-zehos.6-smp.3 (19. November 2026)

Paket E5-H (#384), Stand `task/mc-e5-smp` (Kopf `446b4246`), Cosmos-Commit `5f367e3d`, Version `3.0.97-zehos.6-smp.3`, selbst gebaut mit `scripts/build-cosmos.sh` (SDK 10.0.404).
Rechner: Intel Core Ultra 9 185H (22 logische CPUs), Linux 7.2, QEMU 10.2.2 (Cosmos-Werkzeug), KVM, Gast mit 512 MiB (Standard der Skripte).
CPU-Zahl über `ZEHOS_QEMU_SMP=1` beziehungsweise `=4`; das Gastprotokoll zeigte 1 beziehungsweise 4 ACPI-CPUs. Beide Konfigurationen liefen parallel auf demselben Rechner, daher sind
Laufzeiten nur grob vergleichbar. Alle Läufe nutzten neue Arbeitsordner und neu angelegte Images; vorhandene Images wurden nicht berührt.

| Lauf | 1 CPU | 4 CPUs |
| --- | --- | --- |
| `test-storage-ext2-guest.py` (Probe-ISO) | lauf1 20/20 PASS, lauf2 9/9 PASS, Image bitgleich, `e2fsck -fn` Exit 0; 9 s | identisch (20/20, 9/9, Exit 0); 10 s |
| `test-storage-data-disk.py` (32/64/128 GiB, Proben A–E, G1/G2) | alle bestanden; 149 s | alle bestanden; 149 s |
| `test-storage-ext2-root.py --size 2` (E4.0 Lauf 1, enthält Sperre #247 und Mehrleser-Stress j) | **23 PASS, 1 FAIL (`l2`)**; 1635 s; `e2fsck -fn` des Root-Images danach Exit 0 | **23 PASS, 1 FAIL (`l2`)**; 1658 s; `e2fsck -fn` Exit 0 |
| Stress j (60 s, drei Threads) | angelegt 1617, umbenannt/gelöscht 1407, gelesen 4282, 914 Dateien gleich, 0 Fehler | angelegt 1549, umbenannt/gelöscht 1259, gelesen 3517, 920 Dateien gleich, 0 Fehler |

**Abweichung (blockiert nach Abnahme von #384 den PR nach `master`):** Schritt `l2` (Ersetzen einer Datei bei vollem Datenträger) meldet bei beiden CPU-Zahlen
„Ersetzen bei vollem Datentraeger gelang“; die Spezifikation verlangt einen Fehler mit unverändertem Original. Der Lauf endete deshalb als No-Go (Exit 1); die Läufe 2–5 des Skripts
wurden nicht ausgeführt. Der Fehler ist bei 1 und 4 CPUs gleich und damit kein SMP-Effekt; ein Vergleichslauf auf dem Stand 3.0.97 ohne SMP wurde nicht gemacht, ob `l2` dort bestand, ist offen
(frühere Dokumentation nennt für Lauf 1 nur einen Abbruch in Schritt e, nicht den Schritt `l2`). Ursache nicht untersucht.

**Nicht geprüft:** Läufe 2–5 und der Hochgruppenlauf (32/128 GiB) von `test-storage-ext2-root.py`; Gegenprobe von `test-storage-data-disk.py` mit `--legacy-image`;
`test-storage-filesystems.py` ist ein reiner Host-Metadatenleser ohne Gastlauf und wurde nicht eigens ausgeführt (nur dessen Hosttest gehört zur Testsuite); 8 CPUs; VMware und echte Hardware.
Hosttests (`dotnet test`) wurden für diesen reinen Dokumentationsbeitrag nicht erneut ausgeführt.

### E5-H Nachtrag: Befunde zu `l2` und zum 512-MiB-Gast (20. November 2026)

Quelle: Meldung des Koordinators (Agent, nicht selbst nachgeprüft); die Läufe unten wurden von anderen Agenten ausgeführt, ihre Rohdaten liegen nicht in diesem Branch.

- **`l2` war echter Datenverlust, kein Skriptfehler:** Beim Ersetzen einer Datei bei vollem Datenträger blieb das Original auf Länge 0 zurück. Behoben in [PR #531](https://github.com/peterzw98/ProjektZehOS/pull/531) (Länge der Temp-Datei prüfen vor dem Rename). Beleg laut Meldung: ohne Fix rot, mit Fix Gastlauf `l2` PASS. Der oben berichtete Lauf (23 PASS, 1 FAIL) gilt damit für den Stand ohne diesen Fix.
- **512-MiB-Gast instabil (Stand 20. November 2026, überholt; aktuelles Ergebnis im Abschnitt „E4.0 mit 512 MiB auf Pin smp.22 (7. Dezember 2026)“ unten):** E4.0 stürzt dort nichtdeterministisch ab (Page Fault, CR2 `0x8`/`0x10`, in `StepG` beziehungsweise `StepI2`/`Ext2Formatter.Format`). Ursache laut Meldung eine Cosmos-Allokation, die `null` statt `OutOfMemoryException` liefert (vgl. Abschnitt zu Inode-Cache und GC-Fragmentierung). Diese Ursache wurde im Branch `cosmos` nicht geprüft.
- **Mit `--memory 1G`:** E4.0 Lauf 1 PASS=29 FAIL=0, `e2fsck -fn` Exit 0 für Root und Zusatzplatte. Die Angabe nennt keine CPU-Zahl; ob 1 und 4 CPUs gleich verlaufen, ist hier nicht belegt.
- **Offen (Stand 20. November 2026, siehe Abschnitt vom 7. Dezember 2026 unten):** E4.0-Läufe 2–5 liefen zum Zeitpunkt der Meldung noch; `test-storage-ext2-root.py` ist damit nur mit 1 GiB belegt, nicht mit dem Standardwert 512 MiB. Ein sicherer Mindestspeicher ist daraus nicht abgeleitet. Weiter nicht geprüft: VMware, echte Hardware.

### E5-H Wiederholung auf Cosmos 3.0.97-zehos.6-smp.10 (20. November 2026)

Paket E5-H (#384). Stand: `origin/task/mc-e5-smp` @ `f3a87011` (Pin `3.0.97-zehos.6-smp.10`, `cosmos`-Commit `52114521`, Cosmos wirft `OutOfMemoryException` statt `null`, cosmos #540) plus die zwei Commits von [PR #531](https://github.com/peterzw98/ProjektZehOS/pull/531) (Fix zu `l2`) in einem lokalen, nicht gepushten Integrationsstand. Cosmos selbst gebaut mit `scripts/build-cosmos.sh` (SDK 10.0.404), ISOs mit `cosmos build` und Umgebungsvariablen `ZehOSStorageProbe`, `ZehOSSecurityRecovery`, `ZehOSStorageRootProbe`.
Rechner: Linux 7.2, QEMU/KVM q35, je **1 Lauf** pro Zelle, höchstens zwei Gäste von mir gleichzeitig; zeitweise liefen fremde Gäste mit, Laufzeiten sind grob. Neue Arbeitsordner und Images.

| Lauf | 1 CPU | 4 CPUs |
| --- | --- | --- |
| `test-storage-ext2-guest.py` | PASS, 10 s, `e2fsck -fn` Exit 0 | PASS, 9 s, Exit 0 |
| `test-storage-data-disk.py` (Standardgrößen) | PASS, 142 s | PASS, 146 s |
| `test-storage-ext2-root.py --size 2 --memory 1G`, Lauf 1 | PASS=29 FAIL=0, 3054 s, `e2fsck -fn` Exit 0 (Root und Zusatzplatte), Zähler Gast = `dumpe2fs` | PASS=29 FAIL=0, 2752 s, ebenso Exit 0 |
| dasselbe mit `--memory 512M`, Lauf 1 | **FAIL `l2`**, 23 PASS, 1392 s; `e2fsck -fn` des Root-Images Exit 0 (Platte voll, 524288/524288 Blöcke) | **FAIL `l2`**, 23 PASS, 1476 s; Exit 0 |

Das Skript meldet bei `--last-run 1` Exit 1 („unvollständig“); das gilt für die 1G-Läufe, deren Lauf 1 vollständig bestand.

**Abweichung 512 MiB:** Mit smp.10 tritt der Allokationsfehler jetzt als `OutOfMemoryException` auf (bisher Page Fault auf `null`). Schritt `l2` endet mit „OutOfMemoryException: Insufficient memory to continue the execution of the program.“ unmittelbar nach den erwarteten „No space left“-Zeilen; ob #531 das `l2`-Ergebnis von smp.3 (Original gekürzt) behebt, ist bei 512 MiB nicht belegt, weil `l2` vorher am Speicher scheitert; `l1` bestand. Mit 1 GiB bestand `l2` mit dem Fix. Ab Schritt `d` meldet der GC wiederholt `[GC] WARNING: Mark stack overflow` (64 Mal in einem Lauf), zuletzt direkt vor dem Fehler. Zwei Wiederholungen 512M/1 CPU (Probe mit zusätzlicher Stack-Ausgabe, lokal, nicht eingecheckt) scheiterten schon in Schritt `g` (13 PASS, nach 389 s) mit derselben Ausnahme: Ort nichtdeterministisch (`g` oder `l2`). Die Stack-Ausgabe von `exception.StackTrace` blieb leer (NativeAOT-Kernel ohne Stackmetadaten); ein Stack liegt daher nicht vor. Läufe 2–5 wurden wegen No-Go nicht erreicht.
Einordnung: Peter meldet in #538 den Cosmos-Patch `page-alloc-split` (Fragmentierung nach großen Arrays) mit Gegenprobe; ein ZehOS-Pin mit diesem Patch (smp.11) und ein Gastlauf dazu stehen aus.

**Lesestress (#247):** kein eigenes Skript; Stress `j` (drei Threads) ist Teil von `test-storage-ext2-root.py` Lauf 1 und bestand mit 1 GiB bei 1 und 4 CPUs (Läufe oben); bei 512 MiB wurde `j` vor dem Abbruch mit PASS durchlaufen.

**Nicht geprüft (Stand 20. November 2026; 512 MiB und Läufe 2–5 siehe Abschnitt vom 7. Dezember 2026 unten):** E4.0 Läufe 2–5 (mit 1 GiB nicht ausgeführt, mit 512 MiB nicht erreicht), Hochgruppenlauf 32/128 GiB, `test-storage-filesystems.py` (Host-Metadatenleser), `--legacy-image`, 8 CPUs, 512 MiB mit `page-alloc-split`, VMware und echte Hardware. Hosttests nicht ausgeführt (reine Doku). Die 1-GiB-Abnahme gilt nur für diese Konfiguration, kein Mindestspeicher abgeleitet.

## E4.0 mit 512 MiB auf Pin smp.22 (7. Dezember 2026, #927)

Stand: `origin/master` `8da47e891`; das ISO stammt aus `5f8312cc8` (Probe `-p:ZehOSStorageRootProbe=true`, Pin `3.0.97-zehos.6-smp.22`). Zwischen beiden Ständen ändert sich unter `ProjektZeh/` nur `DefaultItemExcludes` in `ProjektZeh.csproj` (kein Kernelcode). Skript von `8da47e891`, QEMU 10.2.2 q35, KVM, Gast 512 MiB (`--memory 512M`), `--size 2`, Root 2 GiB. Beide CPU-Zahlen liefen gleichzeitig auf demselben Rechner, je ein Lauf, neue Arbeitsordner außerhalb von `/tmp`. Protokolle je Lauf eigener Name (`log-full-c1-a.txt`, `log-full-c4-a.txt`, lokal im Scratchpad, nicht eingecheckt).

| Lauf | 1 CPU | 4 CPUs |
| --- | --- | --- |
| 1 frisch mit Last | PASS=29 FAIL=0, 633 s, `e2fsck -fn` Exit 0, Zähler Gast = `dumpe2fs` | PASS=29 FAIL=0, 627 s, Exit 0, Zähler gleich |
| 2 Neustart und Prüfung | PASS=11 FAIL=0, 120 s, Exit 0 | PASS=11 FAIL=0, 113 s, Exit 0 |
| 3 Abbruch (kill) nach 0,3 / 2 / 7 / 20 s: `e2fsck -fn` | Exit 0 / 0 / 0 / 0 | Exit 4 / 0 / 4 / 0 |
| 3 danach `e2fsck -fy` auf Kopie, dann `-fn` | je Exit 1, dann 0 (alle vier) | je Exit 1, dann 0 (alle vier) |
| 4 Gate ReadOnly (je Kopie) | PASS=4 FAIL=0, Image unverändert (4 von 4) | PASS=4 FAIL=0, Image unverändert (4 von 4) |
| 5 auf repariertem Image | PASS=7 FAIL=0, `e2fsck -fn` Exit 0, Zähler gleich (4 von 4) | PASS=7 FAIL=0, Exit 0, Zähler gleich (4 von 4) |

Das Skript meldet für beide „ERGEBNIS 2 GiB: Go“, Exit 0 (kein Stromausfall-Beleg, Spec Abschnitt 1). Der Exit 4 von `e2fsck -fn` nach hartem Abbruch ist der erwartete Zustand eines ungeordnet beendeten Dateisystems; die Reparatur mit `-fy` (Exit 1) und die Nachprüfung (Exit 0) sowie Lauf 5 bestanden in allen acht Fällen.

Vorläufer am selben Tag (nur Lauf 1, `--last-run 1`, ISO `5f8312cc8`, je 1 und 4 CPUs): 512 MiB dreimal je CPU-Zahl PASS=29 FAIL=0. **Die Protokolle der ersten vier dieser sechs Läufe wurden beim Messen überschrieben**; belegt sind sie nur durch die Angabe des Messenden, die Protokolle der letzten zwei (je ein Lauf, 1107 s und 1090 s) liegen vor. Je einmal bei 1 und 4 CPUs mit weniger Speicher: 384 MiB, 256 MiB und 192 MiB jeweils PASS=29 FAIL=0 (384 MiB 1102 s / 1092 s, 256 MiB 1718 s / 1695 s, 192 MiB 1700 s / 1698 s); Läufe 2 bis 5 wurden damit nicht gefahren.

**Einordnung:** Die Abnahme aus #927 (E4.0 mit `--memory 512M` auf dem aktuellen Pin, 1 und 4 CPUs) ist mit dem vollständigen Lauf 1 bis 5 je einmal erfüllt; der frühere Fehler (Abschnitte „E5-H Nachtrag“ und „Wiederholung smp.10“ oben, Stand 20. November) tritt nicht mehr auf. Das ist **kein Beleg für 192 MiB als Produktprofil**: nur Lauf 1 mit einer Wiederholung je Zelle, ein 2-GiB-Root, keine Dauerlast, kein VMware, keine Hardware. Die Ursache der Änderung ist **wahrscheinlich, nicht bewiesen**, der Cosmos-Patch `ext2-inode-cache-evict` (#670, seit `smp.13`; höchstens 1024 saubere Inodes im Cache je Mount statt eines wachsenden Wörterbuchs, vgl. Abschnitt zum Inode-Cache). Die Zwischenversionen `smp.14` bis `smp.21` wurden nicht gefahren; andere Patches (`gc-freelist`, `page-alloc-split`, `gc-oom-throw`) kommen als Ursache gleichermaßen in Frage. Die Wiederholungsrate bei Fehlern ist unbekannt (je Zelle ein Lauf mit Läufen 2 bis 5, dazu zwei frühere Läufe mit Lauf 1).
