// Software-Interrupts fuer die Diagnose "irq" der Lastprobe (nur -p:ZehOSLoadProbe=true): int3 aus Ring 0, ohne EOI.
.intel_syntax noprefix
.text

// void zehos_load_probe_breakpoints(int count), count > 0
.global zehos_load_probe_breakpoints
zehos_load_probe_breakpoints:
1:      int3
        dec     edi
        jnz     1b
        ret
