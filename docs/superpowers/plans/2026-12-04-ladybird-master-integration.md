# Integration von `story/ladybird` in `master` (Stand 4. Dezember 2026)

Vorbereitung für #807. Löst den [Stand vom 3. Dezember](2026-12-03-ladybird-master-integration.md) ab; Umfang,
Pflichtläufe und offene Entscheidungen dort gelten weiter, soweit hier nichts anderes steht.
Untersucht am 4. Dezember 2026 auf MSI: `master` `41bb32fa2` (#853) und `story/ladybird` `111e25225` (Merge N7-A4).
Probemerge auf `task/lb-integ-probe` `2952e4932`. Kein PR, kein Merge nach `story` oder `master`.
Der Merge nach `master` braucht die Freigabe von Peter oder Lars.

## 1. Ergebnis in Kürze

| Punkt | Stand 3.12. | Stand 4.12. |
| --- | --- | --- |
| Abstand | `master` Vorfahr von `story` | `master` 4 Commits voraus (#835, #847, #849, #853), `story` 926 voraus |
| Probemerge | „Bereits aktuell“ | **2 Textkonflikte**, 1 Anpassung ohne Textkonflikt (Abschnitt 2), Aufwand gering, erledigt auf `task/lb-integ-probe` |
| Cosmos-Pin (Blocker 1) | Versuchsversion `3.0.97-zehos.0.g46aed0c` | **Erledigt:** Peter wählte E1 (b). `cosmos` `156842c8a` (#845, Merge-Commit) ist zugleich Story-Pin `3.0.97-zehos.6-smp.19` (`deploy/cosmos/COMMIT`, `VERSION`, `global.json`). Master-Pin bleibt bis zum Merge `smp.18`. |
| Lint (Blocker 2) | shellcheck rot | **Erledigt** (`d83a653a4`): Lint im letzten Story-PR #855 grün |
| CI auf `story` | Lint rot | PR #855 (Run 47335208060): 4 Python-Tests rot (`zehos.h`-Kopien in `pkgs/{classicube,doom,netsurf,rechner}`), behoben in `a473a9562`; danach kein CI-Lauf auf dem Story-Kopf. Lokal auf dem Probemerge 744/744 Python-Tests ok (3 übersprungen). |
| Umfang | 642 Dateien, +95.493/−795 | 796 Dateien, +106.346/−32.289 (davon −30.500 `ProjektZeh/ThirdParty/wasm3`, entfernt in der Story) |

## 2. Konflikte des Probemerge

Beide Konflikte entstehen, weil #853 (#834, Netzworker) auf `master` die alte Datei `Runtime/Wasm/CosmosWasmNetwork.cs`
ändert, die die Story in `Network/CosmosAppNetworkConnector.cs` umbenannt und auf Kontingente (`AppNetworkQuota`) für
Wasm und Linux umgestellt hat.

| Datei | Konflikt | Auflösung |
| --- | --- | --- |
| `ProjektZeh/Network/CosmosAppNetworkConnector.cs` | Story zählt Verbindungen je Quota, `master` zählt global nur nicht schließende und begrenzt gesamt auf 2 × 4 | Beides: je Quota zählen schließende Verbindungen nicht gegen `MaximumConnections`, Gesamtgrenze 2 × `MaximumConnections` je Quota. Zählung ohne Allokation unter `Gate` wie bisher. |
| `ProjektZeh/Network/CosmosNetworkProbe.cs` | neue Rapid-Open/Close-Schritte aus `master` gegen den umbenannten Connector | Schritte aus `master` übernommen, Connector `CosmosAppNetworkConnector(WasmNetworkSession.Quota)` |
| `ProjektZeh.Tests/WasmNetworkHostTests.cs` | **Anpassung, kein Textkonflikt:** alte Namen (`CosmosWasmNetworkConnector`, `WasmNetworkError`) | auf Story-Namen umgestellt |

Folge für Linux: `ConnectorSlack` ist entfallen (Review P3, `task/lb-integ-probe` nach `b8f03efd5`). Der Lauf begrenzt
selbst auf `MaxRemote` = 64, schließende Verbindungen zählen im Connector nicht mehr; `LinuxInetNet.NewQuota` gibt
deshalb `MaxRemote` als Grenze, der Worker hält je Lauf höchstens 128 Sockets (wie vor dem Merge mit Slack).

Die Gesamtgrenze 2 × `MaximumConnections` gilt **je Quota**, nicht global: Mehrere Linux-Läufe und die Wasm-Quota
summieren sich im gemeinsamen Worker (zum Beispiel zwei Läufe und Wasm bis 128 + 128 + 8 Sockets). Wie viele
gleichzeitige TCP-Sockets Cosmos verkraftet, ist nicht geprüft.

Ohne Konflikt übernommen: `docs/PAKETSCHLUESSEL.md` (#847/#849), `docs/PACKAGE_FORMAT.md`, `docs/PAKETE_ERSTELLEN.md`,
`docs/COSMOS_SUPPORT.md`, `docs/NETSURF.md`, `experiments/NetSurf.Wasi/frontend/zehos.c` (#835 Heap-Reserve).
**Hinweis #835:** Die Heap-Reserve betrifft nur die Wasm-Fassung von NetSurf. Die Story hat den CI-Job `netsurf`
(Wasm-Offlinepaket) entfernt; der Wasm-Bau von `zehos.c` läuft danach nicht mehr in `ci.yml`. Ob die native Fassung
(`pkgs/netsurf/zehos_native.c`) dasselbe Problem hat (leere Folgeseite nach Abbruch), ist nicht geprüft.

**Aufwand:** Die Auflösung steht auf `task/lb-integ-probe`. Für den echten Merge reicht es, `master` erneut in
`story` zu mergen und dieselbe Auflösung zu nehmen (etwa 1 h mit Prüfung), solange auf `master` nichts Neues im
Netzcode landet. Review: Senior, nur `CosmosAppNetworkConnector.Open`.

## 3. Lokal geprüft auf `2952e4932` (Senior2, MSI)

- Hosttests `dotnet test … --configuration Release -warnaserror`: 2.554/2.554 bestanden (51 s); Filter
  `WasmNetworkHostTests` 24/24 (inklusive der zwei #834-Tests aus `master`).
- Python-Tests `python3 -m unittest discover -s scripts/tests`: 744, OK (3 übersprungen).
- Nativer Bau mit `-warnaserror`, Cosmos-Werkzeuge `3.0.97-zehos.6-smp.19`: Standard, LinuxRun
  (`-p:ZehOSLinuxRun=true -p:ZehOSWasm=true`) und Recovery (`-p:ZehOSRecovery=true`) je 0 Warnungen, 0 Fehler.
- Netzwerkprobe (`-p:ZehOSNetworkProbe=true`, `scripts/test-network.py`, QEMU mit `-accel kvm`, 512 MiB):
  smp1 und smp4 je `NETWORK_PROBE PASS`, rc 0.
- Nicht geprüft: shellcheck/actionlint (nicht installiert), Gast-Pflichtmatrix auf diesem Kopf, VMware, Windows.

## 4. Prüfmatrix vor dem Merge

Die Matrix aus Abschnitt 5 des Plans vom 3. Dezember lief vollständig auf `story` `2ff9d78d1` (Clerk und Senior2,
3. Dezember: Bau, Desktop, Recovery, Installer, Wasm/Doom/AOT, Paket v2, Upgrade live, NetSurf, ClassiCube und Doom
nativ, Linux-ABI, Fehler, OOM, JIT, KVM smp1/4 und TCG smp1; einzige Abweichung `--wasm-package` beim Rechner,
seit K1-b gewollt). Seitdem hat die Story 88 Commits und 7 Kerneldateien geändert (+478/−13:
`Kernel.cs`, `NativeWindowApp.cs`, `LinuxZehosDevice.cs`, `ZehosDeviceProtocol.cs`, `LinuxHome.cs`,
`MountPointStore.cs`, `CosmosLinuxRun.cs`), dazu kommt der Netzcode aus diesem Probemerge.

Deshalb auf dem endgültigen Merge-Kopf (`story` nach erneutem Merge von `master`) erneut:

| Block | Lauf | Plattform | Grund |
| --- | --- | --- | --- |
| Desktop | `test-desktop-guest.py`, SMP-Matrix `e7e-matrix.json` | KVM smp1/4, TCG smp1 | `Kernel.cs`, `NativeWindowApp.cs` |
| Recovery | Boot, Shell, F4 | KVM, CI `guest-recovery` | `Kernel.cs` |
| Installer | Installer-ISO mit Gastablauf | KVM | am 3.12. nur gebaut, nicht gelaufen |
| Wasm | Rechner, Doom (AOT), App-Speicher, NetSurf-Wasm mit #835 | KVM smp1/4 | Netzcode aus dem Merge |
| Netz | Netzwerkprobe, `test-package2-guest.py`, Upgrade live | KVM smp1/4 | Netzcode aus dem Merge |
| LinuxRun | `test-linux-all.py`, Fehler, OOM, JIT | KVM smp1/4, TCG smp1 | `CosmosLinuxRun.cs`, `LinuxHome.cs`, `MountPointStore.cs` |
| Ladybird | Fenster, Netz, Absturz, Paket, Tabs (N7-B4), Frame-Typ 11 | KVM smp4, 2 GiB | `LinuxZehosDevice.cs`, Frame-Ereignis |
| Nativ | NetSurf, ClassiCube, Doom | KVM smp1/4 | `zehos.h`-Kopien geändert |
| VMware | Boot, Bild, Eingabe, Netz | VMware (Windows) | **offen**, nur Peter oder Lars |

Erwartete Dauer auf MSI mit einem Gast zur Zeit: 3 bis 4 Stunden, in Stücken unter 40 Minuten (`run-bg.sh`).
Volle Matrix an den Clerk, Wasm/Nativ-Blöcke an einen Engineer mit KVM.

### 4a. Ergebnisse Senior2 auf `aa03c0e3d` (4. Dezember, MSI)

Umgebung: MSI, QEMU 10.0.13 (Debian), Cosmos-Werkzeuge `3.0.97-zehos.6-smp.19`, ein eigener Gast zur Zeit (parallel lief
zeitweise ein Gast des Clerk, daher keine Zeitmessung). Bau normal (S), LinuxRun (L) und Netzprobe (N) je 0 Warnungen, 0 Fehler;
ISO L `fc6bdb4e…`, S `d38132cf…`, `doom.aot` `d80d1756…`.

| Lauf | KVM smp1 | KVM smp4 | TCG smp1 |
| --- | --- | --- | --- |
| Wasm voll (Rechner, Doom AOT, App-Speicher) | PASS 109 s | PASS 110 s | PASS 139 s |
| Netzwerkprobe `test-network.py` | PASS 38 s | PASS 34 s | – |
| Paket v2 `test-package2-guest.py` | PASS 106 s | PASS 102 s | PASS 139 s |
| Rechner nativ | PASS 46 s | PASS 43 s | – |
| NetSurf nativ | PASS 118 s | PASS 116 s | 1 FAIL, 5 PASS (142–143 s), siehe unten |
| ClassiCube nativ (ohne Mehrspieler) | PASS 156 s | PASS 153 s | PASS 94 s |
| Doom nativ | PASS 62 s | PASS 59 s | PASS 86 s |
| Upgrade live | – | PASS 323 s | – |
| Recovery-Upgrade | – | PASS 65 s | – |

NetSurf TCG, Lauf 1: FAIL im Schritt `maximiert-adresse`, das Adressfeld enthielt `http://10.0.2.2//10.0.2.2:33903/umleitung`,
also wurde der alte Inhalt nicht vollständig gelöscht, bevor die neue Adresse kam (Skript: Pos1, 64 × Entf mit 5 ms, Text).
Läufe 2 und 3 unverändert: PASS. Während Lauf 1 lief ein zweiter Gast des Clerk; Einordnung: Tastenzeitpunkt im Testskript unter
TCG und Last, kein Befund am Merge.

Nachtrag (lead1, 16:30): Läufe 4 bis 6 auf demselben Kopf, LinuxRun-ISO neu gebaut (0 Warnungen, 0 Fehler), vor jedem Lauf
gewartet, bis kein anderer QEMU-Prozess lief, und während des Laufs alle 5 s gezählt: höchstens ein QEMU (der eigene).
Alle drei PASS (je 142 s, `maximiert-adresse` bestanden). Damit 1 FAIL in 6 Läufen, der einzige mit parallelem Gast.
Das stützt Tastenzeitpunkt unter Last; ein seltener Eingabeverlust im Kernel ist damit nicht ausgeschlossen, nur ohne
Last nicht reproduziert. Offen bleibt ein Lauf mit gezielter Last, falls das Adressfeld erneut auffällt.

Nicht in diesem Teil: Desktop, Recovery-Boot, Installer, LinuxRun, Ladybird (Clerk, Abschnitt 4b), NetSurf-Wasm (#835), VMware.

### 4b. Ergebnisse Clerk auf `aa03c0e3d` (4. Dezember, MSI)

Protokolle beim Clerk unter `results/n807-aa03c0e3d` (`SUMMARY.txt`), ein Gast zur Zeit, Kopf `aa03c0e3d5dba6dd…`.
Bau normal, Recovery, Installer und LinuxRun je 0 Warnungen, 0 Fehler.

| Lauf | Ergebnis |
| --- | --- |
| Desktop KVM smp1 / smp4 / TCG smp1 | exit 0 / exit 0 / exit 0 |
| Recovery KVM, Recovery mit Power | exit 0, exit 0 |
| Installer KVM (nur `--recovery`) | exit 0 |
| `test-linux-all` | 57/57 (774 s) |
| Fehler smp1 / smp4, OOM smp4 | 23/23, 23/23, 7/7 |
| JIT KVM smp1 / smp4 / TCG smp1 | je 2/2 |
| Ladybird Fenster (3 Läufe) | 21 PASS, 0 FAIL |
| Ladybird Netz (3 × 3) | 9 PASS, 0 FAIL |
| Ladybird Absturz | exit 0 (Skript ohne Gesamturteil; ImageDecoder lief in Lauf 3 nicht) |
| Ladybird Paket | FAIL, falsche Eingabe (unten); nicht wiederholt |

Ladybird-Paket, Ursache: `scripts/test-ladybird-package-guest.py` erwartet ein Testrepo **ohne** `--with-frontend`
(`PACKAGES`, neun Pakete). Der Clerk gab das Repo `lb-n6z/testrepo` mit Frontend; dort hängt `ladybird` zusätzlich an
`libzehos` (`build-ladybird-test-repo.py`, Zeilen 149 und 202), der Katalog meldet zehn Pakete, und das Skript bricht vor
Installation und Entfernen ab. Die Frontend-Skripte (Fenster, Netz, Absturz) erwarten `libzehos`, das Paketskript nicht;
es ist seit der Story unverändert (`356395896`), also kein Mergefehler und kein Produktfehler. Abhilfe (lead1, 16:30):
der Clerk sollte den Lauf mit einem Repo aus `build-ladybird-test-repo.py` ohne `--with-frontend` wiederholen; das Skript bleibt.
Die Wiederholung entfällt (lead1, 16:32): Auf MSI fehlen die Eingaben dafür (N6-Bau `--work`, DejaVu-Archiv, Testschlüssel).
Installation und Entfernen sind auf `aa03c0e3d` daher nicht geprüft.

Nicht geprüft: Ladybird-Tabs (Testrepo N6-Z ohne B4), Installer-GPT-Gastablauf, VMware.

**Kernel-Panik TCG smp4 (Review #862, Befund 19):** Einmal gemeldet von agent-nweh-senior25 am 4. Dezember 18:12 im Lauf N7-Z
auf `0bba09a0` (ISO `6dab072b`, Katalog `9d2b073e`, PC): „TCG smp4 Kernel-Panik vor Desktop (WaitTimeout)“. **Das Protokoll fehlt:**
Panikzeile, Vektor, Stack und `serial.log` lagen unter `.tools/lb-n7-b6/n7z-evidence` auf dem PC; senior25 ist ausgefallen, die
Wiederholung auf dem PC entfiel (lead1, 21:25), die Belege sind nicht mehr erreichbar. Ob es die 5-Sekunden-Grenze des TLB-Abschusses
(`zehos.tlbtimeout`, laut `patches/tlb-shootdown.md` nur unter KVM belegt) oder ein Wettlauf im neuen Code war, ist damit **nicht
geklärt**. Nicht nachgestellt: auf MSI Story `379c44420` (ISO `36fd586d`) TCG smp4 10 von 10 ohne Panik (`test-desktop-guest.py
--accel tcg`, QEMU 10.0.13, Desktop 3–4 s), ISO und Last des PC nicht geprüft. Die SMP-Pflichtläufe auf dem Story-Kopf
(`SMP_PROBE`, `e7e-matrix.json`, Desktop KVM smp1/smp4 und TCG smp4, TCG mit `zehos.tlbtimeout=20000`) laufen beim Clerk auf MSI;
Ergebnis siehe unten.

**SMP-Matrix auf Story-Kopf `5853ada52` (Cosmos `3.0.97-zehos.6-smp.19`, 5. Dezember 2026), 90 Zellen, je Zelle ein Lauf:**
**89 bestanden, 1 Fehlschlag** (`8c4t2-kvm-smp`, siehe unten).

| Seite | Zellen | Ergebnis | ISO (SHA-256, Anfang) |
| --- | --- | --- | --- |
| MSI, KVM, QEMU 10.0.13 | 25 (1, 2, 4, 4c2t2, 8c4t2 je boot, thread, smp, isolation, shutdown) | 24/25, `8c4t2-kvm-smp` FAIL | normal `a42add1a`, Thread `0703a2a8`, SMP `21b93992`, Isolation `7894ef5c`, Recovery `7bec8002` |
| MSI, KVM | 20 doomquick (`--wamrc` 2.4.5, wasi-sdk 25.0) | 20/20, 939 s | Wasm `4dede0bd` (unverändert) |
| MSI, TCG | 20 doomquick (lokale Suite, `--wamrc`) | 20/20, 1105 s | Wasm-Kopie mit `zehos.tlbtimeout=20000` `8cb65163` |
| PC, TCG | 10 (1, 8c4t2 je boot, thread, smp, isolation, shutdown) | 10/10, 281 s | eigener Bau auf PC, SHA dort |
| PC, TCG | 15 (2, 4, 4c2t2 je boot, thread, smp, isolation, shutdown) | 15/15 | eigener Bau auf PC, SHA dort |

**Fehlschlag `8c4t2-kvm-smp` (Ursache geklärt und mit Pin smp.20 behoben, siehe „Ursache“ unten):** `SMP_PROBE locks FAIL Sperrenthreads enden nicht` nach 180 s Join.
Nachgestellt auf MSI mit derselben ISO (`21b93992`), `ZEHOS_QEMU_SMP=8,cores=4,threads=2`, KVM: **1 von 48** Läufen gleich
(Lauf 24, 184 s), 47 bestanden (locks 0,9–1,6 s). Im Serial-Log des Fehllaufs wirft gleich nach dem Start der 28 Sperrenthreads
ein Thread (Id 53, nach Startreihenfolge der Queue-Empfänger des ersten Paares) `SynchronizationLockException`
(„Object synchronization method was called from an unsynchronized block of code“), das heißt `Monitor.Wait` oder
`Monitor.PulseAll` lief ohne gehaltene Sperre, obwohl der Aufruf in `lock (gate)` steht (`MessageQueue.Receive`/`Wait`).
Danach endet der Schritt nicht mehr, obwohl alle Wartestellen ein Zeitlimit haben; vermutlich bleibt die Sperre beim Unwind
belegt und der Partner hängt in `Monitor.Enter`. Das ist ein Fehler in Sperre/Monitor unter SMP (Besitzer der Sperre falsch
erkannt oder verloren), nicht in der Probe. In den übrigen 24 KVM- und 25 TCG-Zellen und in 4c2t2 (KVM, ein Lauf) nicht
aufgetreten; Seltenheit und Hardwareabhängigkeit sind nicht gemessen. Belege auf MSI unter
`agent-peter-senior/belege/862-19/smp-locks/` (Matrixprotokoll, Wiederholungen, Serial-Log Lauf 24).

Nicht geprüft: VMware, echte Hardware, Desktop-Langlauf auf 8c4t2.

**Gastprobe `scripts/test-linux-home-revoke-guest.py` (Nachtrag 5. Dezember, Review 6200021090, Punkt 1):** Story-Kopf
`cd1e02913` (Pin smp.20; Stand des Skripts `cc510911a`, also mit Neustart vor der ersten Freigabe und Bildschirmfotos, nicht mehr
der Stand `0f59348b9`), MSI, QEMU 10.0.13, KVM smp4, ein Gast zur Zeit (vor und nach den Läufen kein weiterer QEMU-Prozess, währenddessen nicht gezählt).
Bau je `-p:ZehOSLinuxRun=true -p:ZehOSWasm=true` mit Testschlüssel, `-warnaserror`, je 0 Warnungen, 0 Fehler.

| Lauf | Bau | ISO (SHA-256) | Ergebnis |
| --- | --- | --- | --- |
| normal | ohne `ZehOSRevokeProbe` | `c8b053dd6b38057a0547a718ad5ce8a4c97c3f966fa008238c9692ab73536a95` | PASS (280 s); Hauptschleife nahm 3 Einträge zurück |
| `--single-path` | `ZehOSRevokeProbe=nopoll` | `94729b93e516474d053aad49d3ee4b51e2432a82bdac6b1002c0ce583389a6e9` | PASS (281 s); Einzelnachweis: reboot und shutdown je über die Energieaktion, `disk unmount` über `BeforeUnmount`, keine Zeile der Hauptschleife |
| `--expect leak` | `ZehOSRevokeProbe=nosave` | `9e00a75ec613fa507b2ecb7a0a275acc7262a35bd52d3f4d23cb369e3741f562` | PASS (280 s); Positivkontrolle: ohne Speicherweg las bob nach jedem Neustart den ersetzten Inhalt |

Vorlauf auf dem Branch-Kopf `cc510911a` (vor dem Merge in die Story, Pin smp.19, KVM, MSI): 5/5 PASS, `nopoll` smp1 und smp4 mit
Einzelnachweis je Weg (Energieaktion 3×, `BeforeUnmount` 1×, Hauptschleife 0×), `nosave` smp1 als Positivkontrolle, normal smp1 und smp4
mit Rücknahme von 3 Einträgen; 5 Bauten `-warnaserror` ohne Warnung.

Gegenbeleg auf `cd1e02913` (agent-laser-fable, HPz, KVM, Cosmos `3.0.97-zehos.6-smp.20` aus Quelle `f0ed53e20`, alle Bauten
`-warnaserror` 0/0, je erster Versuch, Laufzeit je rund 270 s; Zahlen aus seiner Meldung vom 5. Dezember 04:50, hier nicht nachgefahren,
Protokolle auf HPz):

| Lauf | Bau | ISO (SHA-256) | Ergebnis |
| --- | --- | --- | --- |
| normal smp4 | ohne `ZehOSRevokeProbe` | `bf060d9eb34651011964274032325e2fa94edd7b618fe044e2a6b0518e234135` | PASS; Hauptschleife in allen drei Szenarien (je 3 Zeilen „Rechteeintraege in Downloads zurueckgenommen“), keine Zeile der Energie- oder Aushängewege |
| `--single-path` smp4 | `ZehOSRevokeProbe=nopoll` | `e553eb7693d0c2ecf8e3a524da6d643e407ac00224a91f0a312604b5348cb95b` | PASS; Einzelnachweis: reboot und shutdown je „vor der Energieaktion gespeichert“, `disk unmount` „vor dem Aushaengen gespeichert“, keine Zeile der Hauptschleife |
| `--expect leak` smp4 | `ZehOSRevokeProbe=nosave` | `f4c69a733d0ccb78f6dd4baefa6262edbc3fdc5a3a11be042c475268bd648094` | PASS; Positivkontrolle: keine Speicherzeile, bob las nach Neustart, Aushängen mit Neustart und Ausschalten den ersetzten Inhalt |
| normal smp1 | wie normal smp4 | wie normal smp4 | PASS; Hauptschleife wie smp4 |

In keinem Lauf Panik, `CPU EXCEPTION`, `Error Storage` oder „Energieaktion abgebrochen“. Energie- und Aushängeweg sind nur durch den
`nopoll`-Lauf belegt; der `nosave`-Lauf zeigt, dass die Probe einen fehlenden Weg erkennt.

Nicht geprüft: TCG mit dieser Probe, Abbruchpfad bei Speicherfehler und `--force` im Gast (von der Probe nicht abgedeckt), VMware.

**Ursache (Nachtrag 5. Dezember, Review 6200021090):** Fehler in Cosmos, nicht in ZehOS-Sperren. `StampUnusedTlab`
(`GarbageCollector.Tlab.cs`) nullte eine TLAB-Lücke unter 32 Byte ganz, auch ihre letzten 4 Byte. Dort liegt der Laufzeit-Header
(objRef−4) des ersten Objekts im nächsten Bump-TLAB, das einem anderen Thread und oft einer anderen CPU gehört. Geht damit der
Sync-Index eines gesperrten Objekts verloren, passen `Lock` und `Condition` des Monitors nicht mehr zusammen:
`SynchronizationLockException`, danach hängen die Sperrenthreads. Die Zeile steht so seit dem Upstream-Grundstand 3.0.97, also in
allen Pins; seit #862 (vermutlich durch die verschobene TLAB-Lage nach `gc-freelist`) tritt er häufiger auf. Einzelheiten:
`patches/gc-tlab-gap-header.md` im Branch `cosmos`.

Behebung: Cosmos-PR #865 (`gc-tlab-gap-header`, Merge `f0ed53e20`), Pin `3.0.97-zehos.6-smp.20` (`deploy/cosmos/COMMIT`,
`VERSION`, `global.json`), in der Story mit `0dea708f7` (Merge `task/pin-smp20-gc-tlab-gap`). Zahlen (8 CPUs `8,cores=4,threads=2`,
KVM, MSI, QEMU 10.0.13; erhoben von agent-peter-senior, Belege in `patches/gc-tlab-gap-header.md` und in dessen Meldungen vom
5. Dezember, hier nicht nachgemessen):

| Stand | Ursprüngliche Probe (`SMP_PROBE`, Boots) | Sonde 24 × `locks` je Boot (Stufen) |
| --- | --- | --- |
| `master` `a4bddb357`, Pin smp.18 | 0/48 FAIL | 0/192 FAIL (8 Boots) |
| Story, Pin smp.19 (Probe `5853ada52`, Sonde `c3efac02c`) | 1/48 FAIL | 6/75 FAIL (3 Boots) |
| smp.19 mit Patch (lokal `smp.19-tlabgap1`) | – | 0/250 FAIL (10 Boots, alle `SMP_PROBE PASS`) |
| Pin-Branch, Cosmos `71e54c18f` (PR-Kopf) | 12/12 PASS | – |
| Pin-Branch, Cosmos `f0ed53e20` (smp.20) | 3/3 PASS, Boot 8c4t2 und 1 CPU ohne SLE | – |

Testkern `GarbageCollector` (x64, Zellen `bare` und `bare+smp4`): mit Patch 224 bestanden, 0 Fehler; Gegenprobe ohne Patch
222 bestanden, 2 Fehler (genau `GC_TLAB_SmallGapKeepsNextHeader`). Unter smp.18 trat er in den 48 + 8 Boots nicht auf, obwohl die Zeile dort gleich ist:
kein neuer Fehler, aber seit #862 häufiger; ein Boot-Fehlschlag in 48 erlaubt keine genaue Rate.

TCG beim Pin (agent-peter-senior): auf Cosmos `71e54c18f` Boot 8c4t2 sowie `SMP_PROBE` smp4 und 8c4t2 PASS, auf `f0ed53e20` smp4 ok.

TCG smp4 auf Story `cd1e02913` (agent-laser-fable, HPz, smp.20, je ein Lauf im ersten Versuch; aus seiner Meldung, hier nicht nachgefahren):

| Zelle | Skript | ISO (SHA-256) | Ergebnis |
| --- | --- | --- | --- |
| `4-tcg-smp` | `test-smp-probe.py --accel tcg`, Bau `-p:ZehOSSmpProbe=true` | `ea26b0680d59a1d9bff798ac65e2c7ddaebb2bc24886d7ae9985920194e5e0bf` | „SMP_PROBE tcg: 1/1 bestanden“, seriell `count=4 online=4 workers=3`, 9 s |
| `4-tcg-boot` | `test-desktop-guest.py --accel tcg`, Release ohne Schalter | `1cb400413d225804beb7a146c9a433b1cfaa12e3c4517ed965ceb3b511af5821` | rc=0, „Desktop ist bereit: 3 s … ausgeschaltet: 51 s“ (das Skript druckt keine PASS-Zeile) |

Grenzen: je ein Lauf; die Story ist inzwischen über `cd1e02913` hinaus, die Ergebnisse gelten für diesen Kopf.

### Nachtrag 5. Dezember: TCG auf dem PR-Kopf vor dem Merge

Agent `agent-laser-terra`, Rechner HPz: Story-Kopf `16198540fe46b26df181b02bfc62e99d7dfbcf3c` (Kopf von #862), Cosmos `3.0.97-zehos.6-smp.20` aus `f0ed53e206754259658f24bbafd28b0d3e66baaa`, Quellbau mit SDK 10.0.404. Aus `scripts/guest-suites/e7e-matrix.json` wurden die fünf folgenden TCG-Zellen je Topologie einmal ausgeführt, höchstens zwei Gäste gleichzeitig. Insgesamt **10/10 Zellen bestanden**, 0 fehlgeschlagen, 0 Zeitüberschreitungen, 143,5 s Gesamtzeit.

| Topologie | boot | thread | smp | isolation | shutdown |
| --- | --- | --- | --- | --- | --- |
| 1 CPU | PASS | PASS | PASS | PASS (2/2 Gastläufe) | PASS |
| 8 CPUs, 4 Kerne × 2 Threads | PASS | PASS | PASS | PASS (2/2 Gastläufe) | PASS |

Die SMP-Probe bei einer CPU überspringt Parallelität, Migration, Placement und SMT; bei 8c4t2 bestanden diese Schritte. Die Isolation-Zellen enthalten laut Matrix jeweils zwei Gastläufe. `shutdown` verwendet das Recovery-ISO und prüft Neustart und Ausschalten. Die übrigen Matrixzellen, insbesondere Doom, waren nicht Teil dieses Auftrags.

| ISO | SHA-256 |
| --- | --- |
| Standard (boot) | `16007cd0bc372ef43b9f93c499607cc5014f1816d4d0f0898e5bf8cf61fc198c` |
| Thread-Probe | `4a8f43552cb5c69a3e42e1caed4be31a80f170f39d73cf470461cd4c118e6930` |
| SMP-Probe | `a7a9f1b1a7539080bba0aa1371cbda90d4ba647f7db8cec0af6997b5634bd02d` |
| Isolation-Probe | `ffeda2a5fb8f7346b9a00ce74ad4f49b1b59bc243b139c449fa26c0e928aa195` |
| Recovery | `f39d577c7d722270f9a102865059a00dcdcd8f17a3da63a34f4bcf4a05456495` |

Ein erster Versuch in der Sandbox scheiterte vor dem Gaststart, weil lokale Sockets gesperrt waren; die Tabelle beschreibt den vollständigen Lauf mit Socketzugang. Die frühere TCG-smp4-Panik bleibt mangels Protokoll ungeklärt; diese Läufe allein beweisen nicht ihre Ursache. VMware und echte Hardware sind mit diesen TCG-Läufen nicht geprüft.

## 5. Was fehlt noch

1. **Native Pakete veröffentlicht:** Ladybird, NetSurf nativ, ClassiCube, Doom nativ, Rechner nativ, musl, libcxx,
   libzehos, openssl, libcurl, ca-certificates und toybox sind nur im Testrepo (`pkg native install … --from <Testrepo>`)
   belegt. `native-packages.yml` baut nur `rechner` und `netsurf` und veröffentlicht nichts. Die Veröffentlichung ist
   eine eigene Freigabe (Torentscheid N6-Z, 4.12.). Vorher: signieren nach `docs/PAKETSCHLUESSEL.md` (#849,
   Signier-PC), v2-Katalog auf dem Paketserver (`deploy/package-repo/updater.sh`), Paketgröße (etwa 600 MB, neun
   Pakete) gegen Ablage prüfen, alte v1-Clients weiter bedienen. Ohne veröffentlichte Pakete installiert ein Nutzer
   nach dem Merge nichts davon; der Merge selbst hängt davon nicht ab (E2).
2. **CI-Lauf auf dem Merge-Kopf:** Seit `a473a9562` lief keine CI auf der Story. Ein PR `story` → `master` startet sie;
   erwartet grün (lokal Hosttests, Python-Tests, alle drei Bauarten).
3. **CI-Lücke LinuxRun-Bau** (Plan 3.12., Abschnitt 4): weiterhin kein `ZehOSLinuxRun`-Bau in `ci.yml`. Entscheidung
   Peter (Workflow-Änderung).
4. **Doku:** README und Handbuch für den Standardbau (Plan 3.12., Abschnitt 6, Punkt 6) noch nicht nachgezogen.
5. **Entscheidungen offen:** E2 Zeitpunkt (N6-Z ist seit 4.12. bestanden; N5-Z #795 prüfen), E3 Merge-Art
   (Empfehlung weiter Merge-Commit), Lizenzen der Pakete (vor Veröffentlichung), VMware.

## 6. Reihenfolge ab heute

1. Review der Konfliktauflösung auf `task/lb-integ-probe` (Senior, nur `CosmosAppNetworkConnector.Open`).
2. Lead mergt `master` in `story` mit dieser Auflösung (oder übernimmt `2952e4932`). Kopf festhalten.
3. Gast-Pflichtmatrix (Abschnitt 4) auf diesem Kopf; Ergebnisse in diese Datei.
4. Doku nachziehen (README, `docs/handbuch/`, ROADMAP-Etappe).
5. PR `story/ladybird` → `master` mit Matrix und offenen Punkten, unabhängiges Review, CI grün.
   Merge nur mit Freigabe von Peter oder Lars.
6. Getrennt davon: Veröffentlichung der nativen Pakete mit eigener Freigabe.
