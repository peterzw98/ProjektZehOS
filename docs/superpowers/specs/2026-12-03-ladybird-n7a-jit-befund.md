# Ladybird N7-A0: JIT unter Linux

Grundlage ist [N7-A](../plans/2026-12-02-ladybird-n7a-jit.md). Die Quellstudie verwendet Ladybird `6fba5b78a1043fe93b3451204e04dcc0e3bd983a` aus dem glibc-L1-Baum. `git status` zeigt für `Libraries/LibJS` keine Abweichung vom Commit.

## Quellenbefund

`Libraries/LibJS/Rust/src/jit/executable_memory.rs` legt Code-Chunks mit mindestens 4 MiB anonym mit RX an. Ohne Schutzschlüssel wechselt der Schreibpfad die betroffenen Seiten vor dem Kopieren zu RW und danach zurück zu RX. Der gleiche Pfad übernimmt spätere Patches. `mprotect`-Paare sind deshalb an Schreibvorgänge gebunden. Die separat reservierte Tabelle in `entry_table.rs` umfasst 1.048.576 Slots in drei Arrays à acht Byte je Slot, also 24 MiB. Ihr `mmap` verlangt RW und `MAP_NORESERVE`.

In der pkey-Initialisierung prüft `.init_array` zuerst `/proc/self/task`. Erst eine vollständig lesbare Liste mit genau einem Eintrag führt zu `pkey_alloc`. Der Schlüssel aktiviert den alternativen Pfad nur bei erfolgreicher Allokation und erfolgreichem `pkey_mprotect` für den jeweiligen Chunk. `pkey_set` ändert danach die Schreibrechte des aufrufenden Threads. Für Linux x86-64 sind die drei Funktionen als externe C-Symbole deklariert. Der vorhandene N6-musl-Sysroot exportiert sie in `libc.so` nicht. Die Symbolauflösung ist damit ein eigener Prüfpunkt des JIT-Baus, unabhängig von der späteren Kernelantwort auf die Systemaufrufe.

`Libraries/LibJS/JIT/Rust/src/compile_pool.rs` startet Übersetzungsthreads bedarfsgerecht und wartet auf einer `Condvar`. Die Warteschleife verwendet `wait_timeout`. `compile_queue.rs` gibt nach einer Sekunde Leerlauf nicht mehr benötigten Speicher frei. `options.rs` berechnet ohne feste Vorgabe das Worker-Limit als verfügbare CPUs minus eins, begrenzt auf 1 bis 8. `LIBJS_JIT=sync` führt die Übersetzung synchron aus. Aus dem Limit folgt keine feste Worker-Zahl pro Probe.

Die beiden untersuchten Rust-Verzeichnisse enthalten für Linux keine direkten Aufrufe von `membarrier`, `madvise`, `rseq`, `sigaction` oder `sigaltstack`. Die Thread-Erzeugung und Zeitmessung laufen über die Rust-Standardbibliothek. Die transitiven Aufrufe von Rust, libc und Launcher gehören in den Systemaufrufvergleich.

| Aufruf oder Pfad | ZehOS heute | Prüfpunkt |
| --- | --- | --- |
| `mmap` RX, `mprotect` RW/RX, `munmap` | Anonyme Abbildung und Schutzwechsel vorhanden. W+X je Abbildung wird abgelehnt. | Codeabbildungen und Schutzwechsel im nativen Trace identifizieren. |
| `mmap` RW mit `MAP_NORESERVE` | `DoMmap` reicht die anonyme Reservierung an `MapAnonymousLocked` weiter. Das zusätzliche Flag wird dabei nicht ausgewertet. | 24-MiB-Eintragstabelle und tatsächliche Seitennutzung in einer Gastprobe trennen. |
| `/proc/self/task`, `pkey_alloc`, `pkey_mprotect` | Kein `/proc/<pid>/task`. Beide Schutzschlüssel-Aufrufe fallen auf `-ENOSYS` zurück. | A6 ist aus der Reihenfolge im Quelltext abgeleitet. Ein fehlender Verzeichniseintrag sperrt diesen Pfad bereits vor `pkey_alloc`. |
| `membarrier`, `rseq` | `-ENOSYS`. ZehOS dokumentiert den libc-Rückfall für `rseq`. | JIT-Bedarf gegen einen Kontrolllauf ohne JIT abgrenzen. |
| `madvise`, `clone`, `futex`, `clock_gettime`, `sigaltstack` | Syscall-Dispatcher vorhanden. Mehrere `madvise`-Hinweise sind wirkungslose Hinweise. | Varianten, Rückgaben und Thread-Zahl im Trace prüfen. |

## glibc-Bau und Messläufe

Der vorhandene L1-Baucache wurde von `ENABLE_JS_JIT=OFF` auf `ON` umgestellt. `cmake --build … --parallel 3 --target js` baute die Rust-Crate und linkte `js` netzlos. SHA-256 der ausführbaren Datei ist `397b2d15aa22fbc200d47845b3649b97485da30fc31786cc19e257d2e8a51f5d`.

Ausführung auf Debian 13 unter WSL2 (`6.18.58.1-microsoft-standard-WSL2`, x86-64, Intel Core Ultra 9 185H, 22 sichtbare CPUs, glibc 2.41). `strace` 6.13 und `libunwind8` 1.8.1 wurden aus prüfsummenverifizierten Debian-Paketen in den Arbeitsordner entpackt. Es wurde kein Systempaket installiert. Pro Modus und Probe lief ein neuer `js`-Prozess. Der Trace verfolgte alle Threads.

```sh
LIBJS_JIT=on strace -f -ttt -T \
  -e trace=%memory,%process,%signal,pkey_alloc,pkey_mprotect,membarrier,rseq,openat,getdents64,prctl,sched_getaffinity,clock_gettime,futex \
  -o glibc-on-sort.trace ./js sort.js
```

`sort.js` erzeugt 10.000 Werte aus MINSTD mit Startwert `12345` und prüft nach numerischer Sortierung jedes benachbarte Paar. Erwartet wurden Minimum `386084`, Wert an Index `5000` gleich `1083685531` und Maximum `2147271030`. `jit-loop.js` summiert in 1.000 Aufrufen einer Funktion jeweils 20.000 aufeinanderfolgende Werte. Die Gesamtsumme von `0` bis `19999999` ist `199999990000000`. Alle sechs Prozesse lieferten die geprüften Ergebnisse und Exit 0.

| Probe | Modus | Gesamtlauf ms | `mprotect` gesamt | `mprotect` im Code-Chunk RW + RX | `mprotect` gesamt/s | im Code-Chunk/s | JIT-Worker |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Sortieren | `on` | 82 | 49 | 6 + 6 | 598 | 146 | 2 |
| Schleife | `on` | 126 | 45 | 5 + 5 | 357 | 79 | 1 |
| Sortieren | `sync` | 56 | 43 | 6 + 6 | 769 | 215 | 0 |
| Schleife | `sync` | 117 | 41 | 5 + 5 | 351 | 86 | 0 |
| Sortieren | `off` | 56 | 31 | 0 + 0 | 552 | 0 | 0 |
| Schleife | `off` | 134 | 31 | 0 + 0 | 232 | 0 | 0 |

Die Rate bezieht sich auf den Gesamtlauf einschließlich Start und Trace-Aufwand. Die Zählung verbindet unterbrochene Syscall-Zeilen mit ihren Fortsetzungen. Ein Schutzwechsel gehört nur dann zum Code-Chunk, wenn sein gesamter Adressbereich darin liegt. Jeder JIT-Lauf legte einen 4-MiB-Code-Chunk und eine 24-MiB-RW-Tabelle an. Die Wechsel für die Schleife betrafen jeweils 4 KiB. Beim Sortieren waren es zehn Wechsel über 4 KiB und zwei über 8 KiB. Die Worker-Zahl stammt aus `prctl(PR_SET_NAME, "LibJS JIT")`.

| Aufruf | Anzahl über alle sechs Läufe | ZehOS heute | Lücke im gemessenen Pfad |
| --- | ---: | --- | --- |
| `mmap` | 660 | Vorhanden | Gastprobe für RX-Chunk und RW-Tabelle offen. |
| `mprotect` | 240, davon 44 im Code-Chunk | Vorhanden | Gastprobe für Schutzwechsel und Ausführung offen. |
| `munmap` | 23 | Vorhanden | Keine im Trace. |
| `clone3` | 3, nur `on` | Vorhanden | Gastprobe für Worker offen. |
| `futex` | 22 | Vorhanden | Gastprobe für Worker offen. |
| `rt_sigaction` | 2, nur `on` | Vorhanden | Host-Thread-Start. |
| `rseq` | 9, davon je 1 auch bei `off` | libc erhält `-ENOSYS` | Registrierung von glibc beim Start des Prozesses oder Threads. |
| `pkey_alloc` | 6, jeweils `-ENOSPC` | `-ENOSYS` | Alle gemessenen Läufe nutzten den Rückfall. |
| `pkey_mprotect`, `membarrier`, `madvise`, `sigaltstack` | Je 0 | Siehe Quellenbefund | Kein Bedarf in diesen Läufen beobachtet. |

Die Ausgabe des synchronen Sortierlaufs enthält nach der 24-MiB-Tabelle unter anderem:

```text
mmap(NULL, 4194304, PROT_READ|PROT_EXEC, MAP_PRIVATE|MAP_ANONYMOUS, -1, 0) = …
mprotect(…, 4096, PROT_READ|PROT_WRITE) = 0
mprotect(…, 4096, PROT_READ|PROT_EXEC) = 0
```

Für A6 wurden in zwei weiteren glibc-Sortierläufen die erwarteten ZehOS-Rückgaben im Testprozess einzeln simuliert. Ein `ENOENT` beim Öffnen von `/proc/self/task` übersprang `pkey_alloc` vollständig. Bei lesbarem `/proc/self/task` und simuliertem `-ENOSYS` von `pkey_alloc` wurde ebenfalls kein `pkey_mprotect` aufgerufen. Beide Läufe verwendeten den 4-MiB-RX-Chunk mit RW/RX-Wechseln und lieferten das erwartete Ergebnis. Das bestätigt die beiden unabhängigen Rückfallbedingungen aus der Quellstudie.

## musl-Bau

Der vorhandene N6-Paketbaum und der gepinnte L1-Baum enthalten in beiden untersuchten JIT-Quellverzeichnissen dieselben Dateien. Der vorhandene Alpine-/musl-Buildcache wurde mit unverändertem N6-Patchsatz auf `ENABLE_JS_JIT=ON` umgestellt. Die Rust-Crate für `x86_64-unknown-linux-musl` baute. Das Linken von `js` mit GCC 15.2 und dem N6-Sysroot scheiterte mit Exit 1:

```text
undefined reference to `pkey_alloc'
undefined reference to `pkey_set'
undefined reference to `pkey_mprotect'
```

Die drei Funktionen liegen im Linux-x86-64-Pfad, der bisher auch für musl kompiliert wird. Das vorhandene musl 1.2.6 exportiert diese C-Symbole nicht. Die Kernel-Rückgabe `-ENOSYS` kann erst eintreten, wenn ein funktionsfähiges Binary existiert. Für musl liegt daher aus A0 kein JIT-fähiges `js` und keine Laufzeitmessung vor. Es wurden keine neuen Upstream-Patches angewandt.

## Ergebnis für das Tor A0-Z

- **A1, glibc:** Für beide Proben genügt auf diesem Host der Pfad mit RX-Abbildung und RW/RX-Wechseln. Die Trace-Matrix zeigt keine zusätzlichen JIT-Speicheraufrufe, die eine Änderung der W^X-Regel erfordern. Die drei `clone3`-Aufrufe und zusätzlichen `rseq`-Registrierungen gehören zum Start der Übersetzungsthreads. Die Aussage gilt für die gemessenen Proben und lässt die musl-Laufzeit und die SMP-Gastprobe offen.
- **A6:** Die Quellstudie und die beiden simulierten Rückgaben belegen den Rückfall. Das Fehlen von `/proc/self/task` und `-ENOSYS` bei `pkey_alloc` schalten die pkey-Variante jeweils unabhängig voneinander ab.
- **A2, musl:** Der unveränderte Bau liefert einen Linkerblocker, bevor eine ZehOS-Lücke gemessen werden kann. Der Folgeschritt braucht eine mit musl überprüfte Build-Entscheidung für den optionalen pkey-Pfad. Danach können die beiden Proben unter musl wiederholt werden. Die N7-A1-Gastprobe für Schutzwechsel und Ausführung bleibt offen.

Der Lead hat für A0-Z entschieden, den `mprotect`-Pfad beizubehalten und N7-A2 auszulassen. In N7-A3 soll der Build den optionalen Schutzschlüsselpfad auf GNU-libc begrenzen. Die Messdaten, Fixtures und Baulogs wurden vor dem Entfernen der temporären glibc- und musl-Bauordner gesichert.
