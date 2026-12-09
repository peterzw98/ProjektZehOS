# N1 Bericht: C#-Laufzeit (NativeAOT, musl) auf der ZehOS-ABI

Stand: 2026-12-09, Experiment-Branch `experiment/n1-csharp-laufzeit` (Probe `experiments/Csharp.AotProbe/`), Kernel `origin/master` @ `0e18a3c9f`
(Bau `cosmos build`, `ZehOSLinuxRun=true`, Werkzeuge 3.0.97-zehos.6-smp.24). Gastlauf unter QEMU/KVM. **Abbruchkriterium 1 hat gegriffen:**
`hello` startet im Gast nicht; weitere Stufen wurden im Gast nicht gefahren.

## 1. Baubefehle und Annahmen

- Podman statt Docker (Docker-Socket ohne Recht): `podman run --rm -v "$PWD":/src:Z -w /src/experiments/Csharp.AotProbe mcr.microsoft.com/dotnet/sdk:10.0-alpine sh -c 'apk add --no-cache clang build-base zlib-dev zlib-static >/dev/null && dotnet publish -c Release -o /src/experiments/Csharp.AotProbe/out'`
- Abbild vorhanden, SDK 10.0.405. Pakete `clang build-base zlib-dev zlib-static` genügen. Die Probe braucht `using System; System.IO; System.Threading;` (kein `ImplicitUsings`).
- `StaticExecutable=true` ergibt `static-pie linked` (`file`). Es gibt kein `PT_INTERP`; `PT_TLS` vorhanden.
- Nicht geprüft: NativeAOT von Windows aus. Die ISO muss mit `cosmos build` gebaut werden; `dotnet build` allein aktualisiert `output-x64/ProjektZeh.iso` nicht.
  PATH muss die Werkzeuge der Version aus `deploy/cosmos/VERSION` enthalten.

## 2. Größen

| Variante | Bytes |
| --- | --- |
| Standard (invariant, statisch, Speed) | 1 589 360 |
| ohne `InvariantGlobalization` (ICU nur bei Bedarf geladen) | 1 704 560 |
| `OptimizationPreference=Size` | 1 540 144 |
| ohne `StaticExecutable` (dynamisch gegen musl, `PT_INTERP` musl) | 1 507 104 |

## 3. Linux-Gegenprobe (Host, Debian, statisches Programm)

Alle sieben Stufen außer `idle` meldeten `OK`, Exit 0 (`gc`: gen0=340 gen2=20; `threads`: sum=8000000; `timer`: ms=1500; `env`: 12 CPUs, Version 10.0.16).
`strace -f` (in Alpine-Container, ptrace erlaubt) für `hello`/`gc`/`threads`/`idle`:

| Aufruf | Beobachtung | Stand in ZehOS (Probe im Gast, C-Programm) |
| --- | --- | --- |
| `membarrier` (QUERY, REGISTER_PRIVATE_EXPEDITED, danach je GC ein Aufruf) | 342 Aufrufe bei `gc`, 52 bei `threads` | **fehlt** `-ENOSYS` |
| `mlock` auf Hilfsseite | im Linux-Lauf nicht sichtbar (membarrier gelingt); die Laufzeit nutzt es nur im Ausweichpfad | **fehlt** `-ENOSYS` |
| `get_mempolicy(NULL,NULL,0,NULL,0)` | beim Start | **fehlt** `-ENOSYS` |
| `mmap` 33 GB `PROT_NONE` + `madvise(DONTDUMP)` | GC-Region | vorhanden (auch 17 TiB `NORESERVE` ok) |
| `mprotect`, `munmap`, `madvise`, `mremap` (33 Fehlschläge ENOMEM wie ABI) | GC, Stackmessung | vorhanden bzw. wie Linux |
| `clone` (Thread), `tkill`+`rt_sigreturn` (400 bei `threads`, Suspension), `futex`, `gettid`, `set_tid_address`, `sigaltstack`, `prctl(PR_SET_NAME)` | | vorhanden |
| `sysinfo`, `sched_getaffinity` (1 CPU), `prlimit64`, `statfs("/sys/fs/cgroup")`, `pipe2`, `getdents64`, `lseek` | | vorhanden |
| geöffnete Dateien | `/sys/devices/system/cpu/possible`, `/sys/devices/system/cpu/cpu0/cache/index0-3/{size,level}`, `/sys/devices/system/node` (Verzeichnis), `/proc/self/mountinfo`, `/proc/self/cgroup`, `/sys/fs/cgroup/{cpu.max,memory.max}`, `/proc/meminfo` | im Gast nur `/proc/meminfo`; die übrigen `-ENOENT` (die Laufzeit toleriert Fehlen, soweit aus dem Linux-Lauf erkennbar) |

## 4. Beobachtungstabelle (Gast, KVM)

| Stufe | smp | Läufe | bestanden | Symptom | vermutete Ursache |
| --- | --- | --- | --- | --- | --- |
| hello | 1 | 3 | 0 | keine Ausgabe, `LINUXRUN END exit 255`, kein FAULT | Abbruch vor `Main` (Exit 255 kommt nicht von `Main`, das liefert nur 0/1); Spur in Abschnitt 4a: `mlock` -ENOSYS |
| hello | 4 | 2 | 0 | wie oben | wie oben |
| gc, threads, timer, file, throw, env | 1/4 | 0 | – | nicht gefahren (Abbruchkriterium 1) | – |
| Gegenprobe: musl-C `hello` als `static-pie` und `static` | 1 | je 1 | 1 | `HELLOC OK` | Lader und static-pie sind in Ordnung |

Eingrenzung: `static` gegen `dynamisch` zu tauschen ist nicht möglich (dynamisch braucht `ld-musl` in der Prozesswurzel; nicht versucht). Eine C-Sonde im Gast
(`membarrier`, `mlock`, 33-GiB-Reservierung, Thread, `sysinfo`, `get_mempolicy`) zeigt als einzige Fehlschläge `membarrier`, `mlock`, `get_mempolicy` und fehlende `/sys`-Dateien.
**Vermutung (durch die Syscall-Spur in 4a bestätigt, soweit es die Aufrufe betrifft):** Die NativeAOT-Laufzeit initialisiert `FlushProcessWriteBuffers`; ohne `membarrier`
fällt sie auf eine `mprotect`-Hilfsseite zurück, die sie mit `mlock` festnagelt. `mlock` liefert `-ENOSYS`, danach folgt `exit_group(-1)` (255) ohne Ausgabe, also Abbruch vor `Main`.
Die Quelle der Laufzeit wurde dafür nicht gelesen; die Vermutung ist zu prüfen (`mlock` als No-op-Erfolg im Gast probieren).

## 4a. Syscall-Spur im Gast (nachgetragen, 2026-12-09)

Im Kernel gibt es keine Trace-Option mehr (`task/lb-syscall-trace` gelöscht). Für die Diagnose wurde lokal, **nicht committet**, eine Zeile hinter
`LinuxSyscalls.Dispatch` in `CosmosLinuxRun.cs` ergänzt (Serial `SYSTRACE <nr> <a0> <a1> <a2> = <ergebnis>`, ohne `write` auf fd 1/2); Probe-Bau
(`ZehOSLinuxRunProbe`), `hello`, smp 1, KVM. Gleiche Binärdatei wie in Abschnitt 4 (static-pie, 1 589 360 Bytes). Der Lauf endete wie zuvor mit `exit 255`.
Vollständige Spur, 21 Aufrufe (Rest davor nur Kernelmeldungen):

```
9 mmap(0,0x200,RW)=ok  158 arch_prctl SET_FS  218 set_tid_address  13 rt_sigaction x5  204 sched_getaffinity=8
2 open(...)=-ENOENT  204  12 brk x2  9 mmap x2
324 membarrier(0,0,0)            = -38 (ENOSYS)
9 mmap(0,0x1000,RW)              = Adresse
149 mlock(Adresse,0x1000)        = -38 (ENOSYS)
11 munmap(Adresse,0x1000)        = 0
231 exit_group(-1)               -> LINUXRUN END exit 255
```

**Ergebnis:** Der Lauf endet nach `membarrier` = -ENOSYS, `mlock` = -ENOSYS und einem `munmap` der Hilfsseite sofort mit `exit_group(-1)` (255), ohne weiteren Aufruf
und ohne `write`. Kein `get_mempolicy`, kein `clone`, keine Ausgabe. Damit ist **`mlock` -ENOSYS (nach `membarrier` -ENOSYS)** der Auslöser, nicht `get_mempolicy`.
Das ist der bekannte Weg der NativeAOT-Laufzeit für `FlushProcessWriteBuffers` (Hilfsseite per `mlock` festnageln; scheitert das, Abbruch beim Start); die Laufzeitquelle
wurde nicht gelesen, die Zuordnung der Zeilen zu dieser Funktion folgt aus der Reihenfolge der Aufrufe. **Nicht bestätigt:** ob mit `mlock` = 0 `hello` bis zum Ende läuft
(das wäre eine Kernelmaßnahme, nicht Teil der Diagnose); danach können weitere Hürden folgen (GC-Suspension, Threads). Die Spur wurde nur für smp 1 und einen Lauf erhoben.

## 5. Messwerte

Startzeit, Threads und Speicher im Leerlauf: nicht gemessen (`hello` läuft nicht). Linux-Referenz: ein Prozess mit 2 Threads beim Start (Hauptthread + `.NET Finalizer`), danach je GC-Hilfsthreads; zwei `clone` bei `hello`/`idle`.

## 6. Fehlt in der ABI

| Punkt | Schweregrad |
| --- | --- |
| `mlock` (Ausweichpfad von `membarrier`) | letzter Aufruf vor `exit_group(-1)` (Spur 4a); als Ursache belegt durch die Spur, nicht durch eine Gegenprobe mit `mlock`=0 |
| `membarrier` | vermutlich Ausweichpfad; mit Mehrkernen TLB-Shootdown nötig (nicht geprüft) |
| `get_mempolicy` | vermutlich harmlos (Rückgabe ignoriert), nicht geprüft |
| `/proc/self/mountinfo`, `/proc/self/cgroup`, `/sys/fs/cgroup/*`, `/sys/devices/system/cpu/*`, `/sys/devices/system/node` | nur weniger genau (Limits, Cache-Größen); `-ENOENT` wird laut Linux-Spur toleriert |
| nicht geprüft: Verhalten der GC-Suspension (`tkill` + Signalhandler), `sigaltstack` unter Last | – |

## 7. Empfehlung zu Tor G0

Trägt noch nicht: `hello` scheitert vor der ersten Ausgabe, an `mlock` (Spur 4a). Nächster Versuch (Kernelarbeit, nicht Teil von N1): `mlock`/`munlock` als Erfolg ohne Wirkung,
`get_mempolicy` und `membarrier` je Entscheidung, dann N1 ab Stufe `hello` wiederholen. Die Entscheidung über Tor G0 trifft Peter.

Nicht geprüft: VMware (Schritt 7), alle Gaststufen außer `hello`, Messungen (Schritt 6), 100-mal-`hello`.

## 8. Folgeversuch: mlock und membarrier als No-Op (2026-12-09)

Experiment-Branch `experiment/n1-mlock-stub` @ `51ac75e61` (von `origin/master` @ `0e18a3c9f`, **nie mergen**). Zwei Aenderungen im Kernel: (1) `mlock`/`munlock`/`mlock2`
(149/150/325) liefern 0, `membarrier` (324) liefert fuer jedes Kommando 0 (QUERY=0, also keine Kommandos unterstuetzt; die Laufzeit nimmt dann den mlock-Pfad).
(2) Nur Probe-Bau: `CosmosLinuxRunProbe.cs` uebergibt `[name, name]` statt `[name, "a1", "b 2"]`; dieselbe Binaerdatei (1 589 360 Bytes) liegt im Buendel unter den Stufennamen
`hello gc threads timer file throw env`, die Stufe ist der Programmname. Bau: `cosmos build --arch x64 --config Release` in `ProjektZeh/` mit Umgebung
`ZehOSLinuxRun/ZehOSLinuxRunProbe=true`, `ZehOSLinuxRunBundle=<buendel>`; **`obj/` und `output-x64/` vorher loeschen**, sonst bleibt das alte Buendel im ISO (`.incbin` wird bei gleichem Pfad nicht neu gebaut).
Lauf: `scripts/test-linux-run.py run`, KVM, je smp 1 und 4, 3 Laeufe.

| Stufe | smp1 (3 Laeufe) | smp4 (3 Laeufe) | Beobachtung |
| --- | --- | --- | --- |
| hello | 3/3 OK | 3/3 OK | `AOTPROBE hello OK`, 0,1 bis 0,4 s |
| gc | 3/3 OK | 3/3 OK | gen0=341 gen2=20 (wie Linux 340/20) |
| threads | 3/3 OK | 3/3 OK | sum=8000000, 9 bis 11 TLB-Abschuesse bei smp4 |
| timer | 3/3 OK | 3/3 OK | ms=1525 bis 1558 |
| throw | 3/3 OK | 3/3 OK | finally=3 |
| env | 3/3 OK | 3/3 OK | ProcessorCount 1 (smp1) bzw. 3 (smp4), Version 10.0.16 |
| file | 0/3 | 0/3 | `Exception: ProcessPath null` (`Environment.ProcessPath`) |

**Ergebnis:** Mit `mlock`=0 und `membarrier`=0 kommt `hello` durch; es bricht **kein weiterer Syscall**. GC, 8 Threads mit je GC-Suspension (tkill, Signal), Timer, Ausnahmen laufen auf
1 und 4 CPUs. Kriterium 1 besteht damit (fuer die Stufen hello bis env, ausser `file`). Der Syscall-Rest fuer diese Stufen ist `mlock`-Familie plus `membarrier`.
`file` scheitert nicht an einem Syscall, sondern an `ProcessPath` = null; vermutlich fehlt dem Probe-Lauf (Buendelstart ohne Programmpfad in der Wurzel, `StartPathOf` in `CosmosLinuxRun.cs`)
der Pfad fuer `/proc/self/exe`; **nicht untersucht**, ob die Shell (`run`) ihn setzt, und der Datei-Teil der Stufe (ELF lesen, schreiben) lief nicht.

**Grenzen:** (1) `membarrier=0` ist **kein** Speicher-Barriere; mit QUERY=0 fuehrt die Laufzeit `FlushProcessWriteBuffers` ueber die `mprotect`-Hilfsseite aus. Ob diese Ersatzroute bei 4 CPUs
ohne echten TLB-Shootdown fuer `mlock`-lose Seiten korrekt ist, zeigt der Lauf nicht (Kernel meldet bei `threads` smp4 Abschuesse, aber ohne Korrektheitsbeweis; 3 Laeufe sind kein Beweis).
Ein echtes `mlock` (Seiten festhalten) oder `membarrier(PRIVATE_EXPEDITED)` mit IPI/Shootdown wuerde die Annahme absichern. (2) Nicht gefahren: `idle`, 100-mal-`hello`, Messungen (Start, Speicher), `get_mempolicy`
(kommt in der Spur nicht vor), VMware, TCG. (3) Argumente der Probe stammen aus dem Namen, nicht aus einer echten Befehlszeile. (4) Je Lauf liefen alle sieben Programme nacheinander im selben Boot.

