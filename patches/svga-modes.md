# svga-modes

- **Commit:** Squash des PRs (Hash beim Merge); Basis `cosmos` 5a558eedd
- **Dateien:** `src/Cosmos.Kernel.Drivers/Pci/Display/VmwareSvga/VmwareSvgaState.cs` (Modusliste `s_modes`)
- **Grund:** Die Liste des VMware-SVGA-Treibers kannte 2560x1440 und 3840x2160 nicht, obwohl beides gängige Hostauflösungen sind; ZehOS (#1160) konnte sie daher weder wählen noch als Standard nehmen. Zwei Einträge, 32 Bit, nach Fläche einsortiert. Ob der VRAM reicht, prüft `SetMode` wie bisher.
- **Grenzen:** Nur die Liste; keine Auswahl nach EDID oder Host (Policy bleibt in ZehOS).
- **Entfernter ZehOS-Umweg:** keiner.
- **Prüfung:** siehe PR (Gastlauf mit dem ZehOS-Branch `feature/anzeige-erkennung-1160`).
