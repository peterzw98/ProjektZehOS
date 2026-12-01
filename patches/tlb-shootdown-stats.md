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
- **Prüfung:** offen (nativer Bau, `UserPaging` bare/smp4, ZehOS `task/lb-n4z-probe` Satz n4smp KVM smp4).
