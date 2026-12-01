# N5-J Teil 2: Pruefstellen je Aufruf (Fundstellen in docs/LINUX_ABI.md @957fc32e1)

Zeilen aus Tabellen, die EFAULT, Zeiger, Laenge/Länge, EINVAL-Grenzen, Ueberlauf oder Pruefreihenfolge nennen. Nur gelesen.

| Zeile | Aufruf(e) | Pruefstellen (Stichworte) |
| --- | --- | --- |
| 20 | 0 `read` | -EFAULT |
| 22 | 1 `write` | -EFAULT, Laenge, Laengenkappung |
| 23 | 20 `writev` | Laengenkappung |
| 26 | 9 `mmap` | Laenge, Adresse>2^47 |
| 27 | 11, 10 `munmap`, `mprotect` | Laenge, Adresse>2^47 |
| 38 | 13, 14 `rt_sigaction`, `rt_sigprocmask` | sigsetsize |
| 39 | 127 `rt_sigpending` | -EFAULT, Zeiger, Maske, sigsetsize |
| 44 | 202 `futex` | -EFAULT |
| 65 | 0, 19 `read`, `readv` | -EFAULT, Laenge, Laengenkappung |
| 67 | 18 `pwrite64` | Laenge |
| 69 | 77 `ftruncate` | Laenge |
| 75 | 79 `getcwd` | Laenge, Puffer zu klein |
| 259 | 25 `mremap` | -EFAULT |
| 260 | 302, 97, 160 `prlimit64`, `getrlimit`, `setrlimit` | -EFAULT |
| 261 | 204 `sched_getaffinity` | Laenge, Maske |
| 262 | 157 `prctl` | Zeiger |
| 312 | 62 `kill` | Maske |
| 364 | 22, 293 `pipe`, `pipe2` | -EFAULT |
| 389 | 61 `wait4` | -EFAULT |
| 411 | 49 `bind` | Laenge |
| 413 | 42 `connect` | Laenge |
| 414 | 43, 288 `accept`, `accept4` | Laenge |
| 415 | 51, 52 `getsockname`, `getpeername` | Laenge |
| 416 | 53 `socketpair` | -EFAULT |
| 417 | 46, 44 `sendmsg`, `sendto` | Datagrammgroesse |
| 418 | 47, 45 `recvmsg`, `recvfrom` | Laenge |
| 446 | 42 `connect` | Laenge |
| 447 | 43, 288 `accept`, `accept4` | Laenge |
| 448 | 51, 52 `getsockname`, `getpeername` | Laenge |
| 449 | 44, 46 `sendto`, `sendmsg` | Laenge, Datagrammgroesse |
| 476 | 319 `memfd_create` | Laenge |
| 479 | 9 `mmap` | Laenge, Offset-Ueberlauf |
| 537 | 271 `ppoll` | -EFAULT, Ueberlauf, Pruefreihenfolge, Maske, unlesbar, sigsetsize |
| 538 | 157 `prctl` | -EFAULT |
| 559 | 0, 1 `read`, `write` auf eventfd | Ueberlauf |
| 563 | 254 `inotify_add_watch` | Pruefreihenfolge, Maske |
| 581 | 233 `epoll_ctl` | -EFAULT, Pruefreihenfolge, unlesbar |
| 582 | 232, 281, 441 `epoll_wait`, `epoll_pwait`, `epoll_pwait2` | -EFAULT |
| 605 | 286 `timerfd_settime` | -EFAULT, Pruefreihenfolge, unlesbar |
| 625 | 56 `clone` ohne `CLONE_VM` | Maske |
| 796 | 9 `mmap` `MAP_SHARED` einer regulären Datei | Laenge, Offset-Ueberlauf |
