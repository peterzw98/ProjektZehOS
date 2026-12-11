# sysret-ss-rpl

- **Commit:** Entwurf, kein PR, nicht gebaut (wartet auf Freigabe eines Projektbenutzers)
- **Dateien:** `src/Cosmos.Kernel.Core.X64/Cpu/UserModeX64.cs` (`SetUpCurrentCpu`)
- **Grund:** `STAR[63:48]` war 0x38 ohne RPL. Intel setzt bei `sysretq` RPL 3 in CS und SS selbst (SDM: `SS.Selector := (IA32_STAR[63:48]+8) OR 3`), AMD bei SS nicht. Auf einem Ryzen 7 9800X3D lief das Programm nach dem ersten `sysretq` deshalb mit SS = 0x40, und der nächste Interrupt oder Fehler aus Ring 3 scheiterte in `UserMode.Prepare` an SS = 0x43 (`InvalidReturn`): Jedes Linux-Programm endete unter KVM nach wenigen Millisekunden. Linux schreibt die Basis ebenfalls mit RPL 3 (`__USER32_CS`). Auf Intel ändert sich nichts.
- **Grenzen:** x64.
- **Entfernter ZehOS-Umweg:** keiner (die Diagnose `experiment/amd-iretq-1173` in ZehOS wird nie gemergt)
- **Prüfung:** offen. Direkt gemessen (`mov %ss` nach `getpid`, Gast): KVM auf AMD 0x40, mit Rückweg per `iretq` 0x43; TCG beide Male 0x43. Ursache zusätzlich belegt mit der Diagnose (Rückweg per `iretq`): LinuxAbi `s1` und `v10`, KVM auf AMD, smp 1, 2, 4: ohne 0/6, mit 6/6. Nach dem Bau zu prüfen: dieselben Läufe ohne Diagnose auf AMD, `test-linux-all` auf Intel, Testkern `UserMode`.
