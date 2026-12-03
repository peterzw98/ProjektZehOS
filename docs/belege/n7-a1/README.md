# Belege N7-A1: Gastmatrix der JIT-Probe

Gastprotokolle der 26 Läufe, auf die sich `docs/LINUX_ABI.md`, Abschnitt „W^X und ausführbarer Speicher (N7-A1)“, stützt.

- Rechner MSI, QEMU 10.0.13 (Debian 1:10.0.13+ds-0+deb13u1), 3. Dezember 2026.
- ISO aus `story/ladybird` `f6f2f531` mit `-p:ZehOSLinuxRun=true` (SHA-256 beginnt mit `73fead76e8cb13ef`), Probe `scripts/jit-probe.c` aus `task/lb-n7-a1-probe` `23d70e5db`.
- Aufruf je Konfiguration: `ZEHOS_QEMU_SMP=<n> python3 scripts/test-jit-probe-guest.py --iso <iso> --work <ordner> --accel <kvm|tcg> --runs <n>`,
  Konfigurationen nacheinander, ein Gast gleichzeitig: KVM smp1 und smp4 je 10 Läufe, TCG smp1 und smp4 je 3 Läufe.

Dateien je Konfiguration (`kvm1`, `kvm4`, `tcg1`, `tcg4`):

- `<konf>-ergebnis.json`: Auswertung des Testskripts (unverändert kopiert).
- `<konf>-ausgabe.txt`: Programmausgabe je Lauf, aus den hexadezimalen `LINUXRUN OUT`-Zeilen des seriellen Protokolls dekodiert,
  mit `LINUXRUN BEGIN`/`END`. Das vollständige serielle Protokoll (je 66 bis 148 KB) liegt nicht im Repository.

Alle 26 Läufe: `JITPROBE ende ok fehler=0` und `LINUXRUN END exit 0`.

`linux-host-ausgabe.txt`: dieselbe Probe nativ auf dem Linux-Host (fünf Läufe), Grundlage der Host-Zahlen in `LINUX_ABI.md`.
