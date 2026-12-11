using System;
using System.Diagnostics;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.Threading;
// Cosmos.Kernel.System.Threading hat eine gleichnamige oeffentliche CpuSet; IScheduler.SelectCpu verlangt die des Kerns.
using CpuSet = Cosmos.Kernel.Core.Scheduler.CpuSet;

#pragma warning disable COSMOS0001

namespace ProjektZeh.Scheduling;

/// <summary>
/// Cosmos-Adapter des Klassenschedulers: die einzige Datei mit <see cref="IScheduler"/>-Signaturen. Die Policy liegt in
/// <see cref="ClassRunQueues{T}"/> (hostgetestet); Etappe 5 passt nur diesen Adapter an die neue Schnittstelle an.
/// Ab Etappe 5 (Upstream 5b) ist die Hauptschleife ein normaler Thread der Klasse Interaktiv; die Policy sieht nie einen Idle-Thread.
/// </summary>
/// <param name="cpu0ServicesFirst">Versuch #1173: an CPU 0 gebundene Threads beginnen in Klasse Interaktiv.</param>
/// <param name="nudgeStalledTicks">#727: CPUs ohne Tick anstossen (<see cref="StalledTickWatch"/>); der Kernel setzt es nur unter VMware.</param>
internal sealed class CosmosClassScheduler(CpuTopology topology, bool nudgeStalledTicks, bool cpu0ServicesFirst = false) : IScheduler, IVoluntaryMove, ITickObserver
{
    // Yielded und PickFailed haben keinen Fehlerweg; die Kapazitaet je Klasse muss die Threadzahl decken (Cosmos kennt kein Mehr).
    private const int CapacityPerClass = SchedulerThread.MaxThreadCount;
    private const int TraceLength = 128;

    /// <summary>
    /// Zustand je CPU: Queues, Auswahlspur und Verdraengungen. Nur unter der Queue-Sperre dieser CPU geschrieben; ausgenommen
    /// TickWatch und MoveProposed, die diese CPU in ihrem Timer-Interrupt auch ohne Sperre benutzt.
    /// </summary>
    private sealed class CpuQueues(ClassRunQueues<SchedulerThread> queues, StalledTickWatch? tickWatch)
    {
        public readonly ClassRunQueues<SchedulerThread> Queues = queues;
        public readonly StalledTickWatch? TickWatch = tickWatch;
        public readonly uint[] Trace = new uint[TraceLength];
        public int TraceNext;
        public int TraceCount;
        public ulong Preemptions;
        public ulong BusyNs;
        // SelectMoveTarget hat dem Laufenden in diesem Tick ein Ziel genannt. Nur diese CPU, in ihrem Timer-Interrupt; die Auswahl
        // desselben Interrupts verbraucht es.
        public bool MoveProposed;
    }

    // Beginnt mit dem ersten Typzugriff (praktisch die Registrierung des Schedulers), nicht mit dem Boot.
    private static readonly long startTimestamp = Stopwatch.GetTimestamp();

    internal static ulong TickNs => ClassRunQueues<SchedulerThread>.TickNs;

    public string Name => "ZehOS Klassen";
    internal CpuTopology Topology { get; } = topology;
    internal bool NudgesStalledTicks => nudgeStalledTicks;

    // Allokation ist nur hier, in ShutdownCpu und in OnThreadCreate erlaubt (IScheduler-Vertrag, Upstream 5b).
    public void InitializeCpu(PerCpuState state)
    {
        var queues = new ClassRunQueues<SchedulerThread>(CapacityPerClass, thread => thread.SchedulerData as ClassThreadState);
        state.SchedulerData = new CpuQueues(queues, nudgeStalledTicks ? new StalledTickWatch(Topology.CpuCount) : null);
    }

    public void ShutdownCpu(PerCpuState state)
    {
        state.SchedulerData = null;
    }

    // Die Policy sieht nie einen Idle-Thread (Upstream 5b); die Hauptschleife ist ein normaler Thread.
    public void OnThreadCreate(PerCpuState state, SchedulerThread thread)
    {
        var created = new ClassThreadState();
        // Versuch #1173: Treiberarbeiter, Alarm und Finalizer bindet Cosmos an CPU 0. Rechnen dort Programme (Normal), warteten sie
        // bis zu einer ganzen Scheibe (20 ms); als Interaktiv verdraengen sie beim Wecken sofort.
        if (cpu0ServicesFirst && thread.Affinity.Count == 1 && thread.Affinity.Contains(0)) created.Class = ThreadClass.Interactive;
        thread.SchedulerData = created;
    }

    public void OnThreadReady(PerCpuState state, SchedulerThread thread)
    {
        if (thread.SchedulerData is ClassThreadState ready) ready.ReadyAt = Stopwatch.GetTimestamp();
        Cpu(state)?.Queues.Ready(thread);
    }

    public void OnThreadBlocked(PerCpuState state, SchedulerThread thread) => Cpu(state)?.Queues.Blocked(thread);

    public void OnThreadYield(PerCpuState state, SchedulerThread thread)
    {
        Cpu(state)?.Queues.Yielded(thread);
    }

    public void OnThreadExit(PerCpuState state, SchedulerThread thread)
    {
        Cpu(state)?.Queues.Blocked(thread);
        thread.SchedulerData = null;
    }

    /// <summary>
    /// Unter der Queue-Sperre. null heisst laut Vertrag: der Laufende behaelt die CPU, sonst laeuft der Idle-Thread. Liefert die
    /// Policy den Laufenden zurueck, wird daraus null, damit der Mechanismus ihn nicht als neuen Thread behandelt.
    /// </summary>
    public SchedulerThread? PickNext(PerCpuState state)
    {
        if (Cpu(state) is not { } cpu) return null;
        var current = state.CurrentThread;
        // Wer die CPU verlassen muss (freiwilliger Umzug, Affinitaet), gilt nicht als Laufender: Behielte ihn die Policy bis zum Ende
        // seiner Scheibe, fiele die CPU trotz Wartender auf den Idle-Thread.
        bool leaves = cpu.MoveProposed || current?.Affinity.Contains(state.CpuId) == false;
        cpu.MoveProposed = false;
        var running = !leaves && current is { State: SchedulerThreadState.Running, IsIdle: false } ? current : null;
        // Ein Thread, der per Thread.Yield abgibt, kommt hinten wieder an (Cosmos-Patch yield-now, PerCpuState.SwitchIsYield).
        var next = cpu.Queues.Pick(running, state.SwitchIsYield);
        if (next == null || ReferenceEquals(next, running)) return null;
        if (next.SchedulerData is ClassThreadState { ReadyAt: not 0 } woken) RecordWake(next, woken);
        // E6-B: die CPU, auf der er zuletzt lief, ist der Cache-Hinweis fuer ClassPlacement.SelectCpu.
        if (next.SchedulerData is ClassThreadState nextState && nextState.LastCpu != (int)state.CpuId)
        {
            nextState.LastCpu = (int)state.CpuId;
            // #674 V2: Grundlage fuer die Mindestlaufzeit vor einem freiwilligen Umzug.
            nextState.OnCpuSince = Stopwatch.GetTimestamp();
        }
        cpu.Trace[cpu.TraceNext] = next.Id;
        cpu.TraceNext = (cpu.TraceNext + 1) % TraceLength;
        if (cpu.TraceCount < TraceLength) cpu.TraceCount++;
        return next;
    }

    // Messung #1173: Verzug vom Wecken bis zur Auswahl in us; Gruppe 0 = an CPU 0 gebundene Dienste, 1 = Interaktiv sonst, 2 = Rest.
    private static readonly long[] wakeCount = new long[3], wakeSum = new long[3], wakeMax = new long[3], wakeLate1 = new long[3], wakeLate10 = new long[3];
    private static ulong[] loadBusy = [];
    private static void RecordWake(SchedulerThread thread, ClassThreadState state)
    {
        long us = (Stopwatch.GetTimestamp() - state.ReadyAt) * 1_000_000 / Stopwatch.Frequency;
        state.ReadyAt = 0;
        int g = thread.Affinity.Count == 1 && thread.Affinity.Contains(0) ? 0 : state.Class == ThreadClass.Interactive ? 1 : 2;
        System.Threading.Interlocked.Increment(ref wakeCount[g]);
        System.Threading.Interlocked.Add(ref wakeSum[g], us);
        if (us > wakeMax[g]) wakeMax[g] = us;
        if (us >= 1000) System.Threading.Interlocked.Increment(ref wakeLate1[g]);
        if (us >= 10000) System.Threading.Interlocked.Increment(ref wakeLate10[g]);
    }

    /// <summary>Messung #1173: Last je CPU und Weckverzug seit dem letzten Aufruf; Thread-Kontext.</summary>
    public static string MeasureLine(long spanUs)
    {
        var t = new System.Text.StringBuilder("CPU0LAST");
        if (loadBusy.Length != KernelCpus.Count) loadBusy = new ulong[KernelCpus.Count];
        for (uint c = 0; c < (uint)KernelCpus.Count; c++)
        {
            if (Snapshot(c) is not { } s) continue;
            t.Append(" cpu").Append(c).Append('=').Append((long)(s.BusyNs - loadBusy[c]) / 10 / Math.Max(spanUs, 1)).Append('%');
            loadBusy[c] = s.BusyNs;
        }
        string[] names = ["dienste", "interaktiv", "rest"];
        for (int g = 0; g < 3; g++)
        {
            long n = System.Threading.Interlocked.Exchange(ref wakeCount[g], 0), sum = System.Threading.Interlocked.Exchange(ref wakeSum[g], 0);
            t.Append(" | ").Append(names[g]).Append(" n=").Append(n).Append(" mittel_us=").Append(n == 0 ? 0 : sum / n)
                .Append(" max_us=").Append(System.Threading.Interlocked.Exchange(ref wakeMax[g], 0))
                .Append(" ab1ms=").Append(System.Threading.Interlocked.Exchange(ref wakeLate1[g], 0))
                .Append(" ab10ms=").Append(System.Threading.Interlocked.Exchange(ref wakeLate10[g], 0));
        }
        return t.ToString();
    }

    public void OnPickFailed(PerCpuState state, SchedulerThread thread) => Cpu(state)?.Queues.PickFailed(thread);

    /// <summary>
    /// #727: Jeder Tick jeder CPU, auch auf dem Idle-Thread. Im IRQ ohne Sperre: Zaehler und laufende Threads fremder CPUs sind
    /// Schnappschuesse, keine Allokation. Ohne VMware (TickWatch null) nur die Typpruefung.
    /// </summary>
    public void OnCpuTick(PerCpuState state, PerCpuState[] allCpuStates)
    {
        if (Cpu(state)?.TickWatch is not { } watch) return;
        int count = Math.Min(allCpuStates.Length, watch.CpuCount);
        for (int i = 0; i < count; i++)
        {
            if (i == (int)state.CpuId || allCpuStates[i] is not { } other) continue;
            bool runsThread = other.CurrentThread is { IsIdle: false, State: SchedulerThreadState.Running };
            if (watch.Observe(i, other.TickCount, runsThread)) SchedulerManager.Nudge((uint)i);
        }
    }

    public bool OnTick(PerCpuState state, SchedulerThread current, ulong elapsedNs)
    {
        if (Cpu(state) is not { } cpu) return false;
        current.TotalRuntime += elapsedNs;
        // Last in echten Nanosekunden (unabhaengig von der Tickrate); der Idle-Thread zaehlt nicht, falls Cosmos ihn doch meldet.
        if (!current.IsIdle) cpu.BusyNs += elapsedNs;
        if (!cpu.Queues.Tick(current, elapsedNs)) return false;
        cpu.Preemptions++;
        return true;
    }

    // Groesste CPU-Zahl, fuer die SelectCpu und Balance ihre Spannen auf dem Stack anlegen. Beide laufen auch im IRQ auf dem
    // Interruptstapel; darueber gilt der Rueckfall (eigene CPU, sonst die erste erlaubte) bzw. kein Ausgleich.
    private const int MaxPlacedCpus = 64;

    /// <summary>
    /// E6-B: Platzierung nach <see cref="ClassPlacement.SelectCpu"/> mit Topologie, Klassen der laufenden Threads und Wartenden.
    /// Ohne Queue-Sperre, auch aus dem IRQ: nicht allokieren, nichts sperren, nichts werfen. Laufende Threads und Queue-Laengen
    /// fremder CPUs sind Schnappschuesse; Cosmos prueft die Antwort gegen die erlaubte Menge.
    /// </summary>
    public uint SelectCpu(SchedulerThread thread, PerCpuState[] cpus, CpuSet allowed)
    {
        uint fallback = allowed.Contains(thread.CpuId) ? thread.CpuId : allowed.First;
        int count = cpus.Length;
        // Weicht die gelesene Topologie von der Zahl der verwalteten CPUs ab, wuerde ClassPlacement werfen.
        if (count != Topology.CpuCount || count > MaxPlacedCpus) return fallback;
        Span<bool> allowedByCpu = stackalloc bool[count];
        Span<ThreadClass?> running = stackalloc ThreadClass?[count];
        Span<int> queued = stackalloc int[count];
        bool any = false;
        for (int i = 0; i < count; i++)
        {
            allowedByCpu[i] = allowed.Contains((uint)i);
            any |= allowedByCpu[i];
            var state = cpus[i];
            var current = state?.CurrentThread;
            // Ein beendeter Thread bleibt bis zum naechsten Wechsel CurrentThread (bis zu einem Tick), rechnet aber nicht mehr. Zaehlte
            // er als laufend, landete ein neuer Thread hinter einem Interaktiv-Thread, obwohl diese CPU frei ist. Das Wecken dort
            // loest ueber den Reschedule-Interrupt sofort den Wechsel aus.
            running[i] = current == null || current.IsIdle || current.State == SchedulerThreadState.Dead ? null
                : current.SchedulerData is ClassThreadState runningState ? runningState.Class : ThreadClass.Normal;
            queued[i] = state != null && Cpu(state) is { } cpu ? cpu.Queues.Waiting : 0;
        }
        if (!any) return fallback;
        var own = thread.SchedulerData as ClassThreadState;
        int selected = ClassPlacement.SelectCpu(Topology, own?.Class ?? ThreadClass.Normal, own?.LastCpu ?? -1, allowedByCpu, running, queued);
        return selected >= 0 ? (uint)selected : fallback;
    }

    /// <summary>
    /// Unter beiden Queue-Sperren. Ready: steht auf der Quelle und zieht um. Running: in keiner Struktur (Verdraengung beim
    /// Wechsel) und wird danach ohne OnThreadReady Ready, deshalb hier auf dem Ziel einreihen.
    /// </summary>
    public void OnThreadMigrate(SchedulerThread thread, PerCpuState fromState, PerCpuState toState)
    {
        // #674 V2: jeder Umzug (auch Ausgleich und Verdraengung) sperrt den naechsten freiwilligen fuer MinSinceMove.
        if (thread.SchedulerData is ClassThreadState moved) moved.MovedAt = Stopwatch.GetTimestamp();
        if (thread.State == SchedulerThreadState.Ready) OnThreadBlocked(fromState, thread);
        OnThreadReady(toState, thread);
    }

    /// <summary>
    /// E6-B: Eine CPU ohne eigene Arbeit zieht den vordersten verschiebbaren Thread der hoechsten Klasse einer anderen CPU, in der
    /// Reihenfolge von <see cref="ClassPlacement.StealOrder"/> (Geschwister, Verbund, Rest). Im IRQ ohne Sperre gerufen: nimmt je
    /// fremde CPU deren Sperre, nie zwei zugleich und nie die eigene, und nennt nur einen Thread, der unter dieser Sperre gelesen
    /// wurde. Cosmos prueft die Antwort unter beiden Sperren erneut. Keine Allokation.
    /// </summary>
    public SchedulerThread? Balance(PerCpuState state, PerCpuState[] allCpuStates)
    {
        if (Cpu(state) is not { } own || own.Queues.Waiting > 0) return null;
        // Wie Stride: nur eine CPU ohne Arbeit zieht. Der periodische Aufruf aus dem Tick kommt auch, waehrend hier ein Thread
        // weiterlaeuft; ein Zug dann tauschte bei jedem Aufruf wartende Threads zwischen Nachbarn hin und her.
        if (state.CurrentThread is { IsIdle: false, State: SchedulerThreadState.Running }) return null;
        int count = allCpuStates.Length;
        int self = (int)state.CpuId;
        if (count != Topology.CpuCount || count > MaxPlacedCpus || self >= count) return null;
        Span<int> order = stackalloc int[count];
        int length = ClassPlacement.StealOrder(Topology, self, order);
        uint cpuId = state.CpuId;
        for (int n = 0; n < length; n++)
        {
            var victim = allCpuStates[order[n]];
            if (victim == null || Cpu(victim) is not { } other || other.Queues.Waiting == 0) continue;
            using (SchedulerManager.LockCpu(victim))
            {
                // Eine CPU auf ihrem Idle-Thread behaelt, was sie hat: Der Thread wurde gerade dorthin geweckt, und ihr eigener
                // Interrupt-Ausgang fuehrt ihn gleich aus (wie Stride).
                if (victim.CurrentThread is not { IsIdle: false } busy || busy.State != SchedulerThreadState.Running) continue;
                // PeekStealable nimmt einen Delegaten; ein Lambda mit cpuId allokierte hier im IRQ eine Closure. At(i) liefert
                // dieselbe Reihenfolge (Klassen aufsteigend, je Klasse vorn zuerst).
                var queues = other.Queues;
                for (int i = 0; i < queues.Count; i++)
                    if (queues.At(i) is { } candidate && MayMoveTo(candidate, cpuId)) return candidate;
            }
        }
        return null;
    }

    // #674 V2: Mindestlaufzeit auf der CPU (das laengste Quantum, Hintergrund) und Abstand zwischen zwei Umzuegen (zwei
    // Pruefintervalle von Cosmos), beides in Stopwatch-Einheiten, damit der IRQ nicht in Nanosekunden umrechnen muss.
    private static readonly long minOnCpuTicks = Stopwatch.Frequency * 4 * (long)TickNs / 1_000_000_000;
    private static readonly long minSinceMoveTicks =
        Stopwatch.Frequency * 2 * SchedulerManager.VoluntaryMoveIntervalTicks * (long)TickNs / 1_000_000_000;

    /// <summary>
    /// #674 V2: Cosmos fragt im Tick der CPU, die den Thread rechnet, ob er auf einen ganz freien Kern umziehen soll, weil sein
    /// SMT-Geschwister belegt ist (<see cref="ClassPlacement.SelectMoveTarget"/>). Im IRQ ohne Sperre wie <see cref="SelectCpu"/>:
    /// Schnappschuesse, keine Allokation; Cosmos prueft das Ziel unter beiden Sperren erneut. Die eigene CPU heisst kein Umzug.
    /// </summary>
    public uint SelectMoveTarget(PerCpuState state, SchedulerThread current, PerCpuState[] allCpuStates, CpuSet allowed)
    {
        uint self = state.CpuId;
        int count = allCpuStates.Length;
        if (count != Topology.CpuCount || count > MaxPlacedCpus || self >= count) return self;
        if (current.SchedulerData is not ClassThreadState own) return self;
        Span<bool> allowedByCpu = stackalloc bool[count];
        Span<ThreadClass?> running = stackalloc ThreadClass?[count];
        Span<int> queued = stackalloc int[count];
        for (int i = 0; i < count; i++)
        {
            allowedByCpu[i] = allowed.Contains((uint)i);
            var cpuState = allCpuStates[i];
            var other = cpuState?.CurrentThread;
            // Wie SelectCpu: ein beendeter Thread rechnet nicht mehr.
            running[i] = other == null || other.IsIdle || other.State == SchedulerThreadState.Dead ? null
                : other.SchedulerData is ClassThreadState otherState ? otherState.Class : ThreadClass.Normal;
            queued[i] = cpuState != null && Cpu(cpuState) is { } cpu ? cpu.Queues.Waiting : 0;
        }
        long now = Stopwatch.GetTimestamp();
        long onCpu = own.LastCpu == (int)self ? now - own.OnCpuSince : 0;
        long sinceMove = own.MovedAt == 0 ? long.MaxValue : now - own.MovedAt;
        int target = ClassPlacement.SelectMoveTarget(Topology, (int)self, allowedByCpu, running, queued, onCpu, sinceMove,
            minOnCpuTicks, minSinceMoveTicks);
        if (target < 0) return self;
        if (Cpu(state) is { } queues) queues.MoveProposed = true;
        return (uint)target;
    }

    // Nicht gepinnt (mehr als eine CPU erlaubt), das Ziel erlaubt, bereit und schon einmal gelaufen: Einen Thread im Zustand
    // Created verschiebt Cosmos nicht (wie Stride, LastThreadAllowedOn).
    private static bool MayMoveTo(SchedulerThread thread, uint cpuId) =>
        thread.State == SchedulerThreadState.Ready && thread.Affinity.Count > 1 && thread.Affinity.Contains(cpuId);

    /// <summary>0, 1, 2 = Interaktiv, Normal, Hintergrund; andere Werte werden ignoriert. Der Aufrufer haelt die Queue-Sperre.</summary>
    public void SetPriority(PerCpuState state, SchedulerThread thread, long priority)
    {
        if (priority is < 0 or > 2) return;
        Cpu(state)?.Queues.SetClass(thread, (ThreadClass)priority);
    }

    // Der Aufrufer haelt die Queue-Sperre; die Sperre ist nicht reentrant, deshalb hier weder Maske noch LockCpu.
    public long GetPriority(SchedulerThread thread) =>
        thread.SchedulerData is ClassThreadState classState ? (long)classState.Class : (long)ThreadClass.Normal;

    public int GetRunQueueCount(PerCpuState state) => Cpu(state)?.Queues.Count ?? 0;

    public SchedulerThread? GetRunQueueThread(PerCpuState state, int index) => Cpu(state)?.Queues.At(index);

    /// <summary>
    /// Verdraengungen ueber alle CPUs, Auswahlspur und Wartende je Klasse (Interaktiv, Normal, Hintergrund) der CPU 0.
    /// Thread-Kontext, kein Hook: nimmt die Sperre jeder CPU einzeln, nie zwei zugleich, und allokiert nur ausserhalb.
    /// </summary>
    public static (ulong Preemptions, uint[] ThreadIds, int[] WaitingByClass) Snapshot()
    {
        var buffer = new uint[TraceLength];
        var waitingByClass = new int[3];
        int count = 0;
        ulong taken = 0;
        for (uint id = 0; id < (uint)KernelCpus.Count; id++)
        {
            if (SchedulerManager.GetCpuState(id) is not { } state) continue;
            using (SchedulerManager.LockCpu(state))
            {
                if (Cpu(state) is not { } cpu) continue;
                taken += cpu.Preemptions;
                if (id != 0) continue;
                count = cpu.TraceCount;
                for (int i = 0; i < count; i++) buffer[i] = cpu.Trace[(cpu.TraceNext - count + i + TraceLength) % TraceLength];
                for (int c = 0; c < waitingByClass.Length; c++) waitingByClass[c] = cpu.Queues.CountOf((ThreadClass)c);
            }
        }
        return (taken, count == buffer.Length ? buffer : buffer[..count], waitingByClass);
    }

    /// <summary>
    /// Diagnose einer CPU: laufender Thread (null = Idle), seine Klasse, Wartende je Klasse und belegte Nanosekunden (Summe der
    /// OnTick-Zeitanteile mit einem Nicht-Idle-Thread). Thread-Kontext wie <see cref="Snapshot()"/>: nimmt nur die Sperre dieser CPU.
    /// </summary>
    public static (uint? RunningId, ThreadClass RunningClass, int[] WaitingByClass, ulong BusyNs)? Snapshot(uint cpuId)
    {
        if (cpuId >= (uint)KernelCpus.Count || SchedulerManager.GetCpuState(cpuId) is not { } state) return null;
        var waitingByClass = new int[3];
        using (SchedulerManager.LockCpu(state))
        {
            if (Cpu(state) is not { } cpu) return null;
            for (int c = 0; c < waitingByClass.Length; c++) waitingByClass[c] = cpu.Queues.CountOf((ThreadClass)c);
            var current = state.CurrentThread;
            bool running = current is { IsIdle: false };
            var threadClass = running && current!.SchedulerData is ClassThreadState classState ? classState.Class : ThreadClass.Normal;
            return (running ? (uint?)current!.Id : null, threadClass, waitingByClass, cpu.BusyNs);
        }
    }

    /// <summary>Gemessene Nanosekunden seit dem Start der Zaehlung, Nenner fuer die Last aus <see cref="CpuDiagnostics.LoadPercent"/>.</summary>
    public static ulong ElapsedNs => (ulong)(Stopwatch.GetElapsedTime(startTimestamp).Ticks * 100);

    private static CpuQueues? Cpu(PerCpuState state) => state.SchedulerData as CpuQueues;
}
