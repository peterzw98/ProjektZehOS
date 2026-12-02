# Ladybird N4: Threads, Prozesse, IPC, Netz (Umriss)

> Umriss. Geschnitten nach Tor N2-Z. Grundlage: [Entwurf, Abschnitte 4 bis 6](../specs/2026-11-24-native-pakete-design.md#6-systemaufrufe); Bedarf: [L2-C](../specs/2026-11-19-ladybird-l2-prozesse.md), [L2-D](../specs/2026-11-19-ladybird-l2-threads.md), Aufrufliste N1-C.

**Ziel:** Satz S3. Ersetzt 12.7, 12.8 und 12.9 für native Pakete (#418, #419, #420).

| Bahn | Inhalt |
| --- | --- |
| Threads | `clone`/`clone3`, `futex`, TLS, Threadende; danach mehrere CPUs je Prozess mit TLB-Abgleich per IPI ([Entwurf N4-SMP](../specs/2026-11-28-ladybird-n4-smp-entwurf.md)) |
| Ereignisse | `poll`, `epoll`, `eventfd`, `timerfd` auf einer gemeinsamen Wartemechanik |
| Prozesse | `fork` (Kopie beim Schreiben), `vfork`, `execve`, `wait4`, Signale |
| IPC | `AF_UNIX`, `SCM_RIGHTS`, Versiegelung, geteilte Abbildungen |
| Netz | `AF_INET` auf dem vorhandenen TCP/UDP-Stack, DNS über musl |

Threads und Ereignisse zuerst, danach Prozesse und IPC nebeneinander; Netz nach Ereignissen. **Abnahme:** Tor N4-Z. **Risiko:** Deskriptor-Lebensdauer über Prozesse (Zyklen durch übergebene Sockets), verlorene Weckrufe bei `futex`, Threadgrenze 256 in Cosmos.

## Stand 28. November 2026

| Paket | Stand auf den Story-Zweigen |
| --- | --- |
| S0 · Monitor | Cosmos-Teststand `a8d2d3897`. Bei 4 CPUs auf KVM und TCG je 221 bestanden, 11 übersprungen, 0 Fehler. |
| S1 · TLB | Cosmos `472d2c50f` mit TLB-Abschuss, erstmals in ZehOS über S2 gepinnt. |
| S2 · CPU-Bindung | ZehOS `d5526ec8` bündelt TLB-Invalidierungen für zusammenhängende Bereiche. `zehos.linuxsmp=1` hebt die Bindung eines Linux-Laufs auf eine CPU auf. Voreinstellung bleibt `0`. |
| S3 · Ring-3-Abbruch | `4a43cde4`, Cosmos `57b69576e`. Kick ermöglicht den zügigen Abbruch rechnender Ring-3-Threads bei fatalen Signalen. |
| S4 · Futex | `7c10a8dd` teilt Futex-Wartende nach Schlüsseln ein und weckt einzeln. Auf Arbeitsstand `8119a79a` unter KVM 30/30 ohne Opt-in und 16/16 auf 4 CPUs mit Opt-in. |
| S5 · Gastproben | `2f495337` erweitert die Standardsätze um `futex_stress` und `n4smp` und ergänzt den SMP-Testschalter. Eine vollständige Abnahme auf dem zusammengeführten Stand steht aus. |
| Signalzustellung am IRQ-Rückweg | `a75cfb8a`, Cosmos-Pin `0fb91b8df`. Signale mit Handler erreichen auch rechnende Ring-3-Threads. Auf Arbeitsstand `4b595fc0` mit diesem Pin KVM 30/30 ohne Opt-in, 15/15 auf 4 CPUs mit Opt-in sowie die gezielte `n4smp`-Probe 5/5. |

Stand 28. November: N4-Z offen, es fehlten die vollständige Gastmatrix und die gemeinsamen Nachweise für Deskriptorübergabe, geteilten Speicher und Fehlerisolation. Die Einzelproben belegen die angegebenen Stände. [N4-SMP-Entwurf](../specs/2026-11-28-ladybird-n4-smp-entwurf.md) · [IRQ-Signalentwurf](../specs/2026-11-28-ladybird-n4-irq-signal-entwurf.md)

## Tor N4-Z (1. Dezember 2026)

Alle Belege auf MSI (i5-10500H), QEMU 10.0.13 mit KVM; ein Gast zur Zeit.

| Nachweis | Stand | Ergebnis |
| --- | --- | --- |
| Zeitmessung Ladybird (engineer, #first 17:19) | `story/ladybird` `32b9cbc4c`, ein ISO, A = `zehos.linuxsmp=0`, B = `1`, je 5 Runden im Wechsel, smp4, 2 GiB, ruhiger Host | 20/20 rc=0, Bild je Seite identisch. Gastlauf-Mittel static A 77,2 s / B 77,0 s, js A 79,2 s / B 78,8 s, Streuung 1 s: kein messbarer Unterschied (30 s feste Screenshot-Verzögerung enthalten). |
| Gegenprobe TLB-Abschuss (senior2, #first 17:27) | Diagnose-Cosmos ohne Abschuss (`diag/lb-n4z-gegenprobe-cosmos`, nie mergen), Satz `n4smp`, smp4 | 3/3 rot (`tlb_mprotect reads_differ=300`, `tlb_munmap mark_seen` 5,6e7–5,0e8, ein Lauf Zeitlimit); Gegenstück mit Abschuss 3/3 grün. |
| Probe Abschusszähler (senior2, #first 17:27) | Cosmos [`patches/tlb-shootdown-stats.md`](https://github.com/peterzw98/ProjektZehOS/blob/cosmos-patch/tlb-shootdown-stats/patches/tlb-shootdown-stats.md) `cc45931da`, ZehOS `task/lb-n4z-probe` `e1f79b2d4` (Werkzeug, nicht gemergt) | 5/5 PASS. `tlb_mprotect`/`tlb_munmap` je 600 Abschüsse pro Lauf, längster 2–26 µs; erneute Sendungen und Wegschaltungen des Wartenden 0. Die 1,7 und 4,1 ms aus N4-S2 traten nicht mehr auf. |
| Vorgabe umgestellt | `task/lb-n4z-linuxsmp` `69d3365d3`, Pin `2ecd10951` | `test-linux-all.py` (neue Vorgabe) 32/32 bei kvm:1 und kvm:4; `--linuxsmp 0` 16/16 bei kvm:4. Darin `s3` mit `unix_fdpass` (`SCM_RIGHTS`), `memfd_seal` (geteilter Speicher, Versiegelung) und `sigsegv_status` (signal 11) in allen drei Spalten grün. `n4smp` ohne erzwungenen Testschalter: mit Vorgabe `two-cpus ok` (PASS), mit `-p:ZehOSLinuxRunSmp=false` `one-cpu` (gegen die Erwartung rot, wie beabsichtigt). |
| Fehlerisolation | Testbau `-p:ZehOSLinuxRun=true` desselben Kopfes, `test-linux-faults.py`, smp4 | 23/23 Prüfungen in zwei Runden ( Nullzeiger, `ud2`, Division durch 0, `kill(SIGSEGV)`, SIGSEGV im Thread; Folgestart und Terminal bedienbar). |
| Ladybird-Abnahme | derselbe Testbau, Standardbündel, 2 GiB, je 1 und 4 CPUs | static, css, js, img **8/8** im ersten Versuch, Gastlauf 76–79 s, Pixelanteile (14,25 / 98,45 / 3,52 / 27,17 % nicht weiß) bei 1 und 4 CPUs gleich. |

**N4-Z ist erfüllt.** Seit `task/lb-n4z-linuxsmp` ist `zehos.linuxsmp=1` die Vorgabe; `zehos.linuxsmp=0` bindet einen Linux-Lauf wie vorher an eine CPU.
**TCG (nachgetragen, 1. Dezember, MSI, Kopf `ef8bd4153`):** `test-linux-all` mit `tcg:1` und `tcg:4` 32/32 bestanden in 636 s; Ladybird `static` mit 1 CPU 1/1 (Screenshot 798x4087, 145 s). Nicht geprüft: VMware, echte Hardware.
