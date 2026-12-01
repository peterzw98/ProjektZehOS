# tlb-shootdown-stats

- **Commit:** `cosmos-patch/tlb-shootdown-stats` (Basis `story/ladybird-cosmos` 96bb4af49); Auftrag Tor N4-Z (Lead Ladybird, 1.12.), ZehOS-Seite `task/lb-n4z-probe`
- **Dateien:** `src/Cosmos.Kernel.Core/Memory/UserPageTable.cs`, `src/Cosmos.Kernel.Core/Scheduler/SchedulerThread.cs` (`_switchOuts`), `src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs` (Zählen beim Wegschalten), `src/Cosmos.Kernel.Core/PublicAPI.Unshipped.txt`
- **Grund:** Unter N4-S2 dauerten einzelne Abschüsse 1,7 und 4,1 ms statt weniger µs (`tlb_mprotect`, KVM smp4). Aus `Shootdowns` und `LongestShootdownMicroseconds` (seit Boot) ließ sich nicht trennen, ob eine Ziel-CPU spät antwortete (Interrupts lange maskiert, vCPU vom Host entzogen) oder der wartende Thread selbst nicht lief.
  - `SchedulerThread._switchOuts`: zählt, wie oft eine CPU vom Thread wegschaltet (beide Wechselpfade in `SchedulerManager`, unter der Warteschlangensperre der CPU, auf der er läuft; ein Schreiber zur Zeit).
  - `Shootdown` liest den wartenden Thread mit maskierten Interrupts, zählt die erneuten Sendungen (Runden nach `ShootdownResendMs`) und die Wegschaltungen des Wartenden während des Wartens.
  - Neu: `ShootdownResends`, `ShootdownWaitSwitches` (Summen), `LongestShootdownResends`, `LongestShootdownWaitSwitches` (zum längsten Warten), `ResetLongestShootdown()` (neues Maximum, etwa je Programm). Die drei Werte zum längsten Warten sind kein atomarer Satz; ein gleichzeitiger Abschuss kann sie mischen (Diagnose, keine Steuerung).
  - Keine Sperre, keine Allokation, kein Protokoll im Pfad; im Handler `0xF2` nichts geändert.
- **Entfernter ZehOS-Umweg:** keiner.
- **Grenzen:** Eine vom Host entzogene vCPU des Wartenden zählt nicht als Wegschaltung (der Gast merkt sie nicht); lange Wartezeit ohne Wegschaltung und ohne erneutes Senden heißt also: Ziel-CPU spät oder eigene vCPU entzogen.
- **Prüfung (1.12., MSI, QEMU 10.0.13 KVM, n4smp smp4, Host ohne andere Gäste):** Paket `3.0.97-zehos.0.gcc45931` rc=0; nativer ZehOS-Bau `task/lb-n4z-probe` @e1f79b2d4 0 Warnungen/0 Fehler.
  - Probe (dieser Commit cc45931da, ZehOS e1f79b2d4) 5/5 PASS. Je Programm über 5 Läufe: `tlb_mprotect` 600 Abschüsse/Lauf, längster 6–25 µs; `tlb_munmap` 600/Lauf, längster 2–26 µs; `futex_stress` 0–1/Lauf, längster ≤ 2 µs; `kill_spinner`, `sig_spin`, `smp_two_cpus` 0. `ShootdownResends`, `ShootdownWaitSwitches` und die Werte zum längsten Warten überall 0.
  - Gegenprobe (Diagnose-Branch `diag/lb-n4z-gegenprobe-cosmos` @81bb897db, Abschuss übersprungen; nie mergen) 3/3 rot (`tlb_mprotect reads_differ=300`, `tlb_munmap mark_seen` 5,6e7–5,0e8, ein Lauf Zeitlimit), Gegenstück ohne Skip 3/3 grün.
  - `UserPaging` bare und smp4 @cc45931da: 44/50, 0 Fail, 6 Skip. ZehOS-Hosttests 2391/2391.
  - Nicht geprüft: TCG, VMware, echte Hardware.
