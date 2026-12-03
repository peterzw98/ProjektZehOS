# LinuxAbi: Vergleichsprogramme für den Linux-Systemaufruf-Satz

Kleine statische C-Programme (musl, x86-64), die nur deterministischen Text schreiben. Sie laufen auf Linux gegen gespeicherte Erwartungen
(`expected/<satz>/<name>.txt` und `<name>.status`) und später im ZehOS-Gast gegen dieselben Dateien (Plan:
[`docs/superpowers/plans/2026-11-24-ladybird-n1-nachweise.md`](../../docs/superpowers/plans/2026-11-24-ladybird-n1-nachweise.md), Gruppe E; Entwurf:
[`docs/superpowers/specs/2026-11-24-native-pakete-design.md`](../../docs/superpowers/specs/2026-11-24-native-pakete-design.md), Abschnitt 6). Der Vergleicher
(N1-E1) kam mit dem Satz S1; S3 (N1-E2) liegt als eigener Satz daneben; die Werkzeuge (toybox, Rust) folgen mit N1-E3, ohne den Vergleicher zu ändern.

## Benutzung

```sh
sudo apt-get install musl-tools strace     # Debian/Ubuntu; $CC überschreibt musl-gcc
experiments/LinuxAbi/build.sh              # baut src/<satz>/*.c nach out/<satz>/ (statisch, musl); ruft src/<satz>/build.sh, falls vorhanden
python3 experiments/LinuxAbi/run-linux.py --bin experiments/LinuxAbi/out/s1 --expected experiments/LinuxAbi/expected/s1 --json /tmp/s1.json
python3 -m unittest discover -s experiments/LinuxAbi      # Tests des Vergleichers (ohne musl und strace)
```

`run-linux.py` startet jedes Programm in `--bin` mit den Argumenten `a1`, `b 2`, der Umgebung `ZEHOS_ABI=1 LANG=C PATH=/usr/bin:/bin HOME=/ TMPDIR=/tmp XDG_RUNTIME_DIR=/tmp/xdg-runtime XDG_CACHE_HOME=/.cache`
(wie `run` in ZehOS), leerem stdin,
`umask 022` und einem frischen leeren Arbeitsverzeichnis. Verglichen werden stdout und stderr (zusammen, Bytes) und der Status (`exit <n>` oder
`signal <n>`). Danach läuft jedes Programm ein zweites Mal unter `strace -f -c`; der JSON-Bericht (`--json`) nennt je Programm die Aufrufe
und insgesamt ihre Anzahl, ohne dass sie in den Vergleich eingehen. Exit 0: alles gleich. Exit 1: Abweichung, auch bei fehlender Erwartung, fehlendem
Programm oder Zeitüberschreitung (60 s). Exit 2: falsche Benutzung. `--update` schreibt die Erwartungen aus einem echten Lauf neu und ist nur auf Linux
erlaubt; Erwartungen entstehen nie von Hand. Binärdateien (`out/`) werden nicht eingecheckt.

Im Gast kommt dieselbe Ausgabe über denselben Aufruf (Argumente und Umgebung sind fest) zustande; `run-linux.py` selbst läuft nur auf Linux.

### Alle Gastsätze mit einem Befehl

```sh
CC=<musl-gcc> python3 -I scripts/test-linux-all.py [--sets s1 s3 ...] [--configs kvm:1 kvm:4 tcg:1] [--work <ordner>] [--linuxsmp 0|1]
```

Baut je Satz mit `build.sh`, packt das Bündel, baut den Kernel (`-warnaserror`, `-p:ZehOSLinuxRunProbe=true`) und fährt das ISO je Stufe
(Standard KVM smp1, KVM smp4, TCG smp1) gegen `expected/`; am Ende steht eine Tabelle Satz × Stufe, Exit 0 nur bei lauter PASS. Logs und ISOs liegen im
`--work`-Ordner (Standard `.tools/linux-all/<Zeit>`). Besonderheiten (spin aus `v3neg`, `v7b` nur mit Status, `v7bfull` mit Füllplatte nur KVM) stehen in
`SPECIAL` des Skripts. Aufräumen: Datenplatten (`data.qcow2` unter `.tools/linux-run/`) und Satz-ISOs werden nach jedem Lauf gelöscht (`--keep-images` behält sie); Strg+C gibt die Tabelle der bisherigen Läufe aus (Exit 130); build.sh und dotnet haben ein Zeitlimit von 3600 s. Nicht enthalten: Desktop-Terminal-Tests (`test-linux-stdin.py`, `test-linux-js.py`) und der Satz `tools`.

Vorgabe ist `--linuxsmp 1` wie die Kernel-Vorgabe seit Tor N4-Z (Threads eines Programms auf allen CPUs des Laufs). `--linuxsmp 0` baut alle Sätze
zusätzlich mit `-p:ZehOSLinuxRunSmp=false`: Die Probe verhält sich wie mit `zehos.linuxsmp=0` (Bindung an eine CPU), ohne `Bootloader/limine.conf` zu ändern.
Der Satz `n4smp` läuft immer mit `-p:ZehOSLinuxRunSmp=true`. Nach jedem Programm schreibt die Probe
`LINUX_RUN time <name> ms=<n> shootdowns=<n> longest_us=<n>` (Laufzeit, TLB-Abschüsse des Programms, längste Wartezeit eines Abschusses seit dem Boot);
`test-linux-run.py` zeigt sie im Log hinter der Ausgabe, verglichen wird sie nicht.

## Satz N4smp (Threads eines Programms auf mehreren CPUs, N4-S2 bis S5)

Nur im Gast und nur unter KVM; gebaut mit `-p:ZehOSLinuxRunSmp=true`. Der Lauf bekommt die Worker-CPUs (ab CPU 1, `CpuSelection.Workers`), also
eine CPU bei smp1 und smp2: Dort gilt für `smp_two_cpus` die Erwartung aus `expected/n4smp/smp1` (`one-cpu`).

Der Satz `fuzz` (N5-J) ruft die Systemaufruf-Schicht mit festen Zufallsargumenten auf (`src/fuzz/syscall_fuzz.c`, Saat `0x5A45484F53`, 2,5·10^5 Aufrufe, Zeigerklassen NULL/Kernelbereich/Randseite/halb/gültig, dazu 20 unbekannte Nummern und gezielte Fälle für die ausgenommenen Aufrufe `exit`, `execve`, `fork`/`clone3`, `kill`/`tgkill`/`tkill`, `wait4`, `rt_sigreturn`). Ein Wächterprozess läuft daneben; ein Haenger im Aufruf (40 s) beendet den Fuzz-Prozess mit SIGKILL. Die Ausgabe ist deterministisch, geprüft wird der Status; danach läuft `zz_alive`. Nur KVM (`--configs kvm:1 kvm:4`), rund 20 s je Stufe. Mindestbedingung je Nummer: mindestens ein Erfolg und ein -EFAULT bei gültigen Dateinummern, sonst Fehler; Ausnahmen mit Begründung in `exempt()`. Der Fuzz-Prozess darf das Arbeitsverzeichnis wechseln, die Nachbar-Dateien liegen daher unter absolutem Pfad. Die Schutzregeln des Fuzz-Prozesses stehen im Kopfkommentar.

| Programm | prüft |
| --- | --- |
| `smp_two_cpus` | Tor N4-Z: zwei Threads rechnen je 2 s; Prozess-CPU-Zeit gegen Wandzeit > 1,6 und zwei verschiedene CPUs (`getcpu`): `two-cpus ok`; erlaubt die Affinität nur eine CPU: `one-cpu` |
| `tlb_munmap` | 300 Runden: A liest eine Seite, B entfernt sie und schreibt eine Marke in frische Seiten; A endet jede Runde mit SIGSEGV und liest die Marke nie über die alte Adresse |
| `tlb_mprotect` | 300 Runden: A schreibt, B setzt `PROT_READ` und liest zweimal; beide Lesungen gleich, A bekommt SIGSEGV |
| `futex_stress` | vier Threads: Mutex-Zähler 4 × 25 000, dann je 10⁵ Runden im Ring mit `pthread_cond_broadcast` und mit `pthread_cond_signal` (eine Bedingung je Thread); Zähler genau, Reihenfolge nie verletzt, kein Hänger |
| `kill_spinner` | fatale Signale (kill, tgkill, Fehler eines Geschwisters) beenden Threads, die im Ring 3 rechnen (N4-S3) |

Gegenprobe `futex_stress` (Host, Linux): mit `-DFUTEX_STRESS_NOLOCK` fehlt der Mutex in Teil 1, der Zähler bleibt deutlich unter 100 000.

## Satz N5fix (Regressionsproben der N5-J-Fixes, nur Gast)

`src/n5fix` prüft sich selbst wie V7b (keine Linux-Erwartung, Exit 0); der Satz läuft in `scripts/test-linux-all.py` mit. Der Probe-Bau
(`-p:ZehOSLinuxRunProbe=true`) legt dazu am Boden jedes Linux-Kernelstapels ein Wächtermuster an und prüft es nach jedem Aufruf
(`ProjektZeh/Runtime/CosmosKernelStackCanary.cs`): Cosmos-Threadstapel haben keine Schutzseite, ein Überlauf bliebe sonst unbemerkt. Ein
überschriebenes Muster beendet den Lauf mit „Kernelstapel übergelaufen (Probe)“.

| Programm | prüft |
| --- | --- |
| `scm_chain` | F1 (N5-J Teil 2, Branch `task/lb-n5-fuzz`, `docs/N5J_PRUEFSTELLEN.md`): Kette aus 10000 Unix-Sockets, je eines per `SCM_RIGHTS` im nächsten, nur vier Nummern offen; das letzte `close` gibt die Kette frei (Pipe am Ende sieht EOF). Ohne Fix rekursiv, Stapelüberlauf; mit Grenze für Dateien unterwegs endet die Kette früher mit `ETOOMANYREFS` |
| `scm_cycle` | F3: 5000 Paare, die ihre eigenen Enden tragen (Zyklen ohne GC nie frei); das erste `ETOOMANYREFS` kommt nach 400 bis 1100 Runden (Grenze RLIMIT_NOFILE 1024 wie Linux' `too_many_unix_fds`) |
| `tcp_backlog` | F2: 3000 nichtblockierende `connect` auf `listen(l, 0)`, je gleich geschlossen, ohne `accept`: danach warten höchstens 129 Verbindungen (ZehOS: 1 + 128 Überhang, Linux: 1), der Lauschende arbeitet weiter |

## Satz S1

| Programm | prüft |
| --- | --- |
| `args_env_auxv` | `argc`/`argv`/`envp`, Hilfsvektor (`AT_PAGESZ PHENT PHNUM PHDR ENTRY BASE RANDOM UID EUID GID EGID SECURE EXECFN HWCAP`), ohne Werte, die vom Benutzer oder Lader abhängen |
| `files` | `openat`/`open` (`O_EXCL`, `O_NOFOLLOW`), `read write readv writev lseek fstat stat lstat access rename unlink`, Lücke hinter dem Dateiende, Fehlernummern |
| `symlinks` | `symlink`, `readlink`, `lstat`, `stat` über den Link, `O_NOFOLLOW` (`ELOOP`); nur unter Linux und auf Dateisystemen mit Symlinks, **nicht im Gast-Bündel**; das Gegenstück im Gast ist `v7bsymlink` (FAT liefert `EPERM`) |
| `dirs` | `mkdir rmdir getdents64 getcwd chdir rename unlink`, Fehlernummern (`EEXIST ENOENT ENOTEMPTY ENOTDIR EISDIR`) |
| `mmap_anon` | `mmap` anonym, `MAP_FIXED`, `munmap` (Teile), `mprotect`, `madvise(DONTNEED)` (Nullung), `MAP_NORESERVE`, Fehlerwege |
| `mprotect_fault` | Schreiben auf eine schreibgeschützte Seite: Status `signal 11`, Ausgabe davor vollständig |
| `brk` | Wachsen, Schrumpfen, Nullung beim erneuten Wachsen, Ablehnung unter dem Start und über dem Benutzerraum |
| `clock` | `clock_gettime` (monoton, `CLOCK_REALTIME` nach 2020), `nanosleep` (mindestens 20 ms), Fehlerwege |
| `random` | `getrandom`: zwei Aufrufe verschieden, Flags, Fehlerwege (nie die Werte) |
| `long_double` | x87 80 Bit (`long double`, Exponent bis 4932), SSE, FPU-Zustand über einen Systemaufruf hinweg |
| `tls` | `__thread` (`.tdata`/`.tbss`, 3000-Byte-Feld), FS-Basis über `arch_prctl(ARCH_GET_FS)` und `%fs:0` |
| `badptr` | ungültige, Kernel- und nichtkanonische Zeiger an 14 Aufrufe (readlink auf /proc/self/exe, kein Symlink auf FAT nötig): `EFAULT` (14), kein Absturz; `mprotect` auf Ungemapptes: `ENOMEM` |
| `unknown_syscall` | unbekannte Nummern (und `-1`): `ENOSYS` (38), der Prozess läuft weiter |

Stand der Erwartungen: erzeugt mit `--update` auf Linux `6.12.90+deb13.1-amd64` (Debian 13, x86-64, musl 1.2.5, musl-gcc von Debian). Auf demselben
Kernel liefen mehrere Läufe hintereinander (`run-linux.py` ohne `--update`) ohne Abweichung; auf anderen Linux-Versionen sind die Erwartungen bisher
nicht gegengeprüft. `symlinks` ist nur auf Linux belegt (nicht im Gast-Bündel); sein Gast-Gegenstück ist `v7bsymlink` (Satz V7b).

### Aufrufe in S1

`strace -f -c` zeigt für die 12 Programme zusammen 39 verschiedene Aufrufe (`execve` stammt vom Start durch `strace`; `exit_group` führt `strace -c` nicht
auf). Alle liegen im Satz S1 des Entwurfs bis auf vier, die als eigener Commit in den Entwurf nachgetragen sind: `symlink` (`files`, nötig für
`lstat`/`readlink`), `chdir`, `rmdir` (beide `dirs`) und `fcntl` (musl-`opendir`, steht dort bisher erst in S2).

## Satz S3

Gemeinsame Hilfen stehen in `src/s3/util.h` (ungepufferte Ausgabe, `T(label, aufruf)` schreibt Rückgabewert und `errno`; jedes Programm setzt einen Wecker von 30 s,
ein Hänger endet als `signal 14`). Kindprozesse und Threads schreiben nichts, sie melden sich über Exitcode, geteilten Speicher oder Deskriptoren. Gezeigt werden nie PIDs,
Adressen, Ports oder Zeiten; zeitabhängige Aussagen sind nur Untergrenzen (mindestens 15 ms), Wartezeiten ohne Ereignis haben 10 s Obergrenze und werden nicht erreicht.

| Programm | prüft |
| --- | --- |
| `threads` | `clone` (musl-Threads), Mutex, Bedingungsvariable, `__thread` je Thread (inkl. 2000-Byte-Feld), `gettid`, geerbte Signalmaske, abgekoppelter Thread, `tgkill` |
| `futex` | `WAIT`/`WAKE` privat und geteilt (zwischen Prozessen), `EAGAIN`, Zeitüberschreitung relativ und absolut (`WAIT_BITSET`), Bitmaske 0, `CMP_REQUEUE`, mehrere Wartende |
| `fork_cow` | `fork`/`vfork`/`clone3`: Copy-on-Write privat, geteilt sichtbar, `wait4`/`waitpid` (Exit, Signal, `WNOHANG`, `ECHILD`, `rusage`), `getppid`, Fehlerwege von `clone3` |
| `exec` | `execve`: Argumente und Umgebung, ignoriertes Signal bleibt, behandeltes wird Standard, Maske bleibt, Deskriptoren (ohne/mit `CLOEXEC`), Fehlernummern; aus einem `fork`-Kind und im selben Prozess (Exitcode 33) |
| `pipe_epoll` | `pipe2`, `epoll` (Level, `EPOLLET`, `EPOLLONESHOT`, `MOD`/`DEL`, `HUP`), `poll`/`ppoll`, `eventfd2` (Zähler, Semaphor), `timerfd` (einmalig, periodisch), `EPIPE`, volle Pipe, Kind weckt `epoll_wait` |
| `unix_fdpass` | `socketpair` (STREAM, DGRAM, SEQPACKET), `SCM_RIGHTS` (ein/zwei Deskriptoren, `MSG_CMSG_CLOEXEC`, `MSG_CTRUNC`, an ein Kind), `SO_PEERCRED`, benannter Socket mit `accept4`, Fehlernummern |
| `memfd_seal` | `memfd_create` (Flags, Namen), `F_ADD_SEALS`/`F_GET_SEALS` für `SEAL`, `SHRINK`, `GROW`, `WRITE` und die Folgen für `write`, `ftruncate`, `mmap`, `mprotect`; Kind sieht die Siegel |
| `tcp_echo` | `AF_INET` nur auf 127.0.0.1: Echo (200006 Byte) zwischen Elternteil und Kind, `shutdown`/EOF, Sockoptionen, `EADDRINUSE`, `ECONNREFUSED`, `EADDRNOTAVAIL`, nichtblockierendes `connect` mit `poll`, UDP |
| `sigsegv_status` | `SIGSEGV`-Handler (`si_code`, `si_addr`), `sigaltstack`, `raise`/`kill`/`sigprocmask`/`sigpending`, `EINTR`, Kind stirbt an `SIGSEGV`/`SIGKILL`, zuletzt eigener Absturz: Status `signal 11`, Ausgabe davor vollständig |

Stand der Erwartungen: wie bei S1 mit `--update` auf Linux `6.12.90+deb13.1-amd64` erzeugt (musl 1.2.5). Auf demselben Kernel liefen 20 Läufe hintereinander (und fünf weitere
unter voller CPU-Last) ohne Abweichung; andere Kernelversionen sind nicht gegengeprüft. `memfd_seal`, `exec` und `tcp_echo` hängen an Linux-Verhalten (EBUSY bei offener
Schreibabbildung, `ENOEXEC` für leere ausführbare Dateien, `EADDRNOTAVAIL` für 192.0.2.1 ohne `ip_nonlocal_bind`), das die Gastimplementierung bewusst nachbilden muss.

Annahmen und bekannte Schwächen von S3:
- `pipe_epoll`: `EPOLLET` auf einer Pipe verhält sich in Linux 5.5 bis 5.13 anders (zweite Meldung ohne neue Daten); die Erwartung gilt für Kernel ab 5.14.
- `exec`: setzt voraus, dass das Arbeitsverzeichnis nicht `noexec` eingehängt ist und kein `binfmt_misc` eine leere ausführbare Datei abfängt (sonst weicht `ENOEXEC` ab).
- `tcp_echo`: braucht eine aktive Loopback-Schnittstelle. `connect ohne Server` nimmt den Port eines eben geschlossenen Sockets; eine Wiederverwendung durch einen fremden Prozess in dieser Zeit ist möglich, aber sehr unwahrscheinlich. `SO_ERROR=111` setzt voraus, dass das nichtblockierende `connect` zunächst `EINPROGRESS` meldet und den Fehler später liefert.
- `memfd_seal`: scheitert bei `vm.memfd_noexec=2` (dann ist `MFD_ALLOW_SEALING` ohne `MFD_NOEXEC_SEAL` verboten).
- Endet ein Programm durch den Wecker (`signal 14`), können Kinder verwaist zurückbleiben; `run-linux.py` beendet nach einer Zeitüberschreitung die Prozessgruppe, nach regulärem Ende aber nicht (nur erwähnt, nicht behoben).

### Aufrufe in S3

`strace -f -c` zeigt für die 9 Programme zusammen 69 verschiedene Aufrufe. Alle liegen in S1 bis S3 des Entwurfs bis auf 26, die als eigener Commit in die Zeile S3 nachgetragen sind
(Signale, Sockets, `getppid`, `ppoll`, `pipe`, `pwrite64`, `ftruncate`, `setitimer`; `alarm` in `util.h` läuft in musl über `setitimer`).

## Satz V3 (Ladybird-Vorstellung, Stufe a)

`src/v3`: `hello` (Text ausgeben, Ende mit 0) und die Gegenprobe `segv` (Schreiben auf eine nur lesbare Seite, `signal 11`), Erwartungen wie oben
mit `--update` auf Linux erzeugt. `src/v3neg/spin` dreht ohne Systemaufruf und hat keine Erwartung: Im Gast muss der Kernel es nach dem Zeitlimit
beenden (`signal 9`). Gastlauf: `scripts/test-linux-run.py` (Bündel bauen, ISO mit `-p:ZehOSLinuxRunProbe=true -p:ZehOSLinuxRunBundle=<bündel>`,
dann `run --expected experiments/LinuxAbi/expected/v3 --status "spin=signal 9" --programs hello segv spin`).

## Satz V7b (Dateisystem der Prozesse, nur Gast)

`src/v7b` prüft, was es so nur im ZehOS-Gast gibt, und hat deshalb **keine** Linux-Erwartung: Die Programme prüfen sich selbst (`src/v7b/check.h`), jede abweichende
Zeile endet auf ` FEHLER`, der Exitcode ist dann 1. Ein Gastlauf braucht nur `--status <name>=exit 0`.

| Programm | prüft |
| --- | --- |
| `v7bnames` | FAT findet Einträge auch über den 8.3-Kurznamen; über Linux trifft nur der eigene Name (`ABCDEF~1.TXT` `-ENOENT` für open, stat, lstat, access, readlink, unlink, chdir, rmdir, opendir), Anlegen, `mkdir`, `symlink`, `rename` auf den Kurznamen `-EEXIST`; die Liste zeigt keinen Kurznamen |
| `v7bopen` | Entfernte, offene Datei: `stat`/`open`/`unlink`/`rename` `-ENOENT`, nicht in der Liste, Anlegen und `mkdir` des Namens `-EEXIST` bis zum Schließen, `rmdir` des Ordners `-ENOTEMPTY`, Lesen und Schreiben über den Deskriptor; `rename` eines Ordners mit offenem oder entferntem, offenem Kind (auch Enkel) `-EBUSY`, Geschwister mit gleichem Präfix und die offene Datei selbst umbenennbar, nach dem Schließen alles frei (PR #741) |
| `v7bsymlink` | `symlink` auf dem FAT-Datenlaufwerk `-EPERM` und legt nichts an (`lstat`/`readlink` des Namens `-ENOENT`), `readlink` einer regulären Datei `-EINVAL`; Gastbeleg dafür, dass `symlinks` (S1) nicht im Gast-Bündel läuft |
| `v7bquota` | Kontingent je Wurzel (64 MiB Nettowachstum): `ftruncate` und Lücke darüber `-ENOSPC`, Füllen bis `-ENOSPC`, Freigabe durch `unlink` und `ftruncate` nach unten, Lücken lesen sich als Nullbytes, `pwrite` nach der Freigabe |
| `v7bfull` | Schreiben bis zum Ende mit `-ENOSPC` (nicht `-EIO`), Länge gleich dem Geschriebenen, nach dem Löschen wieder Platz. Mit `run-guest-full.py` ist die Platte voll, bevor das Kontingent greift |

```sh
python3 -I scripts/test-linux-run.py run --iso <iso> --expected experiments/LinuxAbi/expected/s1 \
    --status "v7bnames=exit 0" --status "v7bopen=exit 0" --status "v7bquota=exit 0" --status "v7bsymlink=exit 0" --status "v7bfull=exit 0" --programs ... v7bnames v7bopen v7bquota v7bsymlink v7bfull --accel kvm
FILLER_MIB=478 python3 -I experiments/LinuxAbi/run-guest-full.py run --iso <iso> ...   # gleiche Argumente, Seed mit Fülldatei (504-MiB-Platte)
```

Grenzen: `v7bquota` setzt voraus, dass vorher im selben Gastlauf höchstens 24 MiB Wachstum stehen geblieben sind (es prüft „zwischen 40 und 64 MiB geschrieben“).
`v7bfull` mit Fülldatei: `write` am Ende liefert `-ENOSPC` (PR #741, im Gast belegt); `write` hinter einer Lücke liefert bei voller Platte noch `-EIO`
(bekannte Grenze, `docs/LINUX_ABI.md`), das Programm nimmt dort `-EIO` oder `-ENOSPC` an und meldet `-EIO` mit „bekannte Grenze“.
`rename` einer Datei auf ihren eigenen Kurznamen ist `-EEXIST` (vfat unter Linux benennt um), bekannte Abweichung aus PR #741.

## Satz V14 (Schreiben an fester Stelle, Dateilänge)

`src/v14/pio`: `pwrite64`, `preadv`/`pwritev` (Position bleibt, auch bei `O_APPEND`), `ftruncate` (kürzen, verlängern mit Nullbytes, Fehlerwege einschließlich
nur lesend offen, Verzeichnis, `/dev/null`, stdout), `fsync`/`fdatasync` (Datei, nur lesend offen, Verzeichnis, `/dev/null`, stdout). Erwartung mit `--update` auf
Linux `6.12.117+deb13-amd64` erzeugt (musl 1.2.5), drei weitere Läufe ohne Abweichung; `strace` war dabei nicht installiert (keine Aufrufliste). stdout ist unter
`run-linux.py` eine Pipe, im Gast das Terminal; beide liefern für `pwrite` `ESPIPE` und für `ftruncate`/`fsync` `EINVAL`.
