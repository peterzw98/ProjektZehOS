# Ladybird N7-A: JIT von LibJS im Gast

Teil der [N7-Übersicht](2026-12-02-ladybird-n7-plan.md). Issue-Titel: **Ladybird N7-A: JIT von LibJS im Gast**. Stand 2. Dezember 2026, Basis `story/ladybird` `c3713d58`.

**Ziel:** Ein Ladybird-Bau mit `ENABLE_JS_JIT=ON` führt JavaScript im Gast mit dem optimierenden JIT von LibJS aus. W^X bleibt im Kernel erhalten. Der Nutzen ist gemessen, und die Sicherheitsgrenzen sind beschrieben.

## Befunde und Annahmen

Gelesen wurden der ZehOS-Stand `c3713d58`, Cosmos auf `story/ladybird-cosmos` (`46aed0c2`) und der Ladybird-Quelltext des N6-Paketbaus in WSL (`/var/tmp/zehos-n6-paket.*/source`). Laut N6-Plan ist das Stand `6fba5b78`. Der Baum hat kein `.git`, deshalb ist der Commit dort nicht nachprüfbar. Gelesen wurde nur, gebaut und ausgeführt wurde nichts.

### Belegt

| Nr | Befund | Beleg |
| --- | --- | --- |
| B1 | Der Kernel lehnt `PROT_WRITE\|PROT_EXEC` in einer Abbildung ab: `mmap` und `mprotect` liefern `-ENOMEM`. Der ELF-Lader lehnt W+X-Segmente ab. | `ProjektZeh/Processes/LinuxUserProcess.cs:1823-1828` (`TryAccess`), `docs/LINUX_ABI.md:101`, `ProjektZeh/Processes/ElfLoader.cs:410,467` |
| B2 | Auch Cosmos lehnt W+X ab, beim Abbilden und beim Schutzwechsel. | `src/Cosmos.Kernel.Core/Memory/UserPageTable.cs:229-231` (`TryMap`), `:267-271` (`TryProtectRange`) auf `story/ladybird-cosmos` |
| B3 | Ein Wechsel RW → RX → RW per `mprotect` ist heute möglich (`MapAccess.ReadExecute`). Jeder Schutzwechsel läuft über `TryProtectRange` mit einem TLB-Abschuss auf allen CPUs, auch wenn ein Recht dazukommt. | `LinuxUserProcess.cs:1356-1445`, `CosmosLinuxRun.cs:2429-2430`, `UserPageTable.cs:267-305` |
| B4 | Eine `memfd`, die zweimal mit `MAP_SHARED` abgebildet wird (einmal RW, einmal RX), ist erlaubt. W^X gilt je Abbildung, nicht je Frame. | [Risk-1, Punkt 4](../specs/2026-11-27-ladybird-risk-1-speicher.md), `LinuxUserProcessShared.cs:52-81` |
| B5 | Ein unechter Ausführfehler (eine andere CPU sieht noch den alten NX-Eintrag) endet heute als SIGSEGV. Nur Schreibfehler werden wiederholt. Weil jeder Schutzwechsel abschießt (B3), entsteht dieser Fall nach der Rückkehr von `mprotect` nicht. | `LinuxUserProcess.cs:1120-1133` (`IsStaleWriteFault`), [N4-SMP-Entwurf](../specs/2026-11-28-ladybird-n4-smp-entwurf.md) |
| B6 | Der LibJS-JIT schreibt Code unter Linux x86-64 in anonyme Blöcke, die mit `PROT_READ\|PROT_EXEC` abgebildet sind. Für jeden Schreibvorgang setzt er die betroffenen Seiten mit `mprotect` auf RW, kopiert und setzt sie zurück auf RX. Danach folgt `__clear_cache`, auf x86-64 ohne Wirkung. Speicher ist nie zugleich schreib- und ausführbar. | `Libraries/LibJS/Rust/src/jit/executable_memory.rs:7-17,176-192,290-315` |
| B7 | Gibt es Schutzschlüssel, nimmt der JIT einen anderen Weg: `pkey_alloc` in `.init_array`, aber nur, wenn `/proc/self/task` genau einen Eintrag hat. Danach folgt `pkey_mprotect(RWX)`, und die Schreibrechte wechseln je Thread. Scheitert `pkey_alloc` oder lässt sich `/proc/self/task` nicht lesen, nimmt er den `mprotect`-Weg aus B6. | `executable_memory.rs:52-113,194-205,252-259` |
| B8 | Code-Patches, zum Beispiel beim Invalidieren, laufen über denselben Schreibweg (`patch` → `write_codes_in_chunk`), also mit zwei `mprotect` je Patch. | `executable_memory.rs:487-507` |
| B9 | Der JIT ist in einem JIT-Bau standardmäßig an. Zur Laufzeit lässt er sich mit `LIBJS_JIT=off` abschalten. `sync` übersetzt im Hauptthread an festen Stellen. Der Browser reicht `LIBJS_*` an alle WebContent-Prozesse weiter. | `Libraries/LibJS/JIT/ARCHITECTURE.md` Abschnitt 13, `JIT/Rust/src/options.rs:159-195,379-395` |
| B10 | Übersetzt wird in Threads: Ohne `compile-threads` entsteht ein Thread je Kern minus 1, mindestens 1 und höchstens 8. | `options.rs:376,436-444` |
| B11 | Ohne JIT wird nur die einfache Variante des Interpreters gebaut. Ein JIT-Bau enthält dazu die profilierende Variante, die Rückmeldungen sammelt. `LIBJS_JIT=off` in einem JIT-Bau ist deshalb nicht gleich dem OFF-Bau. | `ARCHITECTURE.md` Abschnitt 13.1 |
| B12 | Der ZehOS-Kernel kennt `pkey_alloc` (330), `pkey_mprotect` (329) und `membarrier` (324) nicht: Diese Aufrufe liefern `-ENOSYS`. In `LinuxProcFiles.cs` gibt es kein `/proc/<pid>/task`. | `ProjektZeh/Processes/Syscalls/LinuxSyscalls.cs:102-103` (Rückfall `-ENOSYS`), kein Treffer für 324/329/330 oder `task`; `membarrier` `-ENOSYS` auch in [V31](2026-11-27-ladybird-v31-strace.md) |
| B13 | `EFER.NXE` ist gesetzt. Benutzerseiten ohne Ausführrecht tragen NX, die Kernelhälfte hat kein U-Bit. | `docs/COSMOS_SUPPORT.md:306`, [Risk-1](../specs/2026-11-27-ladybird-risk-1-speicher.md) |

**Folgerung aus B1 bis B12:** Der mprotect-Weg des LibJS-JIT (B6) braucht nur, was ZehOS heute schon hat. Der pkey-Weg (B7) bleibt aus zwei Gründen aus, die beide schon gelten: `pkey_alloc` liefert `-ENOSYS`, und `/proc/self/task` fehlt. Eine W^X-Ausnahme im Kernel ist **nicht** nötig. Vermutlich ist kein Kernelpatch nötig. Ob das stimmt, zeigt erst N7-A1.

### Nicht geprüft (Annahmen)

| Nr | Annahme | Geprüft in |
| --- | --- | --- |
| A1 | Der JIT ruft außer den Aufrufen aus B6 keine weiteren auf, die ZehOS nicht hat (etwa `membarrier`, `madvise`-Varianten, Signale für Schutzseiten). Gelesen wurde nur `executable_memory.rs`, nicht der ganze JIT-Teil (`JIT/Rust`, `Rust/src/jit`). | N7-A0 (Linux-`strace`) |
| A2 | Der JIT baut mit musl, dem sysroot und den N6-Patches. Der Bau ist bisher nur mit `ENABLE_JS_JIT=OFF` belegt. | N7-A3 |
| A3 | Die Kosten je Schreibvorgang sind tragbar: zwei `mprotect` mit je einem Abschuss auf allen CPUs, die die Tabelle geladen haben (B3, B8). Gemessen ist nur der Abschuss selbst (`cosmos-patch/tlb-shootdown-stats`), nicht dieser Takt. | N7-A1, N7-A4 |
| A4 | Der JIT bringt im Gast einen messbaren Gewinn. Unter TCG übersetzt QEMU den JIT-Code ein zweites Mal; der Gewinn kann dort klein sein oder ins Minus gehen. | N7-A4 |
| A5 | Ein Fehler im JIT-Code (falscher Sprung, NX-Fehler) endet als SIGSEGV nur des eigenen Prozesses. Für Ring-3-Fehler ist das belegt (Tor N2-Z), für Ausführfehler auf frisch umgeschalteten Seiten unter smp4 nicht. | N7-A1 |
| A6 | Ohne `/proc/self/task` (B12) bleibt der pkey-Weg auch dann aus, wenn ZehOS später `pkey_alloc` anbietet. Ein späteres `/proc/<pid>/task` schaltet ihn nicht stillschweigend frei, solange `pkey_alloc` `-ENOSYS` liefert. | N7-A0, festgehalten in N7-A5 |

## Arbeitspakete

| ID | Inhalt | Rolle | Opus | Branch | Braucht |
| --- | --- | --- | --- | --- | --- |
| N7-A0 | Befundbericht: Aufrufliste des JIT unter Linux, Lesestudie der übrigen JIT-Dateien | scientist + PC-Bau | nein | `task/lb-n7-a0-befund` | — |
| N7-A1 | Gastprobe für ausführbaren Benutzerspeicher | senior | **ja** | `task/lb-n7-a1-probe` | — |
| N7-A2 | Lücken schließen, die A0/A1 zeigen (nur diese) | senior | **ja** | `task/lb-n7-a2-kernel` | Tor A0-Z |
| N7-A3 | Ladybird-Bau mit `ENABLE_JS_JIT=ON` im Testrepo | senior25 (PC) | nein | `task/lb-n7-a3-bau` | Tor A0-Z, freier Bauplatz |
| N7-A4 | Messung mit und ohne JIT | engineer, Läufe: Clerk | nein | `task/lb-n7-a4-messung` | A3, N6-C, N6-H1 |
| N7-A5 | Sicherheitsbericht und Abnahme | senior | **ja** (Prüfung) | `task/lb-n7-a5-sicherheit` | A1 bis A4 |

### N7-A0 Befundbericht

- **Inhalt:**
  - Auf dem PC unter Linux `js` aus `6fba5b78` mit `ENABLE_JS_JIT=ON` bauen, mit glibc wie L1 und danach mit musl wie N1-D. Das Rezept ist `experiments/Ladybird.Probe/musl/build.sh` mit geändertem Schalter, ohne neue Patches.
  - `strace -f -e trace=memory,process,signal,pkey_alloc,pkey_mprotect,membarrier,rseq` auf `sort.js` und einer Schleifenprobe `jit-loop.js` (neu, 2·10⁷ Additionen). Jeweils mit `LIBJS_JIT=on`, `LIBJS_JIT=sync` und `LIBJS_JIT=off`.
  - Zählen: `mprotect` je Sekunde, Größe der Codeblöcke, Zahl der Übersetzungsthreads.
  - Lesestudie `Libraries/LibJS/JIT/Rust/src` und `Libraries/LibJS/Rust/src/jit`: Signale, Schutzseiten, `/proc`-Zugriffe, Zeitgeber.
- **Ausgabe:** `docs/superpowers/specs/2026-12-xx-ladybird-n7a-jit-befund.md`. Darin eine Tabelle „Aufruf | Anzahl | ZehOS heute | Lücke“. A1 und A6 gelten danach als belegt oder widerlegt.
- **Fertig:** Bericht mit Kopf, Umgebung und `strace`-Auszügen. Die Bauordner sind gelöscht.

**Tor N7-A0-Z (Lead, Info an Peter):** Welche Lücken gibt es? Kommt der JIT mit dem mprotect-Weg aus, entfällt N7-A2 oder schrumpft auf einzelne Aufrufe. Braucht er W+X in einer Abbildung, stoppt der Block, bis Peter entschieden hat ([offene Frage 1](2026-12-02-ladybird-n7-plan.md#offene-fragen-an-peter)).

### N7-A1 Gastprobe ausführbarer Speicher (Opus)

- **Dateien:** `scripts/jit-probe.c` (statisch gegen musl, wie `scripts/zehos-window-probe.c`), `scripts/test-jit-probe-guest.py`, `docs/LINUX_ABI.md` (Abschnitt W^X).
- **Fälle der Probe**, jeder mit eigener Zeile `JITPROBE <fall> ok|FAIL <grund>`:
  1. `rx-flip`: `mmap(RX)`, `mprotect(RW)`, `mov eax, imm32; ret` schreiben, `mprotect(RX)`, aufrufen. Der Rückgabewert muss stimmen.
  2. `repatch`: 10⁴-mal denselben Code mit neuem `imm32` patchen und aufrufen. Gemessen werden Zeit je Paar `mprotect` und Fehlerzahl 0.
  3. `cross-cpu`: Thread A (an CPU 1 per `sched_setaffinity`, sonst ohne Bindung) ruft den Code in einer Schleife auf. Thread B patcht ihn auf CPU 2 unter einem Mutex, den A vor jedem Aufruf nimmt. Wie im LibJS-JIT läuft kein Code, solange geschrieben wird (B6). Ziel: 10⁴ Runden ohne SIGSEGV.
  4. `wx-refused`: `mmap(RWX)` und `mprotect(RWX)` liefern `-ENOMEM` (Regression zu B1).
  5. `nx-fault`: Sprung in eine RW-Seite endet als SIGSEGV mit `si_code=SEGV_ACCERR`. Der Kindprozess stirbt, die Probe meldet das.
  6. `memfd-dual`: Eine `memfd` wird RW und RX abgebildet. Schreiben über die eine Sicht ist über die andere ausführbar (B4).
  7. `pkey`: `pkey_alloc(0, 0)` liefert `-ENOSYS`.
- **Fertig:** KVM smp1 und smp4 je 10/10, TCG 1 CPU und 4 CPUs je 3/3. Bei smp4 steht die Zeit je `mprotect`-Paar im Bericht. Hosttests ändern sich nur, wenn A2 nötig wird.

### N7-A2 Lücken schließen (Opus, bedingt)

Nur die Punkte, die A0 und A1 belegen. Mögliche Lücken mit festen Schnittstellen:

| Lücke | Schnittstelle | Ort |
| --- | --- | --- |
| `membarrier` gebraucht | `membarrier(MEMBARRIER_CMD_QUERY)` liefert die unterstützten Befehle. `REGISTER_PRIVATE_EXPEDITED[_SYNC_CORE]` liefert 0. `PRIVATE_EXPEDITED[_SYNC_CORE]` ist ein IPI an alle CPUs des Prozesses über den vorhandenen Abschussweg; sonst `-EINVAL` wie Linux. | `LinuxSyscalls.cs` (`DispatchMore`), Cosmos nur falls kein IPI ohne Abschuss nutzbar ist: Patch `membarrier-ipi` auf `story/ladybird-cosmos` nach `docs/regeln/COSMOS_PATCHES.md` |
| unechte Ausführfehler ohne Abschuss (nur falls A3/A4 zeigen, dass der Abschuss beim Hinzufügen von X zu teuer ist) | `IUserPagesQuery.MapsTo(ulong page, ulong frame, bool write, bool execute)`, im Seitenfehler `IsStaleFetchFault(ulong page, ulong error)` analog zu `IsStaleWriteFault`. Cosmos-Patch `exec-query`: `UserPageTable.TryTranslate(ulong user, bool write, bool execute, out ulong physical)` | `LinuxUserProcess.cs`, `CosmosLinuxRun.cs`, Cosmos |
| `pkey_*` | **nicht** einbauen. Bleibt `-ENOSYS` (A6, N7-A5) | — |

- **Fertig:** Hosttests für jeden neuen Aufruf, einschließlich Fehlerfällen. Cosmos-Testkern smp4 wie im N4-SMP-Entwurf, falls Cosmos berührt wird. N7-A1 läuft erneut grün.

### N7-A3 Bau mit JIT

- **Inhalt:**
  - Neuer Rezeptschalter `ZEHOS_JS_JIT=1` in `pkgs/ladybird/build.sh`, Standard `0`. Bei 1 baut CMake mit `-DENABLE_JS_JIT=ON`. Der Paketname bleibt gleich, die Version bekommt den Zusatz `+jit`. Das Paket landet nur im lokalen Testrepo (`scripts/build-ladybird-test-repo.py --jit`).
  - Kein Laufzeitpatch nötig: `LIBJS_JIT=off` schaltet ab (B9).
  - Bauzeit, Spitzenspeicher, Paketgrößen und Patchzahl vorher und nachher stehen im Bericht. Die zusätzlichen Rust-Crates des JIT laufen über `cargo vendor` wie in N6-A, ihre Lizenzen kommen in den Lizenzbestand.
- **Fertig:** Zwei Bauten sind bytegleich oder die Abweichungen sind erklärt. `js` und `Hub` starten im Gast. `LIBJS_JIT=help` gibt im Gast `In effect: LIBJS_JIT=on,…` aus.

### N7-A4 Messung

- **Proben:** `sort.js` aus N6-C (Ausgabe gegen Linux), `jit-loop.js` aus A0, `js.html` im Fenster (Zeit bis zum ersten Bild).
- **Varianten:**
  - V0: OFF-Bau,
  - V1: JIT-Bau mit `LIBJS_JIT=off`,
  - V2: JIT-Bau mit JIT,
  - V3: JIT-Bau mit `LIBJS_JIT=sync`.
  - Der Unterschied zwischen V0 und V1 kommt aus B11 und wird getrennt ausgewiesen.
- **Umgebungen:** KVM smp1, KVM smp4, TCG 1 CPU. Linux-Referenz auf demselben Rechner. Je Fall 10 Läufe (KVM) und 3 Läufe (TCG), angegeben werden Median, Minimum und Maximum.
- **Zahlen:**
  - Laufzeit,
  - Faktor V2/V0,
  - PSS aus `smaps_rollup` (N6-H1),
  - Zahl der `mprotect` und Abschüsse je Lauf (Zähler aus `tlb-shootdown-stats`, falls in der Story, sonst Kernelzähler im Testbau),
  - Threads je Prozess (B10).
- **Fertig:** Gleiche Ausgabe wie Linux in jedem Lauf. Bericht mit Tabelle je Umgebung. Fällt V2 unter TCG langsamer aus als V0, steht das als Befund im Bericht. In dem Fall gilt die Empfehlung „JIT unter TCG aus“; das Paket kann `LIBJS_JIT=off` setzen, wenn der Kernel TCG meldet.

### N7-A5 Sicherheitsgrenzen und Abnahme (Opus, Prüfung)

- **Bericht** `docs/superpowers/specs/2026-12-xx-ladybird-n7a-sicherheit.md` mit folgenden Festlegungen:
  - W^X bleibt Kernelregel (B1, B2). Der JIT nutzt nur den Wechsel je Abbildung. Die Doppelabbildung über `memfd` (B4) bleibt möglich, Peter entscheidet über sie ([offene Frage 1](2026-12-02-ladybird-n7-plan.md#offene-fragen-an-peter)).
  - Schutzschlüssel kommen nicht. Begründung: Der pkey-Weg bildet die Seiten RWX ab und schützt nur per Thread-Register. Das widerspricht B2.
  - Angriffsfläche: Fremdes JavaScript erzeugt Maschinencode im Ring 3 eines WebContent-Prozesses. Die Grenze bleiben Ring 3, NX und der Prozess. `--disable-sandbox` gilt weiter (N6, offener Punkt 2). Ohne Sandbox reicht ein JIT-Fehler bis zu allen Rechten dieses Prozesses. Mit JIT steigt das Risiko gegenüber dem Interpreter.
  - Die bekannten Grenzen aus dem [Entwurf native Pakete, Abschnitt Sicherheit](../specs/2026-11-24-native-pakete-design.md) bleiben: gemeinsame Seitentabellen (Meltdown), kein ASLR und kein seccomp. Das fehlende ASLR wiegt mit JIT schwerer.
  - Schalter: Das Paket startet mit JIT. `LIBJS_JIT=off` in der Paketumgebung schaltet ab. Als Vorgabe bis zur Entscheidung schlägt der Plan **aus** vor.
- **Abnahme:** Unabhängiges Review ohne P1/P2. N7-A1 und `sort.js` mit JIT laufen in KVM 10/10 bei smp1 und smp4, in TCG 3/3.
- **Peter entscheidet** über die Vorgabe des JIT im Paket.
