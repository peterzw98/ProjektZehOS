# N5-J Teil 2: Prüfstellen für Zeiger und Längen je Aufruf

Stand: Code `task/lb-n5-fuzz` @73dc85302 (Basis story/ladybird 9410f6e6). Audit nur gelesen, nichts gebaut oder im Gast belegt (agent-peter-senior, 2026-12-01).
Ersetzt den Stichwort-Entwurf (Fundstellen nur in `LINUX_ABI.md`). Spalten: Prüfstelle im Code (Datei:Zeile), überlaufsicher, Befund P1–P3.
P1 = Kernel-Absturz, Hänger, Speicherschaden oder Wirkung auf andere Prozesse; P2 = falsches Ergebnis, Ausnahme, Ressourcenerschöpfung; P3 = Abweichung von Linux.

## Zentrale Schicht

- `IUserMemory` (`ProjektZeh/Processes/Syscalls/IUserMemory.cs:10`), umgesetzt in `ProjektZeh/Processes/LinuxUserProcess.cs:1454-1500` (`TryRead`, `TryWrite`, `CanWrite`,
  `TryReadCString`) und `CopyLocked` (`:1600-1652`). Bereich über `UserRange.Contains(0, ElfLoader.UserEnd = 0x7FFF_FFFF_F000, addr, len)` (`IUserMemory.cs:28`,
  `LinuxUserProcess.cs:1805`): **überlaufsicher** (`len <= end - addr`), Kernelhälfte und nichtkanonische Adressen ausgeschlossen; Rechte aller Seiten werden vor
  dem Kopieren unter `_memGate` geprüft (`PagesAllowLocked`, `:1655`), deshalb kein TOCTOU gegen `munmap` eines anderen Threads.
- Ausnahmen aus `LinuxSyscalls.Dispatch` erreichen den Kernel nicht: einziger Aufrufer `ProjektZeh/Runtime/CosmosLinuxRun.cs:1273`, `catch` `:1286-1292` beendet den
  **ganzen Lauf** (`LeaveAll`). Eine künftige Ausnahme in einem Handler trifft also alle Prozesse des Laufs, nicht nur den Aufrufer.
- P3: `CopyLocked` ist nicht „alles oder nichts“, wenn `Populate` mitten im Bereich scheitert (OOM, Dateiseite hinter EOF): vordere Seiten sind dann schon geschrieben,
  Ergebnis `-EFAULT`. `TryReadCString` meldet zu lange Zeichenketten als `false` (Aufrufer: `-EFAULT` statt `-ENAMETOOLONG`/`-E2BIG`, außer bei Pfaden).

## Befunde P1/P2 (je ein Fix-Block vorgeschlagen)

| Nr | Prio | Aufruf | Stelle | Auslöser | Vorschlag |
| --- | --- | --- | --- | --- | --- |
| F1 | **P1** | `close` auf AF_UNIX mit SCM_RIGHTS | `ProjektZeh/Processes/Syscalls/LinuxUnixSocket.cs:498-507` → `:36-46` → `ProjektZeh/Processes/LinuxUserProcess.cs:814-818` → `ProjektZeh/Processes/Syscalls/LinuxFileSyscalls.cs:154-157` | Kette: je Runde `socketpair`, alten Socket per `SCM_RIGHTS` ins neue Paar schicken, altes Paar schließen; N=100000, nur 4 fd offen; letztes `close` gibt rekursiv N Ebenen frei → Kernel-Stapelüberlauf | Freigabe iterativ (Arbeitsliste statt Rekursion) oder Linux-Grenze für Dateien in Nachrichten (F3) |
| F2 | P2 (Kernelheap: grenzwertig P1) | `connect` AF_INET nichtblockierend | `ProjektZeh/Processes/Syscalls/LinuxUnixSocket.Listen.cs:185-192` (aus `ProjektZeh/Processes/Syscalls/LinuxSyscallsInet.cs:273`) | `listen(l,0)` auf 127.0.0.1:P, Schleife `socket(SOCK_NONBLOCK)`/`connect` → `-EINPROGRESS`/`close` ohne `accept`: `_pending` wächst ohne Grenze (Kommentar „begrenzt durch fd der Verbindenden“ gilt nach `close` nicht) | Rückstand hart begrenzen (Linux: SYN verwerfen), geschlossene Verbinder aus `_pending` entfernen |
| F3 | P2 | `sendmsg` SCM_RIGHTS | `ProjektZeh/Processes/Syscalls/LinuxSyscallsSocket.cs:287-306`, `ProjektZeh/Processes/Syscalls/LinuxUnixSocket.cs:498-500` | Schleife `socketpair(sv)`; `sendmsg(sv[0], SCM_RIGHTS[sv[0],sv[1]])`; `close` beide → Zyklen werden nie frei (`LINUX_ABI.md:426`), keine Grenze für Dateien unterwegs | Zähler je Prozess wie Linux `too_many_unix_fds` (RLIMIT_NOFILE), `-ETOOMANYREFS` |
| F4 | P2 | `fcntl` `F_SETLK`/`F_OFD_SETLK` | `ProjektZeh/Processes/Syscalls/LinuxFileLocks.cs:28` (`_ranges.Add` `:118`, `:162`), Einstieg `ProjektZeh/Processes/Syscalls/LinuxFileLockSyscalls.cs:114` | Schleife `F_WRLCK` auf `l_start=2*i, l_len=1`: Tabelle wächst ohne Grenze, Suche O(n) unter dem laufweiten `FileGate` → alle Dateiaufrufe des Laufs werden langsamer, Heap läuft voll | Höchstzahl Sperren je Lauf/Prozess (`-ENOLCK`) |
| F5 | P2 | `clone`/`clone3`/`fork` mit `CLONE_SETTLS` | `ProjektZeh/Processes/LinuxUserProcess.cs:388`, `ProjektZeh/Processes/LinuxFork.cs:63`, `ProjektZeh/Processes/Syscalls/LinuxSyscallsSpawn.cs:98`; Gegenbeispiel `arch_prctl` prüft (`ProjektZeh/Processes/Syscalls/LinuxSyscalls.cs:592`) | `tls=0xFFFF800000000000`: clone meldet Erfolg, `UserMode.SetFsBase` (`ProjektZeh/Runtime/CosmosLinuxRun.cs:1124`, `:1690`) wirft beim Start → Prozess SIGKILL, `run.Error` | tls wie `arch_prctl` prüfen (`< UserEnd`, sonst `-EPERM`) vor dem Anlegen |
| F6 | P2 | `read(0)`, `poll` auf das Terminal | `ProjektZeh/Processes/Syscalls/LinuxSyscallsInput.cs:125`, `ProjektZeh/Processes/LinuxTerminalSession.cs:171-206` (read), `:234-250` (poll) | Kind blockiert in `read(0,buf,1)`, Eltern `kill(kind, SIGKILL)`: Schleife prüft nur `_interrupted`/`_detached`, nicht Abbruch/Signal → `wait4` und Laufende hängen bis zum nächsten Tastendruck | in der Warteschleife `Aborted(p)` und anstehende Signale prüfen (`-EINTR`) |
| F7 | P2 | `wait4`/Ernten bei Doppel-fork | `ProjektZeh/Processes/LinuxSpawn.cs:199-219` (`root._orphanHolders`) | Schleife `fork`; Kind forkt Enkel und endet; Eltern `waitpid`: tote Halter bleiben mit fd-Tabelle und Adresskarte in der Liste, `Contains` O(n) | Halter entfernen, sobald das letzte Kind geerntet ist |
| F8 | P2 | `epoll_wait` nach `fork` | `ProjektZeh/Processes/Syscalls/LinuxEpoll.cs:124` (`DropStale(p)`) | Eltern `epoll_ctl(ep, ADD, 5)`, `fork`, Kind `close(5)` und `epoll_wait(ep)`: geteilte Instanz verliert fd 5 auch für die Eltern | Einträge an die Datei binden (Linux: Lebensdauer der Datei), nicht an die fd-Tabelle des Aufrufers |

Fuzz-Bezug: F1, F2, F3, F4 und F7 brauchen gezielte Schleifen; der Zufallsfuzz (Teil 1) erreicht sie praktisch nicht. Regressionsproben gehören in die Fix-Blöcke.

## Tabellen je Aufrufgruppe

Vollständige Ergebnisse der vier Teilprüfungen (je eigene Abkürzungen für Pfade im Kopf der Gruppe). Die Befunde oben sind am Code nachgeprüft; die P3 in den Gruppen sind nicht einzeln nachgeprüft.

### n5j-A: Pruefung der Syscall-Handler (Zeiger, Laengen, Arithmetik)

Umfang: ProjektZeh/Processes/Syscalls/LinuxSyscalls.cs, LinuxSyscallsMore.cs, LinuxSyscallsLimits.cs, LinuxSyscallsSoft.cs,
LinuxSyscallsTerminal.cs, LinuxSyscallsInput.cs, LinuxSyscallsStart.cs, LinuxSyscallsWait.cs, LinuxSyscallsSpawn.cs (Stand Worktree
/home/peter/zehos-n5j, nur gelesen). Zentrale Schicht (TryRead/TryWrite/CanWrite/TryReadCString in LinuxUserProcess.cs) gilt als geprueft
und wird nur zitiert. Pfade relativ zur Repo-Wurzel; `S/` = `ProjektZeh/Processes/Syscalls/`.

#### Ausnahmen aus Dispatch

`LinuxSyscalls.Dispatch` wird nur aus `ProjektZeh/Runtime/CosmosLinuxRun.cs:1273` (OnSyscall, `[UnmanagedCallersOnly]`) gerufen.
`catch (Exception)` in `ProjektZeh/Runtime/CosmosLinuxRun.cs:1286-1292`: setzt `run.Error`, `UserMode.LeaveCurrent(Killed)` und
`LeaveAll(run, me, Killed)` (`CosmosLinuxRun.cs:545-573`: setzt `run.Cancelled`, verlaesst alle Threads aller Prozesse des Laufs,
`Futexes.Abort` je Prozess). Eine Ausnahme bringt also nicht den Kernel zu Fall, beendet aber den ganzen Lauf (alle Prozesse, nicht
nur den Verursacher). In den neun Dateien wurde kein Weg gefunden, auf dem Benutzerargumente eine Ausnahme ausloesen (alle Allokationen
begrenzt: Chunk 4096, MaxIov 1024, nfds 1024, clone3 4096, RusageSize 144 usw.). Kindthreads/Kindprozesse fangen Ausnahmen beim Start
in `CosmosLinuxRun.cs:1147-1151` (ChildBody) und `:1704-1707` (ProcessBody), siehe Befund Nr. 7.

#### Tabelle

| Nr | Aufruf | Pruefstelle (Datei:Zeile) | ueberlaufsicher | Befund |
|----|--------|---------------------------|-----------------|--------|
| 1 | read (0) | S/LinuxSyscalls.cs:42; S/LinuxSyscallsInput.cs:45-46 (n = min(count, 4096), `buf + n < buf`, CanWrite), :123 (`new byte[(int)room]`, room <= 4096) | ja | P2: Lesen vom Terminal ist nur durch Strg+C/Esc/Abmelden der Shell unterbrechbar. S/LinuxSyscallsInput.cs:125 ruft `input.ReadInput(tmp)` ohne Abbruch; ProjektZeh/Processes/LinuxTerminalSession.cs:171-206 prueft nur `_interrupted`/`_detached` (gesetzt nur von Shell/ShellForeground.cs:77-103), nie `Futexes.IsAborted` oder anstehende Signale. Ausloeser: Kind (fork) ruft `read(0, buf, 1)` ohne Eingabe, Elternteil `kill(kind, SIGKILL)`; `LeaveProcess` (CosmosLinuxRun.cs:575-593) setzt nur RequestLeave und `Futexes.Abort` - der Kindthread bleibt im Kernel haengen, `wait4` des Elternteils und das Laufende haengen bis zur naechsten Taste. Ebenso `exit_group` eines zweiten Threads oder ein Signal mit Handler (kein -EINTR wie bei Pipes, vgl. S/LinuxPipe.cs:127). |
| 2 | read (0), Routing | S/LinuxSyscalls.cs:42 | n.a. | P3: Die Wahl "Eingabe oder Datei" liest `GetDescriptor(fd)` ohne FileGate, DoReadInput liest ihn erneut (S/LinuxSyscallsInput.cs:30). Ein paralleles close/dup2 durch einen anderen Thread ergibt -EBADF statt eines Dateilesens; kein Speicherschaden. |
| 3 | readv (19) | S/LinuxSyscallsInput.cs:62 (cnt <= 1024), :74 (`iov + i*16 < iov`), :81 (Einzel- und Summenpruefung gegen MaxRw, vor Addition), :95-109 (Kuerzung auf 4096, CanWrite je Eintrag), :134 (`(int)Math.Min(lens[i], got-at)`) | ja | P3: Summe 0 liefert sofort 0 (S/LinuxSyscallsInput.cs:89-92); eventfd/inotify ergeben unter Linux -EINVAL fuer Puffer < 8/16. P3: Daten werden vor dem TryWrite aus der Quelle entnommen; hebt ein anderer Thread (V10) den geprueften Puffer zwischen CanWrite und TryWrite auf, gehen gelesene Bytes verloren (S/LinuxSyscallsInput.cs:140-143, Kommentar "keinen anderen Thread" ist seit V10 veraltet). Gilt auch fuer read. |
| 4 | write (1) | S/LinuxSyscalls.cs:109 (Kappung MaxRw), :135 (tmp <= 4096), :145 (`buf + done < buf`) | ja | |
| 5 | writev (20) | S/LinuxSyscalls.cs:185 (cnt <= 1024), :197 (`iov + i*16 < iov`), :204 (Einzel- und Summenpruefung vor Addition), Laengen einmal gelesen (kein Doppellesen) | ja | P3: Summe > MaxRw ergibt -EINVAL, Linux kuerzt (dokumentierte Abweichung). |
| 6 | exit (60), exit_group (231) | S/LinuxSyscalls.cs:46-53 (`A0 & 0xff`) | ja | |
| 7 | clone (56) | S/LinuxSyscalls.cs:55 -> ProjektZeh/Processes/LinuxUserProcess.cs:341-401 | nein | P2: `tls` mit CLONE_SETTLS wird ungeprueft als FS-Basis uebernommen (LinuxUserProcess.cs:388 Thread, ProjektZeh/Processes/LinuxFork.cs:63 fork-Pfad); arch_prctl prueft dagegen (S/LinuxSyscalls.cs:592). Beim Start ruft ChildBody `UserMode.SetFsBase` (CosmosLinuxRun.cs:1124, Prozess-Pfad :1690), das in Cosmos (UserMode.cs:288) fuer Werte >= 0x8000_0000_0000 `ArgumentOutOfRangeException` wirft. Wird gefangen (CosmosLinuxRun.cs:1147/1704), also kein Kernelabsturz, aber: clone meldet Erfolg (TID), danach wird der ganze Prozess mit SIGKILL beendet und `run.Error` gesetzt; Linux liefert -EPERM. Ausloeser: `clone(CLONE_VM|CLONE_FS|CLONE_FILES|CLONE_SIGHAND|CLONE_THREAD|CLONE_SYSVSEM|CLONE_SETTLS, stack, 0, 0, tls=0xFFFF800000000000)`; fork-Variante `clone(SIGCHLD|CLONE_SETTLS, 0, 0, 0, 0x8000000000000000)`. |
| 8 | clone3 (435) | S/LinuxSyscallsSpawn.cs:63-64 (64 <= size <= 4096), :68 (`stackalloc byte[(int)size]`, <= 4 KiB), :74-80 (Restbytes 0), :92 (`stack > ulong.MaxValue - stackSize`) | ja (Stack), nein (tls) | P2: wie Nr. 7, `tls` (clone_args Offset 56) geht ungeprueft durch (S/LinuxSyscallsSpawn.cs:98). Ausloeser: clone3 mit flags = CLONE_SETTLS, tls = 0xFFFF800000000000, size 64. Nicht kanonischer Stackzeiger: UserMode.Enter weist ihn ab (Probe "badret", CosmosUserModeProbe.cs:746), Prozess endet; entspricht im Ergebnis Linux (SIGSEGV). |
| 9 | fork (57), vfork (58) | S/LinuxSyscallsSpawn.cs:33-40 (feste Argumente) | n.a. | |
| 10 | execve (59) | S/LinuxSyscallsSpawn.cs:111 (Pfad ueber LinuxPath.Resolve unter FileGate), :142 (MaxArgCount, MaxArgBytes vor jedem Eintrag), :147 (`array + i*8 < array`), :158 (TryReadCString, max 128 KiB) | ja | P3: Zeichenkette > 128 KiB liefert -EFAULT statt -E2BIG (TryReadCString gibt false, LinuxUserProcess.cs:1494-1496). P3: `total += s.Length + 1` zaehlt UTF-16-Einheiten nach UTF-8-Dekodierung (S/LinuxSyscallsSpawn.cs:163), Mehrbyte-Zeichen zaehlen bis zu 3x zu wenig (Grenze 2 MiB effektiv bis ~6 MiB); ungueltige UTF-8-Bytes in argv/envp werden zu U+FFFD verfaelscht. P3: MaxArgCount gilt je Feld, nicht fuer argv+envp zusammen. Speicher bleibt begrenzt. |
| 11 | tgkill (234), tkill (200) | S/LinuxSyscalls.cs:62-64 -> LinuxUserProcess.cs:519 (`(uint)signal > 64`, tid/tgid <= 0) | ja | |
| 12 | brk (12) | S/LinuxSyscalls.cs:65-72 -> LinuxUserProcess.cs:1137 (`newBrk > ElfLoader.UserEnd`) | ja | |
| 13 | mmap (9) | S/LinuxSyscalls.cs:241 (len 0, Offset-Ausrichtung), :251 (`len > ulong.MaxValue - 0xfff`), :271 (MAP_FIXED: `a.A0 > MaxUserSpan`, `flen > MaxUserSpan - a.A0`), :287 (geteilt anonym), :330, :349/:372 (EOVERFLOW-Pruefung ohne Ueberlauf), :393 (`offset > long.MaxValue - flen`), :522 (tmp <= FileChunk); Ziel: LinuxUserProcess.cs:1173/1195 (InUserRange) | ja | P3: MAP_SHARED_VALIDATE (flags & 3 == 3) ergibt -EINVAL (S/LinuxSyscalls.cs:241), Linux nimmt es an. P3: MAP_FIXED_NOREPLACE wird ignoriert (Hinweis statt fester Adresse/EEXIST). Obere 32 Bit von prot/flags werden durch `(int)` verworfen (Linux: unsigned long). |
| 14 | munmap (11) | S/LinuxSyscalls.cs:557 (addr, len <= 2^47) -> LinuxUserProcess.cs:1330 (InUserRange) | ja | |
| 15 | mprotect (10) | S/LinuxSyscalls.cs:567 (addr, len <= 2^47, prot-Bits) -> LinuxUserProcessShared.cs:101-118, LinuxUserProcess.cs:1357 | ja | |
| 16 | arch_prctl (158) | S/LinuxSyscalls.cs:592 (SET_FS < 2^47), :600-602 (GET_FS 8 Byte) | ja | |
| 17 | set_tid_address (218) | S/LinuxSyscalls.cs:77-79 (Zeiger nur gespeichert, spaeter TryWrite) | ja | |
| 18 | gettid (186), getpid (39) | S/LinuxSyscalls.cs:80-83 | n.a. | |
| 19 | set_robust_list (273), rseq (334) | S/LinuxSyscalls.cs:84-85; rseq ueber default -> -ENOSYS | n.a. | |
| 20 | ioctl (16) | S/LinuxSyscallsTerminal.cs:73 (fd), :79-91 (FIONBIO 4 Byte, FIONREAD `(int)readable`), :101-117 (TCGETS/TCSETS 36 Byte), :120-134 (8 Byte), :135-164 (4 Byte, group < 0) | ja | P3: request wird als ulong verglichen; Linux nimmt `unsigned int cmd` (z. B. 0x1_0000_5401 ist unter Linux TCGETS, hier -ENOTTY). FIONREAD auf Dateien > 2 GiB kuerzt auf int wie Linux. |
| 21 | getpgrp (111), getpgid (121), getsid (124), setpgid (109), setsid (112) | S/LinuxSyscallsTerminal.cs:214-250 | n.a. | |
| 22 | mremap (25) | S/LinuxSyscallsLimits.cs:61-71 (Ausrichtung, Flags, alle Groessen <= 2^47), :75 (IsMapped), :92 (Unmap) | ja | |
| 23 | prlimit64 (302), getrlimit (97), setrlimit (160) | S/LinuxSyscallsLimits.cs:38-39 (Zeiger 0 -> EFAULT), :106-153 (16 Byte lesen/schreiben, `(uint)resource >= 16`) | ja | P3: pid als `(long)a.A0`; Linux nimmt pid_t (int), 0x1_0000_0000 waere dort 0. |
| 24 | sched_getaffinity (204) | S/LinuxSyscallsLimits.cs:169 (len >= 8, Vielfaches von 8), :178 (schreibt genau 8) | ja | |
| 25 | getcpu (309) | S/LinuxSyscallsLimits.cs:185-207 (je 4 Byte, Zeiger optional) | ja | |
| 26 | prctl (157) | S/LinuxSyscallsLimits.cs:215-238 (SET_NAME 1 Byte, GET_NAME 16 Byte, PDEATHSIG <= 64) | ja | |
| 27 | clock_gettime (228) | S/LinuxSyscallsMore.cs:148 (`(uint)clock > 7`), :159/:175 (16 Byte) | ja | |
| 28 | getrandom (318) | S/LinuxSyscallsMore.cs:201 (Flags), :211 (Kappung MaxRw), :212 (tmp <= 4096), :228 (`buf + done < buf`) | ja | |
| 29 | uname (63) | S/LinuxSyscallsMore.cs:242 (390 Byte = sizeof utsname) | ja | |
| 30 | sysinfo (99) | S/LinuxSyscallsMore.cs:267 (112 Byte = sizeof sysinfo x86-64) | ja | |
| 31 | getrusage (98) | S/LinuxSyscallsMore.cs:187 (who), :193 (144 Byte) | ja | |
| 32 | rt_sigaction (13) | S/LinuxSyscallsMore.cs:299 (sigsetsize == 8, 1 <= sig <= 64), :310 (32 Byte), Struktur einmal gelesen | ja | |
| 33 | rt_sigprocmask (14) | S/LinuxSyscallsMore.cs:383 (sigsetsize == 8, how), :389 (8 Byte) | ja | |
| 34 | rt_sigpending (127) | S/LinuxSyscallsMore.cs:429 (sigsetsize <= 128), :442 (`(int)Math.Min(sigsetsize, 8)`) | ja | P3: sigsetsize 9..128 wird angenommen; Linux (kernel/signal.c) lehnt > sizeof(sigset_t) = 8 mit -EINVAL ab. |
| 35 | sigaltstack (131) | S/LinuxSyscallsMore.cs:454 (24 Byte), :467-476 (Modus, MINSIGSTKSZ); Nutzung LinuxSignals.cs:606/625/779 (Wrap von sp+size fuehrt zur Ablehnung des Rahmens) | ja | P3: Zustand je Prozess statt je Thread (LinuxSignalState), kein -EPERM beim Aendern waehrend der Ausfuehrung auf dem Alternativstack. |
| 36 | sched_yield (24) | S/LinuxSyscallsMore.cs:92 | n.a. | |
| 37 | poll (7) | S/LinuxSyscallsMore.cs:512 (nfds <= 1024), :518 (`new byte[(int)nfds*8]` <= 8 KiB), :519/:571 (ein Lesen, ein Schreiben) | ja | P3: Schreibt das ganze Feld (fd, events, revents) zurueck statt nur revents (Linux `unsafe_put_user(revents)`); aendert ein anderer Thread waehrend des Wartens fd/events, werden seine Werte ueberschrieben. P3 (Teil von Nr. 1): ein einzelner Terminal-Eintrag wartet ueber TerminalDescriptor.WaitInput -> LinuxTerminalSession.cs:234-250 ohne Signal- oder Abbruchpruefung; `poll({0,POLLIN},1,-1)` endet nicht bei Signal/kill, nur bei Eingabe oder Strg+C. P3: `poll(NULL,0,-1)` kehrt sofort mit 0 zurueck (dokumentiert). |
| 38 | ppoll (271) | S/LinuxSyscallsStart.cs:40 (sec/nsec), :46 (Kappung PpollMaxMs, kein Ueberlauf), :52 (sigsetsize == 8), :80-97 (Restzeit getrennt in s/ns) | ja | |
| 39 | epoll_wait (232), epoll_pwait (281), epoll_pwait2 (441) | Verteilung S/LinuxSyscallsMore.cs:96-98; Handler S/LinuxEpoll.cs:350-355 (timespec), :367 (sigsetsize 8), :404 (`maxEvents <= 0 || > EpollMaxEvents`), :412 (`(ulong)maxEvents * EventSize`) | ja | (nur Verteilung und Grenzen geprueft, Handler in LinuxEpoll.cs) |
| 40 | close_range (436) | S/LinuxSyscallsStart.cs:132 (Flags, first <= last), :139-140 (Kappung auf FileMaxFds = 1024 vor `(int)`) | ja | |
| 41 | madvise (28) | S/LinuxSyscallsMore.cs:673 (Ausrichtung, len <= 2^47), :705 -> LinuxUserProcess.cs:1226 (InUserRange fuer addr) | ja | |
| 42 | msync (26) | S/LinuxSyscallsMore.cs:652-662 (Flags, `len > ulong.MaxValue - 0xfff`) -> LinuxUserProcessShared.cs:236 (`addr > ulong.MaxValue - len`, IsMapped) | ja | |
| 43 | nanosleep (35) | S/LinuxSyscallsMore.cs:724-729 (ReadTimespec, Saettigung), :747 (`ns > long.MaxValue - now`) | ja | |
| 44 | clock_nanosleep (230) | S/LinuxSyscallsMore.cs:792 (Uhr, Flags), :809 (absolut ohne Ueberlauf) | ja | P3: CLOCK_MONOTONIC_RAW (4) und die groben Uhren (5, 6) werden angenommen; Linux hat dafuer kein nsleep (-EOPNOTSUPP). |
| 45 | getuid/geteuid/getgid/getegid (102/107/104/108) | S/LinuxSyscallsMore.cs:105-108 | n.a. | |
| 46 | futex (202), ohne Threads | S/LinuxSyscallsMore.cs:828 (Ausrichtung), :843/:856/:888 (4 bzw. 16 Byte), :862 (nsec) | ja | |
| 47 | futex (202), mit Threads | S/LinuxSyscallsMore.cs:916, :942 (sec/nsec), :949 (Saettigung bei long.MaxValue/2, `now + ns` ohne Ueberlauf), :976 (`Math.Min((uint)val, int.MaxValue)`), :981 (val/val2 < 0) | ja | P3: FUTEX_WAKE mit negativem val (z. B. -1) weckt alle Wartenden; Linux weckt hoechstens einen (`++ret >= nr_wake`). |
| 48 | pause (34) | S/LinuxSyscallsMore.cs:110 | n.a. | |
| 49 | rt_sigsuspend (130) | S/LinuxSyscallsStart.cs:105 (sigsetsize == 8), :110-114 (8 Byte) | ja | |
| 50 | wait4 (61) | S/LinuxSyscallsWait.cs:38 (Optionen), :44 (INT_MIN), :63 (4 Byte), :140 (rusage 144 Byte) | ja | |
| 51 | waitid (247) | S/LinuxSyscallsWait.cs:77-92 (Optionen, idtype/id), :115 (28 Byte siginfo-Kopf) | ja | |
| 52 | getppid (110) | S/LinuxSyscallsWait.cs:22-23 | n.a. | |
| 53 | kill (62) | S/LinuxSyscallsWait.cs:28-29 -> ProjektZeh/Processes/LinuxWait.cs:147 (`(uint)signal > 64`), :153 (INT_MIN) | ja | |
| 54 | socket..getsockopt (41-55), accept4 (288) | nur Verteilung S/LinuxSyscallsMore.cs:119-121 | n.a. | (Handler ausserhalb des Umfangs) |
| 55 | eventfd (284), eventfd2 (290) | S/LinuxSyscallsSoft.cs:53-54 (`(uint)` initval), :74 (Flags) | ja | |
| 56 | statfs (137) | S/LinuxSyscallsSoft.cs:170 (LinuxPath.Resolve), :204 (120 Byte = sizeof statfs) | ja | |
| 57 | fstatfs (138) | S/LinuxSyscallsSoft.cs:183-195, :204 | ja | |
| 58 | inotify_init (253), inotify_init1 (294) | S/LinuxSyscallsSoft.cs:86 (Flags), :96-100 (EMFILE schliesst Objekt) | ja | |
| 59 | inotify_add_watch (254) | S/LinuxSyscallsSoft.cs:113 (Maske), :118-127 (fd), :129 (Pfad ueber Resolve) | ja | |
| 60 | inotify_rm_watch (255) | S/LinuxSyscallsSoft.cs:157-165 | ja | |
| 61 | epoll_create (213), epoll_create1 (291), epoll_ctl (233) | nur Verteilung S/LinuxSyscallsSoft.cs:61-63 | n.a. | (Handler in LinuxEpoll.cs, ausserhalb) |
| 62 | timerfd_create (283), timerfd_settime (286), timerfd_gettime (287) | nur Verteilung S/LinuxSyscallsSoft.cs:64-66 | n.a. | (Handler in LinuxTimerFd.cs, ausserhalb) |
| 63 | Dispatch, Ausnahmen | ProjektZeh/Runtime/CosmosLinuxRun.cs:1273 (Aufruf), :1286-1292 (catch -> LeaveAll) | n.a. | Keine Ausnahme aus Benutzerargumenten in den neun Dateien gefunden. Folge einer Ausnahme waere Abbruch des ganzen Laufs (alle Prozesse), nicht des Kernels. |

#### Zusammenfassung

- Abgedeckt: 85 Syscall-Nummern in 63 Zeilen (davon 26 Nummern nur als Verteilung: Sockets 16, epoll 6, timerfd 3, rseq 1).
- P1: keiner gefunden.
- P2: (a) clone/clone3 mit CLONE_SETTLS und nicht kanonischem tls (Nr. 7, 8); (b) Terminal-read/poll nicht durch kill, exit_group
  oder Signal unterbrechbar, Haenger bis zur naechsten Taste (Nr. 1, 37).
- Alle Laengen/Zaehler vor der zentralen Schicht sind begrenzt oder ueberlaufsicher geprueft; keine `(int)`-Kuerzung einer
  Benutzerlaenge vor einer Obergrenze, keine ungebremste Allokation, keine Mehrfachlesung eines Benutzerwerts mit Folgen.

### n5j-B: Datei-Syscalls, Pruefung der Handler-Arithmetik (vor der zentralen Schicht)

Basis: Worktree /home/peter/zehos-n5j, nur gelesen. Zentrale Schicht (LinuxUserProcess TryRead/TryWrite/TryReadCString, UserRange.Contains) gilt als geprueft und wird nur zitiert.
Pfade relativ zum Repo-Wurzelverzeichnis; `S/` = `ProjektZeh/Processes/Syscalls/`, `V/` = `ProjektZeh/Processes/Vfs/`.
Projekt ohne `CheckForOverflowUnderflow` (kein csproj/props setzt es): Arithmetik ist unchecked, OverflowException also nur bei `checked`/Convert (nicht gefunden).

#### Uebersicht Syscalls

| Nr | Aufruf | Pruefstelle (Datei:Zeile) | ueberlaufsicher | Befund |
|---|---|---|---|---|
| 2 | open | S/LinuxFileSyscalls.cs:38,73-109; Pfad S/LinuxPath.cs:89-100 (TryReadCString max 4095 + 4096-Byte-Probe) | ja | |
| 257 | openat | S/LinuxFileSyscalls.cs:39,73; dirfd S/LinuxPath.cs:45-59 | ja | |
| 3 | close | S/LinuxFileSyscalls.cs:40,111-123; ReleaseIfUnused 129-174 (Scan 0..1023 = LinuxUserProcess.MaxDescriptors) | ja | |
| 0 | read | S/LinuxFileSyscalls.cs:176-199 (count auf MaxRw=0x7ffff000 begrenzt), ReadToUser 206-248 (Puffer min(count,64 KiB), `buf+done<buf`, Rueckseek bei EFAULT) | ja | |
| 19 | readv | S/LinuxFileSyscalls.cs:250-268 (cnt>1024 -> EINVAL vor `new ulong[cnt]`), ReadvFrom 272-318 (iov+i*16 Ueberlauf, je len und Summe <= MaxRw, iov nur einmal gelesen) | ja | |
| 17 | pread64 | S/LinuxFileSyscalls.cs:320-360 (offset<0 -> EINVAL, count<=MaxRw, Position gesichert/zurueckgesetzt) | ja | P3: offset+count wird nicht auf Ueberlauf geprueft (Linux rw_verify_area: -EINVAL). Trigger: pread64(fd, buf, 100, 0x7FFFFFFFFFFFFFF0) liefert 0 statt -EINVAL. Keine Folge fuer Kernel (ReadAt/CopyLocked kappen auf Dateigroesse). |
| 18 | pwrite64 | S/LinuxFileSyscalls.cs:368-425, Ueberlaufpruefung 396-400; Speicher V/MemoryFileStore.cs:366-401 (EFBIG ab MaxFileBytes), memfd S/LinuxMemFile.cs:322 | ja | |
| 295 | preadv | S/LinuxFileSyscalls.cs:46,391-394 (cnt<=1024), dann ReadvFrom 272 | ja | |
| 296 | pwritev | S/LinuxFileSyscalls.cs:47,391; WritevTo S/LinuxSyscalls.cs:183-230 | ja | P3: kein offset+Summe-Ueberlaufcheck wie bei pwrite64 (397 nur `!vector`). Trigger: pwritev(fd, iov{len=16}, 1, 0x7FFFFFFFFFFFFFF8) -> -EFBIG/-EINVAL aus dem Speicher statt -EINVAL; abgefangen in MemoryFileStore.WriteAt / LinuxMemFile.Write:322. |
| 77 | ftruncate | S/LinuxFileSyscalls.cs:427-442 (length<0 -> EINVAL); V/LinuxOpenFiles.cs:323-332; MemoryFileStore.SetLength 405-420 (EFBIG); memfd S/LinuxMemFile.cs:396-420 (EFBIG ab _maxBytes, Frames lazy) | ja | |
| 74/75 | fsync / fdatasync | S/LinuxFileSyscalls.cs:444-454 | n.a. | |
| 8 | lseek | S/LinuxFileSyscalls.cs:456-488; Dateien V/LinuxOpenFiles.cs:125-150 (NewPosition, EOVERFLOW); memfd S/LinuxMemFile.cs:354-366; /proc S/LinuxProcFiles.cs:779-796 | ja (unchecked Wrap faellt auf <0 -> EINVAL) | P3: Verzeichnis-Zweig 477 `file.DirIndex + offset` ohne Ueberlaufpruefung; Trigger lseek(dirfd, LONG_MAX, SEEK_SET); lseek(dirfd, 1, SEEK_CUR) -> Wrap negativ -> -EINVAL statt -EOVERFLOW. Kein Kernelschaden. |
| 32 | dup | S/LinuxFileSyscalls.cs:52,490-504 | ja | |
| 33 | dup2 | S/LinuxFileSyscalls.cs:53,506-528 (newFd 0..1023) | ja | |
| 292 | dup3 | S/LinuxFileSyscalls.cs:54-60 | ja | |
| 72 | fcntl F_DUPFD / F_DUPFD_CLOEXEC | S/LinuxFileSyscalls.cs:539-542 -> DoDup 498 | nein (Kuerzung) | P3: `(int)arg` kuerzt das 64-Bit-Argument; Trigger fcntl(0, F_DUPFD, 0x100000000) liefert neue Nummer >=0 statt -EINVAL (Linux: arg >= RLIMIT_NOFILE -> EINVAL). Harmlos. |
| 72 | fcntl F_GETFD/F_SETFD/F_GETFL/F_SETFL | S/LinuxFileSyscalls.cs:543-566 | n.a. | |
| 72 | fcntl F_ADD_SEALS/F_GET_SEALS | S/LinuxFileSyscalls.cs:549-553; S/LinuxMemFile.cs:272-294 (unbekannte Bits EINVAL) | ja | |
| 72 | fcntl F_SETPIPE_SZ/F_GETPIPE_SZ | S/LinuxFileSyscalls.cs:574 (default -EINVAL); Pipe fest 64 KiB S/LinuxPipe.cs:76 | n.a. | P3: nicht unterstuetzt (-EINVAL), Abweichung von Linux. |
| 72 | fcntl F_GETLK/F_SETLK/F_SETLKW, F_OFD_* | S/LinuxFileLockSyscalls.cs:67-132 (32-Byte-struct flock, einmal gelesen), LockRange 191-250 (start/len-Ueberlauf -> EOVERFLOW, first<0 -> EINVAL, negatives len), Rueckschrieb 120-131 (32 Byte) | ja | P2: Sperrtabelle unbegrenzt und laufweit geteilt. S/LinuxFileLocks.cs:28 (`List<Range>`), Einfuegen 118/162 ohne Obergrenze; FindConflict/TrySet linear (85, 107, 142) unter der laufweiten FileGate (= LinuxOpenFiles, LinuxUserProcess.cs:154). Trigger: Schleife i=0..N fcntl(fd, F_SETLK, {F_WRLCK, SEEK_SET, start=2*i, len=1}) -> N Range-Objekte auf dem Kernel-Heap (Kernel-OOM moeglich) und O(N^2) Zeit unter FileGate, blockiert alle Dateiaufrufe aller Prozesse des Laufs. Linux begrenzt ueber memcg-Accounting der file_lock-Objekte. |
| 72 | fcntl F_SETLKW (Warten) | S/LinuxFileLockSyscalls.cs:31-60 | n.a. | P3: Verklemmung zweier Prozesse wird nicht erkannt (kein -EDEADLK), Warten bis Signal/Abbruch; in LINUX_ABI.md dokumentiert. |
| 73 | flock | S/LinuxFileLockSyscalls.cs:141-185 (ganze Datei, ein Bereich je offene Datei) | ja | |
| 79 | getcwd | S/LinuxFileSyscalls.cs:683-693 (size < Laenge+NUL -> ERANGE, schreibt nie mehr als size) | ja | P3: kein -ENAMETOOLONG bei cwd > PATH_MAX (cwd kann durch tiefe Verzeichnisse laenger werden). |
| 80 | chdir | S/LinuxFileSyscalls.cs:695-722 | ja | |
| 81 | fchdir | S/LinuxFileSyscalls.cs:724-741 | ja | |
| 22 | pipe | S/LinuxFileSyscalls.cs:66,584-619 (8 Byte Rueckschrieb, bei EFAULT beide Nummern frei) | ja | P3: Pipepuffer (bis 64 KiB je Pipe, S/LinuxPipe.cs:234-258) liegen auf dem Kernel-Heap und zaehlen nicht gegen LinuxFrameBudget; je Prozess bis ~512 Pipes x 64 KiB = 32 MiB. Linux zaehlt pipe-user-pages. Erledigt mit Review #862 Befund 20: LinuxBufferBudget (64 MiB je Lauf fuer Socket- und Pipe-Puffer). |
| 293 | pipe2 | S/LinuxFileSyscalls.cs:67,586 (Flags nur O_CLOEXEC/O_NONBLOCK) | ja | wie pipe |
| 319 | memfd_create | S/LinuxFileSyscalls.cs:627-661 (Name max 249 Byte, Flags geprueft); Groesse S/LinuxMemFile.cs:306-351 (Ueberlauf 322, EFBIG 327, Frames ueber Budget) | ja | |
| 4 | stat | S/LinuxFileMetaSyscalls.cs:34,134-166; WriteStat 60-78 (144 Byte) | ja | |
| 6 | lstat | S/LinuxFileMetaSyscalls.cs:35 | ja | |
| 5 | fstat | S/LinuxFileMetaSyscalls.cs:36,93-132 | ja | |
| 262 | newfstatat | S/LinuxFileMetaSyscalls.cs:37,136-151 (Flags geprueft, AT_EMPTY_PATH) | ja | |
| 21 | access | S/LinuxFileMetaSyscalls.cs:38,168-183 (mode & ~7 -> EINVAL) | ja | |
| 269 | faccessat | S/LinuxFileMetaSyscalls.cs:39-40 | ja | |
| 439 | faccessat2 | S/LinuxFileMetaSyscalls.cs:40 | ja | P3: Flags (A3) werden ignoriert: unbekannte Bits kein -EINVAL, AT_SYMLINK_NOFOLLOW folgt trotzdem, AT_EMPTY_PATH mit "" -> -ENOENT. Trigger faccessat2(AT_FDCWD, "x", F_OK, 0x8000) -> 0. |
| 217 | getdents64 | S/LinuxFileMetaSyscalls.cs:185-242 (cap=min(count,MaxRw), Puffer <=64 KiB, reclen-Grenze 216, schreibt nur `used` <= count) ; ReadDir V/LinuxOpenFiles.cs:442ff (index<0 EINVAL, Ende), /proc/self/fd S/LinuxSyscallsStart.cs:209-245 | ja | |
| 89 | readlink | S/LinuxFileMetaSyscalls.cs:42,244-281 ((long)size<=0 -> EINVAL; n=min(len,size,MaxRw), ohne NUL) | ja | P3: Linux nimmt bufsiz als int; size=0x100000000 -> Linux -EINVAL, hier normales Ergebnis. Harmlos. |
| 267 | readlinkat | S/LinuxFileMetaSyscalls.cs:43 | ja | wie readlink |
| 87 | unlink | S/LinuxFileMetaSyscalls.cs:44,283-308 | ja | |
| 263 | unlinkat | S/LinuxFileMetaSyscalls.cs:45,285 (Flags geprueft) | ja | |
| 84 | rmdir | S/LinuxFileMetaSyscalls.cs:46 | ja | |
| 83 | mkdir | S/LinuxFileMetaSyscalls.cs:47,310-314 | ja | |
| 258 | mkdirat | S/LinuxFileMetaSyscalls.cs:48 | ja | |
| 82 | rename | S/LinuxFileMetaSyscalls.cs:49,316-337 | ja | |
| 264 | renameat | S/LinuxFileMetaSyscalls.cs:50 | ja | |
| 316 | renameat2 | S/LinuxFileMetaSyscalls.cs:51 (Flags !=0 -> EINVAL) | ja | P3: RENAME_NOREPLACE/EXCHANGE nicht umgesetzt (dokumentiert). |
| 88 | symlink | S/LinuxFileMetaSyscalls.cs:52,339-354 (Ziel max 4095 Byte) | ja | P3: Ziel ohne NUL in 4096 Byte -> -EFAULT statt -ENAMETOOLONG (342-345). Trigger symlink(<5000 x 'a'>, "l"). |
| 266 | symlinkat | S/LinuxFileMetaSyscalls.cs:53 | ja | wie symlink |
| 90 | chmod | S/LinuxFileModeSyscalls.cs:24,34-56 | ja | |
| 91 | fchmod | S/LinuxFileModeSyscalls.cs:25 | n.a. | |
| 268 | fchmodat | S/LinuxFileModeSyscalls.cs:26 | ja | |
| 452 | fchmodat2 | S/LinuxFileModeSyscalls.cs:27,36 (Flags geprueft) | ja | P3: AT_EMPTY_PATH akzeptiert, aber Pfad "" -> Resolve -ENOENT (S/LinuxPath.cs:39-42). |
| 86 | link | S/LinuxFileModeSyscalls.cs:28,58-103 (immer -EPERM nach Pruefungen) | ja | |
| 265 | linkat | S/LinuxFileModeSyscalls.cs:29,60 (Flags geprueft) | ja | |

#### Hilfspfade (aus den Handlern erreicht)

| Nr | Aufruf | Pruefstelle (Datei:Zeile) | ueberlaufsicher | Befund |
|---|---|---|---|---|
| - | Pfadlesen (alle Pfad-Syscalls) | S/LinuxPath.cs:89-100 (max 4095 Zeichen + NUL, sonst ENAMETOOLONG/EFAULT; 4096-Byte-Probe fest) ; Normalize 106-138 (kein Ausbruch ueber "/") | ja | |
| - | /proc-Dateien (open/stat/access/read/lseek) | S/LinuxProcFiles.cs:118-160 (TryOpen), 372-402 (Parse/SplitPid: int.TryParse, max 10 Ziffern), Read 755-777 ((int)_pos nur nach _pos < Laenge), Seek 779-796 | ja | |
| - | memfd read/write/lseek/ftruncate | S/LinuxMemFile.cs:296-420, CopyLocked 826-858 (Lesen auf _size-at gekappt, Max(0,...)), CutLocked (nur bei length<_size<=_maxBytes) | ja | |
| - | Pipe read/write | S/LinuxPipe.cs:130-258 (Ring, Capacity 65536, Wachstum gekappt 245; nach Leser-close kein Append wegen EPIPE 197) | ja | |
| - | Regulaere Datei (Speicher) | V/LinuxOpenFiles.cs:216-269; V/MemoryFileStore.cs:344-430 ((int)offset nur nach offset<Length bzw. <MaxFileBytes) | ja | |

#### Zusammenfassung
- 50 Syscall-Nummern abgedeckt (24 in LinuxFileSyscalls, 20 in LinuxFileMetaSyscalls, 6 in LinuxFileModeSyscalls), fcntl zusaetzlich nach Unterbefehlen.
- Kein P1 gefunden. Keine aus Benutzerargumenten erreichbare Exception, keine Allokation mit Benutzergroesse ohne Kappung (Puffer <= 64 KiB bzw. MaxIov=1024), kein Rueckschreiben ueber die Benutzerpufferlaenge, iov und struct flock werden genau einmal gelesen (kein Double-Fetch).
- 1 x P2: unbegrenzte, laufweit geteilte Sperrtabelle (fcntl F_SETLK/F_OFD_SETLK) -> Kernel-Heap-Erschoepfung und O(N^2) unter der laufweiten FileGate.
- Rest P3 (Abweichungen).

### n5j-C: Socket-Syscalls, Pruefung der Benutzerzeiger und -laengen vor der zentralen Schicht

Grundlage: Worktree `/home/peter/zehos-n5j`, nur gelesen. Die zentrale Schicht (`ProjektZeh/Processes/LinuxUserProcess.cs` TryRead/TryWrite/CanWrite,
UserRange.Contains bis ElfLoader.UserEnd, ueberlaufsicher, Seitenrechte vor dem Kopieren) gilt als geprueft und wird nur zitiert.
Abgedeckt: 16 Aufrufe (socket 41, connect 42, accept 43, sendto 44, recvfrom 45, sendmsg 46, recvmsg 47, shutdown 48, bind 49, listen 50,
getsockname 51, getpeername 52, socketpair 53, setsockopt 54, getsockopt 55, accept4 288), jeweils AF_UNIX und AF_INET.
Pfade relativ zum Repo-Wurzelverzeichnis; `S/` = `ProjektZeh/Processes/Syscalls/`.

Alle `new byte[(int)x]` mit Benutzergroesse sind vorher begrenzt (sockaddr_un <= 110, Hilfsdaten <= 20480, Seqpacket <= 212992, Stream-Stueck <= 64 KiB,
UDP <= 65507, Empfangspuffer <= 212992, iovec-Felder <= 1024, SCM_RIGHTS-Antwort <= 16+4*253). Keine erreichbare ArgumentOutOfRange-, Overflow- oder
IndexOutOfRange-Ausnahme gefunden; `LinuxUnixSocket.Connect` (InvalidOperationException) ist durch IsConnected/_connecting/Typpruefung abgeschirmt.

| Nr | Aufruf | Pruefstelle | ueberlaufsicher | Befund |
| --- | --- | --- | --- | --- |
| 1 | Verteiler (alle) | S/LinuxSyscallsSocket.cs:35-57 | ja | fd/level/name/flags als `(int)` wie Linux; addrlen bei bind/connect als `(uint)`, bei AF_INET danach `(int)` (S/LinuxSyscallsInet.cs:124,188) |
| 2 | socket | S/LinuxSyscallsUnixBind.cs:16-57, S/LinuxSyscallsInet.cs:17-44 | n.a. | P3: Typ 11..15 (`type & 0xf`) liefert -ESOCKTNOSUPPORT statt -EINVAL (Linux __sock_create: type >= SOCK_MAX). Trigger: socket(AF_UNIX, 11, 0) |
| 3 | socketpair | S/LinuxSyscallsSocket.cs:67-134 | ja | sv: `svPtr+8<svPtr` und CanWrite vor dem Anlegen (95), Rueckbau bei TryWrite-Fehler (123-130) |
| 4 | bind (AF_UNIX) | S/LinuxSyscallsUnixBind.cs:60-75,77-144; S/LinuxUnixNames.cs:50-73 | ja | Laenge 2..110 vor `new byte[(int)len]`, `addr+len` Ueberlauf geprueft; sun_path ohne NUL bis Laenge, abstrakt mit fuehrendem NUL korrekt |
| 5 | bind (AF_INET) | S/LinuxSyscallsInet.cs:52-86,122-147 | ja | len 0..128 als int, stackalloc 128; P3: Port < 1024 ohne Rechtepruefung (Linux -EACCES ohne CAP_NET_BIND_SERVICE), S/LinuxInetPorts.cs:40-48 |
| 6 | listen | S/LinuxSyscallsUnixBind.cs:146-150; S/LinuxUnixSocket.Listen.cs:98-122; S/LinuxSyscallsInet.cs:166-180 | ja | backlog negativ -> 0, max 4096. P3: listen auf socketpair-SOCK_DGRAM liefert -EINVAL statt -EOPNOTSUPP |
| 7 | connect (AF_UNIX) | S/LinuxSyscallsUnixBind.cs:152-223 | ja | len <= 2 -EINVAL, sonst wie bind; Typvergleich verhindert Connect-Ausnahme |
| 8 | connect (AF_INET, TCP) | S/LinuxSyscallsInet.cs:186-281; S/LinuxUnixSocket.Listen.cs:131-223 | ja | **P2**: nichtblockierendes connect bei vollem Rueckstand stellt mit `overfill` trotzdem an (Listen.cs:185-192); schliesst der Verbindende sein fd, bleibt das Server-Ende samt Client, Link und Kanaelen in `_pending` des Lauschenden haengen. Keine Grenze: Kernel-Heap waechst unbegrenzt (Kommentar "begrenzt durch Dateideskriptoren" trifft nach close nicht zu). Trigger: l=socket(AF_INET,SOCK_STREAM); bind 127.0.0.1:P; listen(l,0); Schleife { c=socket(AF_INET,SOCK_STREAM\|SOCK_NONBLOCK); connect(c,127.0.0.1:P) -> -EINPROGRESS; close(c) } ohne accept. Auch der Lauschende eines anderen Prozesses des Laufs ist als Ziel nutzbar |
| 9 | connect (AF_INET, UDP) | S/LinuxSyscallsInet.cs:205-222,284-302 | ja | |
| 10 | accept/accept4 | S/LinuxSyscallsUnixBind.cs:225-291,332-348 | ja | flags geprueft; *addrlen vorab gelesen (241) und in WriteName/WriteInetName erneut gelesen (353, Inet.cs:91): Doppel-Lesen, aber jeweils neu geprueft, Schreiben <= min(*addrlen,111/16). P3: Fehler beim Zurueckschreiben (zweites Lesen negativ, oder addr zwischendurch per munmap entzogen) liefert -EINVAL/-EFAULT, die neue Nummer bleibt aber eingetragen (Linux do_accept: fput + put_unused_fd, keine Nummer) -> fd-Leck. Trigger: Thread B setzt *addrlen=-1 zwischen Zeile 241 und 283. P3: accept auf UDP -EINVAL statt -EOPNOTSUPP |
| 11 | getsockname/getpeername | S/LinuxSyscallsUnixBind.cs:293-367; S/LinuxSyscallsInet.cs:89-120,326-341 | ja | lenPtr 0 -EFAULT, negativ -EINVAL, schreibt hoechstens *addrlen Bytes, meldet volle Laenge (wie move_addr_to_user). Doppel-Lesen von *addrlen harmlos (zweite Pruefung massgeblich) |
| 12 | sendto (Unix) | S/LinuxSyscallsSocket.cs:608-634,387-434 | ja | len auf MaxRw gekuerzt, Seqpacket > 212992 -EMSGSIZE vor `new byte`. P3: Unix-Stream mit addr!=0 und addrlen=0 liefert -EISCONN/-EOPNOTSUPP (Linux: msg_namelen 0 -> kein Fehler); addrlen > 128 nicht -EINVAL; bei socketpair-SOCK_DGRAM wird eine Zieladresse still uebergangen |
| 13 | sendto (UDP) | S/LinuxSyscallsInet.cs:390-404,347-388; S/LinuxUnixSocket.Inet.cs:298-326 | ja | len > 65507 -EMSGSIZE vor `new byte[(int)len]`; addrlen `(int)` wie Linux; Eingang des Ziels <= 212992 inkl. 512 Aufschlag (Inet.cs:369) |
| 14 | sendmsg: msghdr | S/LinuxSyscallsSocket.cs:312-349 | ja | 56 Bytes einmal gelesen, keine Doppel-Lesung. P3: Unix-Stream prueft msg_namelen auch bei msg_name=NULL (346) -> -EOPNOTSUPP/-EISCONN; Linux __copy_msghdr setzt namelen dann 0. Trigger: sendmsg(stream, {msg_name=NULL, msg_namelen=16, iov...}) |
| 15 | sendmsg: iovec | S/LinuxSyscallsSocket.cs:137-168,171-194 | ja | iovlen > 1024 -EMSGSIZE vor Allokation; Summe ohne Ueberlauf (jede Laenge <= MaxRw vor Addition). P3: Summe > 0x7ffff000 liefert -EINVAL, Linux kuerzt auf MAX_RW_COUNT (nur len > SSIZE_MAX -EINVAL). Trigger: 2 iov je 0x40000000 |
| 16 | sendmsg: Hilfsdaten/SCM_RIGHTS | S/LinuxSyscallsSocket.cs:223-310 | ja | controllen > 20480 -ENOBUFS vor `new byte[(int)]`; `control+len` Ueberlauf geprueft; cmsg_len < 16 oder > Rest -EINVAL; `(int)len` nach Pruefung sicher; CMSG_ALIGN kann nur ueber das Ende hinaus fuehren (Schleife endet); fd-Anzahl <= 253 nach Sammeln (Liste max. ~5120); negative fd -> GetDescriptor null -> -EBADF |
| 17 | sendmsg/Close: SCM_RIGHTS-Kette | S/LinuxUnixSocket.cs:498-507, 37-46; ProjektZeh/Processes/LinuxUserProcess.cs:814-818; S/LinuxFileSyscalls.cs:154-157 | n.a. | **P1**: Freigabe ist synchron rekursiv: Socket.Close -> LinuxSocketFds.Release -> ReleaseInFlight -> ReleaseIfUnused -> Socket.Close des mitgeschickten Sockets -> ... Tiefe = vom Programm gebaute Kettenlaenge, unbegrenzt (Linux: fput verzoegert, kein Rekursionspfad). Stapelueberlauf im Kernel. Trigger: (a0,a1)=socketpair; fuer i=1..N { (b0,b1)=socketpair; sendmsg(b0, SCM_RIGHTS[a1]); close(a0); close(a1); a0=b0; a1=b1 } ; close(a1) (oder Prozessende). Je Schritt nur 4 fds gleichzeitig offen, N z.B. 100000 |
| 18 | sendmsg: in-flight ohne Grenze | S/LinuxSyscallsSocket.cs:287-306; S/LinuxUnixSocket.cs:498-500 | n.a. | **P2**: Kreise (Socket traegt sich selbst) werden nie freigegeben (dokumentierte Grenze, docs/LINUX_ABI.md:426-427), und es gibt keine Obergrenze fuer unterwegs gehaltene Dateien (Linux too_many_unix_fds: RLIMIT_NOFILE je Benutzer). Ein Prozess leakt unbegrenzt Kernel-Heap inkl. gehaltener Dateien (z.B. memfd mit Inhalt). Trigger: Schleife { socketpair(sv); sendmsg(sv[0], SCM_RIGHTS[sv[0],sv[1]]); close(sv[0]); close(sv[1]) } |
| 19 | sendmsg (UDP) | S/LinuxSyscallsSocket.cs:332-367 | ja | msg_namelen int, negativ -EINVAL, min 128; total <= 65507 vor `new byte[(int)total]` |
| 20 | recvfrom (Unix) | S/LinuxSyscallsSocket.cs:636-694 | ja | n = min(len, 212992), CanWrite vor dem Warten. P3: addr!=0 und addrlen=NULL wird still uebergangen (Linux -EFAULT); *addrlen negativ wird auf 0 geklemmt (382) statt -EINVAL |
| 21 | recvfrom (UDP) | S/LinuxSyscallsInet.cs:429-466,107-120 | ja | n <= 65507, Namenspuffer vorab geprueft, Schreiben <= min(*addrlen,16). P3: addr!=0 mit addrlen=NULL still uebergangen (438) |
| 22 | recvmsg: msghdr/iovec | S/LinuxSyscallsSocket.cs:436-468 | ja | msghdr TryRead+CanWrite; iovec wie Nr. 15; jedes iov per CanWrite vor dem Warten; tmp <= 212992 |
| 23 | recvmsg: msg_name | S/LinuxSyscallsSocket.cs:511-526, S/LinuxSyscallsUnixBind.cs:373-389; S/LinuxSyscallsInet.cs:469-495 | ja | Schreiben <= min(msg_namelen, 111/16). P3: msg_namelen negativ wird zu 0 statt -EINVAL (Linux __copy_msghdr) |
| 24 | recvmsg: SCM_RIGHTS-Zustellung | S/LinuxSyscallsSocket.cs:543-606 | ja | room = (controllen-16)/4 als ulong, min 253 -> geschriebene Bytes <= controllen; controlOut <= controllen. P3: Schreibfehler auf msg_control liefert -EFAULT, obwohl die Daten schon verbraucht sind (Linux: MSG_CTRUNC, Datenlaenge zurueck) |
| 25 | recvmsg/recv: Warteschlangen | S/LinuxUnixSocket.cs:212-293; S/LinuxUnixSocket.Inet.cs:359-381 | ja | Je Richtung <= 212992 inkl. 512 Aufschlag je Nachricht, leere <= 256, Dgram <= 10; UDP-Eingang ebenso begrenzt |
| 26 | shutdown | S/LinuxSyscallsSocket.cs:696-705; S/LinuxUnixSocket.cs:427-452 | n.a. | how 0..2. P3: unverbundenes oder lauschendes AF_UNIX-Socket -ENOTCONN, Linux unix_shutdown liefert 0; verbundenes UDP (connect) ebenfalls -ENOTCONN statt 0 |
| 27 | getsockopt | S/LinuxSyscallsSocket.cs:707-791; S/LinuxSyscallsInet.cs:498-525 | ja | *optlen int, negativ -EINVAL, n = min(len, size<=12), stackalloc 12. P3: SO_PEERCRED meldet uid/gid des Aufrufers statt der Gegenseite (783-784; alle Prozesse eine UID) |
| 28 | setsockopt (Unix) | S/LinuxSyscallsSocket.cs:794-813 | n.a. | P3: optval/optlen gar nicht geprueft; setsockopt(fd, SOL_SOCKET, SO_SNDBUF, NULL, 0) liefert 0 (Linux -EINVAL bei optlen < 4, sonst -EFAULT) |
| 29 | setsockopt (AF_INET) | S/LinuxSyscallsInet.cs:531-558 | ja | liest genau 4 Bytes. P3: optlen als ulong statt int; optlen=0xFFFFFFFF (int -1) oder 0x1_0000_0000 wird angenommen, Linux -EINVAL |
| 30 | Namen/Ports (bind, close) | S/LinuxUnixNames.cs:150-174,233-265; S/LinuxInetPorts.cs:35-88 | ja | Ports <= 65535 Eintraege; abstrakte Namen an lebende Sockets gebunden. P3: Release durchsucht bei jedem close beide Namenstabellen des Laufs unter globaler Sperre (O(n)) |

### n5j-D: Pruefung Zeiger/Laengen/Adressen – Speicher, Threads, Signale, Prozesse, epoll/eventfd/timerfd

Repo: /home/peter/zehos-n5j (nur gelesen). Pfade relativ zum Repo-Wurzelverzeichnis.
Abkuerzungen: LUP = ProjektZeh/Processes/LinuxUserProcess.cs, SC = ProjektZeh/Processes/Syscalls/.

#### Zentrale Schicht (TryRead/TryWrite/CanWrite/TryReadCString/CopyLocked)

| Nr | Aufruf | Pruefstelle (Datei:Zeile) | ueberlaufsicher | Befund |
|---|---|---|---|---|
| - | UserRange.Contains | ProjektZeh/Processes/Syscalls/IUserMemory.cs:29-37 | ja | `addr > end` zuerst, dann `length <= end - addr`: kein Wrap moeglich. Obergrenze UserEnd=0x7FFF_FFFF_F000. |
| - | CopyLocked (TryRead/TryWrite) | ProjektZeh/Processes/LinuxUserProcess.cs:1602-1652 | ja | P3 Teilschreiben: Kommentar Z.1615 verspricht "nichts halb geschrieben", aber PagesAllowLocked prueft nur die Karte. Schlaegt Populate mitten im Bereich fehl (Frame-Mangel/Prozessgrenze, oder Dateiseite hinter EOF bzw. Lesefehler = busError), sind die vorderen Seiten schon beschrieben und der Aufruf meldet -EFAULT. Trigger: Puffer, dessen 2. Seite in einer MAP_PRIVATE-Dateiabbildung hinter dem Dateiende liegt: read(pipe, buf_ende_seite1-16, 32) -> 16 Bytes geschrieben, Pipe-Daten verbraucht, Rueckgabe -EFAULT (Linux: Kurzlaenge 16). Datenverlust bei Pipes/Sockets. |
| - | CanWrite | LUP:1458-1469 | ja | vfork-Delegation korrekt; length 0 -> true. |
| - | TryReadCString | LUP:1471-1503 | ja | `addr > ulong.MaxValue - i` sichert Wrap, `max<0` abgewiesen. P3: zu lange Zeichenkette (kein NUL innerhalb max) liefert false -> Aufrufer melden -EFAULT statt -ENAMETOOLONG/-E2BIG. Je Byte ein Lock/Copy (Leistung, kein Fehler). |
| - | vfork-Delegation | LUP:1591-1594, 1124-1127, 1162-1166, 1187-1190, 1213-1216, 1317-1320, 1344-1347, 1460-1463 | n.a. | Alle Speicherwege delegieren an `_vforkOf`; DestroyMemory im vfork-Kind wirkungslos (LUP:1563). Kein Befund. |
| - | Rueckkehr in Ring 3 | Cosmos UserModeX64.IsValid (RIP/RSP < 0x8000_0000_0000_0000, CS/SS fest, RFLAGS-Maske) | ja | Jede Rueckkehr (auch rt_sigreturn, clone-Stack) wird von Cosmos geprueft; ungueltig -> Thread verlaesst Ring 3 (kein Ring-0-#GP). |

#### Syscalls

| Nr | Aufruf | Pruefstelle (Datei:Zeile) | ueberlaufsicher | Befund |
|---|---|---|---|---|
| 9 | mmap | SC/LinuxSyscalls.cs:236-282 (len==0, Offset-Ausrichtung, `len > ulong.MaxValue-0xfff`, MAP_FIXED `addr > 2^47`, `flen > 2^47-addr`); LUP:1173-1183, 1198-1209 (MinAddress, InUserRange); ProjektZeh/Processes/AddressSpaceMap.cs:50-90, 176-204 | ja | P3: MAP_FIXED unter MinAddress liefert -ENOMEM (Linux -EPERM). Dateiabbildung: Offset+Laenge in SC/LinuxSyscalls.cs:357/383/408 gegen LONG_MAX bzw. 2^47 geprueft. Hint wird ignoriert (immer MmapBase), daher keine Kernelhaelfte erreichbar. |
| 10 | mprotect | SC/LinuxSyscalls.cs:565-584; LUP:1355-1422; ProjektZeh/Processes/LinuxUserProcessShared.cs:101-117 | ja | len, addr <= 2^47 vor dem Aufrunden -> kein Wrap; Karte verlangt volle Abdeckung. |
| 11 | munmap | SC/LinuxSyscalls.cs:555-563; LUP:1328-1340; LUP:1748-1789 | ja | P3: Fehler (z.B. vm.max_map_count beim Teilen) meldet -EINVAL statt -ENOMEM. |
| 12 | brk | SC/LinuxSyscalls.cs:65-72; LUP:1135-1158 | ja | `newBrk < _brkStart || > UserEnd`; PageUp(UserEnd) wrappt nicht. |
| 25 | mremap | SC/LinuxSyscallsLimits.cs:54-95 | ja | Groessen/Adresse <= 2^47 vor Aufrunden; nur Verkleinern (Abweichung dokumentiert). |
| 26 | msync | SC/LinuxSyscallsMore.cs:649-669; LinuxUserProcessShared.cs:223-254 | ja | Wrap (flen==0) -> 0; `addr > MaxValue-len` geprueft. |
| 28 | madvise | SC/LinuxSyscallsMore.cs:671-708; LUP:1224-1234 | ja | P3: DONTNEED auf unbelegten Bereich liefert 0 (Linux -ENOMEM). |
| 13 | rt_sigaction | SC/LinuxSyscallsMore.cs:297-; LUP:702-708 | ja | sigsetsize==8, 1<=sig<=64; unter _threadGate. |
| 14 | rt_sigprocmask | SC/LinuxSyscallsMore.cs:381-421 | ja | KILL/STOP-Bits ausmaskiert. |
| 127 | rt_sigpending | SC/LinuxSyscallsMore.cs:427-449 | ja | sigsetsize <=128, Kopie min(size,8). |
| 130 | rt_sigsuspend | SC/LinuxSyscallsStart.cs:103-124 | ja | |
| 15 | rt_sigreturn | ProjektZeh/Processes/LinuxSignals.cs:517-578 | ja | Rahmen per TryRead (Rsp-8, Unterlauf geprueft); RFLAGS nur FixFlags; CS/SS nicht uebernommen; MXCSR gegen MXCSR_MASK maskiert (kein fxrstor-#GP). RIP/RSP in Kernelhaelfte/nichtkanonisch faengt Cosmos IsValid ab. P3: Prozess endet dann ueber "ungueltige Register" statt SIGSEGV-Zustellung. |
| 131 | sigaltstack | SC/LinuxSyscallsMore.cs:451-505; LinuxSignals.cs:589-626, 747-775 | ja | sp+size darf ueberlaufen (wie Linux ungeprueft), aber Setup (LinuxSignals.cs:606/618-627) prueft fpAddr/frame-Unterlauf und OnStack -> SIGSEGV statt Schreiben ausserhalb. P3: kein -EPERM, wenn sigaltstack waehrend Lauf auf dem Alternativstack aufgerufen wird (Linux: EPERM). |
| - | Signalrahmen (Zustellung) | LinuxSignals.cs:589-700 | ja | `sp = Rsp-128` mit Unterlaufpruefung; Schreiben ueber TryWrite (Kernelhaelfte -> false -> ForceSegv). Kein Befund. |
| 62 | kill | SC/LinuxSyscallsWait.cs:26-29; ProjektZeh/Processes/LinuxWait.cs:145-260 | ja | signal (uint)<=64, pid INT_MIN abgefangen. kill(-1) erreicht alle Prozesse des Laufs ausser Wurzel/sich selbst (Linux-Semantik). |
| 200/234 | tkill/tgkill | SC/LinuxSyscalls.cs:61-64; LUP:516-539 | ja | |
| 56 | clone | SC/LinuxSyscalls.cs:54-55; LUP:341-421; ProjektZeh/Processes/LinuxFork.cs:16-121; ProjektZeh/Processes/LinuxSpawn.cs:266-306 | nein (tls) | **P2** tls ungeprueft: LUP:388 (Thread) und LinuxFork.cs:63 (fork) uebernehmen `tls` ohne Pruefung (arch_prctl prueft dagegen, SC/LinuxSyscalls.cs:592). Beim Start ruft ProjektZeh/Runtime/CosmosLinuxRun.cs:1124 bzw. :1690 `UserMode.SetFsBase(tls)`, das bei tls >= 0x0000_8000_0000_0000 `ArgumentOutOfRangeException` wirft (Cosmos UserMode.cs:286-289). Folge: Ausnahme im Kernelthread, gefangen (CosmosLinuxRun.cs:1147/1704), setzt `run.Error` des ganzen Laufs und toetet den Prozess (Thread-Fall: LeaveProcess Killed), waehrend clone dem Aufrufer schon Erfolg gemeldet hat. Linux: -EPERM. Trigger: clone(CLONE_VM\|CLONE_FS\|CLONE_FILES\|CLONE_SIGHAND\|CLONE_THREAD\|CLONE_SYSVSEM\|CLONE_SETTLS, stack, 0, 0, tls=0x0000800000000000) bzw. clone(CLONE_SETTLS\|SIGCHLD, 0,0,0, 0xffff800000000000). parent/child_tid: TryWrite, Fehler ignoriert (wie Linux). stack: ungeprueft, aber Cosmos IsValid. |
| 435 | clone3 | SC/LinuxSyscallsSpawn.cs:56-99 | ja (ausser tls) | size 64..4096, stackalloc begrenzt; `stack > MaxValue-stackSize` geprueft; Zusatzbytes muessen 0 sein. **P2** wie clone: tls aus clone_args (Offset 56) ungeprueft -> gleicher Pfad. |
| 57 | fork | SC/LinuxSyscallsSpawn.cs:37-39; LinuxFork.cs:126-173 | ja | Eager-Kopie aller Frames unter _memGate, Budget des Kindes greift (ENOMEM). |
| 58 | vfork | SC/LinuxSyscallsSpawn.cs:32-35; LinuxSpawn.cs:266-306 | ja | |
| 59 | execve | SC/LinuxSyscallsSpawn.cs:101-170; LinuxSpawn.cs:309-548 | ja | argv/envp je max 32768 Eintraege, gesamt 2 MiB, je String 128 KiB; Zeigerfeld-Wrap geprueft. P3: `total += s.Length` zaehlt UTF-16-Zeichen statt Bytes (SC/LinuxSyscallsSpawn.cs:163): mit 3-Byte-UTF-8-Zeichen passen ~6 MiB statt 2 MiB. P3: ueberlanger String -> -EFAULT statt -E2BIG. P3: LinuxSpawn.cs:390 faengt nur ElfLoadException; jede andere Ausnahme aus ElfLoader.Load laeuft bis CosmosLinuxRun.cs:1286 und beendet ueber LeaveAll den ganzen Lauf (ElfLoader selbst nicht in diesem Pruefumfang). P3: nicht-lazy Weg allokiert bis 128 MiB (LinuxSpawn.cs:530) im Kernelheap; OutOfMemoryException waere ebenso laufweit. |
| 60/231 | exit/exit_group | SC/LinuxSyscalls.cs:46-53; LUP:458-485, 887-907 | ja | clear_child_tid: LUP:502-514 TryWrite, Wake nur bei Erfolg. |
| 218 | set_tid_address | SC/LinuxSyscalls.cs:77-79 | ja | Wert erst beim Ende ueber TryWrite benutzt. |
| 273 | set_robust_list | SC/LinuxSyscalls.cs:84-85 | n.a. | P3: liefert 0, speichert nichts; robuste Mutexe eines beendeten Threads werden nie mit FUTEX_OWNER_DIED freigegeben (Warter haengen). |
| 202 | futex | SC/LinuxSyscallsMore.cs:911-990; ProjektZeh/Processes/LinuxThreads.cs:239-470 | ja | uaddr/uaddr2 4-Byte-Ausrichtung, Timeout nsec/sec geprueft, sec gesaettigt (`> long.Max/2e9`); val2/val (int) <0 -> EINVAL. P3: FUTEX_WAKE prueft uaddr nicht (Linux -EFAULT bei unbelegter Adresse). |
| 35/230 | nanosleep/clock_nanosleep | SC/LinuxSyscallsMore.cs:715-818; LinuxThreads.cs:Sleep | ja | Saettigung bei now+ns. |
| 61 | wait4 | SC/LinuxSyscallsWait.cs:36-69; LinuxWait.cs:74-120 | ja | |
| 247 | waitid | SC/LinuxSyscallsWait.cs:75-135 | ja | |
| - | Prozessbaum (wait4/Reap/exit) | ProjektZeh/Processes/LinuxSpawn.cs:199-219 (KeepOrphansReachable), 136 | n.a. | **P2** Ressourcen-Leck im Kernelheap: Ein beendeter Prozess, der beim Ernten noch ein lebendes Kind hat, wird in `root._orphanHolders` aufgenommen und **nie wieder entfernt** (einzige Remove-Stelle fehlt; nur Clear beim Umzug durch execve, LinuxSpawn.cs:873-879). Jedes LinuxUserProcess-Objekt behaelt Deskriptortabelle (1024 Eintraege), die AddressSpaceMap-Regionen (bis 65530) und die Kapazitaet des `_frames`-Dictionary. `Contains` (Z.214) ist O(n) -> quadratisch. Trigger (Doppel-fork-Schleife, wie `( cmd & )` in einer Shell): loop { pid=fork(); if(pid==0){ /*optional viele mmaps*/ if(fork()==0){ sleep(1); _exit(0);} _exit(0);} waitpid(pid,0,0); } -> je Iteration bleibt ein Prozessobjekt (KiB bis MiB) bis Laufende; erschoepft den Kernelheap fuer alle Prozesse. |
| 158 | arch_prctl (FsBase) | SC/LinuxSyscalls.cs:586-600; LUP:228-236 | ja | ARCH_SET_FS: `arg >= 0x0000_8000_0000_0000` -> -EPERM. Korrekt; nur clone/clone3 umgehen das (siehe oben). |
| 213/291 | epoll_create/epoll_create1 | SC/LinuxEpoll.cs:275-285 | ja | |
| 233 | epoll_ctl | SC/LinuxEpoll.cs:287-330, 46-98 | ja | max 4096 Eintraege. **P2** geteilte epoll-Instanz nach fork: `DropStale(p)` (SC/LinuxEpoll.cs:124) entfernt alle Eintraege, deren fd in der Tabelle *des aufrufenden* Prozesses nicht mehr auf dasselbe Objekt zeigt. Die Instanz ist nach fork dieselbe (LinuxSpawn.cs:579-595). Trigger: Eltern: ep=epoll_create1(0); epoll_ctl(ep,ADD,sock=5,...); fork(); Kind: close(5); epoll_wait(ep,ev,1,0) (oder epoll_ctl) -> Eintrag fd 5 ist auch fuer den Elternprozess weg, dessen epoll_wait meldet sock nie wieder (Linux: Eintrag lebt, solange die Datei offen ist). Auswirkung auf anderen Prozess. |
| 232/281 | epoll_wait/epoll_pwait | SC/LinuxEpoll.cs:376-481 | ja | maxevents 1..INT_MAX/12, `events + maxevents*12` ulong ohne Ueberlauf (max ~2^31) und gegen UserEnd geprueft; Puffer auf min(maxevents,4096)*12 begrenzt. |
| 441 | epoll_pwait2 | SC/LinuxEpoll.cs:337-357 | ja | timespec sec/nsec geprueft, sec gesaettigt (PpollMaxMs). |
| 284/290 | eventfd/eventfd2 (+read/write) | SC/LinuxSyscallsSoft.cs:72-80; SC/LinuxEventFd.cs:80-145 | ja | Laenge >=8, 0xFFFF..FF -> EINVAL, `MaxCount - _count < add` ohne Ueberlauf. P3: blockierendes read/write wartet nur auf Abbruch, nicht auf Signale (kein -EINTR bei Handler-Signal). |
| 283 | timerfd_create | SC/LinuxTimerFd.cs:254-272 | ja | |
| 286 | timerfd_settime | SC/LinuxTimerFd.cs:281-313, 346-357; Set 46-66; Advance 192-213 | ja | sec<0/nsec ausserhalb -> EINVAL; Saettigung; `k*interval` <= now-_next+interval < 2^64. P3: newPtr wird vor flags-Pruefung gelesen (EFAULT vor EINVAL). |
| 287 | timerfd_gettime | SC/LinuxTimerFd.cs:315-329 | ja | P3: WaitMs (Z.223-232) `(_next-now)+999_999` kann bei _next=long.MaxValue und now<1 ms ueberlaufen -> nur 1-ms-Schlafscheiben (praktisch irrelevant). |

#### Zusammenfassung
Abgedeckte Syscalls: 45 (mmap, mprotect, munmap, brk, mremap, msync, madvise, rt_sigaction, rt_sigprocmask, rt_sigpending, rt_sigsuspend, rt_sigreturn, sigaltstack, kill, tkill, tgkill, clone, clone3, fork, vfork, execve, exit, exit_group, set_tid_address, set_robust_list, futex, nanosleep, clock_nanosleep, pause, wait4, waitid, getppid, gettid, arch_prctl, epoll_create, epoll_create1, epoll_ctl, epoll_wait, epoll_pwait, epoll_pwait2, eventfd, eventfd2, timerfd_create, timerfd_settime, timerfd_gettime) plus zentrale Kopierschicht.

Keine P1 gefunden: Alle Adress-/Laengenrechnungen der Speicheraufrufe sind vor dem Aufrunden auf 2^47 begrenzt; Kernelhaelfte und nichtkanonische RIP/RSP faengt Cosmos IsValid; MXCSR wird maskiert.
P2: (1) clone/clone3 tls ungeprueft -> ArgumentOutOfRangeException in SetFsBase, run.Error, Prozess getoetet statt -EPERM. (2) _orphanHolders waechst unbegrenzt (Kernelheap-Leck, Doppel-fork). (3) epoll DropStale entfernt nach fork Eintraege eines anderen Prozesses.
