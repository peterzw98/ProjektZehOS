# Ladybird N5-K: wasm3 entfernen, danach WAMR und `zehos_v1`

Stand 3. Dezember 2026, Basis `story/ladybird` `9c6db87b1`, Issue #794, Rahmen: [N5-Plan, Abschnitt „N5-K Entfernen“](2026-12-01-ladybird-n5-plan.md).
Tor N5-Z ist durch (Peter, 3.12., „1-CPU-Unterschied hinnehmen“). Dieser Plan legt Umfang, Reihenfolge, Risiken und Rückfall fest; umgesetzt wird erst nach Ok von lead1.

## Bestand (gelesen auf `9c6db87b1`)

- `master` ist vollständig in der Story (`git rev-list story..master` = 0). Der im N5-Plan genannte erneute Merge entfällt, wird aber vor dem Start von K1 wieder geprüft.
- **wasm3 im Kernel:** `ProjektZeh/ThirdParty/wasm3` (40 Dateien), `Native/Wasm/host/zehos_host_wasm3.c`, `WasmRuntime.RunWasm3`/`NativeRun`, `WasmEngine.Wasm3`, `WasmEngineSelection.Select`/`FallsBackToWasm3`, Shellbefehl `wasmaot`, Compilerschalter `-Dd_m3MaxNativeStack` (`ProjektZeh.csproj` 84–100).
- **WAMR hängt an Teilen, die heute „wasm3“ heißen:** Die freistehende C-Laufzeit `Native/Wasm/libc` und `Native/Wasm/host` (`zehos_host_core.c`, Arena, Abbruch, AOT-Wächter) sind unter `ZehOSWasm` eingehängt; WAMR (`ZehOSWasmAot`) setzt `ZehOSWasm=true` voraus. Diese Teile bleiben in Stufe 1.
- **Wer heute wasm3 braucht:**
  - Alle veröffentlichten v1-Pakete (`origin/packages`: rechner 1.0.0, doom 1.1.0, classicube 1.1.0, netsurf 1.2.0) enthalten **kein** `.aot`, laufen also nur unter wasm3.
  - Läufe mit Gasbudget (`gas > 0`) laufen immer unter wasm3: `CosmosWasmProbe` (`FixtureGas`) und `CosmosNetworkProbe` (Zeilen 152/153, Wasm-Import Netz erlaubt/verweigert).
  - Recovery, Sicherheits-Recovery und Installer bauen mit `ZehOSWasm=true`, aber ohne WAMR: dort ist wasm3 die einzige Laufzeit.
  - Gasttests: `scripts/test-desktop-guest.py` (CI-Job `guest`) nutzt die Abläufe aus `test-wasm-doom-desktop.py`; die Testpakete der Szenarien `full`, `remove`, `upgrade`, `corrupt`, `minkernel`, `reboot` haben kein `.aot`. `aot`, `aotold` und `aotfault` prüfen ausdrücklich den Rückfall auf wasm3. `measure-wasm-frametimes.py --aot off`, `test-classicube-desktop.py`.
  - Skripttests mit echter C-Brücke: `scripts/tests/test_wasm_abort_native.py`, `test_wasm_input_native.py` bauen `zehos_host_wasm3.c` mit den wasm3-Quellen auf dem Host. `experiments/NetSurf.Wasi/host/run_tests.py --wasm3` ebenso.
  - CI-Jobs `netsurf` und `rechner` bauen die Wasm-Pakete (wasi-sdk), nicht die nativen.
  - Hosttests mit wasm3-Bezug: `WasmEngineSelectionTests`, `PackageTests`, `FaultIsolationPolicyTests`, `DiagnosticCommandTests`, `PackageManifest2Tests`, `PackageService2Tests`.
- Native Rezepte liegen schon unter `pkgs/` (rechner, doom, classicube, netsurf, dazu sysroot und TLS). Veröffentlicht ist davon nichts (N5-Plan, „Offen“ Punkt 1).

## Stufe 1: wasm3 und Motorwahl (`task/lb-n5-ohne-wasm3`)

Ein Branch, vier Commits in dieser Reihenfolge, damit jeder Zwischenstand baut und testet:

1. **K1-a Tests vom wasm3 lösen.** Die v1-Testpakete der Gastszenarien bekommen das AOT-Fixture (`Native/AotProbe`, wie heute im Szenario `aot`); `aot`/`aotold`/`aotfault` prüfen statt „Rückfall wasm3“ künftig „Start abgelehnt mit Meldung“. `CosmosWasmProbe` und die beiden Wasm-Prüfungen in `CosmosNetworkProbe` laufen mit AOT-Fixture ohne Gas oder entfallen (das Netzrecht prüft N5-A für native Läufe). Die beiden nativen Skripttests binden WAMR statt wasm3 (wie `scripts/tests/aot-guard-host.c`) oder entfallen mit Begründung; `NetSurf.Wasi/host/run_tests.py` läuft nur noch über `--iwasm`.
2. **K1-b Kernel.** Löschen: `ThirdParty/wasm3`, `zehos_host_wasm3.c`, `RunWasm3`/`NativeRun`, `WasmEngine`, `Select`, `FallsBackToWasm3`, Gaspfad (`ZEHOS_WASM_OUT_OF_GAS` bleibt als Zahl reserviert), `wasmaot` und `-Dd_m3MaxNativeStack`. Ein v1-Paket ohne passendes `.aot` startet nicht mehr: Meldung im Fenster und Log „<id>: Wasm-Version ohne AOT wird nicht mehr unterstützt; native Version mit `pkg native install <id>`“, kein Absturz, Paket bleibt installiert. Ein AOT-Fehler vor dem Instanziieren endet als Fehler statt Rückfall. Recovery, Sicherheits-Recovery und Installer bauen mit `ZehOSWasm=false` (keine Wasm-Apps mehr dort; die Menüeinträge v1 melden „nicht verfügbar“). `docs/SMP_AUDIT.md`: wasm3-Zeilen streichen.
3. **K1-c CI.** Jobs `netsurf` und `rechner` bauen `pkgs/netsurf` und `pkgs/rechner` mit `scripts/build-native-package.py` und dem freigegebenen Builder-Image (Alpine 3.24.4, Digest aus N3-D). Ist der Image-Digest dort noch Platzhalter oder braucht der Runner ein neues Werkzeug (podman/docker-Pull), frage ich vorher (Abschnitt Entscheidungen, E2). Die Wasm-Bauten (wasi-sdk) entfallen aus der CI, die Quellen bleiben bis Stufe 2.
4. **K1-d Doku.** `README.md` (Lizenzzeile wasm3 MIT raus), `docs/handbuch/APPS.md` und `BEDIENUNG.md` (`wasmaot` weg, v1 ohne AOT), `AGENTS.md` Abschnitt Wasm (wasm3-Sätze), `docs/PACKAGE_FORMAT.md` (v1: `.aot` jetzt Pflicht für den Start), `docs/COSMOS_SUPPORT.md` nur falls sich ein Cosmos-Befund ergibt. Alte Pläne unter `docs/superpowers/` bleiben unverändert (Historie).

**Abnahme Stufe 1:** nativer Bau Standard, Recovery, Sicherheits-Recovery, Installer, LinuxRun und die Probe-Bauten (AOT, AotLoop, Isolation, Abort, Network) je 0 Warnungen/0 Fehler; `nm` der Kernel-ELF ohne `m3_`-Symbole; Hosttests und Skripttests vollständig grün; Gast KVM 1 und 4 CPUs: Desktop `quick` und `aotall`, die vier nativen Apps aus dem Menü (Start, erstes Bild, Schließen), v1-Paket ohne `.aot` zeigt die Meldung und das System läuft weiter, Doom v1 mit `.aot` läuft; TCG 1/1 Desktop; CI grün; Review ohne P1/P2.

## Stufe 2: WAMR, `zehos_v1`, `Runtime/Wasm` (`task/lb-n5-ohne-wasm`, ein Release nach Stufe 1)

Umfang wie im N5-Plan: `ThirdParty/wamr`, `Native/Wasm` (host, libc, wamr-platform), `Native/AotProbe`, `Runtime/Wasm`, `Apps/Wasm`, `WasmRasterizer`, `CosmosWasmNetwork`/`WasmNetwork`, Wasm-Probes, Buildflags `ZehOSWasm*`, `ZehOSAotProbe`, `ZehOSAotLoopExit`, `WasmLaunchRequests`, `run --pkg <id> --wasm` (N5-H), Wasm-Worker in `Kernel.cs`, CI-Prüfung der AOT-Fixtures, `experiments/*.Wasi` und `Wasm.*` (Quellen der v1-Apps), Doku (`AGENTS.md` Wasm, `PAKETE_ERSTELLEN.md`, `PACKAGE_FORMAT.md` v1, `docs/regeln/WASM_PAKETE.md`, `WASM_FEASIBILITY.md`, `AOT_HOSTPROBE.md`).

- Bleibt: Paketformat-v1-**Leser** im Paketdienst, damit installierte v1-Pakete beim Start gemeldet und nicht gelöscht werden („v1-Paket <id> <version> installiert, läuft nicht mehr; native Version …“); `Storage/AppSave` und der neutrale Netz-Connector aus N5-0 (von N5-A/B genutzt).
- **Cosmos-Patch `aot-loop-exit`** wird dann im ZehOS-Kernel nicht mehr genutzt. Er bleibt im Branch `cosmos`, bis ein eigener Cosmos-PR ihn entfernt (Freigabe nötig, eigene Entscheidung, nicht Teil von K2).
- **Abnahme Stufe 2:** Kernelbau ohne Wasm-Quellen (`git ls-files ProjektZeh | grep -i wasm` leer bis auf ausdrücklich behaltene Leser), Hosttests, Desktop und die vier nativen Apps im Gast KVM 1/4 und TCG 1, CI grün, Review ohne P1/P2.

## Risiken

| Risiko | Wirkung | Gegenmaßnahme |
| --- | --- | --- |
| v1-Apps ohne `.aot` starten nicht mehr, native Pakete sind nicht veröffentlicht | Nutzer eines Kernels mit K1 haben keine Apps aus dem Katalog | K1 darf nicht in einen Release (master/Tag), bevor die nativen Pakete im Branch `packages` sind (E1). Auf der Story unkritisch. |
| WAMR braucht Teile unter `ZehOSWasm` (libc, host) | Bau bricht, wenn man den Schalter mitnimmt | `ZehOSWasm` bleibt in Stufe 1 Sammelschalter; nur die wasm3-Items entfallen. Nativer Bau aller Varianten in der Abnahme. |
| Recovery/Installer verlieren Wasm | Menü dort zeigt v1-Apps, die nicht starten | Meldung statt Start; Recovery-Gastlauf (CI `guest-recovery`) in der Abnahme. |
| Abbruchpfad (`AbortWatchdog`, `zehos_host_abort`) hat wasm3-Zweige | Schließen über X hängt | Gastprobe Abbruch (`ZehOSAbortProbe`) und Schließen über X bei Doom AOT in der Abnahme. |
| Probes mit Gas fallen weg | weniger Abdeckung der Hostfunktionen | Fixture-AOT deckt `present`/Netz ab; was nicht abdeckbar ist, steht im PR als „entfallen“. |
| Kernelgröße/Stack ändern sich | Stack-Annahmen der Wasm-Threads | `WasmRuntime.ThreadStackBytes` bleibt (AOT nutzt denselben Thread); nur der wasm3-Schalter fällt. |

## Rückfall

- Stufe 1 und 2 kommen je als ein Merge in die Story; `git revert -m 1 <merge>` stellt den vorigen Stand her (keine Datenmigration, keine Formatänderung: v1-Pakete und `/save`-Stände bleiben auf der Platte unverändert).
- Für Nutzer: ältere ISOs und der eingefrorene v1-Katalog (N5-Plan, Offen 2) bleiben nutzbar.
- Stufe 2 startet erst, wenn Stufe 1 einen Release lang ohne Rückfall lief.

## Entscheidungen (lead1, bei Bedarf Peter)

- **E1** Reihenfolge zu Veröffentlichung: Vorschlag K1 auf der Story sofort, aber Story → master erst nach Veröffentlichung der nativen Pakete (Freigabe Peter). Alternative: K1 erst nach Veröffentlichung beginnen.
- **E2** CI-Jobs `netsurf`/`rechner` mit Builder-Container: Pull des festen Alpine-Images auf GitHub-Runnern ist ein neues Werkzeug in der CI. Vorschlag: zulassen (Image ist freigegeben, Digest gepinnt). Sonst bleiben die Jobs bis zur Freigabe Wasm und werden nur in K2 entfernt.
- **E3** Recovery/Installer ohne Wasm (Vorschlag) statt wasm3 dort zu behalten.
- **E4** Was „ein Release später“ heißt: Vorschlag der erste Tag nach dem Release, der K1 enthält.

## Aufwand und Gastzeit

K1: etwa 1 Tag Arbeit, Gastläufe etwa 90 min (Bauten 6 × ~6 min, Desktop quick/aotall KVM 1/4, Apps, TCG); läuft mit `run-bg.sh` in Teilen unter 40 min. K2: etwa 1 Tag, Gast etwa 60 min.
Keine Paket-, SDK- oder Cosmos-Updates; einzige mögliche Neuerung ist E2.
