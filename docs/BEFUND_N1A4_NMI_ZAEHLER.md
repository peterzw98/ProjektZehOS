# Befund: verschachteltes NMI unter TCG (N1-A4, #627 / #700)

Festgehalten vor dem Löschen des Diagnosebranchs `diag/n1a4-nmi-zaehler` (Kopf `fe3200f52`, Zähler-Code in `src/Cosmos.Kernel.Native.X64/CPU/Interrupts.s`,
nie zu mergen). Die Messwerte stammen aus dem Kommentar von agent-peter-senior vom 25.11.2026 im Cosmos-Patch-PR #700; hier nur übernommen, nicht neu gemessen.

## Messaufbau

Testkern `UserMode`, `-smp 4`, q35, `-cpu max`, QEMU 10.2.2 auf MSI. Jeder Interrupt-Stub prüft beim Eintritt ein Merkerwort je CPU, das der NMI-Stub nach dem
Prolog setzt und erst vor `iretq` löscht. Eintritte dazwischen werden je CPU gezählt (Auslesen über den QEMU-Monitor).

## Messwerte

| Lauf | n | mit Verschachtelung | Absturz | Stillstand | Testergebnis |
| --- | --- | --- | --- | --- | --- |
| TCG `thread=multi` | 20 | 5 (immer CPU 0, 1 bis 2 Eintritte) | 0 | 0 | 23/23 in allen 20 |
| KVM | 20 | 0 (je rund 6000 NMIs) | 0 | 0 | 20/20 |
| TCG `thread=single` | 10 | nicht messbar (10/10 setzen beim Start zurück) | – | – | offen |

- Der verschachtelte Eintritt war jedes Mal Vektor 2; die Rahmenadresse (IST2) war bei äußerem und innerem NMI gleich, der Rahmen des äußeren wurde überschrieben.
- 3 der 5 Fälle lagen vollständig im Stub (`irq2_stub+0x199` und `+0x1e4`), ohne `iretq` dazwischen; die anderen 2 in `__managed__irq` und `InterruptManager.Dispatch`.
- Läufe mit Verschachtelung dauerten 29 bis 31 s statt 21 bis 24 s (nur gedeutet).

## Deutung und Grenzen

Architektonisch sperrt die CPU NMIs bis zum nächsten IRET; der Gastcode kann das nicht verursachen. Wahrscheinliche Ursache ist QEMU-MTTCG (`HF2_NMI_MASK` wird nur in
`helper_iret_*` und `helper_rsm` gelöscht, die Prüfung in `x86_cpu_pending_interrupt` wurde nicht gelesen). **Nicht belegt**; unter KVM nie gesehen. Offen: Gegenprobe mit
`thread=single` (AP-Start schlägt dort fehl). Der Kernelfehler im NMI-Ausgang (vorgemerkter Threadwechsel) wurde separat durch `a5307da6` behoben und ist nicht Teil dieses Befunds.
