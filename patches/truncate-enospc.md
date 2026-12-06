# truncate-enospc

- **Commit:** Merge-Commit `ccc5707b8` (PR #911); Basis `cosmos` f0ed53e2
- **Dateien:** `src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs`
- **Grund:** `Truncate` (`ftruncate`, Aufweiten einer Datei) meldete ein gescheitertes `SetSize` immer als `PalError.EIO` (über 4 GiB `EFBIG`), auch wenn die FAT-Platte voll war. `PWrite` unterscheidet dagegen schon `EFBIG`/`ENOSPC`. Jetzt meldet `Truncate` beim Vergrößern (neue Länge größer als die aktuelle Größe laut `GetAttr`) `ENOSPC`; beim Verkleinern oder bei unlesbarer Größe bleibt es `EIO`. Im ZehOS-Gast zuvor belegt (#743): `write` am Ende `-ENOSPC`, `write` hinter einer 8-MiB-Lücke `-EIO`.
- **Entfernter ZehOS-Umweg:** keiner (ZehOS-Seite: `v7bfull` wieder streng auf `-ENOSPC`, Grenze in `docs/LINUX_ABI.md` streichen, im ZehOS-PR zum Pin)
- **Prüfung:** Cosmos-Bau 0 Fehler; ZehOS-Gast `v7bfull` KVM smp1 mit 6-smp.21: `write` hinter 8-MiB-Lücke liefert `-ENOSPC` (1/1, 33 s). Nicht geprüft: smp4, TCG, VMware. Ext2: über `MaxFileSize` meldet Truncate `ENOSPC` statt `EFBIG`.
