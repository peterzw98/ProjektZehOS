# SynchronizationLockException in lock(gate) unter SMP (8c4t2 KVM): Cosmos-GC nullt fremden Objekt-Header

## Befund
`SMP_PROBE locks` (scripts/test-smp-probe.py, KVM, `ZEHOS_QEMU_SMP=8,cores=4,threads=2`) wirft selten
`SynchronizationLockException` in `Monitor.Wait`/`PulseAll` innerhalb von `lock (gate)`; danach hängen die Sperrenthreads
(Join 180 s). Gefunden in der e7e-Matrix von #862 (Zelle 8c4t2-kvm-smp, Kopf 5853ada52, Cosmos smp.19).

## Ursache
Cosmos `GarbageCollector.Tlab.cs`, `StampUnusedTlab`, Zweig `gap < MinBlockSize + ReservedHeaderSlotSize`:
`MemSet(AllocPtr, 0, gap)` nullt auch die letzten 4 Byte der Lücke. Dort liegt bei einem TLAB aus dem Bump-Bereich
der Laufzeit-Header (objRef-4) des ersten Objekts im nächsten TLAB, das einem anderen Thread/einer anderen CPU gehört.
Der Sync-Index des gesperrten Objekts geht verloren (Sonde: Header 0x080000xx -> 0x00000000, gleiche Thread-ID,
Objekt am TLAB-Anfang). Kein Fehler in ZehOS-Sperren. Die Zeile steht seit dem Upstream-Grundstand (3.0.97) in allen Pins,
auch smp.18 (cosmos ca7eed5e3) und smp.19 (156842c8a).

## Häufigkeit (MSI, QEMU/KVM 8c4t2, 512 MiB)
| ISO | Probe | Ergebnis |
|---|---|---|
| #862 5853ada52, smp.19 | Original-Probe | 1 von 48 Boots FAIL |
| master a4bddb357, smp.18 | Original-Probe | 0 von 48 Boots FAIL (ISO sha256 907263ba…) |
| diag c3efac02c (Story-Stand), smp.19 | Sonde 24x StepLocks/Boot | 6 von 72 Stufen FAIL, 3 von 3 Boots |
| diag auf master a4bddb357, smp.18 | Sonde 24x StepLocks/Boot | 0 von 192 Stufen, 8 Boots (ISO sha256 652a4f45…) |
| diag 6d4e46a59, smp.19 + Patch | Sonde 24x StepLocks/Boot | 0 von 250 Stufen, 10 Boots |

Lesart: Der Fehler ist latent in smp.18 und smp.19. Auf dem Stand von #862 tritt er deutlich häufiger auf. Wahrscheinlich
verschiebt die TLAB-Vergabe aus der Freiliste vor dem Bump-Bereich (Patch gc-freelist, smp.19) die Lage der TLABs.
Nicht getrennt belegt: Die Diag-Stände unterscheiden sich auch im ZehOS-Code (Story gegen master).

## Behebung
Cosmos-Patch `gc-tlab-gap-header` (Branch cosmos-patch/gc-tlab-gap-header @98586b64d, Basis cosmos 156842c8a):
Der kleine Zweig nullt die Lücke ohne ihre letzten 4 Byte. Testkern GarbageCollector (x64, bare und bare+smp4):
mit Patch 224 bestanden/0 Fehler; Gegenprobe (alter MemSet) 222/2, genau der neue Test `GC_TLAB_SmallGapKeepsNextHeader`.
Pin smp.20 als Folge-PR nach #862 (Peter, signiert 02:19).

## Nicht geprüft
TCG, andere Topologien, ARM64, VMware, echte Hardware.

## Grenzen-Zeile für PR #862
- 8c4t2-kvm-smp `SMP_PROBE locks` kann selten hängen (1 von 48 Boots, `SynchronizationLockException` in `lock (gate)`): Ursache ist ein Cosmos-GC-Fehler (`StampUnusedTlab` nullt den Header des Folgeobjekts). Er ist seit 3.0.97 auch auf master/smp.18 vorhanden (Sonde: dort 0 von 192 Stufen, mit #862 6 von 72). Die Behebung kommt als Folge-PR mit Pin smp.20 (Patch gc-tlab-gap-header), Issue #<nr>.
