# Integration von `story/ladybird` in `master` (Stand 3. Dezember 2026)

Vorbereitung für #807. Löst den Abgleich vom 28. November ab
([Branch `docs/lb-master-integration`](https://github.com/peterzw98/ProjektZehOS/blob/docs/lb-master-integration/docs/superpowers/plans/2026-11-27-ladybird-master-integration.md)).
Untersucht am 3. Dezember 2026 lesend und mit lokalem Trockenmerge:
`master` `e06b8724a` (Merge #837) und `story/ladybird` `eab092564` (Merge N7-A1).
Es gibt noch keinen PR und keinen Merge. Der Merge nach `master` braucht die Freigabe von Peter oder Lars.

## 1. Ergebnis in Kürze

| Punkt | Befund | Folge |
| --- | --- | --- |
| Trockenmerge ZehOS | `master` ist Vorfahr von `story/ladybird` (0 Commits nur auf `master`, 767 nur auf `story`). `git merge --no-commit origin/master` auf `story`: „Bereits aktuell“. | Keine Textkonflikte. Kommt vor dem Merge noch etwas auf `master`, ist `master` erneut in `story` zu mergen. |
| Trockenmerge Cosmos | `cosmos` `d36b9c550` gegen `story/ladybird-cosmos` `46aed0c2c`: `git merge-tree` ohne Konflikt. `cosmos` ist nur um die Cosmos-CI (#833, `.github/workflows/cosmos-ci.yml`) voraus. Der Master-Pin `ca7eed5e3` ist Vorfahr des Story-Pins. | Die Cosmos-Zusammenführung ist technisch einfach. Offen ist die Form (Abschnitt 3). |
| Cosmos-Pin | Die Story baut `3.0.97-zehos.0.g46aed0c`. Das ist die Versuchsversion von `scripts/build-cosmos.sh` aus einem Commit, der nur auf `story/ladybird-cosmos` liegt. | **Blocker:** Ein Pin auf `master` braucht einen Commit auf `cosmos` und eine reguläre Version (Abschnitt 3). |
| CI auf `story` | Letzter Lauf (PR #839, Run 47119276665): alle Bau-, Test- und Gastjobs grün, **Lint rot** (shellcheck). Seit dem 1. Dezember sind alle Story-PRs rot. | **Blocker:** Ein PR nach `master` scheitert an „CI ok“ (Abschnitt 4). |
| Umfang | 642 Dateien, +95.493/−795 (Abschnitt 2), etwa 5,5 MiB neue Dateiinhalte, keine Datei über 200 KB, keine Bau-Artefakte. | Nur mit Merge-Commit integrieren, nicht squashen (Abschnitt 6). |

## 2. Umfang

`git diff --numstat origin/master...origin/story/ladybird`, nach oberstem Ordner:

| Bereich | Dateien | Zeilen | Inhalt |
| --- | ---: | ---: | --- |
| `ProjektZeh/` | 110 | +35.690/−433 | Linux-ABI (ELF, Prozesse, Syscalls, VFS, Signale, Sockets), `CosmosLinuxRun` (nur LinuxRun-Bau), Proben, App-Speicher, Paketdienst v2, Terminal-Vordergrund |
| `ProjektZeh.Tests/` | 52 | +20.842/−253 | Hosttests dazu |
| `pkgs/` | 129 | +12.878 | Rezepte: ladybird, netsurf, classicube, doom, rechner, musl/libcxx (+dev), libzehos (+dev), openssl, libcurl, ca-certificates, toybox |
| `scripts/` | 67 | +10.288/−21 | 27 neue Gast- und Prüfskripte (`test-linux-*`, `test-ladybird-*`, `test-package2-*`, `test-*-native-guest.py`, …) |
| `experiments/` | 209 | +9.668/−26 | LinuxAbi-Vergleichsprogramme und Erwartungen, Ladybird-Probe |
| `docs/` | 61 | +5.779/−29 | `LINUX_ABI.md`, `COSMOS_SUPPORT.md`, `SMP_AUDIT.md`, Pläne |
| `deploy/` | 12 | +343/−32 | Cosmos-Pin, `native-builder/` (neu), `package-repo/updater.sh` |
| `global.json`, `.gitattributes` | 2 | +5/−1 | Cosmos-SDK-Version, `eol=lf` für `pkgs/**` und `deploy/native-builder/**` |

Geänderte gemeinsame Pfade (nicht nur neu angelegt), die auch der Standardbau ausführt:
`Kernel.cs`, `Graphics/Desktop.cs`, `Graphics/WindowManager.cs`, `Apps/Terminal/TerminalApp.cs`,
`Apps/ExternalApplication.cs`, `Storage/FileService.cs`, `Storage/AppSave/AppSaveStore.cs` (umbenannt aus
`Runtime/Wasm/WasmSaveStore.cs`), `Runtime/Wasm/WasmRuntime*.cs`, `Runtime/Wasm/WasmNetwork.cs` und
`Network/CosmosAppNetworkConnector.cs` (umbenannt aus `CosmosWasmNetwork.cs`), `Packages/PackageStore2.cs`,
`Shell/PackageShellCommands.cs`, `Scheduling/ClassRunQueues.cs`, `Scheduling/CosmosClassScheduler.cs`,
`Processes/AddressSpaceMap.cs`, `Runtime/BootOptions.cs`.

`ZehOSLinuxRun` ist standardmäßig aus (`ProjektZeh.csproj`: nur mit `-p:ZehOSLinuxRun=true` oder einer Probe).
Ohne diesen Schalter werden `CosmosLinuxRun.cs`, `CosmosLinuxRunProbe.cs`, Teile von `Kernel.cs` und
`CosmosKernelStackCanary.cs` (`#if ZEHOS_LINUX_RUN`) nicht übersetzt. Die plattformunabhängigen Klassen unter
`Processes/` werden dagegen immer gebaut und von den Hosttests geprüft.

## 3. Cosmos-Pin (Blocker 1)

Stand: Master-Pin `ca7eed5e3` = `3.0.97-zehos.6-smp.18`. Story-Pin `46aed0c2c` = `3.0.97-zehos.0.g46aed0c`
(Versuchsversion, `build-cosmos.sh` Zeile 39). `story/ladybird-cosmos` liegt 90 Commits (77 ohne Merges)
vor `cosmos` und bringt 18 neue Patchdateien mit:

`ahci-flush-timeout`, `apic-hhdm`, `fxsave`, `gc-freelist`, `gc-header-clear`, `mce-enable`, `sigreturn-iretq`,
`tcp-synsent-rst`, `tlb-shootdown`, `user-cr3`, `user-frame-reserve`, `user-gdt`, `user-leave-kick`,
`user-mode-probe`, `user-page-tables`, `user-return-work`, `user-stub`, `yield-now`.

Nach `docs/regeln/COSMOS_PATCHES.md` wird jeder Patch per Squash-PR genau ein Commit auf `cosmos`.
Die Story hat das in ihrem Zweig nicht getan (Merges von `cosmos-patch/*` in `story/ladybird-cosmos`).

**Entscheidung Peter/Lars (E1):**

- **(a) Regelkonform:** 18 Squash-PRs gegen `cosmos`, in der Reihenfolge der Abhängigkeiten
  (`user-gdt`, `user-page-tables`, `user-cr3`, `user-stub`, `user-frame-reserve`, `user-mode-probe`, `fxsave`,
  `sigreturn-iretq`, `tlb-shootdown`, `user-leave-kick`, `user-return-work`, `yield-now`, dann die
  unabhängigen). Viele `cosmos-patch/*`-Branches gibt es schon. Aufwand: etwa 18 Reviews. Der Endstand muss
  baumgleich mit `46aed0c2c` plus #833 sein (`git diff` leer), sonst neu prüfen.
- **(b) Ausnahme:** ein PR `story/ladybird-cosmos` → `cosmos` als Merge-Commit. Die 18 Patchdateien liegen schon
  im Baum. Schnell, aber gegen die Regel, und die einzelnen Patches lassen sich nicht mehr einzeln zurücknehmen.

Empfehlung: (a). Die Patches sind fertig und haben ihre Dateien schon. Mechanisch ist das Arbeit für den Engineer,
ein Review je Patch auf Baumgleichheit reicht.

Danach im ZehOS-Integrations-PR `deploy/cosmos/COMMIT` auf den neuen Kopf von `cosmos` setzen und `VERSION` sowie
`global.json` auf die nächste reguläre Nummer (Vorschlag `3.0.97-zehos.6-smp.19`; das Schema bestätigt Peter).
Der Kernel bleibt dabei unverändert, nur Pin und Paketversion ändern sich. Dafür einmal der volle Nachweis
(Abschnitt 5), weil der CI-Feed-Cache-Schlüssel wechselt und Cosmos neu gebaut wird.

## 4. CI (Blocker 2 und Lücke)

**Jobs heute** (`.github/workflows/ci.yml` auf `master`, Story ändert `.github/` nicht): `changes`, `tests`,
`lint`, `tests-windows`, `kernel`, `release-images`, `netsurf`, `rechner`, `guest`, `guest-extra` (ps2, nodisk),
`guest-recovery`, `ci-ok`. Pflichtprüfung ist nur `CI ok`.

**Laufzeit** (Wanduhr, beide mit warmem Cosmos-Feed-Cache):

| Lauf | Start → Ende | längster Job |
| --- | --- | --- |
| `master` Push e06b8724a (Run 47108355563) | 12:43:04 → 12:47:38, 4,6 min | Hosttests 3,4 min |
| Story-PR #839 (Run 47119276665) | 13:46:39 → 13:51:56, 5,3 min | Gast Desktop 1,8 min nach Kernel 3,1 min |

Die Story verlängert die CI also um etwa 0,7 min. Mit neuem Pin (E1) läuft einmal der Cosmos-Feedbau ohne Cache
in `kernel`, `release-images` und `guest-recovery`. Die Dauer wurde nicht gemessen. Grenze ist das Job-Timeout
von 25 min.

**Blocker 2: Lint rot.** shellcheck `--severity=warning` (Run 47119276665, Job „Docs, scripts and workflow lint“):

- `pkgs/classicube/build.sh:37` SC2046 und SC2010 (`$(ls *.c | grep -v …)`), seit `c599112b5` (N5-F).
- `pkgs/musl/build.sh:28`, `pkgs/musl-dev/build.sh:28`, `pkgs/libcxx/build.sh:28`, `pkgs/libcxx-dev/build.sh:28`
  SC2254 (`case "$datei" in $muster)`, Glob ist gewollt), seit `ed3d21e1c` (N3-D).

Behebung als eigenes kleines Paket auf `story`: in `classicube` ein Glob mit Ausschluss statt `ls | grep`,
in den vier Sysroot-Rezepten `# shellcheck disable=SC2254` mit Grund (Glob gewollt). Danach Paketbau
`musl`, `libcxx`, `classicube` einmal laufen lassen und Prüfsummen vergleichen.
Lokal geprüft (eab092564): `check-doc-links.py` ok, `check-tls-roots-age.py` ok (28 Tage),
die vier Teambot-Tests ok. shellcheck und actionlint sind auf MSI nicht installiert.

**Lücke: CI prüft keinen LinuxRun-Bau.** Der `kernel`-Job baut nur den Standard. Ein Fehler in
`CosmosLinuxRun.cs` (2.495 Zeilen) oder in einem `#if ZEHOS_LINUX_RUN`-Zweig fällt erst im Gastlauf von Hand auf.
Vorschlag (eigener PR, Workflow-Änderung, Freigabe Peter): im `kernel`-Job ein zweiter Bauschritt mit
`-p:ZehOSLinuxRun=true -p:ZehOSWasm=true` und `scripts/check-plug-binding.py` auf dem Log.
Erwartete Mehrdauer: etwa 1 bis 1,5 min (zweiter ILC-Lauf, nicht gemessen).
Gastläufe mit KVM gibt es auf GitHub-Runnern nicht. Die Linux- und Ladybird-Gastläufe bleiben Handläufe auf MSI
oder laufen auf dem selbstgehosteten Runner (nur nach Absprache, keine Messungen parallel).

## 5. Gast-Pflichtläufe vor dem Merge

Alle auf **demselben Kopf**: `story` nach Lint-Fix und neuem Pin, mit Kopf-Hash im Bericht. Schreibende Läufe nur
auf isolierten Image-Kopien. Volle Matrizen gehen an den Clerk (`agent-peter-clerk`), die Kernelfragen an den Senior.

| Bau | Lauf | Plattform | Skript |
| --- | --- | --- | --- |
| Standard | Desktop, Terminal, Fokus, Eingabe, Datenplatte | CI (TCG) und KVM smp1/smp4 | `test-desktop-guest.py` |
| Standard | SMP-Matrix | KVM und TCG je 1/4 CPUs | `scripts/guest-suites/e7e-matrix.json` |
| Standard | Wasm: Rechner, Doom, AOT-Paket, App-Speicher (Umbenennung `AppSaveStore`, alte Spielstände lesbar?) | KVM | `test-wasm-doom-desktop.py`, Rechner-Gasttest |
| Standard | DHCP, Paketkatalog v2, Upgrade live | KVM | `test-package2-guest.py`, `test-package2-upgrade-live-guest.py`, `test-rechner-upgrade-guest.py` |
| Standard | NetSurf nativ | KVM und TCG smp1 | `test-netsurf-native-guest.py` (gerade grün auf f6f2f5312, Clerk) |
| Recovery | Boot, Shell, F4 | CI und KVM | CI-Job `guest-recovery` |
| LinuxRun | Linux-ABI-Vergleich (alle Sätze) | KVM smp1/smp4, `linuxsmp` 0 und 1 | `test-linux-all.py` |
| LinuxRun | Fehlerisolation, OOM | KVM | `test-linux-faults.py`, `test-linux-oom-desktop.py` |
| LinuxRun | Ladybird: Fenster, Netz, Absturz/Neustart, Paket | KVM smp4, 2 GiB | `test-ladybird-window-guest.py`, `-net-`, `-crash-`, `-package-` |
| LinuxRun | ClassiCube, Doom nativ | KVM | `test-classicube-native-guest.py`, `test-doom-native-guest.py` |
| LinuxRun | W^X/JIT-Probe | KVM smp1/smp4 | `test-jit-probe-guest.py` |
| Standard | VMware: Boot, Bild, Eingabe, Netz | VMware (Windows) | von Hand, Peter oder Lars |

Abhängig von den Toren: #795 (N5-Z) und #806 (N6-Z) sind offen. Ob der Merge auf die Tore wartet, entscheidet
Peter (E2). Die Pflichtläufe oben prüfen nur, dass nichts zurückfällt. Sie ersetzen keine Torabnahme.

Geschätzte Dauer der Gastläufe auf MSI mit einem Gast zur Zeit: etwa 3 bis 4 Stunden. `test-linux-all.py`
und die Ladybird-Läufe machen den Großteil aus. Die Läufe werden in Stücken unter 40 Minuten mit `run-bg.sh`
ausgeführt.

## 6. Was Peter oder Lars prüfen und entscheiden

1. **E1 Cosmos-Pin:** Form (a) Squash-PRs oder (b) Ausnahme, und das Versionsschema (Abschnitt 3).
2. **E2 Zeitpunkt:** vor oder nach N5-Z (#795) und N6-Z (#806).
3. **E3 Merge-Art:** Merge-Commit (Empfehlung: erhält 767 Commits zum Bisekt, die ZehOS-Version steigt um eins,
   `docs/regeln/PRUEFEN.md` Abschnitt Version) oder Squash. Die Story enthält viele Merge-Commits von Paket-Branches.
   Ein Squash zerstört die Zuordnung zu den Issues.
4. **Lizenzen der neuen Pakete:** `pkgs/classicube` (`COPYING`, Texturen nach `CC-BY-SA-3.0.txt`,
   `TEXTURES.txt`), `pkgs/doom` (`COPYING`, GPL), `pkgs/ladybird` (BSD-2, `check-lgpl-relink.py` für die
   LGPL-Teile, ffmpeg-Patch `0008`), musl, libcxx, openssl, libcurl, ca-certificates, toybox. Werden die Pakete
   ausgeliefert, braucht es die Quell- und Lizenzangaben in den Paketen.
5. **Paketserver:** `deploy/package-repo/updater.sh` schaltet auf das v2-Katalogpaar um (`23f3d48ca`, `c4710c785`,
   N3-G). Der Live-Server ändert sich erst, wenn Peter ihn aktualisiert. Vorher prüfen, ob alte Clients (v1) weiter
   bedient werden.
6. **Standardbau:** Was sieht ein Nutzer ohne `ZehOSLinuxRun`? Neue Shell-Befehle (`pkg native`, Paketdienst v2),
   Terminal-Vordergrund, App-Speicher-Pfad. Handbuch und README sind im Story-Diff kaum angepasst (nur `docs/handbuch/APPS.md` +2 Zeilen,
   README unverändert). Das muss im Integrations-PR nachgezogen werden.
7. **VMware und echte Hardware:** nicht durch QEMU belegt, offen.
8. **CI-Erweiterung** LinuxRun-Bau (Abschnitt 4): ja oder nein.

## 7. Reihenfolge

1. Lint-Fix auf `story` (Engineer, Review).
2. E1 entscheiden, dann die Cosmos-PRs gegen `cosmos` (Engineer, Review je Patch, Freigabe je Merge nach Regel).
3. Pin-Commit auf `story` (`COMMIT`, `VERSION`, `global.json`), nativer Bau Standard, Recovery und LinuxRun mit
   `-warnaserror`, Hosttests.
4. `master` erneut in `story` mergen, falls nötig. Kopf festhalten.
5. Gast-Pflichtläufe (Abschnitt 5) auf diesem Kopf, Ergebnisse in diese Datei.
6. Doku nachziehen (README, `docs/handbuch/`, ROADMAP-Etappe).
7. PR `story/ladybird` → `master` mit Matrix und offenen Punkten. Unabhängiges Review. Merge nur mit Freigabe von
   Peter oder Lars.

## 8. Lokal geprüft (Senior2, MSI, 3. Dezember 2026, `eab092564`)

- Hosttests `dotnet test … --configuration Release -warnaserror`: 2.533/2.533 bestanden, 52 s.
- Nativer Bau Standard (`dotnet build ProjektZeh/ProjektZeh.csproj -c Release -warnaserror`, Cosmos-Werkzeuge
  `3.0.97-zehos.0.g46aed0c`): 0 Warnungen, 0 Fehler.
- Nativer Bau LinuxRun (`-p:ZehOSLinuxRun=true -p:ZehOSWasm=true`): 0 Warnungen, 0 Fehler.
- `check-doc-links.py`, `check-tls-roots-age.py`, Teambot-Tests: ok. shellcheck und actionlint: nicht lokal (nicht installiert), CI-Befund siehe Abschnitt 4.
- Nicht geprüft: Recovery-Bau, Gastläufe (Abschnitt 5), VMware, Windows. Kein Merge, kein PR.
