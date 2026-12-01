# Fuzz-Haenger N5-J (Eingrenzung, Wegwerfwerkzeug)

Ursache laut Kernelstapel (QMP, Stapel bei FAILFAST): `OutOfMemoryException` im Kernel in
`LinuxUnixSocket.OnLastClose` -> `Monitor.PulseAll` -> `ConditionalWeakTable.GetOrAdd` -> `ObjectHeader.GetSyncIndex` -> `SyncTable.AssignEntry` -> `SyncTable.Grow` (neues Array), aufgerufen aus `DoDup2` -> `ReleaseIfUnused` -> `LinuxUnixSocket.Close`.
Das GC-Protokoll davor: "Mark stack overflow", "finalizer queue cannot grow", zuletzt "refills since the last: 2", "Freed 7 objects" = Haufen voll.

* `trial.py <name> "<cfg>" [smp]` baut mit `/fz.cfg` im Buendel, startet den Gast, meldet HANG/Ende (FZ_REBUILD=0: Fuzz nicht neu bauen; FZ_DUMP=1: bei FAILFAST Kernelstapel per QMP).
* `ddmin.py lo hi` : ddmin ueber die Aufrufindizes.
* cfg: `lo hi skip...`; hi==1: nur die setup_fds-Schleife (skip[2]=Durchlaeufe, skip[3]=Maske der Objektarten: 1 Datei, 2 Datei, 4 Verzeichnis, 8 UDP, 16 Pipe, 32 Socketpaar).
  Achtung: HANG_S=12 und die Schleifenmodi zaehlen `calls` nicht -> bei langen Laeufen falscher HANG (nur Treffer mit "[FAILFAST]" im Seriallog zaehlen).
