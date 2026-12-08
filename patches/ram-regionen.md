# ram-regionen

- **Commit:** Hash nach dem Merge nachtragen; Basis `cosmos` 847549758
- **Dateien:** `src/Cosmos.Kernel.Core/Memory/PageAllocator.cs`, `Memory/PageType.cs` (`Hole`), `Memory/GarbageCollector/GarbageCollector.Info.cs`, `Runtime/DebugLiveMemorySnapshot.cs`, `src/Cosmos.Kernel.HAL/DriverKit/DeviceBinding.cs` (`TryAllocateDma`), `src/Cosmos.Kernel.Drivers/Pci/Storage/Ahci/AhciDriver.cs`, `Pci/Audio/HdAudio/HdAudioDriver.cs`, `HdAudioRegisters.cs`, `docs/articles/user/drivers.md` und `driver-concepts/dma.md` mit den Übersetzungen `docs/fr`, `docs/zh`, `tests/Kernels/Cosmos.Kernel.Tests.Memory/Kernel.cs`
- **Grund:** ZehOS #995. Der Seitenallokator verwaltete nur den größten zusammenhängenden Block der Speicherkarte. QEMU q35 teilt mit 4096 und 6144 MiB (mit 2560 noch nicht) den RAM in einen Block unter und einen ab 4 GiB; von 6144 MiB blieben 4095 nutzbar, von 4096 nur 2047.
- **Lösung:**
  1. Eine RAT über die ganze Spanne, statt eines Allokators je Block. Jede Adressrechnung (`RamStart` + Index, Adresstests des GC, `GetAllocation`) bleibt damit gleich. Was kein nutzbarer Block ist, trägt `PageType.Hole`: Es ist nie `Empty`, also findet keine Suche es, und kein Lauf reicht darüber. Aufgenommen werden der größte Block und jeder weitere nutzbare ab 16 MiB, der keinen anderen Eintrag der Speicherkarte überlappt (Kernel, Module, ACPI, Framebuffer). Ein weit entfernter Block bleibt draußen, wenn die RAT für die Lücke mehr als die Hälfte seines Gewinns kostet oder mehr als 1/16 des größten Blocks braucht. Die RAT liegt weiter am Ende des größten Blocks.
  2. Zwei Zonen, getrennt bei 4 GiB, mit je eigenen Suchständen und eigener Zahl freier Seiten. Gewöhnliche Anforderungen nehmen zuerst die obere Zone, damit die untere für Geräte mit 32-Bit-DMA frei bleibt. `FailedRun` merkt sich die kürzeste erfolglose Lauflänge, damit eine volle Zone nicht bei jeder Anforderung neu durchsucht wird.
  3. `aBelow4GiB` in `AllocPages`/`AllocBlock`; `TryAllocateDma` mit `Addressable32Bit` fordert damit wirklich unteren Speicher an, statt einen zu hohen Puffer zurückzugeben. EHCI, OHCI, xHCI (ohne AC64) und die AHCI-Puffer nutzen diesen Weg schon. AHCI nimmt ihn jetzt auch für den Befehlsbereich, HD Audio für Controller ohne 64OK. e1000e, NVMe und virtio übergeben 64-Bit-Adressen und bleiben unverändert.
  4. `TotalPageCount`, `FreePageCount` und `RamSize` zählen ohne Löcher; Anzeige, GC-Angaben und `user-frame-reserve` stimmen ohne weitere Änderung.
- **Grenzen:** Nur x64; ARM64 verwaltet weiter den größten Block, weil dessen Identitätsabbildung nicht jeden Block deckt. Blöcke unter 16 MiB und „Bootloader Reclaimable“ bleiben ungenutzt. Die untere Zone ist nicht reserviert: Ist die obere voll, nehmen gewöhnliche Anforderungen auch sie, danach kann 32-Bit-DMA scheitern. Die größte zusammenhängende Anforderung bleibt auf einen Block und eine Zone begrenzt.
- **Entfernter ZehOS-Umweg:** keiner
- **Prüfung:** QEMU q35 mit KVM, nutzbarer Heap in ZehOS (MiB, 1/4 CPUs):

  | RAM | BIOS vorher | BIOS nachher | UEFI vorher (4 CPUs) | UEFI nachher (4 CPUs) |
  | --- | --- | --- | --- | --- |
  | 512 | 476/473 | 476/473 | 358 | 421 |
  | 2560 | 2524/2521 | 2523/2520 | – | – |
  | 4096 | 2047/2047 | 4059/4056 | 2047 | 4004 |
  | 6144 | 4095/4095 | 6106/6103 | 4095 | 6052 |

  Die Memory-Suite (82/82 mit 512, 2560, 4096 und 6144 MiB) belegt allen Speicher bis auf 16 MiB in Läufen von 1, 16 und 257 Seiten, beschreibt jedes Wort, liest erst danach alles zurück und prüft jeden Lauf gegen die Speicherkarte (6144 MiB: 2019 MiB unter und 4086 ab 4 GiB). Der ZehOS-Desktopablauf (Anmelden, Abmelden, Ausschalten) lief mit allen vier Größen und 1 und 4 CPUs (KVM), mit 6144 MiB auch unter TCG. Hosttests `Cosmos.Kernel.Tests.System`: 472 bestanden, 2 übersprungen. Mit 512 MiB sind GarbageCollector, UserPaging, UserMode, Smp, Threading, Storage, Drivers und Audio ohne Fehler.

  Mit 6144 MiB scheitern drei Tests, die einen kleinen Gast voraussetzen, auf der Basis genauso: `GC_OutOfMemory_HeapExhaustedThrows` (1 GiB darf nicht passen), `Thread_MaxStackSize_Unallocatable_StartThrows` (2 GiB) und `Mmio_HighBar_RemappedOnDemand` (legt eine BAR bei 4 GiB + 256 MiB in den RAM, auch mit 4096 MiB). Die GC-Suite braucht dort mehr als die 10 s Stillstandsgrenze des TestRunners. USB-Sticks an EHCI und OHCI gingen auf der Basis mit 4096 und 6144 MiB nicht (`Manager_ExactlyOneDevice`), mit dem Patch gehen sie. `UsbHotPlug_UnplugDetachesMount` schlug in einem von vier Läufen mit 4096 oder 6144 MiB einmal fehl: `UnregisterDevice` nimmt das Gerät vor `DetachMounts` aus der Liste, der Test fragt dazwischen ab (aus dem Code gelesen, nicht reproduziert).

  Nicht geprüft: VMware, echte Hardware, ARM64, Ladybird unter Last oberhalb der alten Grenze.
