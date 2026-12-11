#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

// L0: Teil von CosmosLinuxRun (Bruecke zu Ring 3: Syscall-, Rueckkehr- und Fehlerbehandlung, fork, exec, Threads). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    private static bool initialized;
    private static ulong hhdm;

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "VirtualToPhysical")]
    private static extern ulong ToPhysical([UnsafeAccessorType("Cosmos.Kernel.Core.Memory.PageAllocator, Cosmos.Kernel.Core")] object? owner, ulong address);

    /// <summary>Signal, das Linux für die Ausnahme schickte (Status wie bei run-linux.py); Tabelle seit V24 in <see cref="LinuxFault"/>.</summary>
    private static int SignalOf(ulong vector) => LinuxFault.SignalOf(vector);

    /// <summary>clone im Kernel: ein Kernelthread für den neuen Linux-Thread, mit den Registern des aufrufenden Threads.</summary>
    private static bool StartChild(Running run, UserPageTable table, LinuxUserProcess process, LinuxThread child)
    {
        Bridge? parent = CurrentBridge(run);
        if (parent == null || parent.Frame == null || parent.Frame->Rip < 2)
        {
            return false;
        }

        var b = new Bridge { Linux = child, Process = process, Start = *parent.Frame, Pending = true, EntryRip = parent.Frame->Rip - 2 };
        b.Start.Rax = 0;
        if (child.StackPointer != 0)
        {
            b.Start.Rsp = child.StackPointer;
        }

        // #967: Zwischen beiden Prüfungen kann ein anderer Thread den eben frei gewordenen Speicher nehmen; dann noch einmal Platz machen.
        bool taken = false;
        for (int i = 0; i < 3 && !taken && process.ReclaimForThread(KernelStackFits); i++)
        {
            taken = TakeSlot(run, b);
        }

        if (!taken)
        {
            return false;
        }

        child.Host = b;
        try
        {
            new Thread(() => ChildBody(run, table, process, b)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    private static void ChildBody(Running run, UserPageTable table, LinuxUserProcess process, Bridge b)
    {
        bool bound = false;
        try
        {
            Volatile.Write(ref b.Sched, FaultIsolation.CurrentSchedulerThread());
            BindCpuTime(b);
            table.BindToCurrentThread();
            bound = true;
            UserMode.SetFsBase(b.Linux.FsBase);

            // Wie im Hauptthread: Sched schreiben, dann Cancelled lesen; LeaveAll schreibt Cancelled, dann liest es Sched.
            Interlocked.MemoryBarrier();
            if (run.Cancelled || process.ExitCode.HasValue)
            {
                return;
            }

            UserMode.Enter(b.EntryRip, b.Start.Rsp);
            if (b.Fault && !ReferenceEquals(process, run.Process))
            {
                ReportFault(process, b);
                process.RecordFault(b.FaultSignal);
            }


            // Weder exit noch exit_group: Absturz oder ungültige Register. Linux beendet dann den ganzen Prozess.
            if (!b.Linux.Exited && !process.ExitCode.HasValue)
            {
                LeaveProcess(run, process, b, Killed);
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
            LeaveProcess(run, process, b, Killed);
        }
        finally
        {
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            process.ThreadGone(b.Linux);
            PassOnSignals(run, process);
            ReleaseSlot(run, b);
        }
    }

    private static bool Initialize(out string why)
    {
        why = string.Empty;
        if (initialized)
        {
            return true;
        }

        if (!UserPageTable.ShareKernelHalf())
        {
            why = "keine Benutzerseitentabellen (ShareKernelHalf braucht EFER.NXE)";
            return false;
        }

        // AddressSpace.HhdmOffset ist intern; der Heap liegt im HHDM (wie N1-A6 den Versatz bestimmt).
        void* probe = NativeMemory.Alloc(64);
        hhdm = (ulong)probe - ToPhysical(null, (ulong)probe);
        NativeMemory.Free(probe);
        UserMode.SyscallHandler = &OnSyscall;
        UserMode.FaultHandler = &OnFault;
        UserMode.ReturnHandler = &OnReturnWork; // N4 IRQ-Signal, Cosmos-Patch user-return-work
        if (!UserMode.Initialize())
        {
            why = "Ring 3 auf dieser CPU nicht verfügbar";
            return false;
        }

        initialized = true;
        return true;
    }

    // ---- Handler: auf dem Kernelstack des Programmthreads, Interrupts an, keine Ausnahme darf hinaus ----

    [UnmanagedCallersOnly]
    private static void OnSyscall(UserFrame* frame)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);
        if (run == null || me == null)
        {
            frame->Rax = unchecked((ulong)-LinuxSyscalls.ENOSYS);
            return;
        }

        // Erster Aufruf eines Kindthreads: Register aus clone übernehmen, nichts verteilen (siehe Bridge.Pending).
        if (me.Pending)
        {
            me.Pending = false;
            *frame = me.Start;
            if (me.StartFpu != null)
            {
                me.StartFpu.CopyTo(new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize));
                me.StartFpu = null;
            }

            return;
        }

        me.Frame = frame;
        try
        {
#if ZEHOS_LINUX_RUN_PROBE
            if (!me.StackCanary)
            {
                me.StackCanary = CosmosKernelStackCanary.Arm(me.Sched, out int canaryReason, out nuint canarySp);
                if (!me.StackCanary && !me.StackCanaryReported)
                {
                    // Review F1 P3: nicht still ohne Prüfung weiterlaufen. Systemaufruf, kein Interruptkontext: Protokoll erlaubt.
                    me.StackCanaryReported = true;
                    Interlocked.Increment(ref CosmosKernelStackCanary.Failed);
                    Serial("LINUX_RUN canary-unarmed reason=" + canaryReason + " sp=0x" + ((ulong)canarySp).ToString("x")
                        + " base=0x" + (me.Sched?.StackBase ?? 0).ToString("x") + " size=0x" + (me.Sched?.StackSize ?? 0).ToString("x"));
                }
            }

#endif
            if (me.FaultReportPending)
            {
                me.FaultReportPending = false;
                ReportFault(me.Process, me, handled: true);
            }

            // V18 rt_sigreturn: Register aus dem Signalrahmen statt eines Ergebnisses; danach können weitere Signale warten.
            if (frame->Rax == LinuxSignalFrame.RtSigreturn)
            {
                SignalReturn(me, frame);
                return;
            }

            // Dieselbe Registerzuordnung wie in den Hosttests (LinuxUserRegs.ToSyscallArgs); AfterSyscall liest daraus die Flags
            // für SIGPIPE und den Neustart. Kopie, weil Dispatch die Argumente ändern darf.
            SyscallArgs call = ToRegs(frame).ToSyscallArgs();
            var args = call;
            me.Process.WaitForOomVictim(call.Number); // #967
            if (!CallFits())
            {
                me.Process.MakeRoomForCall(call.Number, CallFits);
            }

            long takenBefore = me.Process.SignalsTaken;
            long result = LinuxSyscalls.Dispatch(ref args, me.Process);
#if ZEHOS_LINUX_RUN_PROBE
            if (me.StackCanary && !CosmosKernelStackCanary.Intact(me.Sched!))
            {
                throw new InvalidOperationException("Kernelstapel übergelaufen (Probe)"); // beendet den Lauf, nicht den Kernel
            }

#endif
            if (me.Resume)
            {
                ResumeParent(me, frame);
                call.Number = -1; // der Aufruf gehörte dem vfork-Kind; der Elternthread hat nichts neu zu starten
            }
            else
            {
                frame->Rax = unchecked((ulong)result);
            }

            DeliverSignals(me, frame, call, result, takenBefore);
        }
        catch (Exception exception)
        {
            // Ein Fehler der Brücke beendet das Programm, nicht den Kernel.
            run.Error = "Aufruf " + frame->Rax + ": " + exception.GetType().Name + ": " + exception.Message;
            UserMode.LeaveCurrent(Killed);
            LeaveAll(run, me, Killed);
        }
        finally
        {
            me.Frame = null;
        }
    }

    /// <summary>
    /// N4 IRQ-Signal: Rückkehr in den Ring 3 nach <see cref="UserMode.RequestWork"/> (Cosmos-Patch user-return-work), auch aus einem Interrupt.
    /// Läuft wie <see cref="OnSyscall"/> auf dem Kernelstack des Threads mit offenen Interrupts; der Frame trägt alle Register des Programms,
    /// das fxsave-Abbild liegt darunter. Stellt die anhängigen Signale zu wie nach rt_sigreturn: kein Aufruf, also kein Neustart und kein EINTR.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void OnReturnWork(UserFrame* frame)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);

        // Ein Kindthread vor seinem ersten Aufruf steht mit genullten Registern auf dem syscall des Elternthreads (Bridge.Pending): kein
        // Signalrahmen dort, das Signal bleibt anhängig bis zum nächsten Rücksprung. Beim Abbruch verlässt der Thread den Ring 3 ohnehin.
        if (run == null || me == null || me.Pending || run.Cancelled)
        {
            return;
        }

        me.Frame = frame;
        try
        {
            DeliverSignals(me, frame, new SyscallArgs { Number = -1 }, 0, 0);
        }
        catch (Exception exception)
        {
            // Wie im Aufruf: Ein Fehler der Brücke beendet das Programm, nicht den Kernel.
            run.Error = "Signalzustellung: " + exception.GetType().Name + ": " + exception.Message;
            UserMode.LeaveCurrent(Killed);
            LeaveAll(run, me, Killed);
        }
        finally
        {
            me.Frame = null;
        }
    }

    /// <summary>
    /// N4 IRQ-Signal, nach <see cref="UserMode.Enter"/>: Cosmos löscht den Merker von <see cref="UserMode.RequestWork"/> beim Ende von Enter
    /// (user-return-work ab 2ecd10951). Eine Anfrage zwischen der letzten Rückkehr dieses Threads und diesem Löschen ist damit weg, und hatte
    /// <see cref="RequestSignalWork"/> einen anderen Thread des Prozesses ausgelassen (Kernelthread noch ohne <see cref="Bridge.Sched"/>), nimmt
    /// niemand das Signal an den Prozess, bis ein anderer Thread einen Aufruf macht. Jeder Kernelthread betritt den Ring 3 nur einmal (Haupt-,
    /// Kind- und Prozessthread), ein späteres Enter gibt es nicht; deshalb stößt der Thread hier die übrigen an, solange der Prozess lebt und
    /// etwas anhängt. An diesen Thread gerichtete Signale (tgkill) verfallen mit ihm wie bei Linux. Ein Anstoß zu viel kostet nur einen leeren
    /// Durchlauf von <see cref="OnReturnWork"/>.
    /// </summary>
    private static void PassOnSignals(Running run, LinuxUserProcess process)
    {
        if (process.ExitCode.HasValue || process.PendingSignals == 0)
        {
            return;
        }

        RequestSignalWork(run, process, null);
    }

    /// <summary>
    /// N4 IRQ-Signal (<see cref="LinuxUserProcess.OnSignalPending"/>): Die Kernelthreads von <paramref name="process"/> (oder nur der von
    /// <paramref name="target"/>) stellen vor ihrer nächsten Rückkehr in den Ring 3 zu; <see cref="UserMode.RequestWork"/> stößt ihre CPU an,
    /// wenn der Merker neu ist. Wer zuerst zurückkehrt, nimmt das Signal, die anderen finden nichts (Maske und Anhängiges stehen im Prozess).
    /// Der aufrufende Thread nicht: Er stellt nach seinem Aufruf ohnehin zu. Ohne Sperre und ohne Allokation, wie <see cref="CurrentBridge"/>.
    /// </summary>
    private static void RequestSignalWork(Running run, LinuxUserProcess process, LinuxThread? target)
    {
        SchedulerThread? me = FaultIsolation.CurrentSchedulerThread();
        Bridge?[] threads = run.Threads;
        int used = Math.Min(Volatile.Read(ref run.ThreadsUsed), threads.Length);
        for (int i = 0; i < used; i++)
        {
            Bridge? b = Volatile.Read(ref threads[i]);
            if (b == null || !ReferenceEquals(b.Process, process) || (target != null && !ReferenceEquals(b.Linux, target)))
            {
                continue;
            }

            SchedulerThread? sched = Volatile.Read(ref b.Sched);
            if (sched != null && !ReferenceEquals(sched, me))
            {
                UserMode.RequestWork(sched);
            }
        }
    }

    /// <summary>
    /// V18: Vor dem Rücksprung die wartenden Signale mit Handler anspringen (Rahmen auf dem Benutzerstapel, LinuxSignals.cs). Das
    /// fxsave-Abbild des Threads liegt direkt unter dem Rahmen (UserMode.s: <c>sub rsp, FPU_SIZE; fxsave64 [rsp]</c>, frame = rsp davor),
    /// fxrstor64 lädt es beim Rücksprung. Endet der Prozess dabei (SIGSEGV), verlässt der Thread den Ring 3 über OnExit.
    /// </summary>
    private static void DeliverSignals(Bridge me, UserFrame* frame, in SyscallArgs call, long result, long takenBefore)
    {
        LinuxUserProcess process = me.Process;
        if (!process.SignalWaiting && result != -LinuxSignalFrame.EPIPE && result != -LinuxSyscalls.EINTR)
        {
            return; // der häufige Fall ohne Kopien
        }

        LinuxUserRegs regs = ToRegs(frame);
        LinuxSignalFrame.AfterSyscall(process, ref regs, new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize),
            call, result, takenBefore);
        FromRegs(frame, regs);
    }

    private static void SignalReturn(Bridge me, UserFrame* frame)
    {
        LinuxUserRegs regs = ToRegs(frame);
        var fpu = new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        if (!LinuxSignalFrame.Return(me.Process, ref regs, fpu))
        {
            me.Process.ForceSegv();
            return;
        }

        if (LinuxSignalFrame.NonCanonicalStack(regs))
        {
            me.Process.ForceBus();
            return;
        }

        // V45: rcx und r11 aus dem Rahmen gelten; trägt er sie nicht als RIP und RFLAGS (Rahmen einer Ausnahme, V24), kehrt
        // UserMode.s per iretq zurück statt per sysretq (Cosmos-Patch sigreturn-iretq).
        FromRegs(frame, regs);
        DeliverSignals(me, frame, new SyscallArgs { Number = -1 }, 0, 0);
    }

    private static LinuxUserRegs ToRegs(UserFrame* f) => new()
    {
        R8 = f->R8, R9 = f->R9, R10 = f->R10, R11 = f->R11, R12 = f->R12, R13 = f->R13, R14 = f->R14, R15 = f->R15,
        Rdi = f->Rdi, Rsi = f->Rsi, Rbp = f->Rbp, Rbx = f->Rbx, Rdx = f->Rdx, Rax = f->Rax, Rcx = f->Rcx,
        Rsp = f->Rsp, Rip = f->Rip, Rflags = f->Rflags,
    };

    // CS und SS bleiben die des Kernels; UserMode.Prepare prüft RIP, RSP und RFLAGS vor dem Rücksprung (ungültig: der Thread endet).
    private static void FromRegs(UserFrame* f, in LinuxUserRegs r)
    {
        f->R8 = r.R8;
        f->R9 = r.R9;
        f->R10 = r.R10;
        f->R11 = r.R11;
        f->R12 = r.R12;
        f->R13 = r.R13;
        f->R14 = r.R14;
        f->R15 = r.R15;
        f->Rdi = r.Rdi;
        f->Rsi = r.Rsi;
        f->Rbp = r.Rbp;
        f->Rbx = r.Rbx;
        f->Rdx = r.Rdx;
        f->Rax = r.Rax;
        f->Rcx = r.Rcx;
        f->Rsp = r.Rsp;
        f->Rip = r.Rip;
        f->Rflags = r.Rflags;
    }

    /// <summary>
    /// V15: Ende der vfork-Phase (execve oder exit des Kinds). Der Thread läuft als Elternthread weiter: dessen Register aus clone, rax
    /// die PID des Kinds, seine FS-Basis. Das vfork-Objekt gibt nur seine Tabelle ab, Speicher und offene Dateien gehören dem Elternprozess.
    /// </summary>
    private static void ResumeParent(Bridge me, UserFrame* frame)
    {
        LinuxUserProcess child = me.Process;
        me.Resume = false;
        *frame = me.VforkFrame;
        frame->Rax = (ulong)child.Pid;
        me.Process = me.VforkParent!;
        me.Linux = me.VforkThread!;
        me.VforkParent = null;
        me.VforkThread = null;
        UserMode.SetFsBase(me.Linux.FsBase);
        child.Release();
    }

    /// <summary>Hooks eines Prozesses im Kernel (erster Prozess und jedes Abbild nach execve).</summary>
    private static void Wire(Running run, UserPageTable table, LinuxUserProcess process)
    {
        process.OnFsBase = UserMode.SetFsBase;
        process.CurrentThreadSource = () => CurrentBridge(run)?.Linux ?? process.MainThread;
        process.StartThread = child => StartChild(run, table, process, child);
        process.OnThreadExit = (_, code) => UserMode.LeaveCurrent((ulong)code);
        process.OnSignalPending = target => RequestSignalWork(run, process, target);
        process.OnOomVictim = (victim, frames) =>
        {
            ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded();
            Serial("LINUXRUN OOM pid " + victim.Pid + " " + victim.ExePath + " "
                + (frames * (long)AddressSpaceMap.PageSize >> 20) + " MiB privat, angefordert von pid " + process.Pid + " " + process.ExePath + ", frei "
                + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20) + " MiB, Reserve "
                + (UserPageTable.ReservedPages * AddressSpaceMap.PageSize >> 20) + " MiB");
        };
        process.OnMemoryLimit = (frames, files) =>
        {
            ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded();
            Serial("LINUXRUN LIMIT pid " + process.Pid + " " + process.ExePath + " "
                + (frames * (long)AddressSpaceMap.PageSize >> 20) + " MiB privat, " + (files * (long)AddressSpaceMap.PageSize >> 20)
                + " MiB memfd, Grenze " + (process.MaxBytes >> 20) + " MiB je Prozess"
                + ((ulong)(frames + files) * AddressSpaceMap.PageSize < process.MaxBytes ? ", erreicht vom Erzeuger einer fremden memfd" : "") + ", frei "
                + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20) + " MiB");
        };
        process.StartVfork = (child, stack) => StartVfork(run, child, stack);
        process.CreatePages = () =>
        {
            UserPageTable? created = UserPageTable.TryCreate();
            return created == null ? null : new CosmosUserPages(created);
        };
        process.StartExec = (next, image) => StartExec(run, next, image);
        process.ReplaceImage = (next, image) => ReplaceImage(run, next, image);
        process.StartFork = (child, stack) => StartFork(run, child, stack);
    }

    /// <summary>
    /// V21 fork: <paramref name="child"/> (Adressraum schon kopiert) auf eigenem Kernelthread mit eigener Seitentabelle. Er betritt den Ring 3
    /// wie ein Thread aus clone am <c>syscall</c> des Elternthreads und übernimmt beim ersten Aufruf dessen Register (rax 0, Stack aus clone)
    /// und FPU-Zustand (<see cref="Bridge.Pending"/>); der Befehl liegt im Kind an derselben Adresse, weil der Code mitkopiert ist.
    /// </summary>
    private static bool StartFork(Running run, LinuxUserProcess child, ulong stack)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null || me.Frame->Rip < 2)
        {
            return false;
        }

        var table = ((CosmosUserPages)child.Pages).Table;
        Wire(run, table, child);
        child.OnExit = code =>
        {
            UserMode.LeaveCurrent((ulong)code);
            LeaveProcess(run, child, CurrentBridge(run), (ulong)code);
        };
        child.OnKilled = code => LeaveProcess(run, child, CurrentBridge(run), (ulong)code);
        var b = new Bridge
        {
            Linux = child.MainThread, Process = child, Start = *me.Frame, Pending = true, EntryRip = me.Frame->Rip - 2,
            StartFpu = new byte[LinuxSignalFrame.FpuSize],
        };
        b.Start.Rax = 0;
        if (stack != 0)
        {
            b.Start.Rsp = stack;
        }

        new ReadOnlySpan<byte>((byte*)me.Frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize).CopyTo(b.StartFpu);
        if (!TakeSlot(run, b))
        {
            return false;
        }

        child.MainThread.Host = b;
        try
        {
            new Thread(() => ProcessBody(run, table, child, b, b.EntryRip, b.Start.Rsp, child.MainThread.FsBase)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    /// <summary>
    /// V19 execve ohne vfork: Der aufrufende Thread (der einzige des Prozesses) läuft ab dem Rücksprung als <paramref name="next"/> weiter, auf
    /// dessen Seitentabelle am Einsprung des Abbilds: Register null außer RIP, RSP und RFLAGS (IF), FS-Basis 0, FPU im Grundzustand. Ist der
    /// alte Prozess der erste des Laufs, wird <paramref name="next"/> es (Ende, Status, Abbruch des Laufs). Die alte Tabelle ist danach an
    /// keinen Thread mehr gebunden, ihr Prozess gibt sie frei.
    /// </summary>
    private static bool ReplaceImage(Running run, LinuxUserProcess next, UserImage image)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null)
        {
            return false;
        }

        LinuxUserProcess old = me.Process;
        var table = ((CosmosUserPages)next.Pages).Table;
        Wire(run, table, next);
        if (ReferenceEquals(old, run.Process))
        {
            next.OnExit = code =>
            {
                UserMode.LeaveCurrent((ulong)code);
                LeaveAll(run, CurrentBridge(run), (ulong)code);
            };
            next.OnKilled = code => LeaveAll(run, CurrentBridge(run), (ulong)code);
            Volatile.Write(ref run.Process, next);
        }
        else
        {
            next.OnExit = code =>
            {
                UserMode.LeaveCurrent((ulong)code);
                LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
            };
            next.OnKilled = code => LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
        }

        // Erst die neue Bindung, dann der Wechsel der Brücke: Ein Seitenfehler danach geht an den Prozess, dessen Tabelle geladen ist.
        UserPageTable.UnbindCurrentThread();
        table.BindToCurrentThread();
        me.Process = next;
        me.Linux = next.MainThread;
        UserMode.SetFsBase(0);

        // Nur die Register des Programms; CS, SS und die Felder des Einsprungs bleiben (UserMode.Prepare prüft sie beim Rücksprung).
        UserFrame* f = me.Frame;
        FromRegs(f, new LinuxUserRegs { Rip = image.Entry, Rsp = image.StackPointer, Rflags = 0x202 });

        // fxsave-Abbild unter dem Frame (UserMode.s): FCW 0x37F, MXCSR 0x1F80 wie nach FNINIT/Linux fpu__clear; MXCSR_MASK bleibt.
        var fpu = new Span<byte>((byte*)f - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        fpu[..24].Clear();
        fpu[32..].Clear();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(fpu, 0x37F);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(fpu[24..], 0x1F80);
        return true;
    }

    /// <summary>
    /// V15 vfork: Der aufrufende Thread läuft ab dem Rücksprung als <paramref name="child"/> weiter (rax 0, Stack aus clone). Der
    /// Elternthread ist damit blockiert, wie Linux es für CLONE_VFORK verlangt, ohne einen zweiten Kernelthread auf demselben Speicher.
    /// </summary>
    private static bool StartVfork(Running run, LinuxUserProcess child, ulong stack)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null)
        {
            return false;
        }

        me.VforkFrame = *me.Frame;
        if (stack != 0)
        {
            me.Frame->Rsp = stack;
        }

        child.OnFsBase = UserMode.SetFsBase;
        child.CurrentThreadSource = () => CurrentBridge(run)?.Linux ?? child.MainThread;
        child.OnSignalPending = target => RequestSignalWork(run, child, target);
        child.CreatePages = () =>
        {
            UserPageTable? created = UserPageTable.TryCreate();
            return created == null ? null : new CosmosUserPages(created);
        };
        child.StartExec = (next, image) => StartExec(run, next, image);

        // exit vor execve: kein Verlassen des Ring 3, der Thread kehrt nach dem Aufruf als Elternthread zurück.
        child.OnExit = _ =>
        {
            child.ReportEnd(child.WaitStatusOf(9));
            me.Resume = true;
        };
        me.VforkParent = me.Process;
        me.VforkThread = me.Linux;
        me.Process = child;
        me.Linux = child.MainThread;
        return true;
    }

    /// <summary>
    /// V15 execve im vfork-Kind: das neue Abbild auf eigenem Kernelthread mit eigener Seitentabelle; der aufrufende Thread kehrt nach dem
    /// Aufruf als Elternthread zurück (auch wenn kein Thread startet, dann endet das Kind mit SIGKILL).
    /// </summary>
    private static bool StartExec(Running run, LinuxUserProcess next, UserImage image)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.VforkParent == null)
        {
            return false;
        }

        me.Resume = true;
        var table = ((CosmosUserPages)next.Pages).Table;
        Wire(run, table, next);
        next.OnExit = code =>
        {
            UserMode.LeaveCurrent((ulong)code);
            LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
        };
        next.OnKilled = code => LeaveProcess(run, next, CurrentBridge(run), (ulong)code); // kill aus einem anderen Prozess
        var b = new Bridge { Linux = next.MainThread, Process = next };
        if (!TakeSlot(run, b))
        {
            return false;
        }

        try
        {
            new Thread(() => ProcessBody(run, table, next, b, image.Entry, image.StackPointer, 0)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    /// <summary>
    /// Kernelthread eines Prozesses nach execve (am Einsprung des Abbilds) oder fork (V21: am <c>syscall</c> des Elternthreads, siehe
    /// <see cref="StartFork"/>): Ring 3, dann auf die eigenen Threads warten, Ende melden, aufräumen.
    /// </summary>
    private static void ProcessBody(Running run, UserPageTable table, LinuxUserProcess process, Bridge b, ulong entry, ulong stack, ulong fsBase)
    {
        bool bound = false;
        try
        {
            Volatile.Write(ref b.Sched, FaultIsolation.CurrentSchedulerThread());
            BindCpuTime(b);
            table.BindToCurrentThread();
            bound = true;
            UserMode.SetFsBase(fsBase);
            Interlocked.MemoryBarrier();

            // kill vor dem Start (etwa während vfork angekommen): ExitCode steht schon, der Ring 3 bleibt zu.
            if (!run.Cancelled && process.ExitCode == null)
            {
                UserMode.Enter(entry, stack);
                if (b.Fault)
                {
                    ReportFault(b.Process, b);
                    b.Process.RecordFault(b.FaultSignal);
                }
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
        }
        finally
        {
            process = b.Process; // V19: execve ohne vfork ersetzt den Prozess auf diesem Thread
            PassOnSignals(run, process);

            // Wie WaitForThreads, nur für diesen Prozess: erst wenn kein eigener Thread mehr läuft, darf der Adressraum weg.
            while (HasOtherThreads(run, process, b))
            {
                LeaveProcess(run, process, b, Killed);
                Thread.Sleep(SleepSlice);
            }

            process.ThreadGone(b.Linux);
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            try
            {
                process.ReleaseMemoryBeforeReport(); // V50: erst der Speicher, dann der Zombie (wie exit_mm vor exit_notify)

                // N4-S2: Seit dem Cosmos-Abschuss sollte die Tabelle kein Aufheben mehr ablehnen; kommt es doch vor, steht es im Protokoll.
                int refused = process.RefusedUnmaps;
                if (refused > 0)
                {
                    Serial("[linux-run] pid " + process.Pid + " Tabelle lehnte Aufheben ab: " + refused + " Seiten");
                }
            }
            catch (Exception exception)
            {
                run.Error ??= exception.GetType().Name + ": " + exception.Message;
            }
            finally
            {
                // V50 P3: Ende melden, Ids und Slot freigeben, auch wenn das Schließen einer Datei geworfen hat.
                try
                {
                    try
                    {
                        process.ReportEnd(process.WaitStatusOf(9));
                    }
                    finally
                    {
                        process.Destroy(); // auch wenn ReportEnd wirft, sonst leaken die Ids
                    }
                }
                finally
                {
                    ReleaseSlot(run, b);
                }
            }

            if (FrameReclaim.ShouldCollectAtExit(UserPageTable.FreePages, UserPageTable.TotalPages, UserPageTable.ReservedPages))
            {
                GC.Collect();
            }
        }
    }

    private static bool HasOtherThreads(Running run, LinuxUserProcess process, Bridge self)
    {
        for (int i = 0; i < run.Threads.Length; i++)
        {
            Bridge? other = Volatile.Read(ref run.Threads[i]);
            if (other != null && other != self && ReferenceEquals(other.Process, process))
            {
                return true;
            }
        }

        return false;
    }

    [UnmanagedCallersOnly]
    private static int OnFault(UserFrame* frame, ulong vector, ulong error, ulong address)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);
        if (run == null || me == null)
        {
            return 0;
        }

        bool busError = false; // V30-P3: Dateiseite nicht lesbar, Linux schickt SIGBUS statt SIGSEGV
        bool outOfMemory = false; // V43: kein Frame mehr (Kernel-Reserve), Linux beendet mit SIGKILL (OOM-Killer)
        try
        {
            // Im vfork-Kind leitet der Prozess an den Speicher des Elternprozesses weiter (V15).
            if (vector == PageFault && me.Process.HandlePageFault(address, error, out busError, out outOfMemory))
            {
                return 1;
            }
        }
        catch (Exception exception)
        {
            run.Error = exception.GetType().Name + ": " + exception.Message;
        }

        // Abbruch (Zeitlimit, Strg+C) während eines Fehlers: kein Handler mehr und keine Ausnahme melden, der Lauf endet als Abbruch (sonst
        // meldete Describe eine Ausnahme, etwa bei einem Handler, der den Befehl endlos wiederholt).
        // #967: Ebenso in einem Prozess, der schon beendet ist (etwa das Opfer des Speichermangels): sein Status steht fest.
        if (run.Cancelled || (outOfMemory && me.Process.ExitCode != null))
        {
            return 0;
        }

        // V24: Hat der Prozess einen Handler für das Signal, läuft er statt des Prozessendes (Linux force_sig_fault). Nicht im vfork-Kind:
        // Es läuft auf dem Kernelthread und im Speicher des Elternprozesses, ein Handler mit siglongjmp darin bliebe ungeprüft.
        ulong faultRip = frame->Rip; // DeliverFault setzt den Rahmen auf den Handler
        try
        {
            // V43: Ohne Speicher kein Handler: Er bräuchte selbst Seiten (Stack, Absturzbericht), SIGKILL lässt sich nicht abfangen.
            if (!outOfMemory && !me.Process.InVfork && DeliverFault(me, frame, vector, error, address, busError))
            {
                // Nur merken (kein Protokoll im Ausnahmehandler); Fault bleibt false, der Thread läuft im Handler weiter.
                me.FaultVector = vector;
                me.FaultSignal = busError ? LinuxFault.SigBus : SignalOf(vector);
                me.FaultError = error;
                me.FaultAddress = address;
                me.FaultRip = faultRip;
                me.FaultReportPending = true;
                return 1;
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
        }

        // V15: Eine Ausnahme in einem Kindprozess (nach execve) beendet nur ihn; sein Thread meldet sie nach dem Verlassen.
        // Im vfork-Kind (vor execve) bricht sie den ganzen Lauf ab: Der Thread trägt die Register des blockierten Elternthreads.
        int signal = outOfMemory ? LinuxFault.SigKill : busError ? LinuxFault.SigBus : SignalOf(vector);
        me.Fault = true;
        me.FaultVector = vector;
        me.FaultSignal = signal;
        me.FaultError = error;
        me.FaultAddress = address;
        me.FaultRip = frame->Rip;
        if (!ReferenceEquals(me.Process, run.Process) && !me.Process.InVfork)
        {
            return 0;
        }

        run.Fault = true;
        run.FaultVector = vector;
        run.FaultSignal = signal;
        run.FaultError = error;
        run.FaultAddress = address;
        run.FaultRip = frame->Rip;
        return 0;
    }

    /// <summary>
    /// V24: Signalrahmen für eine Ausnahme. Das fxsave-Abbild liegt wie beim Aufruf direkt unter dem Frame: Der Interrupt-Stub von Cosmos
    /// sichert es dort (ThreadContext.Fpu vor R15, Interrupts.s fxsave64/fxrstor64), der Frame ist der IRQContext ab R15. Was hier hineinkommt,
    /// lädt der Rücksprung des Stubs, ebenso die geänderten Register (UserModeX64.PrepareReturn prüft sie vorher).
    /// </summary>
    private static bool DeliverFault(Bridge me, UserFrame* frame, ulong vector, ulong error, ulong address, bool busError)
    {
        LinuxUserProcess process = me.Process;
        var fpu = new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        bool mapped = vector == PageFault && process.HasMapping(address);
        LinuxFault fault = LinuxFault.Of(vector, error, address, frame->Rip, mapped, fpu, busError);
        LinuxUserRegs regs = ToRegs(frame);
        if (!LinuxSignalFrame.DeliverFault(process, ref regs, fpu, fault))
        {
            return false;
        }

        FromRegs(frame, regs);
        return true;
    }

    /// <summary>
    /// V38: Eine Ausnahme ohne Handler beendet einen Kindprozess sonst still (nur der Wartestatus des Elternprozesses trägt das Signal).
    /// Eine Zeile ins serielle Protokoll mit Prozess, Thread, Vektor, Fehlercode, Adresse und RIP samt Ort (Bibliothek+Versatz). Läuft im
    /// Threadkontext nach dem Verlassen des Ring 3 (OnFault darf weder allokieren noch protokollieren); der Adressraum lebt noch, denn er
    /// wird erst nach dem letzten Thread des Prozesses freigegeben. Der Hauptprozess des Laufs meldet seine Ausnahme schon über Describe.
    /// </summary>
    private static void ReportFault(LinuxUserProcess process, Bridge b, bool handled = false)
    {
        try
        {
            Serial((handled ? "LINUXRUN FAULT HANDLER pid " : "LINUXRUN FAULT pid ") + process.Pid + " tid " + b.Linux.Tid + " " + process.ExePath + " signal " + b.FaultSignal
                + " Ausnahme " + b.FaultVector + " Fehlercode 0x" + b.FaultError.ToString("x") + " Adresse 0x" + b.FaultAddress.ToString("x")
                + " (" + process.DescribeAddress(b.FaultAddress) + ") RIP 0x" + b.FaultRip.ToString("x") + " (" + process.DescribeAddress(b.FaultRip) + ")");
        }
        catch (Exception)
        {
            // Nur Diagnose: Ein Fehler beim Beschreiben darf das Prozessende nicht verhindern.
        }
    }
}
#endif
