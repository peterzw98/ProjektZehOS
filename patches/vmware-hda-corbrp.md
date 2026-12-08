# vmware-hda-corbrp

- **Commit:** Squash-Commit nach Merge nachtragen. Basis `cosmos` `3c3ebacc1`.
- **Dateien:** `src/Cosmos.Kernel.Drivers/Pci/Audio/HdAudio/HdAudioDriver.cs`, `HdAudioCodec.cs`, `HdAudioState.cs`.
- **Grund:** VMware HDA (`15ad:1977`) verwirft den üblichen zweistufigen CORBRP-Handshake. Für diese PCI-Funktion genügt das Rücklesen des gelöschten Resetbits und eines Lesezeigers auf null nach dem Reset-Schreibzugriff. Vor dem Controller-Reset müssen die beiden Command-DMA-Engines stehen. Der CORB-Schreibzeiger wird vor dem Lesezeiger auf null gesetzt.
- **Stumme Wiedergabe:** Ohne Interruptleitung quittiert der Treiber den Pufferabschluss beim Abfragen der Position; VMware hielt die Position sonst nach der ersten Periode an. Liegt zwischen Wandler und Pin ein Mischer, werden sein passender Eingang und sein Ausgang geöffnet.
- **Entfernter ZehOS-Umweg:** keiner.
- **Prüfung:** Auf der Basis-ISO bricht VMware Player 17.5.2 beim CORBRP-Reset ab. Mit der Korrektur ist der 440-Hz-Testton in der Windows-Loopback-Aufnahme neben einem Referenzton messbar; QEMU/KVM-Gegenprobe im PR.
