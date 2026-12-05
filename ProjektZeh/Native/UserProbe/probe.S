/*
 * Ring-3-Probeprogramm fuer die Gastfaelle von N1-A6 (docs/superpowers/plans/2026-11-24-ladybird-n1-nachweise.md).
 *
 * Flaches, positionsunabhaengiges Binaerabbild ohne Relokation: Der Kernel bildet es an eine beliebige Seitengrenze der
 * unteren Haelfte ab (lesbar und ausfuehrbar, nicht schreibbar) und springt mit UserMode.Enter(basis + versatz, rsp) in
 * einen Einstieg. Jeder Fall hat einen festen Einstieg; die Versaetze stehen in der Kopftabelle und aendern sich nicht,
 * wenn ein Fall waechst (Platzhalter mit .org, Ueberlauf laesst den Bau scheitern). Aufrufer lesen den Versatz immer ueber den
 * NAMEN aus der Tabelle (ZUP1), nie als Zahl im Code. Platz: Tabelle bis 64 Eintraege (ab 0x10), Slots 0x1000 + 0x10 * Index,
 * Ruempfe ab 0x1400; neue Faelle (N1-B4) werden am Ende der Tabelle und der Slots angehaengt.
 *
 * Annahmen ueber den CPU-Zustand (sonst endet ein Fall nur durch das Zeitlimit statt durch die erwartete Ausnahme):
 * die TSS hat keine E/A-Bitmap (iomap_base >= Limit, sonst ist `in` kein #GP), CR4.PVI = 0 (sonst ist `cli` kein #GP),
 * CR4.TSD = 0 (sonst ist `rdtsc` in loop ein #GP). Grenzen der Messung: loop liefert die Summe der TSC-Ticks ueber
 * 1 000 000 Aufrufe, also nur einen Mittelwert je Lauf (kein Median je Aufruf); die TSC-Frequenz muss der Kernel loggen.
 * KERNEL_ADDR ist der HHDM-Anfang: ob dort gemappt ist (Schutzverletzung) oder nicht, haengt vom Lader ab; beides ist #PF,
 * der Fehlercode (P-Bit) gehoert ins Log. Namen in der Tabelle sind hoechstens 23 Zeichen, damit ein NUL folgt.
 *
 * Systemaufrufe (syscall; rax = Nummer, Rueckgabe in rax, rcx und r11 zerstoert wie bei Linux):
 *   0x7A01  zaehlen: der Kernel erhoeht einen Zaehler; keine Argumente.
 *   0x7A02  beenden: rdi = Ergebnis (0 = Fall erreicht sein Ziel, sonst Fehlerkennung), rsi = Hilfswert (loop: TSC-Ticks
 *           des gesamten Laufs). Der Handler ruft LeaveCurrent; der Aufruf kehrt nie zurueck.
 *   0x7A03  pruefen (switch): rdi = Kennung; der Kernel vergleicht sie mit dem laufenden Thread und prueft, dass der Rahmen auf
 *           dessen Kernelstack liegt. Rueckgabe 0 = stimmt, sonst Fehlerkennung.
 * Faelle ohne Ende (spin) und fault_* beenden nicht selbst: spin endet durch RequestLeave, fault_* durch den FaultHandler.
 * Stack: nur fpu braucht 32 Byte unterhalb von rsp, kein anderer Fall fasst den Stack an.
 */

        .intel_syntax noprefix
        .text
        .global probe_base
probe_base:

.equ SYS_COUNT, 0x7A01
.equ SYS_EXIT,  0x7A02
.equ LOOP_CALLS, 1000000
.equ FPU_ROUNDS, 20000000               /* Runden ohne Systemaufruf; A6 darf anpassen, bis die Laufzeit passt */
.equ KERNEL_ADDR, 0xFFFF800000000000     /* kanonisch, obere Haelfte: #PF statt #GP */

.equ SYS_CHECK, 0x7A03
.equ SYS_SAMPLE, 0x7A05                  /* N1-A7 sysmed, N1-B5: rdi = Ticks, rsi = Gruppe; der Kernel sammelt, ausgewertet wird nach dem Messfenster */
.equ MED_CALLS, 100000
.equ SYS_YIELD, 0x7A06                   /* N1-B5 aswitch: der Kernel gibt die CPU ab (Thread.Yield) */
.equ SYS_DEVICE, 0x7A04                  /* N1-B4 device: Kernel fasst ein Geraet an; 0 weiter, 1 fertig, sonst Fehlerkennung */

/* Endlosschleife. Kein `jmp .`: den Punkt als Sprungziel kennt der Assembler von clang (Kernelbau) in Intel-Schreibweise nicht. */
.macro HANG
8:      jmp 8b
.endm

.equ TABLE_OFF, 0x000
.equ SLOT_OFF,  0x1000
.equ SLOT_SIZE, 0x10
.equ BODY_OFF,  0x1400
.equ CAPACITY,  64

/* Kopf: "ZUP1", Anzahl, Eintragsgroesse (32), Kapazitaet; je Eintrag Name (24 Byte, mit 0 aufgefuellt), Versatz (u32), 0 (u32). */
        .org TABLE_OFF
        .ascii "ZUP1"
        .long 30
        .long 32
        .long CAPACITY

/* Ein zu langer Name (> 24 Byte) ergibt eine as-Warnung (.fill mit negativer Anzahl); build.sh macht daraus einen Abbruch. */
.macro NAMED name, index
1:      .ascii "\name"
        .fill 24 - (. - 1b), 1, 0       /* Namen bis 23 Zeichen: ein NUL folgt */
        .long SLOT_OFF + SLOT_SIZE * \index
        .long 0
.endm

        NAMED loop, 0
        NAMED spin, 1
        NAMED fpu, 2
        NAMED fault_de, 3
        NAMED fault_ud, 4
        NAMED fault_gp_cli, 5
        NAMED fault_gp_hlt, 6
        NAMED fault_gp_in, 7
        NAMED fault_pf_read, 8
        NAMED fault_pf_write, 9
        NAMED fault_pf_exec, 10
        NAMED badret, 11
        NAMED leave, 12
        NAMED fault_avx, 13
        NAMED fpu2, 14
        NAMED switch, 15
        NAMED isolate, 16
        NAMED readat, 17
        NAMED execat, 18
        NAMED sparse, 19
        NAMED device, 20
        NAMED aswitch, 21
        NAMED pfault, 22
        NAMED sysmed, 23
        NAMED umip_sgdt, 24
        NAMED umip_sidt, 25
        NAMED umip_sldt, 26
        NAMED umip_str, 27
        NAMED umip_smsw, 28
        NAMED smep_target, 29

.macro SLOT index, target
        .org SLOT_OFF + SLOT_SIZE * \index, 0xCC   /* Luecken als int3 */
        jmp \target
.endm

        SLOT 0, body_loop
        SLOT 1, body_spin
        SLOT 2, body_fpu
        SLOT 3, body_fault_de
        SLOT 4, body_fault_ud
        SLOT 5, body_fault_gp_cli
        SLOT 6, body_fault_gp_hlt
        SLOT 7, body_fault_gp_in
        SLOT 8, body_fault_pf_read
        SLOT 9, body_fault_pf_write
        SLOT 10, body_fault_pf_exec
        SLOT 11, body_badret
        SLOT 12, body_leave
        SLOT 13, body_fault_avx
        SLOT 14, body_fpu2
        SLOT 15, body_switch
        SLOT 16, body_isolate
        SLOT 17, body_readat
        SLOT 18, body_execat
        SLOT 19, body_sparse
        SLOT 20, body_device
        SLOT 21, body_aswitch
        SLOT 22, body_pfault
        SLOT 23, body_sysmed
        SLOT 24, body_umip_sgdt
        SLOT 25, body_umip_sidt
        SLOT 26, body_umip_sldt
        SLOT 27, body_umip_str
        SLOT 28, body_umip_smsw
        SLOT 29, body_smep_target

        .org BODY_OFF, 0xCC

/* loop: 1 000 000 Zaehlaufrufe, danach Ende mit rsi = verstrichene TSC-Ticks (Messung fuer N1-A7). */
body_loop:
        rdtsc
        shl rdx, 32
        or rax, rdx
        mov r8, rax
        mov r9d, LOOP_CALLS
1:      mov eax, SYS_COUNT
        syscall
        dec r9d
        jnz 1b
        rdtsc
        shl rdx, 32
        or rax, rdx
        sub rax, r8
        mov rsi, rax
        xor edi, edi
        mov eax, SYS_EXIT
        syscall
        HANG                           /* nie erreicht */

/* sysmed (N1-A7): Je Aufruf ein rdtsc-Paar um den Zaehlaufruf; die Differenz geht NACH dem Messfenster per SYS_SAMPLE (0x7A05) (rdi = Ticks,
 * rsi = 1) an den Kernel, der den Median bildet. Davor MED_CALLS leere rdtsc-Paare (rsi = 0) als Eigenkosten der Messung. */
body_sysmed:
        mov r9d, MED_CALLS
1:      rdtsc
        shl rdx, 32
        or rax, rdx
        mov r8, rax
        rdtsc
        shl rdx, 32
        or rax, rdx
        sub rax, r8
        mov rdi, rax
        xor esi, esi
        mov eax, SYS_SAMPLE
        syscall
        dec r9d
        jnz 1b
        mov r9d, MED_CALLS
2:      rdtsc
        shl rdx, 32
        or rax, rdx
        mov r8, rax
        mov eax, SYS_COUNT
        syscall
        rdtsc
        shl rdx, 32
        or rax, rdx
        sub rax, r8
        mov rdi, rax
        mov esi, 1
        mov eax, SYS_SAMPLE
        syscall
        dec r9d
        jnz 2b
        xor edi, edi
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* spin: kein Systemaufruf; nur Unterbrechungen holen den Thread zurueck. */
body_spin:
1:      pause
        jmp 1b

/* fpu: x87-Stapel, FCW, MXCSR und XMM0-15 mit festen Werten belegen, FPU_ROUNDS Runden ohne Systemaufruf laufen, vergleichen.
 * Ende: rdi = 0 unveraendert, 1 x87-Stapel, 2 FCW, 3 MXCSR, 4 XMM. */
.macro FPU_BODY prefix, fcw, mxcsr, first, second, third
        fninit
        fldcw [rip + \prefix\()_fcw]
        ldmxcsr [rip + \prefix\()_mxcsr]
        \first
        \second
        \third
.irp i, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
        movdqa xmm\i, [rip + \prefix\()_xmm + 16 * \i]
.endr
        mov ecx, FPU_ROUNDS
1:      pause
        dec ecx
        jnz 1b
        mov edi, 1
        \third
        fucomip st, st(1)
        jne \prefix\()_fail
        jp \prefix\()_fail
        fstp st(0)
        \second
        fucomip st, st(1)
        jne \prefix\()_fail
        jp \prefix\()_fail
        fstp st(0)
        \first
        fucomip st, st(1)
        jne \prefix\()_fail
        jp \prefix\()_fail
        fstp st(0)
        mov edi, 2
        fnstcw [rsp - 8]
        cmp word ptr [rsp - 8], \fcw
        jne \prefix\()_fail
        mov edi, 3
        stmxcsr [rsp - 8]
        cmp dword ptr [rsp - 8], \mxcsr
        jne \prefix\()_fail
        mov edi, 4
        movdqu [rsp - 24], xmm0         /* xmm0 dient als Hilfsregister; Original merken */
.irp i, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
        movdqa xmm0, [rip + \prefix\()_xmm + 16 * \i]
        pcmpeqb xmm0, xmm\i
        pmovmskb eax, xmm0
        cmp eax, 0xFFFF
        jne \prefix\()_fail
.endr
        movdqu xmm0, [rsp - 24]
        movdqa xmm1, [rip + \prefix\()_xmm]   /* xmm0 zuletzt: xmm1 ist geprueft und dient als Hilfsregister */
        pcmpeqb xmm1, xmm0
        pmovmskb eax, xmm1
        cmp eax, 0xFFFF
        jne \prefix\()_fail
        xor edi, edi
\prefix\()_fail:
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG
.endm

body_fpu:
        FPU_BODY fpu, 0x027F, 0x5F80, fld1, fldpi, fldl2e

/* fpu2: dasselbe mit anderen Werten, damit zwei Threads sich gegenseitig verraten. */
body_fpu2:
        FPU_BODY fpu2, 0x0F7F, 0x3F80, fldln2, fldlg2, fldl2t

body_fault_de:
        xor edx, edx
        xor ecx, ecx
        mov eax, 1
        div ecx
        HANG
body_fault_ud:
        ud2
        HANG
body_fault_gp_cli:
        cli
        HANG
body_fault_gp_hlt:
        hlt
        HANG
body_fault_gp_in:
        in al, 0x80                     /* IOPL 0, kein E/A-Bitfeld: #GP */
        HANG
/* Ohne CR4.OSXSAVE ist jeder AVX-Befehl #UD: der Kernel sichert nur den fxsave-Bereich (Review #700, P3 b). */
body_fault_avx:
        vmovdqa ymm0, [rip + avx_data]
        HANG
body_fault_pf_read:
        mov rax, KERNEL_ADDR
        mov rax, [rax]
        HANG
body_fault_pf_write:
        mov rax, KERNEL_ADDR
        mov qword ptr [rax], 0
        HANG
body_fault_pf_exec:
        mov rax, KERNEL_ADDR
        jmp rax

/* badret: ein Aufruf, dann Ende; der Kernelhandler verfaelscht die Ruecksprungadresse, Enter muss mit Fehler zurueckkehren. */
body_badret:
        mov eax, SYS_COUNT
        syscall
        xor edi, edi
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* leave: sofort beenden (1000-mal Enter und LeaveCurrent). */
body_leave:
        xor edi, edi
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* switch: Kennung (nicht 0) bei [rsp], Zaehler bei [rsp + 8]; die FS-Basis zeigt auf ein Wort mit derselben Kennung. Rechnet meist
 * ohne Systemaufruf, damit der Tick im Ring 3 trifft, und vergleicht laufend FS, Register, XMM und Stack; dazwischen SYS_CHECK.
 * Ende nur durch RequestLeave oder rdi = 1 FS, 2 Register, 3 XMM, 4 Stack, 5 SYS_CHECK. */
body_switch:
        mov rbx, [rsp]
        lea r12, [rbx + 2 * rbx]
        mov r13, rbx
        not r13
        movq xmm7, rbx
1:      mov r9d, 20000
2:      mov edi, 1
        cmp qword ptr fs:[0], rbx
        jne 3f
        mov edi, 2
        lea rax, [rbx + 2 * rbx]
        cmp rax, r12
        jne 3f
        mov rax, rbx
        not rax
        cmp rax, r13
        jne 3f
        mov edi, 3
        movq rax, xmm7
        cmp rax, rbx
        jne 3f
        mov edi, 4
        cmp [rsp], rbx
        jne 3f
        inc qword ptr [rsp + 8]
        dec r9d
        jnz 2b
        mov rdi, rbx
        mov eax, SYS_CHECK
        syscall
        test rax, rax
        jz 1b
        mov edi, 5
3:      xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* ---- N1-B4 (Adressraeume, CosmosAddressSpaceProbe.cs): laufen auf einer eigenen UserPageTable ---- */

/* isolate: Kennung bei [rsp], Zaehler bei [rsp + 8], Datenadresse bei [rsp + 16]. Zwei Programme nutzen dieselben Adressen in
 * verschiedenen Tabellen: Jedes schreibt seine Kennung, wartet und liest sie zurueck. Teilten sie eine Seite (CR3 nicht
 * gewechselt), saehe eines die Kennung des anderen. Ende nur durch RequestLeave oder rdi = 1 Daten, 4 Stack, 5 SYS_CHECK. */
body_isolate:
        mov rbx, [rsp]
        mov r12, [rsp + 16]
1:      mov r9d, 20000
2:      mov [r12], rbx
        mov ecx, 64
3:      pause
        dec ecx
        jnz 3b
        mov edi, 1
        cmp [r12], rbx
        jne 4f
        mov edi, 4
        cmp [rsp], rbx
        jne 4f
        inc qword ptr [rsp + 8]
        dec r9d
        jnz 2b
        mov rdi, rbx
        mov eax, SYS_CHECK
        syscall
        test rax, rax
        jz 1b
        mov edi, 5
4:      xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* readat: liest das Wort an der Adresse bei [rsp]. Gelingt das, endet der Fall mit rdi = 0x10 (der Kernel erwartet meist #PF). */
body_readat:
        mov rax, [rsp]
        mov rax, [rax]
        mov edi, 0x10
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* execat: springt an die Adresse bei [rsp] (nx: Datenseite, #PF erwartet). */
body_execat:
        mov rax, [rsp]
        jmp rax

/* sparse: Adressliste bei [rsp] (8-Byte-ausgerichtet), Anzahl bei [rsp + 8]. Schreibt jede Adresse an sich selbst, dann
 * zweiter Durchgang mit Vergleich; die Seiten belegt der FaultHandler beim ersten Zugriff. Ende rdi = 0 oder 1, rsi = Index. */
body_sparse:
        mov r12, [rsp]
        mov r13, [rsp + 8]
        xor ecx, ecx
1:      cmp rcx, r13
        jae 2f
        mov rax, [r12 + 8 * rcx]
        mov [rax], rax
        inc rcx
        jmp 1b
2:      xor ecx, ecx
3:      cmp rcx, r13
        jae 5f
        mov rax, [r12 + 8 * rcx]
        mov edi, 1
        cmp [rax], rax
        jne 6f
        inc rcx
        jmp 3b
5:      xor edi, edi
6:      mov rsi, rcx
        mov eax, SYS_EXIT
        syscall
        HANG

/* device: ruft SYS_DEVICE, bis der Kernel 1 (fertig) oder eine Fehlerkennung liefert; die Geraetearbeit laeuft im Handler,
 * also im Kernel auf der Tabelle des Programms. */
body_device:
1:      mov eax, SYS_DEVICE
        syscall
        test rax, rax
        jz 1b
        xor edi, edi
        cmp rax, 1
        je 2f
        mov rdi, rax
2:      xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* aswitch (N1-B5): Gruppe bei [rsp]: 0 allein, 1 Messer mit Peer, 0xFF Peer. SYS_YIELD (rdi = 1: Peer) liefert in rax den Zaehler, den nur
 * der Peer erhoeht. Der Messer beendet eine Runde im Paar erst, wenn der Zaehler gestiegen ist (der Peer lief also nachweislich); allein
 * endet sie nach einem Yield. Ticks (rdtsc-Paar um die ganze Runde) gehen NACH der Runde per SYS_SAMPLE an den Kernel (rsi = Gruppe).
 * Ende nur durch RequestLeave. */
body_aswitch:
        mov rbx, [rsp]
        cmp rbx, 0xFF
        jne 1f
0:      mov edi, 1
        mov eax, SYS_YIELD
        syscall
        jmp 0b
1:      xor edi, edi
        mov eax, SYS_YIELD
        syscall
        mov r10, rax
2:      rdtsc
        shl rdx, 32
        or rax, rdx
        mov r8, rax
3:      xor edi, edi
        mov eax, SYS_YIELD
        syscall
        test rbx, rbx
        jz 4f
        cmp rax, r10
        je 3b
        mov r10, rax
4:      rdtsc
        shl rdx, 32
        or rax, rdx
        sub rax, r8
        mov rdi, rax
        mov rsi, rbx
        mov eax, SYS_SAMPLE
        syscall
        jmp 2b

/* pfault (N1-B5): Anfang der reservierten Adressen bei [rsp], Seitenzahl bei [rsp + 8]. Durchgang 0 schreibt je Seite (Erstzugriff: der
 * FaultHandler belegt sie), Durchgang 1 dieselben Seiten noch einmal (schon abgebildet, Eigenkosten von Store und rdtsc). Je Seite ein
 * rdtsc-Paar um den Store, Ticks per SYS_SAMPLE (rsi = Durchgang). Ende rdi = 0. */
body_pfault:
        mov r12, [rsp]
        mov r13, [rsp + 8]
        xor ebx, ebx
1:      xor r14d, r14d
2:      cmp r14, r13
        jae 3f
        mov r15, r14
        shl r15, 12
        add r15, r12
        rdtsc
        shl rdx, 32
        or rax, rdx
        mov r8, rax
        mov [r15], r15
        rdtsc
        shl rdx, 32
        or rax, rdx
        sub rax, r8
        mov rdi, rax
        mov rsi, rbx
        mov eax, SYS_SAMPLE
        syscall
        inc r14
        jmp 2b
3:      inc ebx
        cmp ebx, 2
        jb 1b
        xor edi, edi
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG

/* umip_* (#733): je ein Befehl, den CR4.UMIP in Ring 3 verbietet (#GP). Laeuft er durch, endet der Fall mit rdi = 0x20. */
.macro UMIP_BODY name, instruction:vararg
body_umip_\name:
        \instruction
        mov edi, 0x20
        xor esi, esi
        mov eax, SYS_EXIT
        syscall
        HANG
.endm
        UMIP_BODY sgdt, sgdt [rsp - 16]
        UMIP_BODY sidt, sidt [rsp - 16]
        UMIP_BODY sldt, sldt word ptr [rsp - 16]
        UMIP_BODY str, str word ptr [rsp - 16]
        UMIP_BODY smsw, smsw word ptr [rsp - 16]

/* smep_target (#733): wird nicht mit Enter betreten, sondern aus Ring 0 gerufen. Mit CR4.SMEP scheitert schon der erste
 * Befehl (#PF am Slot); ohne SMEP kehrt er mit 0x5A zurueck. */
body_smep_target:
        mov eax, 0x5A
        ret

        .balign 32
        .global probe_data
probe_data:
fpu_xmm:
.irp i, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
        .quad 0x1122334455667700 + \i
        .quad 0xFFEEDDCCBBAA9900 - \i
.endr
fpu_fcw:
        .word 0x027F                    /* doppelte Genauigkeit, alle Ausnahmen maskiert (Standard waere 0x037F) */
fpu_mxcsr:
        .long 0x5F80                    /* Rundung nach oben, alle Ausnahmen maskiert (Standard waere 0x1F80) */
        .balign 16
fpu2_xmm:
.irp i, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
        .quad 0x8877665544332200 + \i
        .quad 0x00AA55FF11EE2200 - \i
.endr
fpu2_fcw:
        .word 0x0F7F                    /* erweiterte Genauigkeit, Rundung zur Null */
fpu2_mxcsr:
        .long 0x3F80                    /* Rundung nach unten */
        .balign 32
avx_data:
        .zero 32
        .global probe_end
probe_end:
