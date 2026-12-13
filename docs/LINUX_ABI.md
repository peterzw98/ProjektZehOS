# Linux-ABI (x86-64) für Benutzerprogramme

Stand: Stufe S1 (V2 des Plans `docs/superpowers/plans/2026-11-26-ladybird-vorstellung.md`). Code: `ProjektZeh/Processes/Syscalls/`,
Hosttests: `ProjektZeh.Tests/Processes/LinuxSyscallsTests.cs`.

## Aufbau

- `LinuxSyscalls.Dispatch(ref SyscallArgs, ILinuxProcess) -> long`: Nummer in `Number`, Argumente `A0..A5` (rdi, rsi, rdx, r10, r8, r9).
  Rückgabe ist das Ergebnis oder `-errno`; unbekannte Nummern ergeben `-ENOSYS`.
- `IUserMemory`: jeder Zugriff auf Benutzerspeicher geht hierüber (`TryRead`, `TryWrite`, `TryReadCString`); die Implementierung
  prüft Zeiger und Länge überlaufsicher (Hilfe: `UserRange.Contains`) und liefert bei Fehler `false` (Verteiler: `-EFAULT`).
- `ILinuxProcess`: Speicher, Deskriptoren (`ILinuxDescriptor.Write`), `Brk`, `MapAnonymous`/`Unmap`/`Protect`, `FsBase`, `ClearChildTid`, `Exit`.
  Die Brücke zu echten Prozessen (V3) implementiert sie. Abweichung vom Plan: Deskriptoren schreiben Bytes (`ILinuxDescriptor`), weil
  `ITextOutput` nur Zeilen kennt.

## Aufrufe S1

| Nr | Name | Verhalten |
| --- | --- | --- |
| 0 | `read` | nur Eingaben (`ILinuxInput`, fd 0 des Terminals): wartet wie an einer Pipe auf wenigstens ein Byte, höchstens 4 KiB je Aufruf; 0 einmal je Strg+D; `-EINTR` nach Strg+C/Esc; Puffer wird vor dem Warten geprüft (`-EFAULT`); andere fd gehen an die Dateiaufrufe (V2 unten) |
| 19 | `readv` | wie `read`, ein Lesen verteilt auf die Einträge (musl liest stdin so); höchstens 1024 Einträge, vorab gelesen |
| 1 | `write` | Stückweise Kopie (4 KiB); Länge auf 0x7ffff000 begrenzt; `-EBADF`, `-EFAULT`; ein Fehler nach erfolgreichen Stücken liefert die bisherige Anzahl; nach einem Abbruch (Strg+C, Zeitlimit) endet die Kopie vor dem nächsten Stück mit der bisherigen Anzahl oder `-EINTR` (#735) |
| 20 | `writev` | höchstens 1024 Einträge, Summe über 0x7ffff000 ergibt `-EINVAL` (Abweichung: Linux kürzt stattdessen), Einträge werden vorab gelesen |
| 60, 231 | `exit`, `exit_group` | `ILinuxProcess.Exit(code & 0xff)` |
| 12 | `brk` | wie Linux: bei Fehler der alte Wert, nie ein Fehlercode |
| 9 | `mmap` | genau eines von `MAP_PRIVATE`/`MAP_SHARED`; Länge wird auf Seiten aufgerundet; unbekannte `prot`-Bits `-EINVAL`; anonym mit `MAP_FIXED` ersetzt den Bereich (V2c; unausgerichtet oder über 2^47 `-EINVAL`); Datei-fd als Kopie (V12), reguläre Datei seit V30 Seiten erst beim Zugriff, `MAP_SHARED` einer memfd geteilt (V17), `MAP_SHARED` einer regulären Datei geteilt und zurückgeschrieben (V32), Datei mit `MAP_FIXED` ersetzt den Bereich (V25, siehe unten); fd < 0 ohne ANONYMOUS `-EBADF`; `-EINVAL`, `-ENOMEM` |
| 11, 10 | `munmap`, `mprotect` | Länge wird auf Seiten aufgerundet; `-EINVAL` bei unausgerichteter Adresse, Länge oder Adresse über 2^47, unbekannten `prot`-Bits, `munmap` mit Länge 0; `mprotect` mit Länge 0 liefert 0; `mprotect` ohne Abdeckung `-ENOMEM` |
| 158 | `arch_prctl` | `ARCH_SET_FS` (nur Adressen der Benutzerhälfte, sonst `-EPERM`), `ARCH_GET_FS`; sonst `-EINVAL` |
| 218 | `set_tid_address` | merkt die Adresse je Thread, liefert die Thread-ID (V10) |
| 39, 186 | `getpid`, `gettid` | Prozess-ID; `gettid` die Thread-ID (V10, Hauptthread = PID) |
| 273 | `set_robust_list` | `0` (ohne Wirkung) |
| 111, 121, 124 | `getpgrp`, `getpgid`, `getsid` | Gruppe bzw. Sitzung (V35); der erste Prozess eines Laufs führt beide wie ein Programm in einem neuen pty, Kinder erben sie bei fork/vfork, `execve` behält sie; `getpgid`/`getsid` jedes Prozesses des Laufs (auch Zombie, Suche wie bei `kill`), unbekannte und negative PID `-ESRCH` |
| 109, 112 | `setpgid`, `setsid` | V35 wie Linux: `setpgid(pid, pgid)` für sich selbst oder ein eigenes Kind (sonst `-ESRCH`), 0 = Aufrufer bzw. PID des Ziels; Kind in anderer Sitzung `-EPERM`, Kind nach `execve` `-EACCES`, Sitzungsführer `-EPERM` (auch ohne Änderung), Zielgruppe muss in der Sitzung des Aufrufers bestehen (Zombies zählen), sonst `-EPERM`; negative Gruppe `-EINVAL`. `setsid` neue Sitzung und Gruppe mit der eigenen PID, `-EPERM`, solange ein Prozess in der Gruppe mit dieser PID steht. Abweichung: Die PID einer bestehenden Gruppe kann nach dem Umlauf der Nummern (2^22) neu vergeben werden |
| 16 | `ioctl` | fd 0–2 am Fenster sind ein Terminal (V3 termios): `TCGETS`, `TCSETS`/`TCSETSW`/`TCSETSF`, `TIOCGWINSZ`, `TIOCSWINSZ`, `TIOCGPGRP`, `TIOCSPGRP`; V33: `FIONBIO` auf jedem fd setzt oder löscht `O_NONBLOCK` wie `F_SETFL` (Wirkung bei Pipe, Socket, eventfd, timerfd, inotify; Datei und Terminal ohne Wirkung), `FIONREAD`/`TIOCINQ` liefert ungelesene Bytes für Pipe-Enden (beide), Unix- und Inet-Sockets (Stream und Seqpacket alle, Datagramm das vorderste, lauschend `-EINVAL`) und inotify; reguläre Datei Größe minus Position (wie Linux, nie negativ), Terminal die schon eingegebenen, lesbaren Bytes; eventfd und timerfd `-ENOTTY` wie Linux, Verzeichnis und Gerätedateien `-ENOTTY`; sonst `-ENOTTY` für gültige fd, `-EBADF` für ungültige |
| 228 | `clock_gettime` | Uhren 0-7; 0 und 5 Wanduhr, übrige monoton (CPU-Zeituhren 2, 3 liefern die CPU-Zeit des Prozesses/Threads aus den Scheduler-Ticks (V29c): Auflösung ein Tick (10 ms), ein Thread, der zwischen zwei Ticks nur kurz läuft, liest 0; Kernel- und Benutzerzeit werden nicht getrennt (`getrusage` und `/proc/<pid>/stat`: utime, stime 0)); Uhren 8, 9, 11 (BOOTTIME-Familie) `-EINVAL` (Abweichung); sonst `-EINVAL`. Quelle `ILinuxHost` (optional), sonst DateTime/Stopwatch |
| 318 | `getrandom` | Flags nur GRND_NONBLOCK/RANDOM/INSECURE (RANDOM+INSECURE `-EINVAL`); füllt in 4-KiB-Stücken aus `ILinuxHost.TryFillRandom`; ohne Host `-ENOSYS` (nie schwacher Zufall), Quelle nicht bereit `-EAGAIN`; Abbruch je Stück wie `write` (#735) |
| 63 | `uname` | Linux / zehos / 6.1.0-zehos / x86_64 |
| 13, 14 | `rt_sigaction`, `rt_sigprocmask` | Verwaltung je Prozess, Zustellung an Handler seit V18 (unten); sigsetsize 8, SIGKILL/SIGSTOP nicht abfangbar und nicht blockierbar |
| 127 | `rt_sigpending` | V23: schreibt anhängige und blockierte Signale (Maske je Prozess); `sigsetsize` > 128 `-EINVAL`, kleiner schneidet ab, Zeiger ungültig `-EFAULT` |
| 131 | `sigaltstack` | setzen/abfragen/abschalten; Größe < 2048 `-ENOMEM`; ohne Zustellung wirkungslos; SS_AUTODISARM wird nicht gemerkt (Abweichung) |
| 24 | `sched_yield` | `0`, ruft vorher `Thread.Yield()` auf (gibt die CPU ab) |
| 7 | `poll` | höchstens 1024 Einträge; offene fd melden POLLOUT, POLLIN nur eine Eingabe mit Bytes, Eingabeende oder Abbruch (sonst nie POLLIN), unbekannte fd POLLNVAL; wartet ein Eintrag auf Eingabe, wartet poll darauf in 50-ms-Scheiben (auch mit Frist -1, Abbruch beendet), warten mehrere, weckt seit #1173 jeder Eintrag sofort, der es kann (Pipe-Enden, verbundene Unix-Sockets, eventfd, `/dev/zehos`; ebenso bei `epoll_wait`), die übrigen (TCP nach außen, lauschende Sockets, timerfd, inotify, `/dev/dsp`, Terminal) sieht poll wie vorher nach höchstens einer 10-ms-Scheibe; kann der erste Wartende nicht wecken, gilt das für alle; ohne bereite Einträge und mit Frist > 0 schläft sie die Frist über `ILinuxHost.SleepNanos` ab (ohne Host nicht); Frist -1 (unendlich) schläft nie, Ergebnis 0 |
| 28 | `madvise` | Hinweise 0-3, 10-17 und 19-21 liefern 0 (ohne Wirkung; Abweichung: nach `MADV_DONTFORK` kopiert `fork` den Bereich trotzdem ins Kind); `MADV_WIPEONFORK` (18) `-EINVAL` wie vor Linux 4.14, weil `fork` den Speicher kopiert und ein Erfolg Bibliotheken ihren eigenen Schutz für Zufallszustand und Schlüssel abschalten ließe; `MADV_DONTNEED`/`MADV_FREE` verwerfen den Inhalt, der Bereich liest sich danach als Nullen (V2c; bei memfd nur der Verweis, V17); Unbekanntes und unausgerichtete Adresse `-EINVAL` |
| 202 | `futex` | mit Threads siehe V10; ohne Thread-Fähigkeit (Hosttests) wie S1, Einzelthread: WAIT/WAIT_BITSET mit abweichendem Wert `-EAGAIN`, mit Frist `-ETIMEDOUT` (ohne zu schlafen), ohne Frist `-EDEADLK` (Linux hängt; glibc bricht bei diesem unbekannten Fehler ab, musl dreht in einer Schleife); Wert wird vor der Frist gelesen: kaputte Frist bei abweichendem Wert liefert `-EAGAIN` statt `-EFAULT`/`-EINVAL` (Abweichung); WAKE* 0; CMP_REQUEUE prüft den Wert; WAKE_OP `-ENOSYS` |
| 334 | `rseq` | `-ENOSYS` bewusst (#817): ohne Neuabgleich von `cpu_id` und Abbruch kritischer Abschnitte beim CPU-Wechsel wäre eine Registrierung falsch; glibc und musl fallen zurück. Fuzzer prüft gezielt |

Grenze: `write` verlässt sich auf `ILinuxDescriptor.Write` ≤ angebotene Länge (größere Rückgaben werden nicht abgefangen); je Aufruf ein 4-KiB-Puffer.

Nicht in S1: Dateien (siehe V2 unten), Signalzustellung (siehe V18), Threads (siehe V10), `MAP_FIXED` (V2c), Dateiabbildungen (V12, V17).

## Dateien (V2)

Nur aktiv, wenn der Prozess `ILinuxFiles` anbietet (Dateisystem, Arbeitsverzeichnis, Deskriptortabelle); sonst liefern alle Aufrufe dieses Abschnitts `-ENOSYS`.
Verteiler: `LinuxFileSyscalls.cs` (Inhalt und Deskriptoren) und `LinuxFileMetaSyscalls.cs` (Metadaten und Verzeichnisbaum), Dateisystem hinter `ILinuxFileSystem`.

Pfade (`LinuxPath.Resolve`, für alle Aufrufe gleich): relativ zu cwd oder zum Verzeichnis-fd (`*at`, nur bei relativem Pfad; ungültiger fd `-EBADF`, kein Verzeichnis
`-ENOTDIR`); leerer Pfad `-ENOENT`; ohne NUL in 4096 Bytes `-ENAMETOOLONG`, sonst nicht lesbar `-EFAULT`. Leere Teile und `.` fallen weg, `..` wird **textuell**
aufgelöst, bevor das Dateisystem Symlinks sieht (Abweichung: `link/..` ist der Ordner, in dem der Link liegt, nicht der Elternordner des Ziels); `..` an der Wurzel
bleibt die Wurzel. Ein abschließendes `/` (auch aus `.`/`..` am Ende) bleibt erhalten und verlangt ein Verzeichnis.

| Nr | Name | Verhalten |
| --- | --- | --- |
| 2, 257 | `open`, `openat` | Flags gehen unverändert ans Dateisystem, `mode & 07777`; kleinste freie Nummer; Tabelle voll `-EMFILE` (die Datei wird dann gleich geschlossen) |
| 3 | `close` | entfernt die Nummer; die Datei schließt erst mit der letzten Nummer, die auf sie zeigt (`dup`) |
| 0, 19 | `read`, `readv` | Länge auf 0x7ffff000 begrenzt, Stücke zu 64 KiB; Verzeichnis `-EISDIR`; Terminal liest über `ILinuxInput` (S1-Tabelle, V3 stdin); scheitert das Zurückschreiben, wird die Position zurückgesetzt (`-EFAULT` oder die bisherige Anzahl); `readv` wie `writev` |
| 17 | `pread64` | über Seek nachgebildet (Position bleibt); nicht atomar gegen einen zweiten Thread (es gibt noch keine Threads); Terminal `-ESPIPE`, Versatz < 0 `-EINVAL` |
| 18 | `pwrite64` | V14: wie `write` ab dem Versatz, über Seek nachgebildet wie `pread64` (Position bleibt, auch nach einem Fehler); Versatz < 0 `-EINVAL` vor der Prüfung des Deskriptors, Versatz + Länge über `INT64_MAX` `-EINVAL`; Terminal `-ESPIPE`; Verzeichnis und nur lesend offen `-EBADF`; mit `O_APPEND` hängt es wie Linux ans Ende an |
| 295, 296 | `preadv`, `pwritev` | V14: wie `readv`/`writev` ab dem Versatz `pos_l` (`pos_h` hat auf x86-64 keine Bedeutung), Position bleibt; Fehlerwege wie `pwrite64`, `preadv` auf ein Verzeichnis `-EISDIR`; mehr als 1024 Einträge `-EINVAL` |
| 77 | `ftruncate` | V14: setzt die Länge, die Position bleibt; Verlängern liest sich als Nullbytes und läuft auf der Platte in Schritten mit Kontingent (V7, `-ENOSPC`); Länge < 0 `-EINVAL` vor der Prüfung des Deskriptors; nicht zum Schreiben offen, Verzeichnis, Gerät, Terminal `-EINVAL` wie Linux; über der Dateigrenze des Speichers `-EFBIG` |
| 73 | `flock` | V28b: siehe Abschnitt „Bereichssperren“ |
| 74, 75 | `fsync`, `fdatasync` | V14: Datei und Verzeichnis `0` (beide Speicher schreiben ungepuffert durch: `DirectoryFileStore` öffnet mit Puffergröße 1, Cosmos-FAT schreibt jeden Cluster sofort); `/dev/null`, `/dev/zero`, `/dev/tty` und das Terminal `-EINVAL` wie Linux für Zeichengeräte und Pipes |
| 8 | `lseek` | whence 0-2 (`SEEK_DATA`/`SEEK_HOLE` `-EINVAL`); Terminal `-ESPIPE`; bei Verzeichnissen ist die Position der `getdents64`-Index (`rewinddir`, `seekdir`, `telldir`), `SEEK_END` `-EINVAL` |
| 32, 33, 292 | `dup`, `dup2`, `dup3` | teilen die offene Datei; `dup2` schließt das Ziel still; `dup3` mit gleichen Nummern oder Flags außer `O_CLOEXEC` `-EINVAL` |
| 72 | `fcntl` | `F_DUPFD`, `F_DUPFD_CLOEXEC`; `F_GETFD`/`F_SETFD` führen `FD_CLOEXEC` je Nummer, `execve` schließt solche Nummern (V15); `F_GETFL` bei Dateien immer `O_RDWR` (Abweichung: Öffnungsflags sind nicht sichtbar), bei Pipe-Enden (V13), Unix-Sockets (V16), eventfd und inotify (V20) Zugriffsart mit `O_NONBLOCK`; `F_SETFL` bei Dateien ohne Wirkung (Abweichung), bei den übrigen setzt oder löscht es `O_NONBLOCK`; `F_ADD_SEALS`/`F_GET_SEALS` siehe V17; Bereichssperren `F_GETLK`/`F_SETLK`/`F_SETLKW` und `F_OFD_*` siehe V28b; sonst `-EINVAL` |
| 79 | `getcwd` | Rückgabe Länge mit NUL; zu kleiner Puffer `-ERANGE` |
| 80, 81 | `chdir`, `fchdir` | Ziel muss Verzeichnis sein (`-ENOTDIR`) und Suchrecht haben (`access X_OK`); cwd ist der textuell normalisierte Pfad (Symlinks bleiben darin stehen) |
| 4, 5, 6, 262 | `stat`, `fstat`, `lstat`, `newfstatat` | `struct stat` 144 Bytes; `fstat` auf Terminal: Zeichengerät 136:0; `AT_EMPTY_PATH` mit leerem Pfad wie `fstat`, mit `AT_FDCWD` das Arbeitsverzeichnis |
| 21, 269, 439 | `access`, `faccessat`, `faccessat2` | Modus nur `F_OK`/`R_OK`/`W_OK`/`X_OK`; Flags ohne Wirkung |
| 217 | `getdents64` | Position = Index am Deskriptor, `d_off` = nächster Index; erster Eintrag passt nicht `-EINVAL` |
| 89, 267 | `readlink`, `readlinkat` | gekürzt ohne NUL wie Linux |
| 83, 258, 84, 87, 263 | `mkdir(at)`, `rmdir`, `unlink(at)` | `AT_REMOVEDIR`; andere Flags `-EINVAL` |
| 82, 264, 316 | `rename`, `renameat`, `renameat2` | `renameat2` nur mit Flags 0 (`RENAME_NOREPLACE`/`EXCHANGE` `-EINVAL`) |
| 88, 266 | `symlink`, `symlinkat` | Ziel ist beliebiger Text und wird nicht aufgelöst |
| 90, 91, 268, 452 | `chmod`, `fchmod`, `fchmodat`, `fchmodat2` | V28b: prüft nur, ob das Ziel da ist, und lässt den Modus unverändert (FAT, Abweichung); `fchmodat2` mit `AT_SYMLINK_NOFOLLOW` auf einen Link `-EOPNOTSUPP`, andere Flags als `AT_SYMLINK_NOFOLLOW`/`AT_EMPTY_PATH` `-EINVAL` |
| 86, 265 | `link`, `linkat` | V28b: FAT kennt keine harten Links; nach den Prüfungen von Linux (Quelle fehlt `-ENOENT`, Ziel vorhanden `-EEXIST`, Elternordner fehlt `-ENOENT`) `-EPERM` wie vfat. Flags nur `AT_SYMLINK_FOLLOW`/`AT_EMPTY_PATH` |

Grenzen (Review V2, bewusst offen):

- Der Pfad einer offenen Datei (`ILinuxFile.Path`) ist der beim Öffnen. Wird ein offenes Verzeichnis oder ein Ordner darüber umbenannt, lösen `openat`/`*at` mit diesem
  Deskriptor und `fchdir` weiter gegen den alten Pfad auf (Linux folgt dem Verzeichnis).
- Scheitert bei `read`/`readv` das Zurückschreiben in den Prozess (`-EFAULT`), wird die Position per Seek zurückgesetzt. Bei Dateien ohne Seek (Pipes, Geräte, sobald es sie gibt)
  sind die gelesenen Bytes dann verloren.
- `close` schließt die Datei, wenn keine andere Nummer **dieser** Tabelle (0–1023) mehr auf sie zeigt. Das stimmt, solange Nummern unter 1024 bleiben und kein zweiter Prozess
  die Tabelle oder Dateien teilt (`fork`, Übergabe); dann braucht `ILinuxFile` einen Referenzzähler.

## Prozess und Terminal (V3)

- `LinuxUserProcess` (`ProjektZeh/Processes/LinuxUserProcess.cs`, plattformunabhängig, Hosttests `LinuxUserProcessTests`): `AddressSpaceMap` plus `IUserPages`
  (Frames und Abbildung). Beim Laden bekommen nur Seiten mit Dateibytes und der vorbereitete Teil des Stacks einen Frame; alle anderen (.bss, übriger Stack,
  `brk`, `mmap`) entstehen genullt beim ersten Zugriff (Seitenfehler oder Kernelzugriff über `IUserMemory`, der dieselben Rechte prüft und alles oder nichts kopiert).
  `mprotect` behält Frame und Inhalt (auch über `PROT_NONE`). `PROT_WRITE|PROT_EXEC` scheitert (W^X: `mmap` `-ENOMEM`, `mprotect` `-ENOMEM`; Abweichung von Linux, bewusst; ein JIT wie der von LibJS wechselt eine Abbildung per `mprotect` zwischen RW und RX, Abschnitt „W^X und ausführbarer Speicher (N7-A1)“).
  Anonyme Abbildungen ab 16 TiB (`MmapBase`), `brk` wächst bis an die nächste Belegung; die Frames je Prozess sind begrenzt (nächster Punkt).
  Grenze (#735 P3-2, offen): Die Frames der Seitentabellen zählen nicht gegen die Grenze je Prozess. Cosmos legt sie beim Abbilden selbst an (`PageTables`, ohne
  Kernel-Reserve) und gibt leere Tabellen erst mit der ganzen Tabelle am Prozessende frei. Dicht belegter Speicher braucht etwa 1/512 dazu; wer Seiten
  verstreut abbildet (auch nach `munmap` an immer neuen Adressen), sammelt Tabellen ohne lebende Frames, die sie nicht begrenzt. Gebremst werden
  sie nur durch die Kernel-Reserve (V43): Ein neuer Nutzer-Frame entsteht nur, solange mehr als die Reserve frei ist; ein Abbilden ohne neuen Frame
  (geteilter Frame von memfd oder Datei, Seitenfehler auf einen vorhandenen, nicht abgebildeten Frame, etwa im `fork`-Kind nach `PROT_NONE`, und
  `mprotect`) nur, solange mehr als die Reserve plus drei Seiten frei sind (#735 Review P2-1; sonst Seitenfehler als Speichermangel, SIGKILL, und
  `mprotect` `-ENOMEM`, die Seite bleibt dann unabgebildet und wird beim nächsten Zugriff nachgeholt). Die Prüfung ist ein Schnappschuss ohne Sperre:
  gleichzeitige Seitenfehler mehrerer Threads oder Prozesse können je bis zu drei Tabellen in die Reserve legen. Ob der Kernel nach dem Füllen bis an die
  Reserve bedienbar bleibt, ist nicht im Gast geprüft (kein Gastprogramm treibt Tabellen bis dorthin). Die Tabellen in die Grenze je Prozess einzurechnen
  braucht einen Cosmos-Patch.
- Grenze je Prozess (#973, `LinuxRunLimits.ProcessMaxBytes`, Hosttests `LinuxThreadsTests` und `LinuxOomTests`): private Seiten und die Frames seiner memfds
  zusammen höchstens die Hälfte des Speichers ohne Kernel-Reserve, seit #1156 darüber bis zu drei Viertel, solange 768 MiB für alles andere bleiben, mindestens
  512 MiB. Das sind (gerechnet) 512 MiB bis 1152 MiB nutzbarem Speicher (wie vor #973), die Hälfte bis 1536 MiB, dann 768 MiB weniger als der nutzbare Speicher
  und ab 3072 MiB drei Viertel: 1625 MiB bei 2521 MiB Gesamtspeicher und 2925 MiB bei 4028 (VM mit 4 GiB; bis #1156 1950). Anlass: Mit YouTube erreichte WebContent dort nach etwa
  7 Minuten 1948 MiB, während 1482 MiB frei waren (Zeile `LINUXRUN LIMIT` im `serial.log` aus Peters VM, VMware, 4 GiB, 10. Dezember 2026; im Auftrag zu #1156 genannt,
  das Protokoll liegt nicht im Repository). Die höhere Grenze schiebt das Ende nur hinaus, wenn der Prozess weiter wächst.
  Geprüft mit Ladybird 0.0.0-r6 (10. Dezember 2026, QEMU/KVM, 4 vCPUs, 4096 MiB, Grenze 2945 MiB, ein Gast ohne Neustart dazwischen): Eine Testseite, die Speicher
  belegt, erreichte die Grenze fünfmal (viermal mit Blöcken von 16 MiB, einmal mit Blöcken von 3000 Byte), dabei waren noch 175 bis 736 MiB frei. Jedes Mal endete nur dieser
  WebContent. Zweimal hielt daneben ein anderer Tab 2055 MiB: Der freie Speicher fiel auf die Reserve von 128 MiB, der Kernel beendete den zu diesem Zeitpunkt größeren Tab, der
  wachsende lief bis zu seiner Grenze weiter. Kein Kernelhalt und keine `OutOfMemoryException` im Protokoll; ein Tab mit einer anderen Adresse, der Browser, YouTube (Startseite)
  und der Desktop liefen danach weiter. Tabs derselben Adresse können sich einen WebContent teilen und enden dann gemeinsam (einmal gesehen). Nicht geprüft: VMware und
  Wachstum durch Videos bis an die Grenze. Kinder erben den Wert. Ein Seitenfehler darüber endet mit SIGKILL, auch bei freiem Speicher; davor steht einmal je
  Prozess `LINUXRUN LIMIT pid …` mit Prozess, privaten Seiten, memfd-Frames, Grenze und freiem Speicher im seriellen Protokoll. Liegt der Prozess selbst darunter, nennt die
  Zeile den Erzeuger einer fremden memfd als Grund; die Zahlen bleiben die des Anforderers. Schreibt der Kernel in
  einem Aufruf in eine neue Seite, bekommt das Programm an der Grenze stattdessen `-EFAULT`, ohne diese Zeile.
  Die Grenze bleibt neben Reserve und Opferauswahl (nächster Punkt), weil die Auswahl memfd-Frames nicht zählt und den ersten Prozess nie nimmt: Beide könnten sonst
  zuerst alle anderen Prozesse des Laufs verdrängen. Mehrere Prozesse zusammen begrenzt sie nicht, dafür sind Reserve und Auswahl da.
  Der Kernel führt die Seiten eines Prozesses in einer Liste, die sich beim Wachsen verdoppelt und dafür bei großen Prozessen zusammenhängende Blöcke von
  vielen MiB braucht. Fehlt ein solcher Block, gilt das vor dem Belegen des Frames als Speichermangel (nächster Punkt), obwohl noch Frames frei sein können.
  Dasselbe gilt für die Tabelle einer memfd (#974; `write` meldet dann `-ENOSPC` wie ohne Frame).
  `munmap`, `mprotect`, `madvise` und das Verkleinern mit `brk` schlagen die Seiten kleiner Bereiche einzeln nach; erst ab 1/32 der Kapazität der Liste gehen sie
  über alle Seiten des Prozesses (#974).
  Gemessen mit Ladybird 0.0.0-r2 (6. Dezember 2026, QEMU/KVM, 4 vCPUs, 6144 MiB, maximiert, Diagnose in Schritten von 32 MiB), private Seiten von WebContent nach dem ersten Laden: test.de 191,
  spiegel.de 287, en.wikipedia.org/wiki/Berlin 320, youtube.com 383 bis 415, de.wikipedia.org/wiki/Deutschland 384 MiB; die memfds zählen beim Compositor
  (63 bis 66 MiB). Neuladen erhöht den Wert: Deutschland erreichte beim zweiten Mal 576 MiB und endete mit der alten Grenze bei 512 MiB, während 1669 MiB frei waren.
- Speichermangel (#967, `LinuxOom.cs`, Hosttests `LinuxOomTests`): Bekommt ein Seitenfehler auch nach einer Speichersammlung keinen Frame, weil nur noch die
  Kernel-Reserve frei ist, beendet der Kernel mit SIGKILL den Blattprozess des Laufs mit den meisten privaten Seiten (wie der OOM-Killer von Linux nach
  Speicher). Der Anforderer schläft in Scheiben von 10 ms, bis dessen Speicher frei ist, und wiederholt den Seitenfehler; er hält dabei keine Sperre. Frei sind
  die Frames erst, wenn alle Threads des Opfers den Ring 3 verlassen haben. Endet schon ein Prozess, wartet der Anforderer auf ihn, statt einen zweiten zu
  beenden. Nie gewählt werden der erste Prozess (sein Ende beendet den Lauf) und Prozesse mit laufenden Kindern. Frames einer memfd zählen nicht mit: Sie leben
  weiter, solange ein anderer Prozess sie hält. Die serielle Zeile `LINUXRUN OOM pid …` nennt Opfer, Anforderer, freien Speicher und Reserve.
  Kein Opfer ist ein Prozess mit weniger als 1 MiB privater Seiten (#974): Das ist weniger als der Abstand zur Reserve, unter dem Aufrufe Platz machen.
  Hat der Lauf neben dem Anforderer nur so kleine Kinder, gibt es kein Opfer und der Anforderer endet; ist er der erste Prozess, endet damit der Lauf. Hat ein Opfer
  seinen Speicher abgegeben, endet im ganzen Lauf 250 ms lang kein weiteres; Anforderer warten so lange und versuchen es weiter. Hängt ein Prozess beim Beenden, wartet
  ein Anforderer 500 Scheiben (mindestens 5 s) auf ihn; danach zählt er für niemanden mehr, und die Auswahl nimmt den nächsten (#974).
  Sind Frames frei und fehlt nur der zusammenhängende Block für eine Seitenliste oder memfd-Tabelle, endet je Seitenfehler höchstens ein anderer Prozess (#974): Was er
  freigibt, sind verstreute Seiten; reichen die des größten nicht für den Block, reichen die eines kleineren erst recht kaum. Danach endet der Anforderer.
  Das kann auch der erste Prozess sein und damit der Lauf.
  Wie vorher endet der Anforderer selbst mit SIGKILL, wenn er der größte ist, wenn es kein Opfer gibt, wenn nach 1000 Scheiben (mindestens 10 s, eine Frist für einen
  hängenden Prozess und eine für das nächste Opfer) kein Frame da ist oder wenn die Grenze des Prozesses (bei einer memfd die ihres Erzeugers) erreicht ist.
  Gemessen mit Ladybird 0.0.0-r2 (6. Dezember 2026, QEMU/KVM, 4 vCPUs, 1 GiB, bis sechs Tabs, maximiert), private Seiten: WebContent mit Seite 150 bis 250 MiB, ohne
  Seite etwa 40 MiB; Compositor höchstens 53, `ladybird-zehos` 60 (erster Prozess), RequestServer 19, ImageDecoder 7 MiB. Alle Dienste sind Kinder des ersten
  Prozesses, die Größe allein unterscheidet also. Eine Zusage ist das nicht: Sind nur leere Tabs offen, kann der Compositor der größte sein.
  Grenzen: `/proc/<pid>/oom_score_adj` gibt es nicht; Ladybird setzt es nicht. Von den Systemaufrufen machen nur
  zwei Arten Platz, beide mit höchstens einem Opfer je Versuch und nie mit dem eigenen Prozess: `clone` für den Kernelstapel eines Threads (bis zu drei Versuche)
  und Aufrufe, die Puffer des Programms füllen (`read`, `readv`, `pread64`, `preadv`, `recvfrom`, `recvmsg`, `getdents64`, `getrandom`), an ihrem Anfang, wenn
  weniger als 1 MiB über der Reserve frei ist (`MakeRoomForCall`). Half eine Sammlung oder ein Opfer, macht für 250 ms kein Aufruf des Laufs mehr Platz; kam
  niemand in Frage, pausiert dieser Prozess eine Sekunde. Ein Aufruf, der beginnt, während ein Prozess endet, wartet vorher auf dessen Speicher, außer
  `munmap`, `madvise` und `exit`. Gibt der Prozess ihn nicht her, gilt die Frist von 500 Scheiben für ihn einmal, danach wartet kein Aufruf mehr auf ihn.
  `-EFAULT` beim Schreiben in eine neue Seite bleibt möglich: bei allen anderen Aufrufen, in der Pause, wenn der Speicher erst während des Aufrufs ausgeht,
  wenn der Aufruf mehr als den Abstand braucht oder es kein Opfer gibt; `fork` und `execve` können nahe der Reserve weiter mit `-EAGAIN` oder `-ENOMEM` scheitern.
  `fork` kopiert jede private Seite sofort (kein Copy-on-write). Ein großer Prozess kann den Speicher damit bis an die Reserve füllen; braucht dann ein anderer Prozess eine
  Seite, kann die Auswahl einen unbeteiligten treffen, auch wenn das `fork` danach scheitert. Mit der höheren Grenze je Prozess (#973) sind solche Kopien größer.
  Mit 512 MiB bleibt Ladybird offen, aber ohne Nutzen: Es startet beendete WebContent-Prozesse neu, und sie werden wieder Opfer, solange der Browser offen
  ist. Die Zahl wächst deshalb mit der Laufzeit (37 bis 89 Opfer in den ersten Minuten); alle Tabs blieben leer.
- Deskriptoren 0–2: `TerminalDescriptor` schreibt zeilenweise ins Terminal (UTF-8 erst am Zeilenende, Zeilen über 4096 Bytes werden geteilt); weitere Nummern sind Dateien (V8).
  Lesen (fd 0) über `LinuxTerminalSession`: Enter-Zeilen des Fensters mit `\n`, Strg+D Eingabeende; ohne Sitzung (Gastprobe) leer wie `/dev/null`.
  Wartet das Programm auf Eingabe, wird die angefangene Zeile (`> `) zur Eingabeaufforderung im Fenster. Ausgabe: ANSI-Folgen fallen weg (auch ESC mit
  Zwischenbytes wie `ESC ( B` samt Endbyte), `\r` beginnt die Zeile erst beim nächsten sichtbaren Zeichen neu, die Teilung nach 4096 Bytes trennt keine
  ESC-Folge und kein UTF-8-Zeichen. Unsichtbare Formatzeichen zeigt das Fenster nicht (#735 P3-4): U+00AD, U+061C, U+180E, U+200B–U+200F,
  U+2028–U+202E, U+2060–U+2064, U+2066–U+206F, U+FEFF, U+FFF9–U+FFFB und die Tag-Zeichen U+E0000–U+E007F (Bidi-Steuerung, Nullbreiten, Zeilentrenner);
  U+200C/U+200D fallen mit weg (Ligaturen und Emoji-Folgen zeigt das Fenster ohnehin nicht). Eine ESC-Folge mit Zwischenbytes endet nur mit einem Endbyte
  0x30–0x7E; jedes andere Zeichen (ESC, CR, BS, Zeichen ab 0x80) bricht sie ab und wirkt normal. Grenze: Programmausgabe und Statuszeile (`[exit 0]`) teilen sich das Fenster; ein
  Programm kann eine solche Zeile als gewöhnlichen Text ausgeben, wie an jedem Terminal. Der serielle Spiegel (`LINUXRUN OUT`) bleibt ungefiltert.
- termios (V3 termios): Mit Sitzung (Fenster) sind fd 0–2 ein Terminal, `isatty` ist wahr und musl puffert stdout zeilenweise (musl prüft `TIOCGWINSZ`).
  `TCGETS` liefert die Kernelstruktur (36 Bytes) eines frischen Linux-Terminals: kanonisch mit Echo (`ICANON ECHO ISIG IEXTEN …`, `OPOST ONLCR`, `^C ^D`, VMIN 1).
  `TCSETS*` setzt den Zustand für fd 0–2; davon wirken `ICANON`, `ISIG` und `ICRNL` (V3 raw), der Rest wird nur gespeichert;
  `TCSETSF` verwirft keine getippten Zeilen. `TIOCGWINSZ` aus dem Fenster (sichtbare Zeilen, Spalten; ohne Meldung 24 × 80, Pixel 0), `TIOCSWINSZ` ohne Wirkung.
  `TIOCGPGRP` liefert die PID, `TIOCSPGRP` nimmt nur sie an (sonst `-ESRCH`, negativ `-EINVAL`).
- Rohmodus (V3 raw, für Zeileneditoren wie LibLine der js-REPL): Ohne `ICANON` editiert die Shell nichts, jede Taste geht sofort als Bytes an fd 0 (Zeichen
  UTF-8, Enter CR, mit `ICRNL` LF, Backspace DEL, Pfeile/Pos1/Ende `ESC [ A–D/H/F`, Entf `ESC [ 3 ~`, Esc `ESC`, Strg+Buchstabe 1–26, Einfügen wie Tippen);
  `ECHO` wirkt nicht (die Shell zeigt nur, was das Programm zeichnet). Strg+C bricht mit `ISIG` ab, ohne geht 0x03 an das Programm; Strg+Umschalt+Esc bricht immer ab
  (#735). Die angefangene Zeile zeigt das Fenster wie ein VT100 (`TerminalLine`): Überschreiben an der Cursorspalte, `\r`, Backspace, Tab, CSI `K J C D G H f s u`,
  `ESC 7/8`; Zeilenwechsel (`A`, `B`, Zeile von `H`), Farben und private Folgen fallen weg. Am Zeilenende wird der gezeichnete Stand ausgegeben, nicht die
  Neuzeichnungen; über 4096 Bytes ohne Zeilenende wird die Zeile auf ihren Stand verdichtet. `ESC [ 6 n` (auch über zwei `write` verteilt) beantwortet das
  Terminal in die Eingabe mit `ESC [ <letzte Fensterzeile> ; <Spalte> R` und zeigt die Frage nicht. Antworten dürfen die Eingabegrenze (64 KiB) um 64 Bytes
  überschreiten; darüber verwirft das Terminal sie wie ein volles Linux-tty (ein Programm, das fragt und nie liest, füllt keinen Kernelspeicher).
  Abbruch: Im Rohmodus ist Esc eine Taste wie jede andere (`ESC` an fd 0) und bricht nicht ab; mit `ISIG` bleibt Strg+C der Abbruch. Die reservierte Taste
  Strg+Umschalt+Esc erreicht nie das Programm und bricht unabhängig von `ISIG` und Rohmodus ab (ein zweiter Druck gibt das Fenster frei wie ein zweites
  Strg+C). Nach dem Abbruch verwirft das Terminal Ausgabezeilen über der Grenze (2048), statt das Programm warten zu lassen. Grenze Spalte: Die Cursorspalte zählt
  UTF-16-Einheiten, nicht Zeichenbreiten; Zeichen außerhalb der BMP (Emoji) oder breite CJK-Zeichen verschieben Cursor und `ESC [ 6 n`-Spalte.
  Nicht umgesetzt: VMIN/VTIME (immer wie VMIN 1), mehrzeilige Bearbeitung, Echo im Rohmodus.
  Ohne Sitzung (Gastprobe über die serielle Schnittstelle) bleibt `-ENOTTY`: stdout voll gepuffert wie bei einer Umleitung, die erwarteten Ausgaben bleiben gleich.
- Brücke im Kernel: `ProjektZeh/Runtime/CosmosLinuxRun.cs` und die Teildateien `CosmosLinuxRun.*.cs` (L0: nach Aufgaben geteilt), seit #932 im Standardbau (aus mit `-p:ZehOSLinuxRun=false`, Recovery, Installer); dann gibt es `run [NAME=WERT...] <datei> [argumente...]` (ladbarer Teil des ELF bis 128 MiB,
  ein Programm zugleich (im Normalbau; mit `-p:ZehOSMultiRun=true` bis zu vier; `/data` hält dabei jeder Lauf mit Paket oder Datenwurzel selbst, `disk unmount` und die Energieaktionen lehnen ab, bis der letzte endet (L1b); noch ohne die Punkte aus L1c bis L1f: Speicher, Fenster, Ton, Netz), eigener Kernelthread mit eigener `UserPageTable`). Aus der Shell läuft es neben der Ereignisschleife (V3 stdin): der Befehl kehrt
  sofort zurück, die Shell holt die Ausgabe je Bild ab, Enter-Zeilen gehen an fd 0, Strg+C oder Esc bricht ab (`signal 2`), ein zweites Strg+C gibt das
  Fenster frei, falls das Programm nicht endet; ohne Zeitgrenze. Jeder Schreibaufruf auf fd 1/2 geht zusätzlich hexadezimal ins serielle Protokoll
  (`LINUXRUN OUT <hex>`, ein Stück zu höchstens 4 KiB je Zeile, auch im Fenster); die Gastskripte vergleichen darüber Bytes. Grenze (#735 P3-5): Der
  Spiegel ist nicht begrenzt und kostet an einer echten seriellen Schnittstelle Zeit (115200 Baud: etwa 0,7 s je 4 KiB), aber keinen bleibenden Speicher
  (je Zeile kurzlebige Zeichenketten). Cosmos `Serial.WriteString` sperrt dabei die Interrupts der CPU und den Port für die ganze Zeile (höchstens 256 Bytes,
  `LinuxRunMirror`), an einer echten Schnittstelle also je Zeile etwa 45 ms. Deshalb gibt es ihn seit #932 nur in Prüfbauten: Er ist an, wenn der Bau
  `-p:ZehOSLinuxRun=true` oder `-p:ZehOSLinuxRunProbe=true` ausdrücklich setzt (so bauen alle Gastproben), oder mit `-p:ZehOSLinuxRunMirror=true`;
  der Standard- und Release-Bau (Linux-Lauf ohne ausdrückliche Angabe) spiegelt nichts, `-p:ZehOSLinuxRunMirror=false` schaltet ihn auch im Prüfbau ab. Die Gastprobe läuft weiter synchron mit Zeitgrenze (120 s, danach `signal 9`). AT_RANDOM aus `HardwareRandom` (ohne Ersatz),
  AT_HWCAP aus CPUID. Ein Fehler im Ring 3, den der Prozess nicht als Seitenfehler bedient, beendet nur das Programm (Status `signal <n>` wie Linux: #PF/#GP 11,
  #UD 4, #DE 8, #SS/#NP/#AC 7), seit V24 nur noch, wenn kein Handler ihn nimmt (Abschnitt „Ausnahmen als Signal (V24)“); eine Ausnahme in der Brücke ebenso (`signal 9`).
- Gastprobe: `-p:ZehOSLinuxRunProbe=true -p:ZehOSLinuxRunBundle=<bündel>` startet beim Boot die Programme eines Bündels (`scripts/test-linux-run.py`).
  Pin: `story/ladybird-cosmos` (Patches `user-cr3` u. a.).

## Dateisystem der Prozesse (V7)

- `LinuxFileSystem` (`ProjektZeh/Processes/Vfs/`, plattformunabhängig, Hosttests `LinuxFileSystemTests`) implementiert `ILinuxFileSystem` und `ILinuxFile`
  (Schnittstellen von V2-Dateien, `ProjektZeh/Processes/Syscalls/ILinuxFileSystem.cs`). Die Wurzel "/" liegt auf einem `ILinuxFileStore`:
  `DirectoryFileStore` (Ordner auf der Datenplatte, jeder Zugriff unter `StorageLock`) oder `MemoryFileStore` (Arbeitsspeicher, Tests).
  Darüber virtuell `/dev` mit `null` (liest EOF, verwirft, `lseek` 0), `zero` (liest Nullbytes in jeder Länge, verwirft) und `tty` (schreibt auf den Terminal-Deskriptor des Prozesses, liest EOF, `lseek` `-ESPIPE`).
- Ausbruchschutz: Pfade kommen absolut und normalisiert vom Verteiler; ".." darin ergibt `-EINVAL` (nicht selbst gedeutet). Symlinks löst `LinuxFileSystem`
  Teil für Teil selbst auf, der Speicher folgt keinem Link (im Kernel `CosmosLinuxDiskLinks` über Cosmos-Inodes, weil Cosmos-System.IO Links in jedem Teil folgt).
  Absolute Linkziele beginnen an der Prozesswurzel, ".." im Linkziel ist physisch und endet an der Wurzel (wie `chroot`). Ein Mount unter der Wurzel ist `-EACCES`.
- Grenzen: Pfad ab 4096 Bytes und Teil über 255 Bytes (UTF-8) `-ENAMETOOLONG`, auch für aufgelöste Pfade; 40 Links `-ELOOP`; je Auflösung höchstens 4096 Teile
  (Eingabe und Linkziele), sonst `-ELOOP` (Abweichung: Linux kennt nur die Linkgrenze); 1024 offene Dateien je Dateisystem `-EMFILE`;
  Datei auf der Platte höchstens 1 GiB (`-EFBIG`, Schreiben bis zur Grenze wird gekürzt); `MemoryFileStore` 16 MiB je Datei, 64 MiB und 65 536 Einträge gesamt (`-ENOSPC`).
- Wachstum auf der Platte: Cosmos-FAT kennt keine Lücken (Sparse) und nullt beim Verlängern sofort jeden Cluster. Deshalb wächst eine Datei (Lücke vor einem
  `write` nach `lseek`, `ftruncate` nach oben) in Schritten von höchstens `StorageLock.ChunkBytes` (1 MiB), jeder unter einer eigenen Sperre, damit Desktop und
  Shell dazwischen drankommen. Dazu ein Kontingent je `DirectoryFileStore`, also je Start eines Programms (nicht je Wurzel auf der Platte: jeder Start und jeder
  zweite Prozess auf derselben Wurzel hat wieder 64 MiB, was ein Start hinterlässt, bleibt): höchstens 64 MiB Nettowachstum (`DirectoryFileStore.DefaultQuotaBytes`;
  vorhandene Dateien wie Pakete zählen nicht, Löschen und Kürzen geben frei). Ein Wachstum, das nicht mehr hineinpasst, ist `-ENOSPC`; vor einem `write` hinter
  dem Ende wird die Lücke plus ein Byte geprüft, passt das nicht, entsteht nichts. Ein Schreiben am Rand wird gekürzt. Jeder neu angelegte Eintrag (Datei, Ordner,
  Symlink) zählt zusätzlich pauschal 4096 Byte (`DirectoryFileStore.EntryCostBytes`; jeder belegt einen Cluster): passt das nicht mehr hinein, scheitert das Anlegen mit
  `-ENOSPC` und es entsteht nichts; `unlink` und `rmdir` geben es frei (bei einer entfernten, noch offenen Datei beim letzten Schließen, mit ihrer Länge). Ein per
  `rename` entstandener Name kostet nichts, ein dabei ersetztes Ziel (Datei, Symlink oder leerer Ordner) gibt seine Kosten zurück; `O_CREAT` auf eine vorhandene Datei bucht nichts.
  Entfernte oder durch `rename` ersetzte Dateien, die noch offen sind, belegen unter Cosmos weiter Platz (das Entfernen kommt erst beim letzten Schließen,
  `VfsManager.Paths.cs` `MarkPendingIfOpen`); ihre Länge wird deshalb erst beim letzten Schließen gutgeschrieben, die Gutschrift hängt am Eintrag, nicht am Namen.
  Cosmos lässt dabei auch den Namen bis zum letzten Schließen stehen (sichtbar, ein weiteres `unlink` gelänge). `DirectoryFileStore` führt solche Pfade
  deshalb eigens (sie wandern bei `rename` mit): wie bei Linux sind sie sofort weg (`stat`/`open`/`unlink`/`rename` `-ENOENT`, nicht in Listen), ohne zweite
  Gutschrift. Anlegen, `mkdir`, `symlink` und `rename` auf einen solchen Namen sind `-EEXIST`, solange das Laufwerk ihn noch führt (Abweichung: Linux erlaubt das
  sofort; ein Linux-Host entfernt sofort, dann ist der Name frei), und `rmdir` des Ordners ist bis dahin `-ENOTEMPTY`, ebenso `rename` eines Ordners auf
  ein solches, leer wirkendes Ziel. Einen Ordner, unter dem eine Datei offen oder entfernt, aber noch offen ist, benennt `rename` nicht um (`-EBUSY`; Abweichung:
  Linux benennt um): Cosmos zieht nur die Handles des umbenannten Eintrags selbst mit (`MoveOpenHandles`, `VfsManager.Paths.cs:369-383`, Pin 5790fa74), die
  Kinder behielten ihren alten Pfad; das aufgeschobene Entfernen träfe beim letzten Schließen eine neue Datei unter dem alten Namen, und ein `unlink` unter dem
  neuen Namen fände den offenen Handle nicht (`MarkPendingIfOpen` vergleicht `OpenedPath`, `:425`) und gäbe dessen Cluster frei. Den Namen `<name>.~replace`, unter dem
  Cosmos ein durch `rename` ersetztes, noch offenes Ziel bis zum Schließen beiseitelegt (`DropDisplacedEntry`), sieht das Programm nicht und kann ihn nicht anlegen. Scheitert ein Wachstumsschritt (Platte voll), setzt `DirectoryFileStore` die Datei auf die alte Länge zurück und bucht das
  Kontingent zurück; gelingt auch das nicht, bleibt die Datei halb gewachsen (erreichte Länge, im Kontingent gebucht) und der Fehler des Schritts gilt.
  Grenze: Ändert ein anderer Akteur (Shell, zweiter Prozess) die Länge zwischen der Abfrage und den Schritten, setzen die Schritte auf die alte Länge auf und
  können die Datei kürzen.
  Volle Platte ist `-ENOSPC`: `IOException` mit HResult 28 (nur auf einem Nicht-Windows-Host), 0x70/0x27 (nur unter Windows; unter Linux ist 39 `ENOTEMPTY`) oder unter Cosmos dem PAL-Wert 0x10034 (`PalError.ENOSPC`; Cosmos
  setzt `ConvertErrorPalToPlatform` als Identität ein, `InteropSysFilePlug.cs:336`, Wert aus `Interop.Error.cs:37` im Pin 5790fa74, gemeldet von
  `FileDescriptorTable.cs:248`); `PalError.EFBIG` (0x10016, FAT-Grenze 4 GiB) ist `-EFBIG`, unbekannte Werte `-EIO`. .NET meldet EFBIG aus
  `FileStream.SetLength` unter Unix als `ArgumentOutOfRangeException` (dann `-EINVAL`); die 1-GiB-Grenze fängt das vorher ab. Im Gast belegt (V7b, KVM smp1): `write` am Ende bei voller Platte `-ENOSPC`.
  Wächst eine Datei über eine Lücke (`write` hinter dem Ende, `ftruncate` nach oben) und die Platte wird dabei voll, meldet Cosmos' `Truncate` seit dem Patch `truncate-enospc` ebenfalls `-ENOSPC`.
  Ohne den Patch meldete Cosmos' `Truncate` beim Verlängern jeden Fehler als EIO (`FileDescriptorTable.cs:440-442` im Pin 5790fa74), nicht den PAL-Wert wie `PWrite` (`:248`); `v7bfull` verlangt jetzt `-ENOSPC` (Gast KVM smp1 belegt, #743).
- Rechte: der Prozess gilt als Eigentümer, geprüft werden die Eigentümerbits (r, w, x); fehlendes x auf einem Zwischenverzeichnis, fehlendes w im Elternverzeichnis
  beim Anlegen, Entfernen und Umbenennen `-EACCES`. Platte: Ordner 0755, Dateien 0644 (schreibgeschützt 0444), also ohne Ausführungsbit (`access(X_OK)` `-EACCES`).
- Symlinks auf der Platte nur, wo das Laufwerk sie kann: FAT unter Cosmos nicht (`FatInodeOperations.Symlink` liefert immer false), dann `symlink` `-EPERM` wie Linux auf vfat.
- `close`: die Datei ist danach immer zu und zählt nicht mehr zum Budget; ein Fehler beim Schließen (Platte, etwa `-EIO` beim Zurückschreiben) kommt beim letzten Verweis als Rückgabe von `close` beim Programm an (`ILinuxFile.Close` liefert 0 oder `-errno` und wirft bei Dateifehlern nicht). `dup2`/`dup3` auf ein offenes Ziel und das Prozessende verwerfen ihn wie Linux.
- Namen auf der Platte: was FAT oder Cosmos anders deuten könnte (`:`, `\`, Steuerzeichen, abschließender Punkt oder Leerzeichen, `.zehos-`-Systemnamen) gibt es nicht:
  Abfragen melden es als fehlend, Anlegen `-EINVAL`, Listen lassen es weg. Groß-/Kleinschreibung bestimmt das Laufwerk (`NameComparison`).
  FAT findet einen Eintrag auch über seinen 8.3-Kurznamen (`_ZEHOS~1.DB` für `.zehos-security.db`); `CosmosLinuxDiskLinks` meldet den geführten Namen, und ein
  Treffer, dessen Name nicht (bei FAT ohne Groß-/Kleinschreibung) gleich dem angefragten ist, gilt als fehlend (`-ENOENT`); Anlegen, `mkdir`, `symlink` und
  `rename` auf einen solchen Zweitnamen sind `-EEXIST` (Abweichung von vfat, das den Zweitnamen auf denselben Eintrag deutet), damit nie ein vorhandener Eintrag über
  ihn überschrieben wird. `/dev` verdeckt auf einem solchen Laufwerk jede Schreibweise (`/DEV`, `/Dev`).
- `open`-Flags: Zugriff, `O_CREAT O_EXCL O_TRUNC O_APPEND O_DIRECTORY O_NOFOLLOW` wirken; `O_NOCTTY O_NONBLOCK O_SYNC O_DSYNC O_LARGEFILE O_NOATIME O_CLOEXEC`
  werden angenommen (CLOEXEC gehört zur Deskriptortabelle); `O_TMPFILE` `-EOPNOTSUPP`, übrige (`O_DIRECT`, `O_PATH`, `O_ASYNC`) `-EINVAL`;
  `O_CREAT|O_DIRECTORY` `-EINVAL` wie Linux ab 6.4. Eine entfernte, offene Datei bleibt les- und abfragbar (`MemoryFileStore`; Platte im Gast noch offen).
- Bekannte Abweichung FAT-Datenplatte: Cosmos legt auf FAT keine Symlinks an (`FatInodeOperations.Symlink` liefert immer false), `symlink`/`symlinkat`
  auf der Platte enden deshalb mit `-EPERM` (wie Linux auf vfat); folgende `readlink`, `lstat` und `unlink` des Links finden nichts. Im Gast weicht `s1/files` darum in den
  Symlink-Zeilen ab (erwartete Ausgabe bleibt die von Linux). Im Arbeitsspeicher (`MemoryFileStore`) gibt es Symlinks; ext2 implementiert `Symlink` in Cosmos, als Prozesswurzel im Gast ist das ungeprüft.
- Offen: Gastlauf von `DirectoryFileStore` und `CosmosLinuxDiskLinks`, `/dev/urandom`,
  `/tmp` im Speicher, Eingabe über `/dev/tty`. Weiter offen aus dem Review von #724:
  - Wechsel zwischen Auflösung und Zugriff wird nur am letzten Teil erneut geprüft; Cosmos folgt beim Öffnen des Elternordners Links. Das gilt deshalb nur für einen
    Prozess je Wurzel auf einem Laufwerk ohne Links (FAT); ein zweiter Akteur, der Zwischenordner durch Links ersetzt, ist nicht abgedeckt.
  - FAT-Sonderzeichen `? * " < >`, reservierte Namen (`CON`) und ein führendes Leerzeichen werden angenommen (Cosmos deutet sie nicht, chkdsk/Windows bemängeln sie).
  - Inodenummern falten Groß-/Kleinschreibung nach Unicode, FAT nur ASCII; `rename("/a", "/A")` ist ein No-op statt eine Änderung der Schreibweise.
  - Kosten je Pfadteil im Kernel (Mounts und Elternordner je Abfrage) sind im Gast zu messen; `.`/`..` aus Linkzielen prüfen kein x-Bit.
  - Gastlauf V7b (senior2, KVM): Kurznamen, Kontingent und Lücke geprüft; volle Platte (smp1) mit der damals bekannten Grenze `-EIO` hinter einer Lücke (Stand dieses Laufs; seit #939 `-ENOSPC`, siehe oben bei „Volle Platte“); volle Platte auf smp4, TCG und VMware nicht.
  - Neu Anlegen unter dem Namen einer entfernten, noch offenen Datei ist unter Cosmos `-EEXIST` bis zum letzten Schließen (siehe oben; Linux: Erfolg), ein übliches
    Muster für temporäre Dateien. Im Gast belegt (`v7bopen`, KVM smp1 und smp4), ebenso `-ENOENT` für den entfernten Namen und `-EBUSY` für `rename` eines Ordners mit offenem Kind.
  - 64 MiB reichen für die Testprogramme und js; Ladybird mit Platten-Cache (HTTP-Cache, Profil) kann sie erreichen: beim Anbinden von `run` für Ladybird prüfen.

## Dateien im Prozess (V8)

- `LinuxUserProcess` ist `ILinuxFiles`: Deskriptortabelle mit 1024 Nummern (0–2 auf das Terminal, darüber `-EMFILE`), Arbeitsverzeichnis ab "/",
  Dateisystem aus dem Konstruktor (ohne Angabe ein leeres `MemoryFileStore`, das mit dem Prozess endet). `close` auf 0–2 entfernt nur die Nummer, das Terminal
  bleibt offen. Beim Ende (`Destroy`) schließt der Prozess jede noch offene Datei genau einmal, auch über `dup` geteilte, danach erst gibt er den Speicher frei.
- `run` aus der Shell: Das aktuelle Verzeichnis der Shell ist die Prozesswurzel "/" und das Arbeitsverzeichnis (`cd /data/s1`, dann `run files`); in "/"
  und direkt auf einem Einhängepunkt (`/data`: dort lägen Konten und Pakete) bekommt das Programm ein leeres Dateisystem im Arbeitsspeicher. Lässt sich die Wurzel nicht öffnen, startet das Programm nicht.
  Namen ohne Groß-/Kleinschreibung (FAT-Datenplatte), auch wenn die Wurzel auf einem anderen Laufwerk liegt.
- Rechte der Prozesswurzel (Review V8): Das Programm schreibt im ganzen Unterbaum ohne eigene Rechteprüfung, `cd` prüft aber nur Lesen. Deshalb startet `run`
  auf der Platte nur mit angemeldeter Sitzung, Schreibrecht auf die Wurzel und Verwaltungsrecht (Eigentümer oder Administrator) auf die Wurzel und jeden zugeordneten
  Eintrag darunter (höchstens 4096 Einträge). Nie Wurzel: die Verwaltungswurzel selbst, Komponenten mit `.zehos` am Anfang und im Root-Profil alles unter `/etc`, `/var`
  und `/boot`. Sonst `cause='ProcessRootDenied'`. Einträge ohne Rechtezuordnung (vom Programm angelegt) bleiben erlaubt; zwischen Prüfung und Lauf kann sich der Baum ändern.
- Bündel auf die Platte (V28): `scripts/linux-root-disk.py <buendel.tar[.zst]> <platte.qcow2> --dest lb --strip 1` legt ein tar-Bündel als `/data/lb` auf eine
  neue FAT32-Platte (MBR, Typ `0x0C`, jeder Name mit langem Eintrag, damit Kleinschreibung erhalten bleibt). FAT kennt keine Links: Symlinks und harte Links werden
  zu Kopien (absolute Ziele ab der Bündelwurzel wie in der Prozesswurzel), fehlende Ziele, Ordnerkreise, Namen über 255 Zeichen, Pfade ab 4096 Bytes, in FAT
  verbotene Zeichen, Punkt oder Leerzeichen am Ende, `.zehos`-Teile, Namen, die sich nur in der Schreibweise unterscheiden, Einträge unter einem Link oder
  einer Datei und Namen, die kein UTF-8 sind, brechen vorher ab; ein Abbruch beim Schreiben lässt kein halbes Image zurück.
  `scripts/test-linux-root-disk-guest.py` startet ein Programm daraus im Desktop-Terminal (`cd /data/lb`, `run …`). Mit `--fetch lb/shot.png` holt `scripts/fetch-data-disk-file.py` danach eine vom Programm geschriebene Datei aus der Platten-Kopie (qemu-img + mtools, Gast vorher beendet), etwa den Screenshot von `bin/Hub --headless=screenshot --screenshot-path /shot.png`. Geprüft (27.11., KVM smp 1, Testbau `ZehOSLinuxRun`):
  Name mit 199 Zeichen, gemischte und kleine Schreibweise in `readdir`, aufgelöste Datei- und Ordnerlinks, Datei mit 20 MB. Grenzen: Ausführungsrechte gehen
  verloren (vorhandene Dateien melden 0755, V26). `run` und `execve` lesen vom Programm nur Kopf, Programmköpfe und die Dateibytes von `PT_LOAD` und
  `PT_INTERP` (`ElfFile.LoadedLength`); die Grenze von 128 MiB gilt für diesen Teil, Debugabschnitte dahinter zählen nicht (Ladybirds `WebContent`:
  175 MB Datei, 117 MB ladbar). Seit V30 liest `execve` davon nur den Kopf bis zum Ende der Programmköpfe; die Seiten der Programmsegmente kommen beim ersten Zugriff aus der Datei
  (Abschnitt „Dateiseiten erst beim Zugriff (V30)“). Der Interpreter und das erste Programm von `run` werden weiter ganz gelesen.
- Gastprobe: jedes Programm bekommt wie bei `run-linux.py` ein frisches Verzeichnis, `/data/linuxrun/<name>` (wenn `/data` eingehängt ist, sonst Arbeitsspeicher);
  die serielle Zeile `LINUX_RUN root <name> <wurzel|memory>` nennt es. Arbeitsverzeichnis ist der Unterordner `/w` darin (wird angelegt), weil `run-linux.py`
  ebenfalls in einem Unterordner startet: In "/" zeigte `ls .` den virtuellen Ordner `dev`, und `s1/dirs` erwartet vor `/d/e` noch einen Ordnernamen. Das Gastskript startet mit einem frischen Datenimage; ein zweiter Lauf auf demselben Image
  fände die Dateien des ersten.

## js-Vorbereitung (V9)

Gelesen: Ladybird `6fba5b78a104` (`AK/StackInfo.cpp`, `AK/Rust/src/stack.rs`, `AK/kmalloc.cpp`, `Libraries/LibCore/System.cpp`, `Libraries/LibGC/BlockAllocator.cpp`,
`Libraries/LibGC/PrimitiveStorage.cpp`, `Libraries/LibThreading/Thread.cpp`, `Libraries/LibJS/Rust/src/{source_text,parser/mod}.rs`, `Libraries/LibJS/Rust/src/utilities/{js,line_editor}.rs`,
`Utilities/js.cpp`), dazu musl 1.2 (`pthread_getattr_np`, `getrlimit`, `sysconf`). Nichts davon ist mit einem echten js belegt; das Binary kommt aus V4.
Code: `ProjektZeh/Processes/Syscalls/LinuxSyscallsLimits.cs`, Hosttests in `LinuxUserProcessTests` und `LinuxSyscallsTests`, Gastprogramm `experiments/LinuxAbi/src/v9/jsprep.c`.

| Nr | Name | Verhalten |
| --- | --- | --- |
| 25 | `mremap` | nur mit `ILinuxAddressSpace`, sonst `-ENOSYS`. Alter Bereich nicht ganz abgebildet `-EFAULT`; Verkleinern gibt das Ende frei; gleiche Größe liefert die Adresse; Vergrößern (auch mit `MREMAP_MAYMOVE`) und `MREMAP_FIXED`/`DONTUNMAP` `-ENOMEM` (Abweichung: musl-`realloc` und mimalloc kopieren dann); unausgerichtete Adresse, alte oder neue Größe 0 (nur private Abbildungen), unbekannte Flags, `FIXED`/`DONTUNMAP` ohne `MAYMOVE` `-EINVAL` |
| 302, 97, 160 | `prlimit64`, `getrlimit`, `setrlimit` | nur lesen: `RLIMIT_STACK` = Größe der Stackabbildung (Standard 8 MiB), `RLIMIT_NOFILE` 1024, `RLIMIT_CORE` 0, alle übrigen unbegrenzt; Setzen auf den geltenden Wert `0` ohne Wirkung, jeder andere Wert `-EPERM` (Abweichung: Linux erlaubt Senken), `old` nur bei Erfolg geschrieben (wie Linux); Nullzeiger bei `getrlimit`/`setrlimit` `-EFAULT`, bei `prlimit64` erlaubt; fremde PID `-ESRCH`, Ressource ≥ 16 `-EINVAL` |
| 204 | `sched_getaffinity` | eine CPU (Maske 1), Rückgabe 8; Länge < 8 oder nicht durch 8 teilbar `-EINVAL`, fremde PID `-ESRCH` |
| 157 | `prctl` | `PR_SET_NAME` prüft nur den Zeiger (ohne Wirkung), `PR_GET_NAME` liefert einen leeren Namen (Abweichung); alles andere `-EINVAL` (auch mimallocs `PR_SET_VMA`) |

Warum diese Aufrufe: musls `pthread_getattr_np` misst den Hauptstack, indem es unterhalb des Stackanfangs Seite um Seite `mremap(p-l-PAGE, PAGE, 2*PAGE, 0)`
versucht, solange `-ENOMEM` kommt. Mit `-ENOSYS` meldet es eine Seite; Ladybirds Rust-Seite (`AK/Rust/src/stack.rs:25-38`, genutzt in
`LibJS/Rust/src/parser/mod.rs:186-189`) setzte die Stackgrenze dann über den Stackzeiger, jeder JS-Aufruf wäre „Maximum call stack size exceeded“. Die Schutzseite
unter dem ZehOS-Stack ist eine Abbildung (PROT_NONE) und zählt mit (eine Seite mehr als Linux; LibJS hält `VM_STACK_SPACE_LIMIT` Abstand). Die C++-Seite
(`AK/StackInfo.cpp:122-135`) nimmt bei musl für den Hauptthread `RLIMIT_STACK`; ohne `prlimit64`/`getrlimit` bliebe die Struktur dort uninitialisiert.

### Lücken für js (Stand dieses Abschnitts)

Muss vor dem ersten js-Lauf geschlossen sein:

1. **Threads.** `GC::DecommitWorker` startet beim ersten freigegebenen Block mit aufgeschobenem Decommit einen Thread über `Threading::Thread::start()`,
   und das ist `MUST(try_start())` (`LibGC/BlockAllocator.cpp:349-357,494,638`; `LibThreading/Thread.cpp:58`). Ohne `clone` endet js beim ersten GC mit Abbruch.
   Gebraucht: `clone` mit `CLONE_VM|FS|FILES|SIGHAND|THREAD|SYSVSEM|SETTLS|PARENT_SETTID|CHILD_CLEARTID` (musl `pthread_create`), je Thread eigene FS-Basis,
   eigene TID (`gettid` ≠ `getpid`), `set_tid_address`/`CHILD_CLEARTID` mit futex-Wecken beim Threadende (musl `pthread_join`/`detach`), `exit` (nur der Thread)
   gegen `exit_group` (alle), echtes `futex` WAIT/WAKE mit Frist zwischen Threads (Bedingungsvariable mit `wait_for`), `tgkill` für `pthread_kill`/Abbruch,
   gemeinsamer Adressraum mit Sperre um Karte und Seitentabelle. Der zweite Thread (`LibJS source parking`, `LibJS/Rust/src/source_text.rs:336-342`) ist
   optional: scheitert sein Start, läuft js weiter.
2. **V2c** (`task/lb-v2c-aufrufe`, Review offen): `MAP_FIXED` ist Ladybirds `commit_memory`/`decommit_memory` (`LibCore/System.cpp:193-221`),
   `madvise(MADV_FREE)` der Block-Decommit (`BlockAllocator.cpp:225-260`). Ohne V2c scheitert der erste GC-Chunk mit `MUST`.
3. **Rohmodus** (`task/lb-v3-raw`, Review offen): js liest über libedit (`Utilities/js.cpp:10-48`); LibLine gibt es in diesem Stand nicht mehr.

Sollte vorher geklärt sein (Frage an den V4-Bau):

4. **libedit und terminfo.** Die Umgebung von `run` setzt kein `TERM` (`CosmosLinuxRun.Environment`; `HOME=/` seit V28b). Ohne `TERM` nimmt libedit ein dummes
   Terminal (keine Zeilenbearbeitung); mit `TERM` braucht ein statisches ncurses eine eingebaute Beschreibung (`--with-fallbacks`) oder eine terminfo-Datei
   im Prozessdateisystem. Die Historie geht nach `$HOME/.js-history`, ohne `HOME` (und ohne `/etc/passwd`) nach `/.js-history` (`js.rs:2017-2030`).
5. **ICU-Daten.** Liest das js-Binary ICU-Daten aus einer Datei, braucht es Dateiabbildungen (`mmap` mit fd). Erledigt mit V12 (unten).
6. **Signale.** libedit setzt Handler für SIGINT, SIGWINCH, SIGTSTP u. a.; zugestellt wird nichts. Strg+C beendet das Programm (`signal 2`) statt die Zeile zu verwerfen.

Geprüft, kein Handlungsbedarf: Reservierungen von 64 GiB (GC-Region, 2 × 32 GiB, Kopf und Ende per `munmap`) und 4 TiB + Rand (`PrimitiveStorage`) mit
`PROT_NONE|MAP_NORESERVE` passen in den Bereich ab `MmapBase` und kosten keine Frames; `mprotect`/`munmap` laufen über die Frames, nicht über die Länge.
`MADV_POPULATE_WRITE` (`-EINVAL`) wird ignoriert (`BlockAllocator.cpp:145-148`). `sysconf(_SC_NPROCESSORS_ONLN)` zählt die Maske aus `sched_getaffinity`.
Nicht an diesem Stand gelesen (mimalloc und Rust-`std` liegen außerhalb des Ladybird-Baums), nur erwartet: mimalloc öffnet `/sys/...`-Dateien optional,
Rust-`std` legt unter musl keine Stackwache für den Hauptthread an und braucht `sigaltstack`, `sigaction` und `poll` auf fd 0–2 (gibt es).

## Threads (V10)

Plattformunabhängig in `ProjektZeh/Processes/LinuxThreads.cs` und `LinuxUserProcess` (Hosttests `LinuxThreadsTests`), im Kernel in
`ProjektZeh/Runtime/CosmosLinuxRun.cs`. Gastprobe: `experiments/LinuxAbi/src/v10` (threads, thrxit, thrmain, thrsegv), Erwartungen aus Linux.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 56 | `clone` | nur Threads: `CLONE_VM|FS|FILES|SIGHAND|THREAD|SYSVSEM` müssen alle gesetzt sein, dazu erlaubt `SETTLS`, `PARENT_SETTID`, `CHILD_SETTID`, `CHILD_CLEARTID`, `DETACHED`, Signalbyte (ignoriert wie bei Linux); `THREAD` ohne `SIGHAND` oder `SIGHAND` ohne `VM` `-EINVAL`; `CLONE_VM|CLONE_VFORK` mit Austrittssignal ist ein vfork-Kind (V15, unten), ohne `CLONE_VM` ein fork-Kind (V21, unten), andere Kombinationen und unbekannte Bits `-ENOSYS`; über 64 Threads je Prozess, über 256 Kernelthreads im ganzen Lauf (alle Prozesse zusammen, V36) oder nach `exit_group` `-EAGAIN`. Stack 0 heißt Stack des Elternthreads. TIDs ab PID+1, frei werdende TIDs beendeter Threads nach dem Umlauf bei 2^22 wieder ab 1 (PID und laufende übersprungen) |
| 435 | `clone3` | `-ENOSYS` (glibc fällt auf `clone` zurück) |
| 60 | `exit` | beendet nur den Thread: `clear_child_tid` wird 0 und ein Wartender geweckt (pthread_join); der letzte Thread beendet den Prozess mit seinem Code |
| 231 | `exit_group` | beendet alle Threads; futex-Wartende und Schlafende kehren mit `-EINTR` zurück, ein Lesen auf fd 0 bekommt Dateiende, dann verlassen alle den Ring 3. `clear_child_tid` der übrigen Threads bleibt ungeschrieben: Linux schreibt es nur, solange ein anderer den Adressraum nutzt, und das kann ohne zweiten Prozess, gemeinsamen Speicher oder ptrace niemand sehen |
| 202 | `futex` | WAIT/WAIT_BITSET schlafen wirklich, bis ein anderer Thread weckt (`0`), die Frist abläuft (`-ETIMEDOUT`; WAIT relativ, WAIT_BITSET absolut auf MONOTONIC oder mit `FUTEX_CLOCK_REALTIME` auf der Wanduhr) oder der Prozess endet (`-EINTR`); abweichender Wert `-EAGAIN`; WAKE/WAKE_BITSET wecken in Wartereihenfolge und liefern die Anzahl; REQUEUE/CMP_REQUEUE hängen um; WAKE_OP, PI-Futexe `-ENOSYS`; `FUTEX_PRIVATE_FLAG` ohne Wirkung (ein Adressraum) |
| 200, 234 | `tkill`, `tgkill` | Ziel prüfen (`-ESRCH`, `-EINVAL`), Signal 0 `0`; ignorierte Signale (SIG_IGN, SIGCHLD/CONT/URG/WINCH) `0`; SIGTSTP/TTIN/TTOU mit Standardaktion `0` und verworfen (verwaiste Prozessgruppe, wie Linux); blockierte Signale bleiben anhängig, bis `rt_sigprocmask` sie freigibt (dann Standardaktion) oder `rt_sigaction` sie ignoriert (verworfen); Standardaktion beendet den Prozess (Status `signal <n>`), SIGSTOP ebenfalls (kein Anhalten); mit Handler anhängig, der Handler läuft beim nächsten Rücksprung aus einem Aufruf (V18) |
| 62 | `kill` | V15: Prozesse des Laufs (Baum ab dem ersten Prozess); `pid > 0` ein Prozess (Zombie `0` ohne Wirkung, geerntet `-ESRCH`), `0` die eigene Gruppe, `-<pgid>` die Prozesse der Gruppe (V35; nur Zombies: `0` ohne Wirkung, leer `-ESRCH`), `-1` alle außer Aufrufer und erstem Prozess, der Aufrufer zuletzt; Zustellung wie `tgkill`, an einen anderen Prozess verlassen dessen Threads den Ring 3 (nicht der Aufrufer); während vfork als Maske gemerkt und nach `execve` dem neuen Abbild zugestellt, SIGKILL/SIGSTOP vor den übrigen (endet das Kind vor `execve`, verfällt es). Waisen (Elternprozess beendet, auch geerntet) bleiben erreichbar, hängen aber nicht an init: `getppid` liefert die tote PID, ihr Status geht an niemanden. Keine Rechteprüfung (eine UID je Lauf) |
| 35, 230 | `nanosleep`, `clock_nanosleep` | Uhren 0, 1, 4–7, 9, 11 (REALTIME, MONOTONIC, BOOTTIME, TAI, grobe), mit `TIMER_ABSTIME`; CPU-Zeituhren und unbekannte `-EINVAL`; nach vollem Schlaf `rem` 0 (V2c); mit Threads schläft der Aufruf auf der futex-Tabelle und endet mit `exit_group` (`-EINTR`, `rem` dann unberührt) |
| 34 | `pause` | schläft, bis ein Signal mit Handler kommt oder der Prozess endet (`-EINTR`) |

Umsetzung und Grenzen:

- Je Linux-Thread ein Kernelthread auf derselben `UserPageTable`. Der Kindthread betritt den Ring 3 auf dem `syscall`-Befehl des Elternthreads (RIP − 2) mit
  genullten Registern; sein erster Aufruf übernimmt den gesicherten Frame des Elternthreads (rax 0, neuer Stack) statt verteilt zu werden. Das geht ohne
  Cosmos-Patch, weil der Rückweg aus `syscall` jedes Register aus dem Frame herstellt. FS-Basis je Thread (`CLONE_SETTLS`, `arch_prctl`).
- Der FPU-/SSE-Zustand des Kindes ist der Startzustand (FCW 0x37F, MXCSR 0x1F80), nicht die Kopie des Elternthreads (musl und glibc setzen nichts voraus).
- Seit Tor N4-Z (Vorgabe, `zehos.linuxsmp=1`) laufen die Threads eines Programms auf der ganzen CPU-Menge seines Laufs (N4-S2; `munmap`/`mprotect`
  schießen seit dem Cosmos-Patch tlb-shootdown auf allen CPUs ab). Mit `zehos.linuxsmp=0` (Opt-out) laufen sie wie vorher auf **einer** CPU (die erste
  der Menge des Programmthreads; Kinder erben sie). Im Gast belegt der Satz `n4smp` (`experiments/LinuxAbi/README.md`, N4-S5) das Laufen auf mehreren CPUs;
  `test-linux-all.py --linuxsmp 0` prüft das Opt-out.
- Speicher (Karte, Frames, brk) schützt eine Sperre im Prozess; futex liest den Wert unter der Sperre seines Eimers (N4-S4: 16 Eimer nach
  `(Adresse >> 2) % 16`, Requeue hält beide in aufsteigender Nummer; Reihenfolge: futex-Eimer vor Speicher vor `UserPageTable` vor `PageAllocator`).
  `FUTEX_WAKE` weckt nur die gewählten Wartenden (ein Warteobjekt je Thread), nicht alle des Prozesses. Schlafen in Scheiben von 50 ms, damit Abbruch und Zeitlimit jeden Thread erreichen.
- Ein Absturz in einem Thread (Ausnahme, ungültige Register, Fehler der Brücke) beendet den ganzen Prozess wie bei Linux. `pthread_exit` in `main` lässt die
  anderen weiterlaufen; der Prozess endet mit dem letzten Thread.
- Signalmaske je Thread seit V38, ebenso an einen Thread gerichtete anhängige Signale (tgkill, tkill); Signale an den Prozess und der Alternativstack sind je Prozess (V18 stellt zu, siehe dort); `rt_sigsuspend` gibt es seit v46 (Wartemaske wie ppoll, immer -EINTR); `rt_sigpending` (V23) meldet anhängig und blockiert der einen Prozessmenge (Echtzeitsignale gibt es nicht).
- Dateien (V11): Deskriptortabelle, Arbeitsverzeichnis, `LinuxFileSystem` und die offenen Dateien schützt eine Sperre je Prozess (`ILinuxFiles.FileGate`). Jeder Datei- und Pfadaufruf läuft ganz unter ihr, auch `pread` (Position sichern, lesen, zurücksetzen) ist dadurch atomar; Dateiaufrufe verschiedener Threads laufen nacheinander, auch während einer langsamen Platte. Schreiben auf das Terminal und Lesen von fd 0 halten sie nicht (Lesen wartet auf Eingabe). Reihenfolge: Dateisperre vor Speichersperre und vor `StorageLock`, nie zusammen mit der futex-Tabelle. Grenze: Ersetzt ein Thread fd 0 per `dup2`, während ein anderer `read` darauf beginnt, kann dieser `-EBADF` sehen (die Art des Deskriptors wird vor der Sperre bestimmt).
- Ein Thread, der in `read` auf fd 0 wartet, endet beim Prozessende über das Dateiende der Sitzung; ohne Sitzung (Gastprobe) liest fd 0 ohnehin leer.

## /proc/self/exe und Dateiabbildung (V12)

Ladybird sucht seine ICU-Daten (`icudt78l.dat`, 27 MB) über `readlink("/proc/self/exe")` unter `<bindir>/../share/Lagom/icu/` und bildet sie mit
`mmap(PROT_READ, MAP_SHARED)` ab; die Datei wird danach geschlossen (`LibCore/MappedFile.cpp`).

- `readlink`/`readlinkat` auf `/proc/self/exe` oder `/proc/<eigene PID>/exe` (nach Normalisierung) liefern den Programmpfad im Prozess. `run` setzt ihn
  aus dem Pfad der Shell relativ zur Prozesswurzel: `cd /data/app`, `run bin/js` ergibt `/bin/js`. Liegt das Programm außerhalb der Wurzel
  (`run /data/t/js` aus `/data/app`) oder läuft der Prozess ohne Wurzel auf der Platte (Shell in `/` oder direkt auf einem Laufwerk), gibt es den
  Link nicht (`-ENOENT`). Seit V29 auch `/proc/<pid>/exe` anderer Prozesse des Laufs; das übrige `/proc` steht im Abschnitt V29.
- `mmap` mit Datei-fd war bis V29 eine **Kopie** (seit V30 nur noch für andere Dateiarten als reguläre Dateien, etwa `/proc`; reguläre Dateien siehe
  „Dateiseiten erst beim Zugriff (V30)“): Der Bereich wird anonym belegt, ab dem Versatz (seitenausgerichtet, sonst `-EINVAL`) wie mit `pread` gefüllt,
  hinter dem Dateiende mit Nullen, und erst danach auf den gewünschten Schutz gesetzt. Die Dateiposition bleibt. Das ist `MAP_PRIVATE` bis auf einen
  Punkt: Spätere Änderungen an der Datei sieht die Abbildung nicht. `MAP_SHARED` geht deshalb nur ohne `PROT_WRITE`; beschreibbar geteilt bleibt
  `-ENODEV` (nichts flösse in die Datei zurück). Weitere Fehler: Terminal und Verzeichnis `-ENODEV`, nur zum Schreiben geöffnet `-EACCES`,
  unbekannter fd `-EBADF`. Seiten hinter dem Dateiende lesen sich als Nullen statt `SIGBUS`; über 2 GiB hinaus bleibt der Rest Null.
- `MAP_FIXED` mit Datei-fd: seit V25 erlaubt (siehe „Dynamisch gelinkte Programme (V25)“). Scheitert die Kopie mittendrin (Speichermangel `-ENOMEM`, Lesefehler, Abbruch `-EINTR`), gibt `mmap` den Bereich frei und meldet den Fehler;
  eine teilweise gefüllte Abbildung bleibt nie zurück.
- Die Kopie belegte sofort Speicher in voller Länge (ICU: 27 MB von 512 MiB je Programm) und lief unter der Dateisperre (V11), darin die Speichersperre;
  seit V30 belegt die ICU-Abbildung nur die berührten Seiten.
- Geprüft im Gast (KVM, smp1): `js` findet und lädt die ICU-Daten; der nächste fehlende Aufruf ist `pipe2` (Ereignisschleife, `EventLoopImplementationUnix.cpp:165`).

## Pipes und sysinfo (V13)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxPipe.cs`, `LinuxFileSyscalls.cs` und `LinuxSyscallsMore.cs` (Hosttests `LinuxPipeTests`); Speicher im
Kernel aus `CosmosSystemInfo.PhysicalMemory` (`CosmosLinuxRun.CosmosLinuxHost`). Anlass: der strace von js (V4) zeigt `pipe2` und `sysinfo`; LibCore weckt seine
Ereignisschleife aus anderen Threads über eine Pipe.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 22, 293 | `pipe`, `pipe2` | kleinste freie Nummern für Lese- und Schreibende; vfork-Kinder und `SCM_RIGHTS` teilen die Enden (V15, V16); Flags `O_CLOEXEC` (setzt `FD_CLOEXEC` auf beiden Nummern, V15) und `O_NONBLOCK`, andere (`O_DIRECT`) `-EINVAL`; `-EFAULT` gibt beide Nummern wieder frei, `-EMFILE` ebenso |
| 0, 19 | `read`, `readv` auf dem Leseende | blockiert ohne Daten bis zu einem Schreiben, bis kein Schreibende mehr offen ist (`0`, EOF) oder zum Abbruch (`-EINTR`); mit `O_NONBLOCK` `-EAGAIN`; liefert das Verfügbare, höchstens 4096 Bytes je Aufruf; auf dem Schreibende `-EBADF` |
| 1, 20 | `write`, `writev` auf dem Schreibende | Puffer 64 KiB; bis 4096 Bytes (`PIPE_BUF`) ganz oder gar nicht; voll blockiert es, mit `O_NONBLOCK` `-EAGAIN`; ohne Leseende `-EPIPE` und `SIGPIPE` (V18); auf dem Leseende `-EBADF` |
| 7 | `poll` | Leseende `POLLIN` mit Daten, `POLLHUP` ohne Schreibende; Schreibende `POLLOUT` bei mindestens 4096 Bytes Platz, ohne Leseende `POLLERR` (seit V22 zusammen mit `POLLOUT` wie Linux' `pipe_poll`); wartet auf Pipe-Enden ohne Dateisperre und wacht beim Schreiben, Lesen oder Schließen eines anderen Threads auf |
| 3 | `close` | erst das letzte `close` eines Endes (nach `dup`) meldet dem anderen EOF beziehungsweise `EPIPE`; Ungelesenes wird mit dem Leseende verworfen |
| 5, 8 | `fstat`, `lseek` | `S_IFIFO` mit 0600, Größe 0; `lseek` `-ESPIPE` |
| 99 | `sysinfo` | `uptime` aus der monotonen Uhr in Sekunden, `totalram`/`freeram` in Bytes (`mem_unit` 1) aus dem Seitenverwalter von Cosmos, `procs` 1; Lastwerte, Swap, `sharedram`, `bufferram` 0 |

Grenzen: Ein `write` über 4096 Bytes mit `O_NONBLOCK` wird in Stücken zu 4096 Bytes geschrieben; ist weniger als ein Stück frei, kommt `-EAGAIN` (Linux schriebe
den freien Rest). Schließt ein Thread das Schreibende, während ein anderer noch hineinschreibt, sieht der Leser schon EOF (Linux hält die Datei bis zum Ende
des Aufrufs). `ioctl(FIONREAD)` seit V33; `select` gibt es nicht (`ppoll` seit V19, `epoll` seit V22). Die Pipe-Sperre ist eine Blattsperre: Dateisperre vor Pipe-Sperre, darin weder
Benutzerspeicher noch eine andere Sperre. `read` auf dem Leseende prüft den Puffer vor dem Entnehmen; gibt ein anderer Thread ihn danach per `munmap` oder
`mprotect` frei, scheitert das Zurückschreiben mit `-EFAULT`, und die entnommenen Bytes sind verloren (Abweichung: Linux rückt in `pipe_read` erst nach erfolgreichem Kopieren vor und behält sie).

## Prozesse starten und warten (V15)

Plattformunabhängig in `ProjektZeh/Processes/LinuxSpawn.cs`, `LinuxWait.cs`, `LinuxOpenFiles.cs`, `Syscalls/LinuxSyscallsSpawn.cs` und `LinuxSyscallsWait.cs`
(Hosttests `LinuxSpawnTests`, `LinuxProcessWaitTests`; Gastprogramme `experiments/LinuxAbi/src/v15/spawn.c` und `wait.c`, Erwartung Linux 6.12 in
`expected/v15`). Anlass: Ladybird startet WebContent und die Helfer mit `posix_spawn`; musl ruft dafür `clone(CLONE_VM|CLONE_VFORK|SIGCHLD)` und im Kind
`execve`. `fork` mit eigenem Speicher kam mit V21 (unten).

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 56, 58 | `clone` (vfork-Form), `vfork` | `CLONE_VM|CLONE_VFORK` und Austrittssignal (sonst nichts): das Kind ist ein eigener Prozess (PID aus dem gemeinsamen Namensraum der PIDs und TIDs eines Laufs, Kopie der Deskriptortabelle samt `FD_CLOEXEC`, Handler, Arbeitsverzeichnis) auf dem Speicher und Stack aus `clone` (0: der bisherige) des Elternprozesses; dessen aufrufender Thread wartet, bis das Kind `execve` oder `exit` ruft, und bekommt dann die PID. vfork im vfork-Kind und andere Flags `-ENOSYS`, ohne Mittel `-EAGAIN` |
| 59 | `execve` | im vfork-Kind; außerhalb davon seit V19 Ersatz des eigenen Abbilds (mit weiteren Threads `-ENOSYS`: kein Austausch des Adressraums unter laufenden Threads); Pfadfehler wie `open`, keine reguläre Datei oder ohne Ausführrecht (kein `x` in `st_mode`) `-EACCES` (V26), ladbarer Teil (Kopf bis Ende des letzten Segments, V28) über 128 MiB `-ENOMEM`; argv/envp: Zeichenkette über 128 KiB, mehr als 32768 Einträge oder zusammen über 2 MiB `-E2BIG`; ELF-Fehler `-ENOEXEC` (auch Segmente mit Schreib- und Ausführrecht, W^X); fehlt der Interpreter aus `PT_INTERP`, dessen Fehlernummer (meist `-ENOENT`, V25), kaputte Argumente `-EINVAL`. Danach: neuer Adressraum, Nummern mit `FD_CLOEXEC` geschlossen, Handler auf `SIG_DFL` (SIG_IGN und Signalmaske bleiben, der Alternativstack nicht), während vfork gemerkte Signale zugestellt (siehe `kill`, V10) |
| 61 | `wait4` | `pid > 0`, `-1`, `0` (eigene Gruppe), `< -1` (Gruppe); `WNOHANG` (0 ohne fertiges Kind); `WUNTRACED`/`WCONTINUED` angenommen, warten aber nur auf das Ende (keine gestoppten Prozesse); Status wie Linux (`exit n`: n << 8, Signal: Nummer); rusage Nullen (keine Rechenzeit je Prozess); kein passendes Kind `-ECHILD`, unbekannte Optionen `-EINVAL`, `INT_MIN` `-ESRCH`; `-EFAULT` nach dem Abholen wie Linux |
| 247 | `waitid` | `P_ALL`, `P_PID`, `P_PGID` (`P_PIDFD` `-EINVAL`: es gibt keine pidfds); `WEXITED` nötig, `WNOWAIT` lässt das Kind stehen; mit `WNOHANG` ohne fertiges Kind Nullen in `si_signo`/`si_pid` |
| 110 | `getppid` | PID des Elternprozesses, 0 beim ersten Prozess des Laufs; Waisen behalten die tote PID |
| 62 | `kill` | siehe V10-Tabelle |

Umsetzung und Grenzen:

- Offene Dateien zählt `LinuxOpenFiles` je Lauf: Eine Datei, ein Pipe-Ende, ein Socket (V16) oder eine eventfd/inotify (V20) schließt erst mit der letzten
  Nummer irgendeines Prozesses (`close` im Kind lässt die Pipe der Eltern offen). Ein Prozess schließt beim Ende alle Nummern, bevor `wait4` ihn sieht.
- SIGCHLD geht beim Ende an die Eltern (V18); ignoriert der Elternprozess SIGCHLD oder setzt `SA_NOCLDWAIT`, bleibt kein Zombie.
- Waisen gehen nicht an init (der erste Prozess eines Laufs ist das Programm, kein init); ihr Status geht an niemanden.

## Unix-Sockets (V16)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxUnixSocket.cs` und `LinuxSyscallsSocket.cs` (Hosttests `LinuxUnixSocketTests`, Gastprogramm
`experiments/LinuxAbi/src/v16/pair.c`, Erwartung Linux 6.12 in `expected/v16/pair.txt`). Anlass: Ladybird (LibIPC) verbindet Browser und WebContent über
`socketpair(AF_UNIX)` und reicht Dateien mit `SCM_RIGHTS` weiter. Namen, `socket`/`bind`/`listen`/`connect`/`accept4` stehen in `LinuxUnixNames.cs`,
`LinuxUnixSocket.Listen.cs` und `LinuxSyscallsUnixBind.cs` (Hosttests `LinuxUnixNamesTests`, `LinuxUnixListenTests`, Gastprogramm `src/v16/unix.c`).

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 41 | `socket` | `AF_UNIX` und seit V27 `AF_INET` nur auf Loopback (Abschnitt unten; `AF_INET6` und andere `-EAFNOSUPPORT`); bei `AF_UNIX` `SOCK_STREAM`, `SOCK_SEQPACKET` (`SOCK_DGRAM` über `socket` weiter `-ESOCKTNOSUPPORT`: nur als `socketpair`, V23), unbekannte Flags `-EINVAL`; `SOCK_NONBLOCK`, `SOCK_CLOEXEC` |
| 49 | `bind` | abstrakte Namen (führendes Nullbyte, binär) und Pfade relativ zum Arbeitsverzeichnis; ein Pfad legt eine leere Datei an (vorhanden: `-EADDRINUSE`), die nach `close` stehen bleibt; Länge 2 bindet automatisch (`\0` und fünf Hexziffern); schon gebunden oder angenommenes Ende `-EINVAL`; Namen gelten je Lauf |
| 50 | `listen` | unbenannt oder verbunden `-EINVAL`; Rückstand bis 4096, wie Linux wartet eine Verbindung mehr als angegeben |
| 42 | `connect` | legt das Gegenende sofort an (Senden vor `accept` geht); volle Warteschlange: blockierend warten, sonst `-EAGAIN`; kein Lauschender, gewöhnliche Datei oder anderer Typ unter abstraktem Namen `-ECONNREFUSED`, anderer Typ unter Pfad `-EPROTOTYPE`, fehlender Pfad `-ENOENT` (auch nach `unlink`), verbunden `-EISCONN`, Länge bis 2 `-EINVAL` |
| 43, 288 | `accept`, `accept4` | älteste Verbindung; nicht lauschend `-EINVAL`, leer mit `O_NONBLOCK` `-EAGAIN`; Name des Verbindenden (unbenannt: Länge 2); `SOCK_NONBLOCK`, `SOCK_CLOEXEC`; `close` des Lauschenden beendet nicht angenommene Verbindungen (EOF beim Verbindenden) |
| 51, 52 | `getsockname`, `getpeername` | Länge wie Linux (Pfad mit Nullbyte, abstrakt genau, unbenannt 2), gekürzt auf den Puffer; das angenommene Ende trägt den Namen des Lauschenden; `getpeername` unverbunden `-ENOTCONN` |
| 53 | `socketpair` | nur `AF_UNIX` (`AF_INET` `-EOPNOTSUPP` wie Linux, andere `-EAFNOSUPPORT`), `SOCK_STREAM` und `SOCK_SEQPACKET` (`SOCK_DGRAM` seit V23, verbundenes Paar; Typ außerhalb 1..10 `-EINVAL`, andere `-ESOCKTNOSUPPORT`; Dgram: Nachrichtengrenzen, leere Datagramme, SCM_RIGHTS, kein EOF beim close der Gegenseite, dann Senden `-ECONNREFUSED` (eigenes SHUT_WR zuerst `-EPIPE`), Warteschlange höchstens 10 Nachrichten (max_dgram_qlen, auch leere): voll `-EAGAIN` beziehungsweise blockierend, poll ohne POLLOUT), Protokoll 0; `SOCK_NONBLOCK`, `SOCK_CLOEXEC`; `-EFAULT` vor dem Anlegen |
| 46, 44 | `sendmsg`, `sendto` | Puffer je Richtung 212992 Bytes (`wmem_default`); Stream blockierend ganz, mit `O_NONBLOCK`/`MSG_DONTWAIT` so viel wie passt; Seqpacket ganz oder `-EAGAIN`, über 212992 Bytes `-EMSGSIZE`; Unix-Sockets und Pipes eines Laufs puffern zusammen höchstens 64 MiB (Nutzbytes plus 512 je Nachricht, bei Pipes der Ring über 256 Bytes hinaus), darüber wartet der Schreiber oder bekommt `-EAGAIN` (Linux: `sk_sndbuf`, `pipe-user-pages-soft`); Stream mit Zieladresse `-EISCONN`; `MSG_OOB` `-EOPNOTSUPP`; nach Ende oder `shutdown` `-EPIPE` mit `SIGPIPE`, außer mit `MSG_NOSIGNAL` (V18) |
| 47, 45 | `recvmsg`, `recvfrom` | Stream fasst Nachrichten zusammen und endet nach der ersten mit Dateien; Seqpacket eine Nachricht, Rest verworfen mit `MSG_TRUNC` (`MSG_TRUNC` im Aufruf liefert die volle Länge); `MSG_PEEK`, `MSG_WAITALL`, `MSG_DONTWAIT`, `MSG_CMSG_CLOEXEC`; `msg_name` ist der Name des Senders, `msg_namelen` 0 bei unbenanntem Sender |
| 46/47 | `SCM_RIGHTS` | bis 253 Dateien je Nachricht; die Nachricht hält jede Datei wie eine Nummer (`LinuxOpenFiles` des Laufs), also überlebt sie das `close` des Senders und das Ende eines Kindprozesses; zu kleiner Hilfsdatenpuffer oder volle Tabelle: Rest geschlossen, `MSG_CTRUNC`; `MSG_PEEK` gibt zusätzliche Nummern; `read`/`recvfrom` verwerfen mitgeschickte Dateien; `SCM_CREDENTIALS` angenommen, nicht weitergereicht; andere Typen `-EINVAL` |
| 48 | `shutdown` | `SHUT_RD`: Gepuffertes bleibt lesbar, dann EOF, Gegenseite `-EPIPE`; `SHUT_WR`: eigenes Senden `-EPIPE`, Gegenseite liest den Rest und EOF; sonst `-EINVAL`, ohne Verbindung `-ENOTCONN` |
| 3 | `close` | letzter Verweis (Nummern und Nachrichten): Gegenseite EOF/`-EPIPE`; Ungelesenes und mitgeschickte Dateien verfallen; lag Ungelesenes vor, meldet die Gegenseite einmal `-ECONNRESET` (`send`, `recv`, `SO_ERROR`, `POLLERR`) wie Linux |
| 7 | `poll` | `POLLIN` mit Daten oder nach dem Ende der Gegenseite, `POLLRDHUP` nach deren `SHUT_WR`/`close`, `POLLHUP` wenn beide Richtungen zu sind, `POLLOUT` solange höchstens ein Viertel des Sendepuffers belegt ist |
| 55, 54 | `getsockopt`, `setsockopt` | `SO_TYPE`, `SO_ERROR`, `SO_SNDBUF`/`SO_RCVBUF` (212992), `SO_PEERCRED` (bei `socketpair` PID des Erzeugers), `SO_DOMAIN`, `SO_PROTOCOL`, `SO_PASSCRED`, `SO_ACCEPTCONN` (1 nach `listen`); `setsockopt` nimmt Puffergrößen, `SO_PASSCRED` und `SO_PASSSEC` still an, alles andere (etwa `SO_RCVTIMEO`) `-ENOPROTOOPT` |
| 5 | `fstat` | `S_IFSOCK` mit 0777, Größe 0 |

Grenzen: Ein Socket, das sich selbst (oder einen Kreis von Sockets) in einer ungelesenen Nachricht trägt, wird nie geschlossen (Linux räumt solche Kreise mit
einem Garbage Collector ab). Deshalb gilt wie in Linux 6.12 (`too_many_unix_fds`) eine Grenze: Sind im Lauf mehr als 1024 Dateien
(RLIMIT_NOFILE) in Nachrichten unterwegs, lehnt `sendmsg` mit `SCM_RIGHTS` mit `-ETOOMANYREFS` ab (geprüft nach den Nummern, also `-EBADF` zuerst, und vor dem Anhängen, wie Linux). Abweichung: Linux nimmt Prozesse mit `CAP_SYS_RESOURCE` oder `CAP_SYS_ADMIN` (root) aus, hier gilt die Grenze auch für uid 0 (ohne GC wäre sie sonst wirkungslos); ohne GC bleibt
ein Lauf mit verwaisten Kreisen danach an der Grenze, Linux gibt sie nach `unix_gc` wieder frei (N5-J F3). Das letzte `close` einer langen Kette
(Socket in Socket) gibt iterativ frei, nicht rekursiv (N5-J F1). Der Puffer zählt Nutzbytes, nicht den Verwaltungsaufwand je Nachricht wie Linux; wie viele Bytes bis `-EAGAIN` passen, weicht ab.
Rechte: `bind` legt die Socketdatei mit 0755 an, ohne `umask` (es gibt keine), und `connect` prüft nur, dass der Pfad ein Socket ist, nicht das
Schreibrecht darauf (Linux verlangt `w`); da alle Prozesse eines Laufs eine UID haben, weicht nur ein bewusst schreibgeschützter Socketpfad ab. Pfadnamen
werden als UTF-8 gelesen: ungültige Bytefolgen werden zu U+FFFD, zwei solche Namen können zusammenfallen. Die Socket-Sperre ist eine Blattsperre (Dateisperre vor Socket-Sperre); Senden und Empfangen warten ohne Dateisperre. Pipes und Sockets warten seit V16 mit dem
Abbruch des aufrufenden Prozesses (`ILinuxPollable.ReadAs`/`WriteAs`/`WaitPoll`): Vorher lieferte eine Pipe, die ein beendetes vfork-Kind angelegt hatte, den
Eltern nur noch `-EINTR`.

### AF_INET nur auf Loopback (V27)

Plattformunabhängig in `LinuxUnixSocket.Inet.cs`, `LinuxSyscallsInet.cs` und `LinuxInetPorts.cs` (Hosttests `LinuxInetSocketTests`, Gastprogramm
`experiments/LinuxAbi/src/s3/tcp_echo.c`, Erwartung Linux 6.12 in `expected/s3/tcp_echo.txt`). Es gibt keine Netzwerkkarte und keinen TCP/IP-Stapel: Ein
TCP-Socket ist ein Unix-Stream-Socket mit Familie `AF_INET` und Adresse statt Namen (dieselben Kanäle, Puffer, `shutdown`-, `close`- und `poll`/`epoll`-Regeln
wie oben, ohne `SCM_RIGHTS`); UDP hat einen eigenen Eingang je Socket. Ports gelten je Lauf (alle Prozesse eines Laufs teilen das Loopback-Netz).

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 41 | `socket` | `SOCK_STREAM` (Protokoll 0 oder 6) und `SOCK_DGRAM` (0 oder 17); anderes Protokoll `-EPROTONOSUPPORT`, andere Typen `-ESOCKTNOSUPPORT` |
| 49 | `bind` | `sockaddr_in` ab 16 Bytes (kürzer `-EINVAL`), Familie `AF_INET` (`AF_UNSPEC` nur mit 0.0.0.0, sonst `-EAFNOSUPPORT`); Adresse 0.0.0.0 oder 127.0.0.0/8, sonst `-EADDRNOTAVAIL`; Port 0 vergibt einen aus 32768..60999; belegt `-EADDRINUSE`, schon gebunden `-EINVAL`; TCP und UDP haben getrennte Ports |
| 50 | `listen` | ungebunden: automatisch 0.0.0.0 mit kurzlebigem Port; UDP `-EOPNOTSUPP` |
| 42 | `connect` | Länge als `int` (obere Registerbits zählen nicht), negativ oder über 128 `-EINVAL`, unter 2 `-EINVAL`; `AF_UNSPEC` trennt (V27b, siehe unten). TCP: zuerst der Zustand (verbunden, angenommen oder lauschend `-EISCONN`), dann unter 16 Bytes `-EINVAL`, Familie nicht `AF_INET` `-EAFNOSUPPORT`; Ziel 0.0.0.0 gilt als 127.0.0.1, nicht lokal `-ENETUNREACH`; ohne Lauschenden blockierend `-ECONNREFUSED`, mit `O_NONBLOCK` `-EINPROGRESS` und danach `SO_ERROR` 111 einmal, `poll` `POLLOUT|POLLERR|POLLHUP`, das nächste `connect` liefert den Fehler (`-ECONNREFUSED`, schon mit `SO_ERROR` abgeholt `-ECONNABORTED`), das übernächste versucht neu; Erfolg sofort (auch nichtblockierend 0), bei vollem Rückstand nichtblockierend `-EINPROGRESS` (das nächste `connect` 0, danach `-EISCONN`); ungebunden vorher automatischer Port; UDP: bindet automatisch und setzt die Gegenstelle für `send`/`write`/`getpeername`, danach nimmt das Socket nur Datagramme von ihr an |
| 43, 288 | `accept`, `accept4` | wie oben; Name ist die `sockaddr_in` des Verbindenden (Länge 16); das angenommene Ende trägt den Port des Lauschenden, bei 0.0.0.0 die Adresse 127.0.0.1 |
| 51, 52 | `getsockname`, `getpeername` | `sockaddr_in`, Länge 16, gekürzt auf den Puffer; ungebunden 0.0.0.0:0; unverbunden `getpeername` `-ENOTCONN` |
| 44, 46 | `sendto`, `sendmsg` | TCP übergeht Zieladresse und Hilfsdaten; UDP: Adresslänge als `int`, bei `sendto` mit Adresse unter 16 Bytes (auch 0) `-EINVAL`, bei `sendmsg` `msg_namelen` negativ `-EINVAL`, über 128 gekürzt, 0 ohne Ziel; Familie `AF_INET` oder `AF_UNSPEC`; Datagramm bis 65507 Bytes (sonst `-EMSGSIZE`), Zielport 0 `-EINVAL`, ungebunden vorher automatischer Port; ohne Empfänger oder bei vollem Eingang (212992 Bytes) verfällt es still, die Länge zählt; ohne Ziel und Gegenstelle `-EDESTADDRREQ` |
| 45, 47 | `recvfrom`, `recvmsg` | TCP wie Unix-Stream, `msg_namelen` 0; UDP ein Datagramm, Absender als `sockaddr_in`, Rest verworfen mit `MSG_TRUNC`; `MSG_PEEK`, `MSG_DONTWAIT`; `poll` `POLLIN` mit wartendem Datagramm |
| 55, 54 | `getsockopt`, `setsockopt` | `SO_REUSEADDR`, `SO_REUSEPORT`, `SO_KEEPALIVE` und `TCP_NODELAY` werden gemerkt und gemeldet (ohne Wirkung), Puffergrößen still angenommen, `SO_TYPE`/`SO_ERROR`/`SO_ACCEPTCONN`/`SO_DOMAIN` (2)/`SO_PROTOCOL` (6, 17) wie oben; `optlen` unter 4 `-EINVAL`; alles andere, auch `IPPROTO_IP`, `-ENOPROTOOPT` |

Grenzen: `SO_REUSEADDR` erlaubt kein zweites `bind` auf einen belegten Port, und es gibt kein `TIME_WAIT` (ein Port ist nach dem `close` sofort frei). Die
Adresse gehört nicht zum Portschlüssel: 127.0.0.1:P und 127.0.0.2:P schließen sich aus. Ein verbundenes UDP-Socket erfährt nichts von einem fehlenden
Empfänger (Linux: `ECONNREFUSED` nach ICMP). Kein `SO_LINGER`, `SO_RCVTIMEO`, `TCP_KEEPIDLE`, kein Urgent-Datum; kein `AF_INET6`.

V27b (Review-Nachträge): `connect` mit `AF_UNSPEC` löst bei UDP die Gegenstelle (`udp_disconnect`: ohne `bind` mit Adresse wird sie 0.0.0.0, ohne `bind` mit
Port ungleich 0 wird der Port frei) und lässt ein unverbundenes TCP-Socket ein verweigertes `connect` vergessen; ein lauschendes oder verbundenes TCP-Socket
trennt Linux (Rückstand verwerfen, RST), hier `-EOPNOTSUPP`. Ein nichtblockierendes `connect` bei vollem Rückstand wird hier sofort angestellt (früher
schreibbereit als bei Linux, das das SYN verwirft und wiederholt), aber höchstens 128 über den Rückstand hinaus: Danach verwirft der Lauschende das
`connect` (`-EINPROGRESS`, dann `SO_ERROR` 110 `ETIMEDOUT` und `POLLERR`), sofort statt nach den SYN-Wiederholungen wie Linux, wenn nie jemand
`accept` ruft (N5-J F2: geschlossene Verbinder ließen ihr Ende sonst ohne Grenze im Rückstand). `bind`, automatisches Binden und
UDP-Trennen laufen unter einer Sperre je Socket (kein kurzes `-EINVAL` von `listen` neben einem `bind`); das letzte `close` gibt nur den eigenen Port frei,
ohne die Porttabellen zu durchsuchen.

### AF_INET nach außen (N5-A)

`ProjektZeh/Processes/Syscalls/LinuxInetRemote.cs` (Hosttests `LinuxInetRemoteTests` mit einem Fake-`IAppNetworkConnector`, Gastprobe
`scripts/test-linux-inet-guest.py` mit `experiments/LinuxAbi/src/s3/inet_remote.c`). Ein `AF_INET`/`SOCK_STREAM`-Socket, dessen `connect` auf eine
Adresse außerhalb 127.0.0.0/8 zielt, wird zu einer TCP-Verbindung über den Connector aus N5-0 (`CosmosAppNetworkConnector`, ohne TLS; TLS machen native
Programme selbst, N5-C). Loopback bleibt der V27-Weg oben. Netz bekommen nur Paketläufe (`run --pkg`, Startmenü) eines Pakets mit `capability=net`
(gelesen aus dem Manifest beim Start in `CosmosLinuxRun`); Läufe von der Datenplatte behalten `-ENETUNREACH` wie in V27.

| Fall | Verhalten |
| --- | --- |
| `connect` blockierend | wartet auf den Aufbau; Fehler des Connectors als `-ECONNREFUSED`, `-ECONNRESET`, `-EHOSTUNREACH`, `-ETIMEDOUT`, sonst `-EIO` (im Kernel meldet Cosmos einen gescheiterten Aufbau nur allgemein: `-EIO`, Zeitlimit `-ETIMEDOUT`) |
| `connect` mit `O_NONBLOCK` | `-EINPROGRESS`; `poll`/`epoll` meldet `POLLOUT` nach dem Aufbau, `POLLERR` nach einem Fehler; `SO_ERROR` liefert den Fehler einmal, danach 0 |
| ohne `capability=net` | `connect` nach außen `-EACCES` (auch nichtblockierend sofort); Loopback und `AF_UNIX` bleiben erlaubt |
| Grenze | 64 gleichzeitige entfernte Verbindungen je Lauf (getrennt vom Wasm-Zähler), die 65. `-EMFILE`; Empfangspuffer 64 KiB je Verbindung |
| `read`/`recv`, `write`/`send` | wie TCP oben (`MSG_PEEK` sieht nur den vorgeholten Block, `MSG_DONTWAIT`, EOF nach dem Ende der Gegenstelle); nach einem Fehler einmal dieser, danach `-EPIPE`, ebenso nach `shutdown(SHUT_WR)` |
| `getpeername` | Zieladresse und -port; `getsockname` 0.0.0.0:0 (der Connector nennt den lokalen Port nicht) |
| `listen` | auf einem nach außen verbundenen Socket `-EINVAL` |

**DNS ohne UDP nach außen:** Paketläufe sehen `/etc/resolv.conf` mit `nameserver 127.0.0.53`. Unter 127.0.0.53:53 antwortet ein Kerneldienst auf dem
Loopback-UDP (V27; Ladybird fragt stattdessen 127.0.0.1:53: Jede Loopback-Adresse mit Port 53 geht an den Dienst, solange das Programm Port 53 nicht selbst gebunden hat, und die Antwort kommt von der angefragten Adresse): A über die Kernel-Auflösung (`CosmosNetworkService.Resolve`, Namensserver aus DHCP), AAAA und andere Typen leer (`NOERROR` ohne Eintrag);
kann der Kernel den Namen nicht auflösen, `SERVFAIL` (musl: `EAI_AGAIN`), ohne `capability=net` `REFUSED`, ohne dass der Name den Kernel verlässt.
Die Auflösung läuft in einem gemeinsamen Worker aller Läufe, nicht im `sendto` des Programms; höchstens 64 Anfragen warten, weitere verfallen wie verlorene Pakete.
Ist die Warteschlange voll, fallen zuerst Anfragen inzwischen geschlossener Sockets heraus. Eine Wiederholung (gleiches Socket, gleiche Bytes) einer wartenden
oder laufenden Anfrage bekommt deren Antwort, Anfragen eines inzwischen geschlossenen Sockets verfallen. Grenze (Stau): Einen Namen, den der Kernel nicht
auflösen kann, beantwortet er erst nach seinem Zeitlimit (5 s, Cosmos unterscheidet NXDOMAIN nicht vom Ausbleiben); so lange warten auch Anfragen anderer
Läufe. Verschiedene unbekannte Namen stehen nacheinander an, je 5 s (nur A-Anfragen fragen den Kernel; AAAA wird sofort leer beantwortet): Fragt ein
Programm drei solche Namen, wartet jede spätere Anfrage aller Läufe bis zu 15 s, und musl meldet in der Zeit `EAI_AGAIN`. Abhilfe wäre ein zweiter Worker oder
ein Cache negativer Antworten, beides nicht umgesetzt.

Am Laufende schließt `CosmosLinuxRun` jede Verbindung, die noch offen ist, beim Connector (`LinuxInetNet.CloseAll`), auch wenn eine fd-Tabelle ihr Socket nicht
geschlossen hat; die serielle Zeile `LINUXRUN NET CLOSEALL <n>` zeigt dann ein Leck im Schließweg an.

Grenzen: `shutdown(SHUT_WR)` sendet kein FIN (der Connector kennt kein halbes Schließen; die Gegenstelle sieht das Ende erst beim `close`). `POLLOUT` steht bei
einer verbundenen Verbindung immer (der Füllstand des Sendepuffers ist nicht abfragbar). Kein DNS-Cache, keine Socketoptionen mit Wirkung, kein `AF_INET6`,
kein UDP nach außen. **Cosmos 5f4a517:** `TcpConnection.ProcessSynSent` prüft ACK vor RST; ein RST|ACK auf ein SYN (geschlossener Port der Gegenstelle)
gilt deshalb als Verbindungsaufbau, `connect` meldet 0 statt `-ECONNREFUSED`, das Programm sieht danach EOF. Behebung als Cosmos-Patch `tcp-synsent-rst` (Connect meldet dann `SocketError.ConnectionRefused`); bis ZehOS ihn pinnt, gilt die Grenze.

Geprüft im Gast (`test-linux-inet-guest.py`, QEMU-Benutzernetz in eigenem Namensraum mit Test-DNS für `web.zehos-test`): Paket mit `capability=net` löst den
Namen über 127.0.0.53 auf (keine AAAA-Adresse), nichtblockierendes `connect` mit `SO_ERROR` 0, HTTP/1.0-GET über 40 KiB, unbekannter Name scheitert;
Gegenproben ohne `capability=net`: `connect` `EACCES` (`SO_ERROR` 13), Namensauflösung scheitert. Ergebnisse je Stufe stehen im PR.

## Geteilter Speicher (V17)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxMemFile.cs` und `ProjektZeh/Processes/LinuxUserProcessShared.cs` (Hosttests `LinuxMemFileTests`,
Gastprogramm `experiments/LinuxAbi/src/v17/shm.c`, Erwartung Linux 6.12 in `expected/v17/shm.txt`). Anlass: Ladybird teilt Bitmaps zwischen Prozessen über
`AnonymousBuffer` (`memfd_create`, `ftruncate`, `mmap(MAP_SHARED)`, Weitergabe der Datei über `SCM_RIGHTS`).
Geteilte Abbildungen zählen je Prozess höchstens 65530 Bereiche wie `vm.max_map_count` (`AddressSpaceMap.MaxRegions`), darüber `mmap` `-ENOMEM`
(#735 Review P3-3: in der Karte verschmelzen gleichartige Nachbarn, die Liste der geteilten Bereiche wuchs sonst ohne Grenze). Auch ein Loch mitten in
einem geteilten Bereich (`munmap`, `mmap` mit `MAP_FIXED`) teilt ihn; über der Grenze scheitert das vor jeder Änderung: `mmap` `-ENOMEM`, `munmap`
`-EINVAL` (Abweichung, wie an der Grenze der Karte; Linux meldet `ENOMEM`).

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 319 | `memfd_create` | Name bis 249 Bytes (länger `-EINVAL`), `MFD_CLOEXEC`, `MFD_ALLOW_SEALING`, `MFD_NOEXEC_SEAL` (setzt `F_SEAL_EXEC`), `MFD_EXEC`; `MFD_HUGETLB` `-EINVAL`; Datei aus Frames im Arbeitsspeicher, Länge höchstens der Speicher des Erzeugers (`-EFBIG`) |
| 0, 1, 8, 17, 18, 77 | `read`, `write`, `lseek`, `pread64`, `pwrite64`, `ftruncate` | wie tmpfs: Löcher lesen sich als Nullen, Kürzen nullt den Rest der angeschnittenen Seite; `write` hinter `LONG_MAX` (nach `lseek(LONG_MAX - 1)`) `-EINVAL`, über die Obergrenze `-EFBIG` |
| 5 | `fstat` | `S_IFREG` mit 0777, `st_nlink` 0, Größe, Blöcke nach belegten Frames |
| 9 | `mmap` | `MAP_SHARED` einer memfd: alle Abbildungen, auch in anderen Prozessen, bilden dieselben Frames ab; Frames kommen beim ersten Zugriff; ein Zugriff hinter dem Dateiende ist `SIGBUS` (seit V30-P3, vorher Ende wie ein Seitenfehler ohne Bereich); `MAP_SHARED|MAP_FIXED` `-EINVAL` wie bei anderen Dateien; Offset plus Länge über `LONG_MAX` `-EOVERFLOW` (2^63 - 8192 mit einer Seite geht noch, der Zugriff scheitert dann am Dateiende); `MAP_PRIVATE` bleibt die Kopie aus V12 |
| 11, 28 | `munmap`, `madvise(MADV_DONTNEED)` | gibt nur den Verweis der Seite zurück; der Inhalt bleibt in der Datei. munmap in der Mitte lässt zwei Reststücke mit richtigem Dateiversatz |
| 72 | `fcntl` `F_ADD_SEALS`, `F_GET_SEALS` | nur memfd (sonst `-EINVAL`); ohne `MFD_ALLOW_SEALING` ist `F_SEAL_SEAL` gesetzt (`-EPERM`); `F_SEAL_WRITE` bei geteilter Abbildung `-EBUSY`, auch mit `PROT_READ` oder `PROT_NONE` (Linux 6.12: `VM_MAYWRITE`); danach `write`, beschreibbares `MAP_SHARED` `-EPERM`, `mprotect` mit `PROT_WRITE` auf eine danach entstandene Abbildung `-EACCES`; `F_SEAL_SHRINK`/`F_SEAL_GROW` sperren `ftruncate` und Wachsen durch `write` (`-EPERM`) |

Lebensdauer: Jeder Frame zählt Verweise (Seitentabelle der Datei und jede Prozessseite, die ihn abbildet). Die Datei lebt, solange eine Nummer, eine Nachricht
mit `SCM_RIGHTS` oder eine Abbildung sie hält; danach gibt sie ihre Frames frei. Frames, die eine Prozessseite noch abbildet, bleiben bis zu deren `munmap`
oder Prozessende. Sperren: Speichersperre des Prozesses vor der Sperre der memfd (Blattsperre über dem PageAllocator).

Grenzen: Schrumpft `ftruncate` eine abgebildete Datei, behalten schon abgebildete Seiten ihren alten Frame (Linux entfernt sie, der nächste Zugriff gibt
`SIGBUS`). `mremap` vergrößert
geteilte Abbildungen nicht (wie alle, V9). Geteilte Frames zählen bei jedem abbildenden Prozess gegen seine Speichergrenze. `fork` (V21) erbt geteilte Bereiche als geteilt.

## V18 Signalzustellung (Ladybird: LibCore setzt Handler für SIGCHLD, SIGINT, SIGPIPE)

Prüfung: `experiments/LinuxAbi/src/v18/sig.c` und `badrsp.c` (Erwartung von Linux 6.12 in `expected/v18`), Hosttests in `LinuxThreadsTests` und `LinuxProcessWaitTests`.

- **Zustellung** beim Rücksprung aus jedem Aufruf (`CosmosLinuxRun.DeliverSignals`): alle anhängigen, nicht blockierten Signale mit Handler, niedrigste
  Nummer zuerst, jedes mit eigenem Rahmen über dem vorigen. Rahmen wie Linux x86-64 (`struct rt_sigframe`): an RSP `sa_restorer`, dann `ucontext`
  (uc_stack, sigcontext mit allen Registern, uc_sigmask), dann `siginfo`; darüber das fxsave-Abbild (fpstate, 64-Byte-ausgerichtet). Der Handler
  beginnt mit rdi = Signal, rsi = &siginfo, rdx = &ucontext, RSP ≡ 8 (mod 16), 128 Byte rote Zone frei, DF/TF gelöscht, FPU im Grundzustand.
  Ohne `SA_RESTORER` oder wenn der Rahmen nicht passt, endet der Prozess mit SIGSEGV (Linux: force_sigsegv).
- **`rt_sigreturn` (15)**: Register, RFLAGS (nur CF, PF, AF, ZF, SF, TF, DF, OF, RF, AC wie Linux `FIX_EFLAGS`; TF seit V45-P3: der Befehl nach der Rückkehr fängt SIGTRAP `TRAP_TRACE`), Maske, Alternativstack und FPU aus dem Rahmen; MXCSR wird mit
  der MXCSR-Maske der CPU gefiltert (ein ungültiges Bit wäre bei fxrstor im Ring 0 ein #GP). Seit V45 (Cosmos-Patch `sigreturn-iretq`) kommen auch
  rcx und r11 aus dem Rahmen: Der Rückweg nimmt `sysretq` nur, wenn rcx = RIP und r11 = RFLAGS (ohne RF, TF), sonst `iretq` mit allen Registern. Das
  braucht ein Handler für eine Ausnahme (V24), der zurückkehrt statt `siglongjmp`; vorher kamen rcx und r11 als RIP und RFLAGS zurück. Gastprogramm
  `experiments/LinuxAbi/src/v45/sigret.c`, dazu `sigret_flags.c` (V45-P3: nur rcx = RIP, nur r11 = RFLAGS, beide, TF und RF im Rahmen), `sigtrap_blocked.c` (SIGTRAP aus TF
  bei blockiertem SIGTRAP, SIG_IGN, SIG_DFL und nach rt_sigreturn mit blockierender Maske: Ende mit Signal 5 wie Linux) und `step_syscall.c` (Einzelschritt
  über syscall für getpid, -ENOSYS und rt_sigprocmask: Folge der Fallen, RCX und R11 mit TF); Erwartung Linux 6.12 in `expected/v45`.
  Ein Handler, der RSP im Rahmen verbiegt: nichtkanonisch endet der Prozess mit SIGBUS (Linux: #SS beim ersten Stapelzugriff), ein Wert in der
  Kernelhälfte mit SIGSEGV, weil `UserMode.Prepare` jede Rückkehr mit RIP oder RSP ab `0x0000_8000_0000_0000` ablehnt (Gastprogramm `v18/badrsp.c`,
  als `rspnc` und `rspkern`).
- **Flags**: `SA_SIGINFO` (siginfo: kill `SI_USER` mit si_pid/si_uid, tgkill `SI_TKILL`, SIGCHLD `CLD_EXITED`/`CLD_KILLED`/`CLD_DUMPED` mit si_status),
  `SA_ONSTACK` mit `sigaltstack` (auch `SS_AUTODISARM`), `SA_NODEFER`, `SA_RESETHAND`, sa_mask.
- **EINTR und `SA_RESTART`**: Wartende Aufrufe (read/write auf Pipes und Sockets, recvmsg/sendmsg, accept, wait4/waitid, poll, futex, pause, nanosleep,
  clock_nanosleep) kehren mit `-EINTR` zurück, sobald ein Signal mit Handler wartet. Mit `SA_RESTART` startet die Brücke read, write, readv, writev,
  pread, pwrite, send*/recv*, accept, connect, wait4, waitid und futex ohne Frist neu (RIP - 2, rax = Nummer); poll, nanosleep, pause und futex mit
  Frist liefern `-EINTR` wie Linux. nanosleep schreibt die Restzeit. Reguläre Dateien unterbricht ein Signal nicht.
  Ohne Handler startet die Brücke einen unterbrochenen Aufruf nur neu, wenn während des Aufrufs ein anderer Thread ein Signal nahm
  (`SignalsTaken`); ein `-EINTR` ohne Signal (abgehängtes Terminal) bleibt `-EINTR`, statt endlos neu zu starten.
- **SIGCHLD** beim Ende eines Kinds an die Eltern; Standard und SIG_IGN verwerfen es (SIG_IGN und `SA_NOCLDWAIT` holen das Kind weiter selbst ab).
- **SIGPIPE** nach `-EPIPE` aus write, writev, pwrite, sendto, sendmsg (nicht mit `MSG_NOSIGNAL`); Standardaktion beendet den Prozess wie Linux.
- **Grenzen**: Die Maske ist seit V38 je Thread (ein Handler blockiert sein Signal nur im eigenen Thread, bis rt_sigreturn die Maske des
  Rahmens zurückschreibt), an einen Thread gerichtete Signale stehen bei ihm; Signale an den Prozess und der Alternativstack sind je Prozess. Echtzeitsignale reihen sich nicht mehrfach ein. Ein Thread, der ohne Aufruf rechnet, bekommt
  ein Signal mit Handler seit N4 IRQ-Signal beim Rücksprung eines Interrupts in den Ring 3 (Cosmos-Patch `user-return-work`: Merker am Thread und Anstoß `0xF0`
  an seine CPU, Rückruf `OnReturnWork` mit offenen Interrupts, Zustellung wie nach rt_sigreturn; Satz `n4smp`, `sig_spin`). Auf einer CPU wirkt das mit dem
  nächsten Takt oder Wechsel. Ein Kindthread vor seinem ersten Aufruf (Register aus clone noch nicht geladen) nimmt es erst nach einem späteren Aufruf. Verlässt ein Thread den Ring 3, während ein Signal an den Prozess anhängt (der Merker verfällt am Ende von `Enter`), stößt er die übrigen Threads erneut an (`PassOnSignals`). SIGKILL und Signale mit Standardaktion „beenden“ beenden einen rechnenden Thread trotzdem (`RequestLeave`, Satz `n4smp`,
  `kill_spinner`); Handler für Ausnahmen seit V24 (eigener Abschnitt). sigaltstack meldet `SS_ONSTACK` nicht. Gestoppte Prozesse, `rt_sigtimedwait` und
  `signalfd` fehlen.

## Harte Startlücken: ppoll, prctl, close_range, /proc/self/fd, execve (V19)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxSyscallsStart.cs`, `LinuxSyscallsLimits.cs` (prctl), `LinuxSpawn.cs` und `LinuxSignals.cs`
(Wartemaske), in der Brücke `CosmosLinuxRun.ReplaceImage` (Hosttests `LinuxSpawnTests`; Gastprogramm `experiments/LinuxAbi/src/v19/start.c`, Erwartung
Linux 6.12 in `expected/v19`). Anlass: die Lesestudie zum Ladybird-Startweg (`docs/superpowers/specs/2026-11-27-ladybird-636-vorlauf.md`): LibCore wartet mit
ppoll, setzt im Helferkind `PR_SET_PDEATHSIG` und schließt vor `execve` mit `close_range` oder über `/proc/self/fd`.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 271 | `ppoll` | wie `poll` mit Frist als `timespec` und Signalmaske; Reihenfolge wie Linux: Frist unlesbar `-EFAULT`, negativ oder `tv_nsec` ≥ 10^9 `-EINVAL`, dann `sigsetsize` ≠ 8 `-EINVAL`, Maske unlesbar `-EFAULT`. Die Maske gilt nur während des Wartens (SIGKILL/SIGSTOP bleiben frei); mit Ergebnis gilt sofort wieder die alte, bei `-EINTR` laufen die Handler unter der Wartemaske und der erste Rahmen trägt die alte (rt_sigreturn stellt sie her). Die Restzeit steht danach in `tmo_p`, auch bei sehr großen Fristen ohne Überlauf; ppoll wird nie neu gestartet |
| 157 | `prctl` | `PR_SET_PDEATHSIG` (0 bis 64, sonst `-EINVAL`; 0 schaltet ab) und `PR_GET_PDEATHSIG` (int, `-EFAULT`); endet der Elternprozess, bekommt das Kind sein Signal (`SI_USER`, si_pid 0). Bleibt über `execve`, gilt nicht für ein neues vfork-Kind |
| 436 | `close_range` | schließt alle offenen Nummern von `first` bis `last` (`~0` erlaubt) oder setzt mit `CLOSE_RANGE_CLOEXEC` nur `FD_CLOEXEC`; `CLOSE_RANGE_UNSHARE` ohne Wirkung (es gibt keine geteilten Tabellen); andere Flags oder `first > last` `-EINVAL` |
| 2, 257 | `open`, `openat` auf `/proc/self/fd` | auch `/proc/<eigene PID>/fd`: Verzeichnis, nur lesen; `O_CREAT|O_EXCL` `-EEXIST`, `O_CREAT` oder Schreibzugriff `-EISDIR`; `fstat` `S_IFDIR`; `getdents64` liefert `.`, `..` und jede offene Nummer (Typ `DT_LNK`). Ein fremder Prozess `-ENOENT`; weitere `/proc`-Dateien siehe V29 |
| 59 | `execve` außerhalb eines vfork-Kinds | ersetzt das Abbild des Prozesses unter derselben PID (neue Seitentabelle, FPU im Grundzustand, Nummern mit `FD_CLOEXEC` geschlossen, Handler auf `SIG_DFL` wie V15); Kinder und ihre Waisen gehen an das neue Abbild über, der Elternprozess sieht weiter dieselbe PID. Mit weiteren Threads `-ENOSYS` |

Grenzen: Die Wartemaske gilt wie jede Maske je Prozess, nicht je Thread. Warten mehrere Threads gleichzeitig in ppoll, gilt die zuletzt gesetzte Wartemaske,
bis der letzte von ihnen zurückkehrt; erst dann gilt wieder die Maske von vor dem ersten (der Prozess zählt die wartenden Threads). `execve` mit weiteren
Threads fehlt (kein `de_thread`); anhängige Signale gehen beim Ersetzen ohne vfork verloren (Linux behält sie). Ein fehlendes Ausführrecht ist seit V26 `-EACCES`:
FAT kennt keine Modi, vorhandene Dateien der Datenplatte gelten als ausführbar (0755), nur im Lauf angelegte Dateien behalten ihren Modus aus `open` (Abweichung: nicht über Neustart; `chmod` ändert ihn nicht, V28b).
`execve` auf den Pfad von argv[0] des Starters (Shell: Kernelpfad außerhalb der Prozesswurzel; Gastprobe: Name im Arbeitsverzeichnis), den die Wurzel nicht kennt, startet das Programm unter seinem Pfad in der Wurzel (Abweichung). `/proc/self/fd/<n>` als Link
(`readlink`) fehlt.

## Weiche Lücken: eventfd, statfs, inotify (V20)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxEventFd.cs` und `LinuxSyscallsSoft.cs` (Hosttests `LinuxSoftGapsTests`). Anlass: die Lesestudie
zum Ladybird-Startweg (`docs/superpowers/specs/2026-11-27-ladybird-636-vorlauf.md`, Punkte 4, 5 und 9): libcurl weckt seine Ereignisschleife über eventfd,
fontconfig fragt statfs, Ladybird beobachtet die Zeitzone mit inotify.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 284, 290 | `eventfd`, `eventfd2` | 64-Bit-Zähler mit Startwert; Flags `EFD_CLOEXEC`, `EFD_NONBLOCK`, `EFD_SEMAPHORE`, andere `-EINVAL` (`eventfd` ohne Flags) |
| 0, 1 | `read`, `write` auf eventfd | `read` unter 8 Bytes (auch 0) `-EINVAL`, sonst 8 Bytes: der Zähler, danach 0 (mit `EFD_SEMAPHORE` 1, Zähler minus 1); Zähler 0 wartet oder `-EAGAIN`. `write` unter 8 Bytes oder Wert 2^64 - 1 `-EINVAL`; addiert, ein Überlauf über 2^64 - 2 wartet oder `-EAGAIN`; Ergebnis 8 |
| 7 | `poll` auf eventfd | `POLLIN` bei Zähler > 0, `POLLOUT` solange noch 1 dazupasst |
| 137, 138 | `statfs`, `fstatfs` | `struct statfs` 120 Bytes; Prozesswurzel auf der Platte: `f_type` vfat (`0x4d44`), Größe = Kontingent (V7), frei = Kontingent minus Nettowachstum; im Arbeitsspeicher tmpfs mit dessen Grenzen und Knotenzahl; `f_bsize`/`f_frsize` 4096, `f_namelen` 255, `f_flags` `ST_VALID`, `f_fsid` 0. `fstatfs` auf Pipe, Socket, eventfd/inotify und Terminal meldet pipefs, sockfs, anon_inodefs und devpts wie Linux. Pfadfehler wie `stat`, ungültiger fd `-EBADF` |
| 253, 294 | `inotify_init`, `inotify_init1` | Flags `IN_CLOEXEC`, `IN_NONBLOCK`, andere `-EINVAL`; `F_GETFL` `O_RDONLY` |
| 254 | `inotify_add_watch` | Reihenfolge wie Linux: Maske ohne bekannte Bits oder `IN_MASK_ADD` mit `IN_MASK_CREATE` `-EINVAL`; fd ungültig `-EBADF`, kein inotify `-EINVAL`; Pfadfehler wie `stat` (`IN_DONT_FOLLOW` folgt keinem Link), `IN_ONLYDIR` ohne Verzeichnis `-ENOTDIR`, ohne Leserecht `-EACCES`. Dieselbe Datei (Gerät und Inode) ergibt denselben Watch: `IN_MASK_CREATE` `-EEXIST`, `IN_MASK_ADD` verknüpft die Masken, sonst ersetzt die neue; Watch-Nummern ab 1, nicht wiederverwendet; höchstens 8192 je Instanz (`-ENOSPC`) |
| 255 | `inotify_rm_watch` | unbekannter Watch `-EINVAL`; sonst entfernt, ein Ereignis `IN_IGNORED` (16 Bytes, ohne Namen) wartet; je Instanz höchstens 16384 ungelesene Ereignisse (wie `max_queued_events`), danach einmal `IN_Q_OVERFLOW` (wd -1), weitere fallen weg, bis `read` Platz schafft |
| 0, 1, 7 | `read`, `write`, `poll` auf inotify | `read` liefert ganze Ereignisse; passt das erste nicht, `-EINVAL`; ohne Ereignis wartet es oder `-EAGAIN`; `write` `-EBADF` (nur lesend offen); `poll` nur `POLLIN` |
| 5 | `fstat` | eventfd und inotify: Modus 0600 ohne Dateityp (anon_inode), Größe 0 |

Grenzen: ZehOS meldet **keine Dateiänderungen**; inotify erzeugt außer `IN_IGNORED` nach `inotify_rm_watch` nie ein Ereignis (Ladybird merkt eine geänderte
Zeitzone also erst beim Neustart). `IN_ONESHOT` und `IN_EXCL_UNLINK` werden angenommen und ohne Wirkung gespeichert; `ioctl(FIONREAD)` seit V33. statfs meldet
für den ganzen Baum dieselben Werte, auch für das virtuelle `/dev`; der freie Platz der Platte selbst fließt nicht ein. `select` und `signalfd` fehlen
weiter (`epoll` seit V22). Die Sperren von eventfd und inotify sind Blattsperren wie die Pipe-Sperre (Dateisperre davor möglich); Lesen und Warten laufen ohne Dateisperre.

## epoll (V22)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxEpoll.cs` (Hosttests `LinuxEpollTests`, Gastprogramm `experiments/LinuxAbi/src/v22/epoll.c`, Ausgabe
gleich Linux 6.12). Anlass: LibCore von Ladybird wartet über epoll; s3 `pipe_epoll` prüft den Umfang (braucht darüber hinaus timerfd, seit V22b, und fork).

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 213, 291 | `epoll_create`, `epoll_create1` | `size` ≤ 0 `-EINVAL`; Flags nur `EPOLL_CLOEXEC`, andere `-EINVAL`; anon_inode wie eventfd (fstat 0600, `close` erst mit der letzten Nummer) |
| 233 | `epoll_ctl` | Reihenfolge wie Linux: Ereignis unlesbar (außer `DEL`) `-EFAULT`; epfd oder fd ungültig `-EBADF`; reguläre Datei `-EPERM`; epfd kein epoll, fd gleich epfd oder ein anderes epoll `-EINVAL`; `EPOLLEXCLUSIVE` mit anderen Bits als Ereignis/ET/Wakeup oder bei `MOD` `-EINVAL`; `ADD` doppelt `-EEXIST`, `MOD`/`DEL` unbekannt `-ENOENT`, unbekannte Operation `-EINVAL`; höchstens 4096 Einträge (`-ENOSPC`). `EPOLLERR` und `EPOLLHUP` gelten immer; `MOD` macht einen `EPOLLONESHOT`-Eintrag wieder scharf und vergisst die letzte Flanke |
| 232, 281, 441 | `epoll_wait`, `epoll_pwait`, `epoll_pwait2` | `maxevents` ≤ 0 oder über `INT_MAX/12` `-EINVAL`; Zielpuffer außerhalb des Benutzerbereichs `-EFAULT` (nur Adressbereich wie `access_ok`; ein nicht abgebildeter scheitert erst beim Zurückschreiben); epfd `-EBADF`, kein epoll `-EINVAL`. Bereitschaft wie `poll` (Pipes, Unix-Sockets, eventfd, inotify, Terminal: `EPOLLOUT` immer, `EPOLLIN` mit Eingabe). Pegelgesteuert meldet jeder Aufruf erneut; gemeldete Einträge gehen ans Ende, damit bei kleinem `maxevents` die anderen drankommen. `EPOLLET` meldet bei neu bereiten Bits oder einem neuen Ereignis der Quelle (Pipe: Schreiben oder Ende der Schreibseite; eventfd: `write`; Unix-Socket: Daten oder Ende der Gegenseite), sonst nicht; `EPOLLONESHOT` schweigt nach einer Meldung bis zum nächsten `MOD`. Signalmaske und Frist (`timespec` bei `pwait2`) wie `ppoll`; ein Signal ohne Ereignis `-EINTR`, nie neu gestartet |
| 0, 1 | `read`, `write` auf epoll | `-EINVAL` |

Gewartet wird wie bei `poll`, ohne Dateisperre: auf den ersten nicht bereiten Eintrag in Scheiben von höchstens 50 ms (ein `epoll_ctl` aus einem anderen Thread
wird spätestens dann gesehen), bei mehreren Einträgen oder einem flankengesteuerten, der bereit, aber schon gemeldet ist, in 10-ms-Scheiben mit neuem Durchgang.
Sperren: Dateisperre vor epoll-Sperre vor der Blattsperre des Deskriptors; gewartet wird nie unter der epoll-Sperre.

Grenzen: Ein Eintrag hängt an Nummer und Deskriptor. Zeigt die Nummer nicht mehr auf denselben Deskriptor (`close`, `dup2` darüber), fällt der Eintrag beim
nächsten `epoll_ctl` oder `epoll_wait` weg, auch wenn ein `dup` derselben Datei offen bleibt (Linux behält ihn, bis die letzte Nummer zu ist). Verschachteltes epoll,
die Verteilung von `EPOLLEXCLUSIVE` (wird angenommen, weckt aber alle), `EPOLLWAKEUP`, `EPOLLPRI` und `EPOLLRDHUP` auf Pipes fehlen. `EPOLLET` auf Deskriptoren
ohne Ereigniszähler (Terminal, lauschendes Socket) meldet nur den Übergang von nicht bereit zu bereit; eine zweite wartende Verbindung bei einer schon gemeldeten
meldet ein lauschendes Socket also nicht erneut. Platz zum Schreiben zählt nur als Übergang (Linux weckt `EPOLLOUT` bei jedem Lesen der Gegenseite). Bereitschaft
wird bei jedem Aufruf erfragt, nicht über Rückrufe gesammelt: Ein Aufruf kostet Zeit proportional zur Zahl der Einträge. Ein Prozess nach vfork, der dasselbe epoll
benutzt, sieht die Einträge mit seinen eigenen Nummern.

## timerfd (V22b)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxTimerFd.cs` (Hosttests `LinuxTimerFdTests`, Gastprogramm `experiments/LinuxAbi/src/v22/timerfd.c`,
Ausgabe gleich Linux 6.12). Anlass: s3 `pipe_epoll` und Ereignisschleifen, die Zeitgeber über epoll warten lassen.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 283 | `timerfd_create` | Uhren `CLOCK_REALTIME`, `CLOCK_MONOTONIC`, `CLOCK_BOOTTIME` (hier die monotone Uhr) und die Alarmformen (ohne uid 0 `-EPERM`), andere `-EINVAL`; Flags nur `TFD_CLOEXEC`, `TFD_NONBLOCK`, andere `-EINVAL`; anon_inode wie eventfd, `F_GETFL` `O_RDWR` |
| 286 | `timerfd_settime` | Reihenfolge wie Linux: `new` unlesbar `-EFAULT`; Flags außer `TFD_TIMER_ABSTIME`, `TFD_TIMER_CANCEL_ON_SET` oder ungültiger timespec `-EINVAL`; fd `-EBADF`, kein timerfd `-EINVAL`. `it_value` 0 entschärft, sonst relativ oder absolut (ein vergangener Zeitpunkt läuft sofort ab); ausstehende Abläufe werden verworfen; `old` erhält Intervall und Restzeit (danach `-EFAULT` möglich, der Zeitgeber bleibt gestellt) |
| 287 | `timerfd_gettime` | fd `-EBADF`, kein timerfd `-EINVAL`, dann Restzeit bis zum nächsten Ablauf (einmalig abgelaufen: 0) und Intervall |
| 0, 1, 7 | `read`, `write`, `poll` auf timerfd | `read` unter 8 Byte `-EINVAL`, sonst die Zahl der Abläufe seit dem letzten `read` (periodisch alle verpassten) und zurück auf 0; ohne Ablauf wartet es oder `-EAGAIN`; `write` `-EINVAL`; `poll` und epoll nur `POLLIN`, `EPOLLET` meldet jeden neuen Ablauf |

Es gibt keinen Zeitgeber-Interrupt dahinter: Abläufe werden bei jeder Abfrage aus der Uhr nachgerechnet, Wartende (`read`, `poll`, epoll auf einen Eintrag) schlafen
höchstens bis zum nächsten Ablauf. Bei mehreren epoll-Einträgen gilt die 10-ms-Scheibe von epoll, ein Ablauf kann also bis zu 10 ms spät gemeldet werden. Die Sperre ist
eine Blattsperre wie bei eventfd.

Grenzen: `TFD_TIMER_CANCEL_ON_SET` wird angenommen, `read` liefert aber nie `-ECANCELED` (ZehOS stellt die Wanduhr nicht um); die Alarmuhren wecken kein
schlafendes System; `ioctl(TFD_IOC_SET_TICKS)` fehlt.

## fork (V21)

Plattformunabhängig in `ProjektZeh/Processes/LinuxFork.cs` (Hosttests `LinuxForkTests`), Brücke `StartFork` in `ProjektZeh/Runtime/CosmosLinuxRun.cs`;
Gastprogramme `experiments/LinuxAbi/src/s3/fork_cow.c` und `futex.c` (Erwartung Linux in `expected/s3`). Anlass: s3-Programme und Bibliotheken, die
`fork` ohne `exec` brauchen.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 57 | `fork` | wie `clone(SIGCHLD)`; sind im Lauf 4096 Nummern belegt (Prozesse, Threads und beendete, nicht abgeholte Kinder; `LinuxIds.MaxIds`), `-EAGAIN` wie bei `RLIMIT_NPROC`, ebenso für `vfork` und `clone` eines neuen Prozesses; `wait4` gibt die Nummer frei |
| 56 | `clone` ohne `CLONE_VM` | neuer Prozess (PID aus dem gemeinsamen Namensraum) mit **Kopie** des Adressraums: Karte, brk und Stackgröße gleich, jede private Seite mit Frame als neuer Frame mit demselben Inhalt; geteilte Bereiche (memfd, `MAP_SHARED|MAP_ANONYMOUS`) bleiben geteilt. Deskriptoren mit `FD_CLOEXEC` und Arbeitsverzeichnis wie vfork (Zählung, gemeinsamer Dateizeiger), Handler, Maske und Alternativstack bleiben, anhängige Signale und `PR_SET_PDEATHSIG` nicht. Nur der aufrufende Thread läuft im Kind weiter, als Hauptthread (TID = PID), mit dessen Registern und FPU-Zustand, rax 0, Stack aus `clone` (0: derselbe). Erlaubt: `CLONE_SETTLS`, `CLONE_PARENT_SETTID` (Speicher der Eltern), `CLONE_CHILD_SETTID` (Speicher des Kinds), `CLONE_CHILD_CLEARTID`; Austrittssignal nur `SIGCHLD`. `CLONE_FILES`, `CLONE_FS`, `CLONE_PARENT`, `CLONE_VFORK` ohne `CLONE_VM`, andere Signale und Bits `-ENOSYS`; kein Speicher für die Kopie `-ENOMEM`; kein Kernelthread frei `-EAGAIN` |
| 435 | `clone3` | `clone_args` ab 64 Bytes (darunter `-EINVAL`, über 4096 `-E2BIG`, gesetzte Bytes hinter VER0 `-E2BIG`); `exit_signal` über 64 oder Signal in den Flagbits `-EINVAL`, `stack` und `stack_size` nur zusammen (Stackzeiger `stack + stack_size` wie Linux); sonst wie `clone` |
| 9 | `mmap` `MAP_SHARED|MAP_ANONYMOUS` | jetzt eine namenlose memfd ohne Deskriptor (vorher privat): über fork geteilt. Mit `MAP_FIXED` weiter privat. Seit V24 (Review V21 P3) ist die Länge nicht an den Speicher des Prozesses gebunden: Frames zählen erst beim Zugriff gegen die Grenze, wie privat (1 GiB `MAP_NORESERVE` geht) |
| 25 | `mremap` auf `MAP_SHARED|MAP_ANONYMOUS` | Vergrößern `-ENOMEM` wie bei allen Bereichen (V9), Verkleinern kürzt den geteilten Bereich wie `munmap` |
| 202 | `futex` ohne `FUTEX_PRIVATE_FLAG` | `FUTEX_WAIT` liest den Wert nach jeder Scheibe (50 ms) neu und kehrt mit 0 zurück, sobald er sich geändert hat |

Grenzen: **Kein Copy-on-Write** (Abkürzung): fork kopiert sofort alle belegten privaten Seiten; Zeit und Speicher wachsen mit dem belegten Speicher des
Elternprozesses, und fork scheitert mit `-ENOMEM`, wenn der Rechner nicht genug freie Frames für die ganze Kopie hat (Linux forkt dann noch). Die
futex-Tabelle gehört weiter einem Prozess: Ein `FUTEX_WAKE` aus einem anderen Prozess (geteilter Speicher nach fork) weckt nicht sofort, der Wartende
merkt nur eine Wertänderung nach höchstens einer Scheibe; ein Wecken ohne Wertänderung über Prozesse geht verloren, `FUTEX_REQUEUE` über Prozesse fehlt.
Threads beginnen weiter mit frischem FPU-Zustand (nur das fork-Kind übernimmt ihn). Signale während fork an die Eltern erreicht das Kind nicht.

## Dynamisch gelinkte Programme (V25)

Ladybirds Prozesse aus dem D2-Bau (WebContent, RequestServer, ImageDecoder) sind dynamisch gegen Alpine-musl gelinkt und brauchen `ld-musl`, `libstdc++` und
`libgcc_s` (WebContent auch `libdrm`). Der Kern lädt dafür nur den Interpreter; Bibliotheken lädt und verschiebt `ld-musl` selbst im Ring 3.

- **Lader (`ElfLoader`):** Hat das Programm `PT_INTERP` (erster gilt; 2 bis 4096 Bytes mit abschließender Null wie `binfmt_elf`, zusätzlich absoluter Pfad),
  liest er den Interpreter aus der Prozesswurzel: bei `execve` über das Dateisystem des Prozesses, beim ersten Programm von `run` direkt von der Platte unter der
  Wurzel (ohne Wurzel auf der Platte `-ENOENT`; `..` wird abgelehnt; Verweisen folgt dieser erste Zugriff nicht). Der Interpreter muss `ET_DYN` ohne eigenes
  `PT_INTERP` sein und kommt mit seiner niedrigsten Seite an die feste Adresse `0x7F00_0000_0000` (Linux: unter der mmap-Basis, mit Zufall). Für ihn gelten
  dieselben Prüfungen wie für das Programm (W^X, Überschneidung, Benutzerraum), die Größengrenze zählt beide zusammen; mit dem Programm überschneiden darf er sich nicht.
- **Einsprung und Hilfsvektor:** RIP ist der Einsprung des Interpreters. `AT_BASE` ist dessen Verschiebung, `AT_PHDR`, `AT_PHNUM` und `AT_ENTRY` beschreiben
  das Programm (PIE ab `0x5555_5555_4000`). `brk` beginnt hinter dem Programm. Ohne `PT_INTERP` bleibt alles wie zuvor (`AT_BASE` 0).
- **`mmap` mit Datei und `MAP_FIXED`:** wie `map_library` in musl (Spanne abbilden, dann jedes Segment mit `MAP_FIXED` aus der Datei, auch mit `PROT_EXEC`).
  Der Altbestand wird ersetzt und die Kopie in die neuen Seiten gelesen. Vorab geprüft, mit stehen bleibendem Altbestand: unausgerichtete Adresse oder über 2^47
  `-EINVAL`, Datei nur zum Schreiben offen `-EACCES`, Schreiben und Ausführen zugleich `-ENOMEM` (W^X). Scheitert die Kopie danach (Speicher, Lesefehler,
  Abbruch), bleibt an der Stelle ein Loch, wie bei Linux. `MAP_SHARED|MAP_FIXED` einer memfd bleibt `-EINVAL`.
- **Grenzen:** kein vDSO (Linux zählt ihn als weiteres Objekt in `dl_iterate_phdr`); Dateiabbildungen bleiben Kopien (jede Bibliothek belegt ihren Speicher je
  Prozess, nichts wird zwischen Prozessen geteilt); keine Zufallslage (ASLR).
- **Geprüft im Gast** (KVM, smp1 und smp4, Bündel mit `--file` für `/lib/ld-musl-x86_64.so.1`, `/usr/lib/libstdc++.so.6`, `/usr/lib/libgcc_s.so.1` aus
  Alpine 3.24): `dyn_hello` (Hilfsvektor, malloc, `dlopen` von `libgcc_s.so.1`) und `dyn_cxx` (iostream, Container, Ausnahme über 20 Rahmen, `std::thread` mit
  `thread_local`, statische Konstruktoren und Destruktoren) gleich wie unter Linux (`experiments/LinuxAbi/src/v25`, Bau mit `ALPINE_ROOT`). Nicht geprüft:
  `execve` eines dynamischen Programms aus einem laufenden Programm (gleicher Lader, anderer Dateizugriff), VMware.

## Ausnahmen als Signal (V24)

Plattformunabhängig in `ProjektZeh/Processes/LinuxSignals.cs` (`LinuxFault`, `LinuxSignalFrame.DeliverFault`, Hosttests in `LinuxThreadsTests`), Brücke
`OnFault` in `ProjektZeh/Runtime/CosmosLinuxRun.cs`; Gastprogramme `experiments/LinuxAbi/src/v24/faultsig.c` (Erwartung Linux 6.12 in `expected/v24`) und
`s3/sigsegv_status.c`. Anlass: Ladybird und LibJS fangen SIGSEGV (Stapelüberlauf auf dem Alternativstack, Schreibschutz).

- Eine Ausnahme im Ring 3, die kein bedienbarer Seitenfehler ist, geht wie Linux `force_sig_fault` an den Handler: Rahmen wie bei V18 auf dem Stapel oder
  Alternativstack, siginfo mit `si_addr`, sigcontext mit `err`, `trapno` und `cr2`. Der Handler läuft statt des Befehls; kehrt er per `rt_sigreturn`
  zurück, läuft der Befehl noch einmal (oder ab dem RIP, den der Handler in den ucontext schrieb).
- Signal und `si_code`: #PF SIGSEGV mit `SEGV_MAPERR` (kein Bereich) oder `SEGV_ACCERR` (Bereich, auch `PROT_NONE`), `si_addr` = CR2; #GP und der Rest
  SIGSEGV mit `SI_KERNEL`, `si_addr` 0; #UD SIGILL `ILL_ILLOPN`, #DE SIGFPE `FPE_INTDIV`, #MF/#XM SIGFPE mit Code aus FSW beziehungsweise MXCSR, jeweils
  `si_addr` = RIP; #NP/#SS SIGBUS `SI_KERNEL`, #AC SIGBUS `BUS_ADRALN`.
- Ausnahmesignale reihen sich nicht ein und gehen anhängigen vor; danach folgen anhängige Signale mit eigenem Rahmen darüber (sie laufen zuerst), wie Linux.
- Ist das Signal blockiert oder ignoriert oder hat es keinen Handler, endet der Prozess damit (Linux setzt dann SIG_DFL); ein zweiter Fehler im Handler
  (Signal dort blockiert) ebenso. Passt der Rahmen nicht, endet er mit SIGSEGV.
- Grenzen: `int3` (und `int 3`) im Ring 3 ist unter Cosmos ein #GP (das Gate für #BP hat DPL 0) und wird SIGSEGV statt SIGTRAP; #DB kommt nicht vor.
  Ein Fehler im vfork-Kind vor execve bricht weiter den ganzen Lauf ab. Ein Zugriff hinter das Ende einer geteilten Datei ist SIGSEGV statt SIGBUS.
  Nur QEMU/KVM geprüft.

## Minimales /proc (V29)

Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxProcFiles.cs` (Weiche, Formate, Textdatei) und `ProjektZeh/Processes/LinuxProcView.cs`
(Schnappschuss eines Prozesses im Lauf); Hosttests `LinuxProcFilesTests`, Gastprogramm `experiments/LinuxAbi/src/v29/proc.c` (Erwartung Linux 6.12 in
`expected/v29`). Anlass: Lesestudie #636 Nr. 11. Ladybird liest `/proc/self/status` (`TracerPid`, `Process::is_being_debugged`), im Prozessmanager
`/proc/stat` (Zeile `cpu`, dieselbe Datei nach `seek(0)` erneut) sowie `/proc/<pid>/stat` (utime, stime) und `/proc/<pid>/status` (`RssAnon`,
`RssShmem`, `VmSwap`) **seiner Helferprozesse**. `maps`, `meminfo` und `cpuinfo` liest Ladybird laut Quellen nicht; sie sind für Bibliotheken da.
Es gibt kein Dateisystem `/proc`: `open`/`openat`, `stat`/`newfstatat`, `access`/`faccessat2` und `readlink` leiten nur diese normalisierten Pfade um.

| Pfad | Inhalt |
| --- | --- |
| `/proc/self/status`, `/proc/<pid>/status` | Felder und Reihenfolge wie Linux 6.1 (`Name` = comm, Dateiname des Programms auf 15 Bytes gekürzt, Zeilenumbruch und Backslash als `\n` und `\\` maskiert wie Linux (V29b); `State` R für den Leser selbst, S für andere, Z für nicht abgeholte; `TracerPid` 0; Speicherzeilen in kB mit Tab und Breite 8: `VmSize` Summe der Bereiche, `VmRSS` = `RssAnon` (private Frames) + `RssShmem` (geteilte memfd-Seiten), `VmData` brk, `VmStk` Stackgröße, `VmSwap` 0; bei Zombies ohne Speicherzeilen; `Threads`, `SigPnd`/`SigBlk`/`SigIgn`/`SigCgt` aus dem Signalzustand des Prozesses) |
| `/proc/self/stat`, `/proc/<pid>/stat` | 52 Felder wie Linux 6.1 (pid, (comm), Zustand, ppid, pgrp, session, …, `num_threads`, `vsize`, `rss` in Seiten, `startstack`, `start_brk`, Signalfelder als untere 32 Bit; comm unmaskiert wie Linux); utime, stime, starttime und Fehlerzähler 0 |
| `/proc/self/maps`, `/proc/<pid>/maps` | eine Zeile je Bereich der Karte, `start-end rwxp 00000000 00:00 0`, Name ab Spalte 74: `[heap]` (brk), `[stack]` (Hauptstack), geteilte memfd-Bereiche mit `s` und `/memfd:<name> (deleted)`. Ein Zeilenumbruch im Namen erscheint wie Linux als `\012`. Nebeneinanderliegende anonyme Bereiche mit gleichem Schutz stehen in einer Zeile; an den Grenzen von Heap, Stack und memfd wird geteilt (V29b; `[stack]` heißt jeder Teil des Hauptstacks, Linux nur die VMA mit `start_stack`); Programmdatei und Versatz fehlen (Abbild und Datei-`mmap` sind Kopien, V12) |
| `/proc/self/smaps_rollup`, `/proc/<pid>/smaps_rollup` | N6-H1, für die PSS-Messung: Kopfzeile vom ersten bis zum letzten Bereich mit `[rollup]` ab Spalte 74, dann die 22 Zeilen von Linux 6.12 in Reihenfolge und Breite. Gezählt wird je Frame des Adressraums unter der Speichersperre: `Rss` alle Frames, `Pss` teilt jeden geteilten Frame (memfd, `MAP_SHARED`) durch die Zahl seiner Abbildungen in allen Prozessen (Momentwert, Rechnung mit `PSS_SHIFT` wie Linux), `Pss_Shmem` memfd und `MAP_SHARED|MAP_ANONYMOUS`, `Pss_File` geteilte Dateiseiten, `Pss_Anon` und `Anonymous` die privaten Frames; `Shared_*` Frames mit mindestens zwei Abbildungen, `Private_*` die übrigen. Ohne Dirty-Bit gilt jede private Seite als geschrieben und eine geteilte, wenn eine Abbildung sie beschreibbar hielt; `Referenced` = `Rss`, Swap, KSM, Hugepages und `Locked` 0. Private Seiten haben immer eine Abbildung (fork, Programm und Datei-`mmap` sind Kopien), Linux zählt Programmseiten dagegen als `*_Clean` im Seitencache. Zombie: Lesen `-ESRCH` wie Linux |
| `/proc/self/fd` | Verzeichnis wie V19 (nur der Aufrufer selbst) |
| `/proc/<pid>/exe` | Link auf den Programmpfad jedes Prozesses im Lauf (V12 nur der eigene) |
| `/proc/stat` | `cpu` und `cpu0` mit aller Zeit seit dem Start als idle in USER_HZ (100), übrige Felder 0; `btime`, `processes` (laufende Prozesse des Laufs), `procs_running 1` |
| `/proc/meminfo` | `MemTotal`, `MemFree`, `MemAvailable` aus demselben Wert wie `sysinfo` (V13), übrige Zeilen 0 (kein Swap, kein Cache) |
| `/proc/cpuinfo` | ein Prozessor (passend zu `sched_getaffinity`), Flags nur aus der x86-64-Grundausstattung (`fpu tsc cx8 cmov mmx fxsr sse sse2 syscall nx lm`) |

`<pid>` ist `self` oder die Dezimalzahl eines Prozesses desselben Laufs (Suche wie bei `kill`, nach `execve` das neue Abbild); andere Prozesse,
führende Nullen, unbekannte Dateien und `task/` `-ENOENT`. Die Dateien sind nur lesbar: `stat` liefert `S_IFREG|0444` mit Größe 0 wie Linux,
Schreibzugriff `-EACCES`, `O_CREAT|O_EXCL` `-EEXIST`, `O_DIRECTORY` `-ENOTDIR`; `access` mit `W_OK` oder `X_OK` `-EACCES`. Der Inhalt entsteht wie
bei Linux (seq_file) bei jedem Lesen ab Position 0 neu und setzt sich ab einer anderen Position aus dem zuletzt erzeugten Text fort; `lseek` mit
`SEEK_END` `-EINVAL`. Ist der Prozess einer offenen Datei inzwischen abgeholt, liefert das Lesen `-ESRCH`.

Grenzen: CPU-Zeiten zählt der Kernel je Prozess nicht (Ladybirds CPU-Anzeige bleibt 0 %); `/proc/self/mem`, `/proc/self/fd/<n>` als Link, `environ`,
`cmdline`, `smaps` (je Bereich; `smaps_rollup` gibt es), `task/` und das Auflisten von `/proc` fehlen. `cpuinfo` nennt keine echte CPU (Modell und Flags erfragen Skia und musl über CPUID).
Geprüft im Gast (KVM, smp1 und smp4 je 5 Läufe): `proc` (Ladybird-Muster: `TracerPid`, `sscanf` auf `/proc/stat` vor und nach `seek(0)`, `stat` und
`status` eines Kindes über `posix_spawn`, `exe` des Kindes, ENOENT nach dem Abholen, `maps` mit `[stack]`, `meminfo`, `cpuinfo`, Rechte).

## Bereichssperren, chmod, link, HOME (V28b)

Anlass: Ladybird öffnet sein Profil `Ladybird.db` mit sqlite; ohne `fcntl(F_SETLK)` meldet sqlite „disk I/O error“ und der Hauptprozess endet (V28-Gastlauf).
Plattformunabhängig in `ProjektZeh/Processes/Syscalls/LinuxFileLocks.cs` (Tabelle) und `LinuxFileLockSyscalls.cs` (fcntl), Hosttests `LinuxFileLockTests`.

- **Befehle:** `F_GETLK` (5), `F_SETLK` (6), `F_SETLKW` (7), `F_OFD_GETLK` (36), `F_OFD_SETLK` (37), `F_OFD_SETLKW` (38) mit `struct flock` (32 Bytes). Bereich wie Linux
  `flock_to_posix_lock`: `SEEK_SET`/`SEEK_CUR`/`SEEK_END`, `l_len` 0 bis `OFFSET_MAX`, negatives `l_len` rückwärts; Anfang unter 0 `-EINVAL`, Überlauf `-EOVERFLOW`.
  Unbekannter Typ, `F_GETLK` mit `F_UNLCK` und OFD-Befehle mit `l_pid` ungleich 0 `-EINVAL`.
- **Besitzer:** POSIX-Sperren gehören der PID (Threads teilen sie, `execve` behält sie), OFD-Sperren der offenen Datei (`dup` teilt sie). Die Datei erkennt die
  Tabelle an `st_dev`/`st_ino`; zwei `open` derselben Datei sehen dieselben Sperren. Die Tabelle gilt für alle Prozesse eines Laufs (`LinuxOpenFiles.Locks`, unter
  `FileGate`). Eigene Bereiche werden ersetzt, geteilt und mit angrenzenden gleichen Typs verschmolzen; POSIX und OFD sind verschiedene Besitzer, auch im selben Prozess.
- **Freigabe:** POSIX bei jedem `close` einer Nummer des Prozesses auf die Datei (auch wenn eine andere Nummer sie offen hält, wie Linux), bei `dup2` auf eine belegte
  Nummer, `FD_CLOEXEC` bei `execve` und am Prozessende; OFD beim letzten `close` der offenen Datei.
- **`F_SETLKW`:** Konflikt bei `F_SETLK` ist `-EAGAIN`. `F_SETLKW` versucht es unter der Dateisperre, wartet bei einem Konflikt 1 ms außerhalb und versucht
  erneut, bis es gelingt; ein Signal mit Handler gibt `-EINTR`, der Abbruch des Programms beendet das Warten.
- **Abweichungen:** keine Erkennung von Verklemmungen (Linux `-EDEADLK`; hier wartet `F_SETLKW` bis Signal oder Abbruch); die Öffnungsart wird nicht geprüft (Linux
  `-EBADF` für `F_WRLCK` auf eine nur lesend offene Datei); Pipes, Sockets und Terminal `-EINVAL` statt einer Sperre; ohne Sperrtabelle (Ersatzprozesse der Hosttests)
  `-ENOLCK`. Die Dateikennung ist `st_ino` = FNV-1a des Pfads beim `open` (FAT hat keine Inodes): Nummern, die vor einem `rename` geöffnet wurden, sperren weiter
  unter der alten Kennung, ein `open` unter dem neuen Namen sieht ihre Sperren nicht, und eine neue Datei unter dem alten Namen teilt sie (Linux: die Sperre hängt am
  Inode). Freigabe und Prozessende bleiben richtig, weil jede Nummer ihre Kennung festhält. Für sqlite unkritisch (es benennt die gesperrte Datenbank nicht um).
- **`flock(2)` (73):** `LOCK_SH`, `LOCK_EX`, `LOCK_UN`, mit `LOCK_NB` ohne Warten (`-EAGAIN` = `EWOULDBLOCK`), ohne `LOCK_NB` wartend wie `F_SETLKW` (1 ms, `-EINTR`).
  Ganze Datei, Besitzer ist die offene Datei (`dup` und `fork` teilen sie, ein zweites `open` ist ein anderer Besitzer); flock- und fcntl-Sperren sehen einander nicht.
  Umstufen löst wie Linux erst die alte Sperre (nicht atomar). Freigabe mit `LOCK_UN` oder beim letzten `close` der offenen Datei. Sonstiger Befehl `-EINVAL`, ungültige
  Nummer `-EBADF`. Abweichung: Pipes, Sockets und Terminal `0` ohne Wirkung. `close_range` gibt POSIX-Sperren frei wie `close`.
- **chmod, link:** siehe Tabelle der Dateiaufrufe (V2): `chmod` ohne Wirkung auf FAT, `link` `-EPERM` wie vfat (fontconfig fällt für seine Sperrdatei auf `mkdir` zurück).
- **HOME:** `CosmosLinuxRun.Environment` setzt `HOME=/` (Prozesswurzel); `experiments/LinuxAbi/run-linux.py` und `expected/s1/args_env_auxv.txt` mit derselben Umgebung.
- **Umgebung (V37):** Standardwerte in `ProjektZeh/Processes/LinuxRunEnvironment.cs`: `ZEHOS_ABI=1 LANG=C PATH=/usr/bin:/bin HOME=/ TMPDIR=/tmp
  XDG_RUNTIME_DIR=/tmp/xdg-runtime XDG_CACHE_HOME=/.cache TZ=Europe/Berlin` (`TZ` seit #1156, die feste Zone der Desktopuhr aus `LocalTime.ZoneId`; wirkt nur in Programmen mit eigenen Zonendaten wie ICU, musl bleibt ohne `/usr/share/zoneinfo` bei UTC). Vor dem Start legt `run` `/tmp` (0777, kein Sticky-Bit), `/tmp/xdg-runtime` (0700) und `/.cache`
  (0755) in der Prozesswurzel an, aber nur für Variablen mit Standardwert; scheitert ein `mkdir` außer mit `EEXIST`, gibt `run` nur eine Warnung aus und startet trotzdem. `run NAME=WERT ... <datei>` ersetzt oder ergänzt Einträge wie `env` (Name
  `[A-Za-z_][A-Za-z0-9_]*`, sonst ist das Wort das Programm, etwa `./a=b`); kein Entfernen (`env -u`). Grenzen: 32 Zuweisungen, je 4096 Bytes, ganze Umgebung
  32 KiB, kein NUL; sonst `run:` mit Fehler und ohne Start.
- **Home eines Paketlaufs (N7-home):** Trägt das Paket der Programmdatei `capability=files` und ist ein Konto angemeldet (mit `/data`), setzen Menüstart und
  `run --pkg` `HOME=/home/<konto>` sowie `XDG_DATA_HOME=/.local/share` und `XDG_CONFIG_HOME=/.config` (Daten nach XDG bleiben im Arbeitsspeicher).
  Dauerhaft sind nur `~/.<paket-id>` und `~/Downloads`: je ein Ordner im Home des Kontos auf der Platte (`DirectoryFileStore`, Kontingent je Start 64 MiB
  Nettowachstum, `LinuxHome.DownloadsQuotaBytes` und `ProfileQuotaBytes`), vor dem Start über den Dateidienst angelegt und wie eine Prozesswurzel geprüft
  (`FileService.AuthorizeProcessRoot`). Der Rest von `/home/<konto>` liegt im Arbeitsspeicher. `rename` zwischen den Ordnern oder hinaus ist `EXDEV`, die Ordner
  und ihre Eltern lassen sich weder umbenennen noch entfernen (`EBUSY`). Ohne Fähigkeit, ohne Konto oder bei selbst gesetztem `HOME` bleibt `HOME=/`; das
  serielle Protokoll nennt `LINUXRUN HOME /home/<konto>` oder `LINUXRUN HOME off: <grund>`. Verweigert die Prüfung das Home eines Pakets mit der Fähigkeit, nennt eine Zeile "Start ohne Benutzerordner: <grund>" den Grund (Terminal bei `run --pkg`, Statuszeile des Startmenüs; das Programm läuft trotzdem). Gastprobe: `scripts/test-linux-home.py`.
  Freigaben in `~/Downloads` (Astra-Review #862, Befund 6): Legt ein Programm einen Namen an, entfernt oder benennt ihn um (auch als Ziel eines Umbenennens), meldet
  `DirectoryFileStore.NameChanged` ihn unter `StorageLock` im Abschnitt der Plattenoperation an `FileAccessControl.Revoke`. Bis der Kernel verarbeitet
  (`ProcessPendingRevocations`, Hauptschleife, höchstens zweimal je Sekunde, auch während des Laufs und unabhängig von der Anmeldung), zählt für Nicht-Administratoren
  auf dem Pfad und darunter nur der Eigentümer; die Freigaben des alten Inhalts gelten nicht für den Ersatz. Die Verarbeitung ersetzt den Eintrag durch einen nur für den
  Eigentümer (oder entfernt ihn, wenn der Pfad fehlt) und speichert einmal; scheitert das, bleibt es gesperrt und wird wiederholt. Die Menge ist je Ordner auf 4096 Pfade
  begrenzt (darüber gilt der ganze Ordner) und überlebt Abmelden, Aushängen und Neuladen der Rechte. `shutdown`, `reboot` und `disk unmount` verarbeiten und speichern die Menge zuerst und brechen mit einer
  Meldung ab, solange das nicht gelingt: Speichern scheitert (Platz auf dem Datenlaufwerk schaffen), Rechteverwaltung gesperrt oder /data nicht eingehängt (`shutdown` und `reboot`;
  `disk unmount` darf dann weitergehen, die Menge bleibt im Speicher und hält jede spätere Energieaktion auf, bis /data wieder eingehängt ist). Grenze: Die Menge ist nicht an das Laufwerk gebunden. Wird stattdessen mit `disk use` ein anderes Datenlaufwerk eingehängt, wendet die Hauptschleife die Rücknahmen dort auf gleichnamige Pfade an (sie verlieren ihre Freigaben) und leert die Menge; auf dem ursprünglichen Laufwerk gelten nach dem Wiedereinhängen die alten Freigaben für den ersetzten Inhalt. Die Energieaktion läuft
  nach dem Stopp der Hintergrundaufgaben und direkt vor dem Aushängen; ein Programm mit Home hält /data, sodass das Aushängen dann scheitert. Verloren geht die Menge nur noch
  bei einem Ausfall ohne Energieaktion (Reset, Stromausfall, Panik); nach dem Neustart gilt dann die alte Freigabe. Ausweg bei dauerhaft scheiternder Speicherung: `shutdown --force` und `reboot --force` fahren trotzdem fort und hängen /data wie gewohnt aus (der Speichern-Haken von `disk unmount` blockiert diesen einen Aushängevorgang nicht); erst wenn das gelungen ist, schreiben sie eine Fehlerzeile ins Systemprotokoll und nennen in der Shell vor der Aktion den Verlust (die Vormerkung geht verloren, die alte Freigabe gilt nach dem Neustart). Scheitert das Aushängen, bricht die Energieaktion ab, und die Vormerkung bleibt im Speicher. `--force` übergeht nur ungesicherte Rücknahmen; jede andere Verweigerung (laufendes Programm mit /data, Kennwortoperation, Hintergrundaufgaben, Migration, Root-Profil) bleibt. `disk unmount` hat keine solche Option. Grenze: Überschreibt ein Programm eine vorhandene, freigegebene Datei an Ort und Stelle (öffnen, kürzen, schreiben),
  bleibt die Freigabe; der Benutzer hat diesen Namen freigegeben, und das Programm handelt mit seinen Rechten.
  Gastprobe der Verdrahtung (Review #862, Befund 3): `scripts/test-linux-home-revoke-guest.py` (ein zweites Konto liest die freigegebene Datei, das Programm
  `home_revoke` ersetzt sie, danach `reboot`, `disk unmount` und `reboot` beziehungsweise `shutdown` mit neuem QEMU-Start; das zweite Konto darf sie danach nicht mehr lesen,
  der Eigentümer sieht den neuen Inhalt). Im Normalbau entscheidet die Tippzeit, ob die Hauptschleife oder der Energie-/Aushängepfad speichert; deshalb zwei Nachweisbauten
  (nur Testbau): `-p:ZehOSRevokeProbe=nopoll` (Hauptschleife speichert nie, `--single-path` verlangt je Szenario genau die Zeile seines Weges) und
  `-p:ZehOSRevokeProbe=nosave` (kein Weg speichert, `--expect leak`: Positivkontrolle, das zweite Konto muss nach jedem Neustart lesen).
  Nicht abgedeckt: der Abbruchpfad bei Speicherfehler, der Netzneustart nach Abbruch, die gestrandete Migration, TCG und VMware; ebenso `shutdown --force`/`reboot --force`
  mit `UnmountForPower` (nur Hosttests `RevocationSaveGateTests` und `PowerShellCommandsTests`; die Kernel-Verdrahtung unter `ZEHOS_LINUX_RUN` hat keine Gastprobe).

## Dateiseiten erst beim Zugriff (V30)

Plattformunabhängig in `ProjektZeh/Processes/LinuxFilePages.cs` und `LinuxUserProcessFilePages.cs` (Hosttests in `LinuxUserProcessTests`, Gastprogramm
`experiments/LinuxAbi/src/v30/mmap_file.c` und `mmap_bus.c`, Erwartung Linux 6.12 in `expected/v30`). Anlass: Ladybirds `WebContent` hat 117 MB ladbaren Teil, dazu bildet
`ld-musl` die Bibliotheken mit `mmap` ab; bis V29 wurde all das beim Laden gelesen und kopiert, obwohl der Prozess nur einen Teil berührt.

- **`mmap` einer regulären Datei** (`MAP_PRIVATE`, und `MAP_SHARED` ohne `PROT_WRITE` wie bisher): Der Bereich bekommt sofort seinen Schutz, aber keine
  Frames. Der erste Zugriff (Seitenfehler oder ein Kernelzugriff wie `write` aus dem Bereich) holt einen Frame, liest die Seite ab dem Versatz aus der Datei
  und füllt in der Seite, in der die Datei endet, hinter dem Ende mit Nullen. Schreiben trifft nur den privaten Frame. Die Abbildung hält die Datei offen: `close` und `unlink` danach sind
  erlaubt. Eine noch nicht berührte Seite sieht spätere Änderungen an der Datei, eine schon gelesene nicht (wie Linux, wo die private Seite bis zum
  Schreiben die Seite des Caches ist). `munmap`, `MAP_FIXED` und `madvise(MADV_DONTNEED)` schneiden den Dateiausschnitt mit (nach `DONTNEED` kommt die
  Seite wieder aus der Datei), `fork` gibt dem Kind dieselben Ausschnitte. Je Adressraum höchstens 65530 Ausschnitte (`AddressSpaceMap.MaxRegions`; die
  Karte verschmilzt benachbarte Abbildungen, die Ausschnitte nicht): darüber scheitert `mmap` einer Datei mit `-ENOMEM` und, wie bei geteilten
  Bereichen, ein `munmap` oder `MAP_FIXED`, das einen Ausschnitt in der Mitte teilt, vor jeder Änderung. Andere Dateien (`/proc`, Geräte) werden weiter kopiert.
- **`execve`:** liest vom Programm nur Kopf und Programmköpfe (`ElfFile.HeadLength`); `ElfLoadOptions.FileLength` prüft, dass jedes Segment in der
  Datei liegt. Die Dateiteile der `PT_LOAD`-Segmente sind Ausschnitte wie oben, `.bss` bleibt anonym. Der Interpreter (`ld-musl`) und das erste
  Programm von `run` (`FileService.ReadExecutable`) werden weiter ganz gelesen.
- **Sperren:** Der Seitenfehler liest unter der Speichersperre des Prozesses (`_memGate`), ohne die Dateisperre (`FileGate`); die Quelle ist gezählt
  und wird erst mit dem letzten Ausschnitt geschlossen. Der Ring-3-Seitenfehler läuft in Cosmos mit eingeschalteten Interrupts
  (`UserMode.HandleFault`, Cosmos `5790fa7`, `UserMode.cs:214`); Plattenzugriffe sind dort deshalb so zulässig wie in einem Systemaufruf.
- **`SIGBUS` (V30-P3):** Scheitert das Lesen im Seitenfehler oder liegt die Dateiseite ganz hinter dem Dateiende (schon bei `mmap` oder nach
  `ftruncate` kleiner), meldet der Seitenfehler `SIGBUS` mit `BUS_ADRERR` und der Fehleradresse (Linux `filemap_fault`/`mm_fault_error`); ein
  Handler läuft wie bei V24, ohne Handler endet der Prozess mit Signal 7. Ein Kernelzugriff auf eine solche Seite liefert `-EFAULT` ohne Signal.
  Dasselbe gilt jetzt für eine `MAP_SHARED`-memfd hinter ihrem Ende (bisher Ende wie `SIGSEGV`).
- **Grenzen:** Eine schon gelesene Seite behält nach `ftruncate` kleiner ihren Inhalt (Linux nimmt sie beim Kürzen aus allen Abbildungen, der
  nächste Zugriff ist `SIGBUS`). `ETXTBSY` gibt es nicht: Ein laufendes Programm lässt sich zum Schreiben öffnen, kürzen und überschreiben, und noch
  nicht gelesene Seiten seines Codes kämen dann aus der geänderten Datei (Linux 6.12 verweigert das Öffnen zum Schreiben mit `ETXTBSY`; dafür bräuchte
  es eine Zählung der laufenden Programme je Datei über alle Dateisysteme). Ein Fehler beim Schließen der Datei nach dem letzten Ausschnitt geht verloren (Linux: `close` schreibt auch
  nicht zurück). Dateien des Arbeitsspeichers (`MemoryFileStore`, nur ohne Wurzel auf der Platte) werden ohne eigene Sperre gelesen.

Gemessen im Gast (KVM, 3 GiB, `bin/rssw <n> /libexec/WebContent --disable-sandbox --headless` aus Ladybirds D2-Bündel; `WebContent` läuft bis zur
Übernahme des IPC-Sockets, `Non-existent socket requested`, Exit 1; Höchstwert von `VmRSS` und Abfall von `MemFree`, abgefragt alle 2 ms):

| Stand | smp | Prozesse | VmRSS je Prozess | MemFree-Abfall |
| --- | --- | --- | --- | --- |
| vorher (0cff214d) | 1 | 1 | 153 548 kB | 288 MB |
| vorher (0cff214d) | 4 | 1 | 151 472 kB | 286 MB |
| vorher (0cff214d) | 4 | 4 | ein Wert 153 552 kB (die übrigen nicht erfasst: `execve` las noch) | 745 MB |
| V30 | 1 | 1 | 18 100 kB (zweimal) | 54 MB |
| V30 | 4 | 1 | 18 100 kB | 54 MB |
| V30 | 4 | 4 | 15 108 bis 18 204 kB | 176 MB |
| V30 | 1 | 6 | 17 636 bis 18 168 kB (ein Prozess nicht erfasst) | 279 MB |

Geprüft im Gast (KVM, smp1 und smp4 je ein Lauf): `mmap_file`, seit V30-P3 auch `mmap_bus`, sowie die bisherigen `proc`, `mmap_anon`, `fork_cow`, `exec`, `memfd_seal`, `start`,
`spawn`, `shm` (9/9, mit `mmap_bus` auf V30-P3 10/10). Der Lauf „vorher“ mit 6 Prozessen kam nicht zustande: In 4 von 13 Gaststarts dieser Reihe (beide Stände) blieb die Anmeldung
nach `SATA: command completion timeout` beim Desktop-Start stehen, bevor ein Linux-Programm lief.

## MAP_SHARED auf regulären Dateien (V32)

Anlass: sqlite (Ladybirds Hub, WAL) bildet die Datei `<db>-shm` mit `mmap(PROT_READ|PROT_WRITE, MAP_SHARED)` ab; bis V31 gab das `-ENODEV`, sqlite meldete
`disk I/O error`. Plattformunabhängig in `LinuxMemFile.cs` (Seitenablage mit Rückhaltdatei), `LinuxFileSystem.cs` (Register offener Dateien, `LinuxFileNode`), `LinuxOpenFiles.cs`
(`LinuxRegularFile`), `LinuxUserProcessShared.cs` (msync, munmap, Prozessende); Hosttests `LinuxSharedFileTests`, Gastprogramm
`experiments/LinuxAbi/src/v32/mmap_shared.c`, Erwartung Linux 6.12 in `expected/v32`.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 9 | `mmap` `MAP_SHARED` einer regulären Datei | eine Seitenablage je offener Datei (V32-P2: am Knoten der offenen Datei, den jeder Deskriptor beim `open` bekommt und über `rename`/`unlink` behält) für alle Abbildungen aller Prozesse eines Laufs, wie memfd (V17): Frames kommen beim ersten Zugriff aus der Datei, alle Abbildungen sehen dieselben, auch über `fork` und eigene `open`/`mmap` im Kind; hinter dem Dateiende `SIGBUS` (V30-P3). Auch lesend (ICU-Daten teilen so ihre Frames). Lesender Deskriptor mit `PROT_WRITE` `-EACCES`, `mprotect` mit `PROT_WRITE` darauf `-EACCES`; nur zum Schreiben offen `-EACCES`; Offset plus Länge über `LONG_MAX` `-EOVERFLOW`. `MAP_SHARED|MAP_FIXED` bleibt beim Weg aus V25 (beschreibbar `-ENODEV`) |
| 0, 1, 17, 18, 19, 20, 295, 296 | `read`, `write`, `pread64`, `pwrite64`, `readv`, `writev`, `preadv`, `pwritev` | solange eine Abbildung der Datei lebt: Datei und Frames ändern sich unter der Sperre der Ablage gemeinsam; Lesen sieht, was Abbildungen geschrieben haben, Schreiben landet sofort in der Abbildung |
| 77 | `ftruncate` | Wachsen macht Seiten abbildbar; Kürzen nimmt Frames hinter dem Ende aus der Ablage und nullt den Rest der angeschnittenen Seite; ebenso `O_TRUNC` |
| 26 | `msync` | schreibt die Dateiseiten im Bereich sofort zurück (auch `MS_ASYNC`; `MS_INVALIDATE` ohne Wirkung); unbekannte Flags, `MS_ASYNC|MS_SYNC`, unausgerichtete Adresse `-EINVAL`; Lücke im Bereich `-ENOMEM`; anonyme und private Bereiche 0 |
| 74, 75 | `fsync`, `fdatasync` | schreiben die ganze Ablage der Datei zurück |

- **Zurückschreiben:** bei `msync`, `fsync`, `close` eines Deskriptors der Datei, `munmap` (der wegfallende Teil), Prozessende und mit der letzten Abbildung;
  nur wenn eine Abbildung schreibbar werden durfte (Deskriptor zum Schreiben offen), nur bis zum Dateiende (das Zurückschreiben verlängert die Datei nicht),
  und nur geschriebene Seiten (V32-P2): Eine Seite gilt als geschrieben, sobald eine Prozessseite sie beschreibbar abbildet (Seitenfehler oder `mprotect`);
  sie bleibt es, solange sie abgebildet ist (kein Dirty-Bit der Seitentabelle), und wird nach dem Zurückschreiben ohne Abbildung wieder sauber.
  Danach gibt die Ablage Frames und Datei ab; die nächste Abbildung legt eine neue an. Fehler beim Zurückschreiben in `munmap`, `close` und am Ende gehen verloren
  wie bei Linux; `msync` und `fsync` melden sie.
- **Sperren:** FileGate, Registersperre (`LinuxFileSystem._sharedGate`), Sperre der Ablage, StorageLock, PageAllocator. Der Seitenfehler nimmt Speichersperre,
  Ablage, StorageLock; das Register wird nie unter der Speichersperre genommen (ein Knoten ohne Deskriptor mit inzwischen toter Ablage bleibt im Register, bis
  `open` es ab einer wachsenden Schwelle ausfegt).
- **Offene Datei (V32-P2):** Das Register führt je Name (Speicherpfad, gefaltet wie der Speicher vergleicht) einen Knoten; Deskriptoren desselben Namens teilen
  ihn, `rename` trägt ihn (auch für Dateien unter einem umbenannten Verzeichnis) zum neuen Namen, `unlink` und ein ersetztes `rename`-Ziel nehmen ihn aus dem
  Register. Alte Deskriptoren schreiben so nach `rename`/`unlink` weiter durch ihre Ablage, und eine neue Datei gleichen Namens bekommt eine eigene (V32-Review P2:
  vorher Suche per Pfad-Hash, munmap überschrieb ein `write` des alten Deskriptors, gleicher Name traf die Ablage der neuen Datei).
- **Grenzen:** Eine schon abgebildete Seite behält nach `ftruncate` kleiner ihren Frame (wie memfd, Linux nimmt sie aus allen Abbildungen). Hartlinks (V28b)
  sind unter jedem Namen eine eigene offene Datei mit eigener Ablage: Abbildungen über zwei Namen sind nicht kohärent, und ein `write` über den anderen Namen geht an
  der Ablage vorbei (eine nur lesend abgebildete Seite überschreibt es nicht, eine geschriebene beim Zurückschreiben schon). Kein Zurückschreiben im Hintergrund: Was nur in den Frames steht,
  fehlt nach einem Absturz des Systems (Linux: bis zum Writeback ebenso). Beschreibbar abgebildet, aber nicht beschrieben, zählt als geschrieben. `MAP_PRIVATE`-Abbildungen und
  `execve` lesen ihre Seiten weiter direkt aus der Datei und sehen von einer geteilten Abbildung nur, was schon zurückgeschrieben ist.

Geprüft im Gast (KVM, smp1 und smp4 je ein Lauf, Datenplatte FAT): `mmap_shared` und die bisherigen `mmap_file`, `mmap_bus`, `proc`, `mmap_anon`, `fork_cow`,
`exec`, `memfd_seal`, `start`, `spawn`, `shm` (11/11). V32-P2: Hosttests `RenameAlterDeskriptor…`, `UnlinkUndNeu…`, `NurGeschriebeneSeiten…`,
`RenameEinesVerzeichnisses…` (scheitern auf dem Stand vor P2), Gast KVM smp1 Sätze v32, v30, v17 PASS. Nicht geprüft: sqlite selbst (Hub-Lauf), VMware,
smp4 nach P2, Fehlerweg `-EIO` bei `msync` (kein Hosttest).

## Fenster über /dev/zehos (N3-F)

Anlass: Die nativen Ports der Wasm-Apps (N5) und Ladybird (N6) brauchen Fenster, Bild und Eingabe des Desktops. Vertrag und `libzehos`-Schnittstelle im N5-Plan
(`docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md`, Abschnitt „Vertrag libzehos“); Header `zehos/zehos.h` und Bibliothek in `pkgs/libzehos` und `pkgs/libzehos-dev`.
Plattformunabhängig in `ZehosDeviceProtocol.cs` (ioctl-Nummern, Strukturen, Prüfungen), `LinuxZehosDevice.cs` (Gerät je `open`, Ereignisse, Hub je Lauf),
`LinuxFileSystem.cs` (Eintrag), `Apps/Native/NativeWindowApp.cs` (Desktopfenster); Start und Frist in `CosmosLinuxRun.cs` (`StartFromMenu`, `CloseDeadline`).
Hosttests `ZehosDeviceProtocolTests`, `LinuxZehosDeviceTests`, `LinuxZehosOpenTests`, `NativeWindowAppTests`.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 2, 257 | `open("/dev/zehos")` | Zeichengerät (`rdev` 0xAF0), in `/dev` aufgelistet, `unlink` `-EACCES`. Jedes `open` ist ein eigenes, noch unsichtbares Fenster; höchstens 4 je Prozess (`-EMFILE`). Ohne Desktop (Start mit `run` aus Terminal oder Textshell) `-ENODEV`. Keine `capability` nötig |
| 16 | `ioctl` `ZEHOS_IOC_CREATE` `_IOW('Z', 1, 72)` | `{u32 width, height; char title[64]}`; Größe 1..1920 × 1..1200, Titel UTF-8 mit NUL, sonst `-EINVAL`; zweites CREATE oder CREATE nach dem ersten Bild `-EBUSY` |
| 16 | `ioctl` `ZEHOS_IOC_PRESENT` `_IOW('Z', 2, 32)` | `{i32 memfd; u32 format; u64 offset; u32 width, height, stride_px, palette_offset}`; Format 1 = `0x00RRGGBB`, 2 = 8 Bit mit 256 × u32 Palette im selben memfd. `width` ≤ `stride_px` ≤ 4096, Bereich muss im memfd liegen (`-EFAULT`/`-EINVAL`), fd kein memfd `-EBADF`, PRESENT ohne CREATE `-EINVAL`. Der Kernel kopiert das Bild; das erste Bild macht das Fenster sichtbar. Bei verdecktem oder inaktivem Fenster wartet der Aufruf wie `present` der Wasm-Apps; ein Signal bricht mit `-EINTR` ab, nach dem Schließen `-EPIPE`. `O_NONBLOCK` ändert daran nichts (libzehos öffnet immer damit, gebaute Programme erwarten das Warten) |
| 16 | `ioctl` `ZEHOS_IOC_PRESENT_NOWAIT` `_IOW('Z', 4, 32)` | SDL-K: Argument wie PRESENT, wartet aber nie: `-EAGAIN`, solange PRESENT warten würde (Fenster verdeckt, inaktiv oder länger als 250 ms nicht gezeichnet, noch nicht gezeigt, oder ein anderes PRESENT auf demselben Gerät läuft); das Bild wird dann nicht übernommen. Auch das erste Bild liefert `-EAGAIN`, macht das Fenster aber sichtbar; danach meldet `POLLOUT`, wann ein Bild übernommen würde. Fehler wie PRESENT, aber `-EAGAIN` hat Vorrang vor der Prüfung des Bildes: Ist das Fenster schon gezeigt und nicht bereit oder läuft ein anderes PRESENT, liefert auch ein ungültiges Bild `-EAGAIN` (`-EINVAL` erst, wenn NOWAIT annehmen würde) |
| 16 | `ioctl` `ZEHOS_IOC_POINTER_CAPTURE` `_IOW('Z', 3, 4)` | `u32` an/aus; `-EAGAIN` ohne Fokus. Unbekannte Nummern `-ENOTTY` |
| 16 | `ioctl` `ZEHOS_IOC_CLIP_SET` `_IOW('Z', 5, 16)` | API 2 (#831 Paket 6): `struct zehos_clip {u64 data; u32 length; u32 reserved}`, Text UTF-8 ohne NUL in die systemweite Zwischenablage (dieselbe wie im Terminal); `length` über 65536 (`ZEHOS_CLIP_MAX`) `-E2BIG`, `reserved` ≠ 0 `-EINVAL`, Text nicht lesbar `-EFAULT`, ohne Fokus `-EAGAIN`, ohne CREATE `-EINVAL`. Ungültiges UTF-8 ersetzt der Kernel |
| 16 | `ioctl` `ZEHOS_IOC_CLIP_GET` `_IOWR('Z', 6, 16)` | API 2: schreibt höchstens `length` Bytes der Ablage nach `data` (ohne NUL) und liefert die **volle** Länge in Bytes (größer als `length` heißt gekürzt; `length` 0 fragt nur die Länge ab). Fehler wie SET (ohne `-E2BIG`); ohne Fokus `-EAGAIN`, damit ein Programm im Hintergrund die Ablage nicht mitliest |
| 16 | `ioctl` `ZEHOS_IOC_FULLSCREEN` `_IOW('Z', 7, 4)` | API 2: `u32` an/aus. Einschalten nur mit Fokus nach dem ersten Bild (`-EAGAIN`), Ausschalten gelingt immer. Wirkt asynchron: maßgeblich ist das Ereignis `ZEHOS_EV_FULLSCREEN` (unten), die neue Größe kommt als Typ 10 |
| 0 | `read` | ganze Ereignisse `{i32 type, code, x, y}` (Typen 1-10 wie `poll_event`, `docs/PAKETE_ERSTELLEN.md`; dazu Typ 11 `ZEHOS_EV_FRAME` und Typ 12 `ZEHOS_EV_FULLSCREEN`, siehe unten), so viele in den Puffer passen; Puffer unter 16 Bytes `-EINVAL`; ohne Ereignis `-EAGAIN` bei `O_NONBLOCK`, sonst blockierend (`-EINTR` bei Signal); nach dem Schließen erst die restlichen Ereignisse, dann 0 |
| 1 | `write` | `-EINVAL` (Bilder nur per ioctl) |
| 7, 271, 232 | `poll`, `ppoll`, `epoll_wait` | `POLLIN` bei wartendem Ereignis, `POLLHUP` nach dem Schließen des Fensters (auch ungefragt); `POLLOUT` (SDL-K), wenn PRESENT nicht warten würde: Fenster gezeigt, aktiv und gezeichnet, kein PRESENT im Gang; vor dem ersten Bild und nach dem Schließen nie. Für `EPOLLET` gibt es eine Flanke, wenn das Fenster bereit wird und wenn ein PRESENT endet, während ein NOWAIT abgewiesen wurde |
| 3 | `close` | das letzte `close` des Geräts schließt das Fenster |

- **Bildbestätigung (`ZEHOS_EV_FRAME`, Typ 11):** PRESENT gibt 0 zurück, sobald der Kernel das Bild kopiert hat; gezeichnet wird es erst beim
  nächsten Zeichnen des Desktops, und erst dann werden Zeigerkoordinaten auf dieses Bild abgebildet. Damit ein Programm nach einer
  Größenänderung (Typ 10) erkennt, zu welchem Bild ein Klick gehört, meldet das Gerät beim ersten gezeigten Bild und bei jeder
  Größenänderung des gezeigten Bildes `{11, folge, breite, höhe}`. `folge` zählt die erfolgreichen PRESENT des Fensters ab 1 (ein Bild, das vor
  dem Zeichnen schon ersetzt wurde, wird nie bestätigt); Zeigerereignisse (4-7) vor dieser Meldung haben Koordinaten im vorher gezeigten Bild,
  danach in diesem. Bilder gleicher Größe bestätigt das Gerät nicht. Programme, die Typ 11 nicht kennen, übergehen ihn. Läuft das Fach
  über (1024 ungelesene Ereignisse), fällt das älteste weg, eine Bestätigung aber nur, wenn direkt eine neuere folgt; sonst fällt das Ereignis
  dahinter weg und die Bestätigung bleibt vorn. Verlorene Ereignisse selbst bleiben unerkannt.

- **Vollbild (`ZEHOS_EV_FULLSCREEN`, Typ 12, API 2):** `{12, an, 0, 0}` bei jeder Änderung, auch wenn ZehOS das Vollbild beendet, und mit 0, wenn ein
  Wunsch nicht mehr erfüllt werden kann (das Fenster hat den Fokus verloren, bevor der Desktop ihn übernahm). Im Vollbild zeigt der Desktop nur den Inhalt
  dieses Fensters über den ganzen Bildschirm (auch über der Taskleiste, ohne Rahmen und Titel); jeder Zeiger geht an das Fenster. Das Vollbild endet, wenn das
  Programm 0 meldet, ein anderes Fenster aktiv wird (neues Fenster, Alt+Tab, anderer Desktop), das Fenster minimiert oder geschlossen wird, das Startmenü
  öffnet (Alt+F1), sich die Auflösung ändert, die Sitzung gesperrt oder gewechselt wird, und wenn **Esc oder F4** zur Textshell führen: Esc geht im Vollbild
  nur an das Programm, wenn es den Zeiger eingefangen hat (das erste Esc gibt ihn frei, das nächste führt zur Textshell) oder Esc selbst einfängt
  (`CapturesEscape`, etwa das Terminal mit laufendem Vordergrundprogramm); sonst führt es direkt zur Textshell. F4 führt immer zur Textshell. Zurück im Desktop steht das Fenster wieder in seinem alten Rahmen. Höchstens ein Fenster ist im Vollbild.
- **Kernel ohne API 2:** Die neuen ioctls liefern dort `-ENOTTY`; Programme fallen dann auf eine prozessinterne Ablage zurück und bieten kein Vollbild an.
- **Start aus dem Startmenü:** Pakete v2 mit `entry` (und optional `name`) erscheinen im Startmenü, wenn der Kernel den Linux-Lauf enthält (seit #932 Standard).
  Der Start nimmt denselben Weg wie `run --pkg` (gebundener Paketindex, Umgebung, Prozesse des Laufs), aber ohne Terminal: Ausgaben gehen als `LINUXRUN OUT`
  ins serielle Protokoll, das Ende als `LINUXRUN END`. Wie bei `run` läuft höchstens ein Programm zugleich; ein zweiter Start meldet „Es laeuft schon ein Programm“
  in der Statuszeile des Menüs. Nur Programme aus dem Menüstart haben ein Gerät (`run` im Terminal: `-ENODEV`).
  Grenze: Das Menü prüft beim Klick nur, was sofort feststeht (Paket, `entry`, laufendes Programm); die ELF-Datei liest und lädt der Lauf danach in seinem
  eigenen Thread, damit ein großes Programm den Desktop nicht anhält. Scheitert das (Datei beschädigt, kein Speicher, ungültiges ELF), steht der Fehler nur im
  seriellen Protokoll (`LINUXRUN FAILED <Grund>`); im Desktop erscheint dann einfach kein Fenster.
- **Schließen durch den Benutzer** (X am Fenster, `LINUXRUN WINDOW CLOSED pid=<n>`): kein eigenes Ereignis; `POLLHUP`, `read` liefert 0 nach dem Rest, PRESENT
  `-EPIPE`, `zehos_should_exit` 1. Lebt der Prozess mit diesem Fenster nach 5 s noch, bekommen **alle Prozesse des Laufs** `SIGTERM` (`LINUXRUN WINDOW SIGTERM <Anzahl>`),
  nach weiteren 2 s `SIGKILL` (`LINUXRUN WINDOW SIGKILL <Anzahl>`). Endet der Lauf vorher, kommt kein Signal. Die Frist läuft in einem eigenen Kernelthread,
  nicht im Desktopthread.
- **Sperren:** Die Zwischenablage (`DesktopClipboard`) hat eine Blattsperre; das Gerät nimmt sie außerhalb seiner Sperre. Den Vollbildwunsch merkt sich das
  Fenster unter seiner Sperre; der Desktopthread übernimmt ihn beim nächsten Durchlauf (der Fensterzustand ändert sich nie im Syscall-Thread).
  Gerätesperre vor Fenstersperre (auch `POLLOUT` fragt das Fenster unter der Gerätesperre); das Fenster ruft das Gerät nie unter seiner
  eigenen Sperre zurück (auch den Weckruf für `POLLOUT` nicht), der Fensterhost hält nur seine Warteliste (Blattsperre). PRESENT wartet ohne Gerätesperre.
- **Grenzen:** Das Bild wird kopiert (kein geteilter Puffer). Ein Fenster, für das der Desktop keinen Platz hat (Fenstergrenze), gilt sofort als geschlossen.
  Die Fenstergröße folgt den Regeln des Desktops (mindestens 800 × 560, größere mittig); das Bild wird bei anderer Größe eingepasst.
  NOWAIT (SDL-K): Ein sichtbares Fenster ohne Fokus nimmt kein Bild an; es zeigt das zuletzt angenommene (vor dem ersten angenommenen schwarz), bis es wieder aktiv ist.
  `EPOLLOUT` mit `EPOLLET` auf einem bereiten Fenster ist ein schon gemeldeter, bereiter flankengesteuerter Eintrag: `epoll_wait` fragt dann in 10-ms-Scheiben
  ab (allgemeine epoll-Grenze, Abschnitt „epoll (V22)“), statt bis zum nächsten Ereignis zu schlafen.

Geprüft im Gast (`scripts/test-zehos-window-guest.py`, KVM smp1 und smp4 je ein Lauf, QEMU 10.0.13, MSI): Paket v2 mit `entry` aus `scripts/zehos-window-probe.c`
und `libzehos.c` (statisch gegen musl gelinkt), Start aus dem Startmenü, erstes Bild (Farbe in der Fenstermitte), Taste und Mausklick als Ereignis, Schließen über X mit
`exit 0` ohne Signal; Fristfall (App ignoriert `should_exit` und `SIGTERM`, ein Kindprozess): SIGTERM an 2 Prozesse nach etwa 5,7 bis 6,0 s, SIGKILL an 2 nach
etwa 2,4 s, Lauf endet mit `signal 9`; danach startet das Programm erneut. Nicht geprüft: dynamisch gegen `libzehos.so.1` aus dem Paketbestand, indizierte Bilder und
Zeigerfang im Gast (nur Hosttests), TCG, VMware, echte Hardware.
SDL-K (`znowait` im selben Skript, KVM smp1 und smp4): zwei Fenster eines Prozesses, NOWAIT erstes Bild `-EAGAIN`, `POLLOUT`, dann 0; das zweite Fenster
nimmt dem ersten den Fokus (dort `-EAGAIN` ohne `POLLOUT`, das Programm läuft weiter); nach dem Schließen des zweiten meldet das erste wieder `POLLOUT`.
`libzehos` bietet NOWAIT noch nicht an (die Probe ruft den ioctl mit eigenem memfd). `POLLOUT` und die Flanke für `EPOLLET` (`EdgeSeq`) nur in Hosttests
des Geräts (`LinuxZehosDeviceTests`); `epoll` auf `/dev/zehos` ist weder im Host noch im Gast geprüft.

## Ton über /dev/dsp (AUD-3)

Anlass: native Programme (SDL3 mit OSS-Treiber, ClassiCube) spielen PCM ohne eigenen Treiber. Vertrag im Audio-Plan (`docs/superpowers/plans/2026-12-08-audio-plan.md`,
Abschnitt „Vertrag /dev/dsp“). Plattformunabhängig in `DspProtocol.cs` (Nummern, `audio_buf_info`), `LinuxDspDevice.cs` (Gerät je `open`, ein Strom des Mischers),
`LinuxFileSystem.cs` (Eintrag); den Mischer gibt `CosmosLinuxRun.Audio` an jeden Lauf. Hosttests `DspProtocolTests`, `LinuxDspDeviceTests`, `LinuxDspOpenTests`.

| Nr. | Aufruf | Verhalten |
| --- | --- | --- |
| 2, 257 | `open("/dev/dsp")` | Zeichengerät (`rdev` makedev(14, 3)), in `/dev` aufgelistet. Nur `O_WRONLY`; mit Lesezugriff (`O_RDONLY`, `O_RDWR`) `-EACCES`. Ohne Audiogerät `-ENODEV`, über 16 Ströme je Prozess `-EMFILE`, über 32 insgesamt `-EBUSY`. Strom im Mischer mit PID und Paket-`id` (sonst Programmname) |
| 1 | `write` | nur ganze Frames (s16 LE); blockierend bis alles im Ring liegt (abbrechbar, `-EINTR`), mit `O_NONBLOCK` Teilzahl oder `-EAGAIN`; weniger als ein Frame `-EINVAL` |
| 0 | `read` | `-EBADF` (nur zum Schreiben offen) |
| 7 | `poll` | `POLLOUT` ab einem freien Frame; das Gerät prüft alle 10 ms (der Mischer weckt nicht) |
| 16 | `ioctl` | `SNDCTL_DSP_RESET`, `SYNC`, `SPEED` (8000..48000), `SETFMT`/`GETFMTS` (immer `AFMT_S16_LE`), `CHANNELS` (1, sonst 2), `SETFRAGMENT` (ohne Wirkung), `GETOSPACE`, `GETODELAY`; Nummern gegen musl `sys/soundcard.h` geprüft. `SPEED`/`CHANNELS` verwerfen einen nicht leeren Ring zuerst. Andere Nummern `-ENOTTY` vor dem Argument |

Gast: `scripts/test-audio-guest.py` (AUD-4, `pkgs/audio-test`), SDL3-Beispiel `ton` (AUD-11) und ClassiCube (AUD-9, `--audio`); `fstat` meldet seit AUD-11 ein Zeichengerät. Nicht geprüft: `epoll` auf `/dev/dsp` (keine Flanke),

## W^X und ausführbarer Speicher (N7-A1)

Anlass: der JIT von LibJS (N7-A-Plan `docs/superpowers/plans/2026-12-02-ladybird-n7a-jit.md`, Befund B6; der Plan liegt auf `docs/lb-n7-plan`). Er hält Code in anonymen RX-Abbildungen und schaltet für jeden
Schreibvorgang die betroffenen Seiten mit `mprotect` auf RW und danach zurück auf RX. ZehOS braucht dafür keine Ausnahme von W^X.

- **Regel:** Eine Abbildung ist nie zugleich schreib- und ausführbar. `mmap` und `mprotect` mit `PROT_WRITE|PROT_EXEC` liefern `-ENOMEM`, der ELF-Lader lehnt
  W+X-Segmente ab (Abschnitt V3). Linux erlaubt beides; die Abweichung ist gewollt.
- **Erlaubt:** der Wechsel RW → RX → RW einer Abbildung per `mprotect`. Jeder Schutzwechsel schießt den TLB auf allen CPUs ab, die die Tabelle geladen haben,
  auch wenn ein Recht dazukommt. Nach der Rückkehr von `mprotect` sieht deshalb jeder Thread des Prozesses die neuen Rechte.
- **Erlaubt:** eine `memfd`, die zweimal mit `MAP_SHARED` abgebildet ist, einmal RW und einmal RX. W^X gilt je Abbildung, nicht je Frame. Über die Doppelabbildung
  entscheidet N7-A5.
- **Ausführen ohne Recht:** Ein Sprung in eine Seite ohne Ausführrecht (NX) endet als `SIGSEGV` mit `si_code=SEGV_ACCERR` und der Adresse des Sprungziels. Ohne
  Handler beendet das Signal nur diesen Prozess.
- **Nicht vorhanden:** `pkey_alloc` (330), `pkey_mprotect` (329) und `sched_setaffinity` (203) liefern `-ENOSYS`. Der LibJS-JIT nimmt ohne `pkey_alloc` den
  `mprotect`-Weg. `sched_yield` (24) liefert `0` und gibt die CPU über `Thread.Yield()` ab (vorher nicht: Eine Spinwarte lief bis zum nächsten Tick).

Gastprobe `scripts/jit-probe.c` mit `scripts/test-jit-probe-guest.py` (Prüfbau `-p:ZehOSLinuxRun=true` mit seriellem Spiegel, Start im Desktop-Terminal). Je Lauf acht Fälle:
- `rx-flip`: RX abbilden, auf RW, `mov eax, imm32; ret` schreiben, auf RX, aufrufen.
- `repatch`: 10.000-mal neu patchen und aufrufen, ein Thread; gemessen wird die Zeit je `mprotect`-Paar.
- `cross-cpu`: zwei Threads, 10.000 Runden unter einem Mutex in vier Schritten. B schaltet auf RW und schreibt, A liest die Seite (damit hat A's CPU
  einen TLB-Eintrag mit NX), B schaltet auf RX, A ruft auf. Fehlte beim Wechsel RW → RX der Abschuss auf A's CPU, gäbe es einen unechten
  Ausführfehler (B5). `stale` zählt die Runden, in denen A auf derselben CPU las und aufrief und B auf einer anderen auf RX schaltete. Die Zeit je
  `mprotect`-Paar misst nur die beiden Aufrufe in B, während A's Thread die Tabelle auf einer anderen CPU geladen hat (A3). `sched_setaffinity` fehlt,
  die Threads laufen deshalb ungebunden; `getcpu` zeigt, wo.
- `wx-refused`.
- `nx-fault`: Sprung in eine RW-Seite im `fork`-Kind, ein Thread.
- `nx-flip` (A5): zehn `fork`-Kinder mit je zwei Threads. T führt die RX-Seite aus (Eintrag mit Ausführrecht auf T's CPU), der Hauptthread schaltet sie auf
  RW und schreibt, danach führt T erneut aus. Erwartet: `SIGSEGV` mit `si_code=SEGV_ACCERR` in T, das Kind stirbt, die Probe läuft weiter. `fremd` zählt
  Kinder, in denen T und `mprotect` auf verschiedenen CPUs liefen.
- `memfd-dual` (100 Runden) und `pkey`.

Geprüft am 3. Dezember 2026 auf MSI mit QEMU 10.0.13, Kernel aus `story/ladybird` `f6f2f531`, Probe aus `task/lb-n7-a1-probe` nach dem Review. Ein Gast je Konfiguration, darin die Läufe nacheinander. Protokolle der Läufe: `docs/belege/n7-a1/`.
Zeiten als Median über die Läufe (Minimum bis Maximum):

| Konfiguration | Läufe | `mprotect`-Paar mit zweitem Thread (`cross-cpu`) | Paar ein Thread (`repatch`) | `cross-cpu`: anderer CPU / `stale` je Lauf | `nx-flip`: bestanden / fremd | Fehler |
| --- | ---: | --- | --- | --- | --- | --- |
| KVM, eine vCPU | 10/10 | 4,20 µs (3,98 bis 7,15) | 4,41 µs (3,72 bis 5,28) | 0 / 0 | 100/100, 0 | 0 |
| KVM, vier vCPUs | 10/10 | 4,82 µs (4,57 bis 6,87) | 3,89 µs (3,08 bis 5,39) | 9.997 bis 9.999 / 9.996 bis 9.999 von 10.000 | 100/100, 96 | 0 |
| TCG, eine vCPU | 3/3 | 110,5 µs (89,3 bis 110,9) | 106,4 µs (80,2 bis 128,3) | 0 / 0 | 30/30, 0 | 0 |
| TCG, vier vCPUs | 3/3 | 107,0 µs (106,8 bis 109,1) | 77,7 µs (75,8 bis 89,5) | 9.993 bis 9.995 / 9.979 bis 9.985 von 10.000 | 30/30, 30 | 0 |

In allen 26 Läufen gab es keinen falschen Rückgabewert und keinen falsch gelesenen Wert. Kein unerwartetes `SIGSEGV` trat auf, auch nicht in den rund 100.000
`stale`-Runden unter KVM smp4. `nx-flip` endete in allen 260 Kindern mit `si_code=2` und Signal 11, auch in den 126, in denen die Ausführung mit
altem Recht auf einer anderen CPU lag. Weitere Ergebnisse: `mmap` und `mprotect` mit W+X `-ENOMEM`, `nx-fault` mit `si_code=2`, `pkey_alloc` `-ENOSYS`, jeder Lauf `exit 0`, keine `CPU EXCEPTION`.
Auf dem Linux-Host (MSI, Linux 6.12, 12 Threads, nicht im Gast, fünf Läufe, andere Arbeiten liefen mit) kostet ein Paar im Median 1,69 µs (1,67 bis 1,75) mit einem
Thread und 2,36 µs (2,23 bis 2,56) in `cross-cpu`; `cross-cpu` und `nx-flip` bestehen dort ebenfalls, `wx-refused` und `pkey` scheitern erwartungsgemäß
(Beleg: [`linux-host-ausgabe.txt`](belege/n7-a1/linux-host-ausgabe.txt)).

Grenzen:
- Ein ausgebliebener Abschuss führt nur dann zu einem Fehler, wenn die CPU den alten Eintrag noch im TLB hält. Dass sie ihn gecacht hat, kann die Probe
  nicht sehen. Belegt ist deshalb: In 10⁵ Gelegenheiten (KVM smp4) trat kein unechter Ausführfehler auf. Bewiesen ist nicht, dass jeder einzelne
  Wechsel abschießt.
- Mit vier vCPUs kostet das Paar unter KVM rund 1 µs mehr, wenn ein zweiter Thread die Tabelle auf einer anderen CPU geladen hat (4,82 statt 3,89 µs).
  Das ist der Takt aus A3 für eine Probe mit einer Seite. Wie oft der LibJS-JIT wechselt und was das je Lauf kostet, misst N7-A4.
- Nicht geprüft: VMware und echte Hardware.
