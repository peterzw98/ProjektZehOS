# vmware-hda-corbrp

- **Commit:** Squash-Commit `e0f90673d` (PR #1093); Basis `cosmos` 3c3ebacc1
- **Dateien:** `src/Cosmos.Kernel.Drivers/Pci/Audio/HdAudio/HdAudioDriver.cs`, `HdAudioCodec.cs`, `HdAudioState.cs`.
- **Grund:** VMware HDA (`15ad:1977`) verwirft den üblichen zweistufigen CORBRP-Handshake. Für diese PCI-Funktion genügt das Rücklesen des gelöschten Resetbits und eines Lesezeigers auf null nach dem Reset-Schreibzugriff. Vor dem Controller-Reset müssen die beiden Command-DMA-Engines stehen. Der CORB-Schreibzeiger wird vor dem Lesezeiger auf null gesetzt.
- **Stumme Wiedergabe:** Ohne Interruptleitung quittiert der Treiber den Pufferabschluss beim Abfragen der Position; VMware hielt die Position sonst nach der ersten Periode an. Liegt zwischen Wandler und Pin ein Mischer, werden sein passender Eingang und sein Ausgang geöffnet.
- **Entfernter ZehOS-Umweg:** keiner.
- **Prüfung:** Auf der Basis-ISO bricht VMware Player 17.5.2 beim CORBRP-Reset ab. Mit der Korrektur ist der 440-Hz-Testton in der Windows-Loopback-Aufnahme neben einem Referenzton messbar; QEMU/KVM-Gegenprobe im PR.
- **Nachtrag** (ZehOS-Pin `3.0.97-zehos.6-smp.24` (ZehOS-Branch `task/cosmos-smp24`, 9. Dezember 2026, alle vier Patches zusammen)): VMware Workstation 26.0.1 unter Linux mit 2 und 4 vCPUs, je ein Lauf: „Mischer laeuft“, nach `audio volume 100` und `audio test` 440,0 Hz als stärkste Frequenz in der Aufnahme vom Strom der VM (Spitze 8000), kein „neu gestartet“ bis 35 s danach, `shutdown` beendet die VM. QEMU/KVM: `test-audio-desktop-guest.py` mit 4 CPUs (stumm 0, Lautstärke 30 Spitze 1704, 80 Spitze 4543). Nicht geprüft: längere Wiedergabe, `dsptone`, zwei Ströme unter VMware, VMware unter Windows.
