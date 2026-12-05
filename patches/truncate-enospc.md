# truncate-enospc

- **Commit:** Squash des PRs (Hash beim Merge); Basis `cosmos` f0ed53e2
- **Dateien:** `src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs`
- **Grund:** `Truncate` (`ftruncate`, Aufweiten einer Datei) meldete ein gescheitertes `SetSize` immer als `PalError.EIO` (über 4 GiB `EFBIG`), auch wenn die FAT-Platte voll war. `PWrite` unterscheidet dagegen schon `EFBIG`/`ENOSPC`. Jetzt meldet `Truncate` beim Vergrößern (neue Länge größer als die aktuelle Größe laut `GetAttr`) `ENOSPC`; beim Verkleinern oder bei unlesbarer Größe bleibt es `EIO`. Im ZehOS-Gast zuvor belegt (#743): `write` am Ende `-ENOSPC`, `write` hinter einer 8-MiB-Lücke `-EIO`.
- **Entfernter ZehOS-Umweg:** keiner (ZehOS-Seite: `v7bfull` wieder streng auf `-ENOSPC`, Grenze in `docs/LINUX_ABI.md` streichen, im ZehOS-PR zum Pin)
- **Prüfung:** siehe PR-Text.
