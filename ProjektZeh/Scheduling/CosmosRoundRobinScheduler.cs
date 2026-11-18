using Cosmos.Kernel.Core.Scheduler;

#pragma warning disable COSMOS0001

namespace ProjektZeh.Scheduling;

internal sealed class CosmosRoundRobinScheduler : IScheduler
{
    public const ulong QuantumNs = 2 * SchedulerManager.DefaultQuantumNs;
    private readonly uint[] selectedThreads = new uint[128];
    private int traceNext;
    private int traceCount;
    private ulong preemptions;
    public string Name => "ZehOS RoundRobin";

    public void InitializeCpu(PerCpuState state) => state.SchedulerData = new RoundRobinQueue<SchedulerThread>(SchedulerThread.MaxThreadCount);
    public void ShutdownCpu(PerCpuState state) => state.SchedulerData = null;
    public void OnThreadCreate(PerCpuState state, SchedulerThread thread) => thread.SchedulerData = new SchedulerTimeSlice(QuantumNs);
    public void OnThreadReady(PerCpuState state, SchedulerThread thread)
    {
#if ZEHOS_IRQ_COUNT
        ProjektZeh.Runtime.BurstCounters.WorkerReady(thread.Id);
#endif
#if !ZEHOS_SCHED_FIX
        (thread.SchedulerData as SchedulerTimeSlice)?.Reset();
#endif
        (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.Add(thread);
    }
    public void OnThreadBlocked(PerCpuState state, SchedulerThread thread)
    {
#if ZEHOS_IRQ_COUNT
        ProjektZeh.Runtime.BurstCounters.WorkerBlocked(thread.Id);
#endif
        (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.Remove(thread);
    }
    public void OnThreadYield(PerCpuState state, SchedulerThread thread) => OnThreadReady(state, thread);
    public void OnThreadExit(PerCpuState state, SchedulerThread thread)
    {
        OnThreadBlocked(state, thread);
        thread.SchedulerData = null;
    }
    public SchedulerThread? PickNext(PerCpuState state)
    {
        var next = (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.Take();
        if (next != null)
        {
#if ZEHOS_IRQ_COUNT
            ProjektZeh.Runtime.BurstCounters.Switches++;
            ProjektZeh.Runtime.BurstCounters.WorkerPicked(next.Id);
#endif
#if ZEHOS_SCHED_FIX
            // Diagnose: die Scheibe beginnt bei der Auswahl. Ein Thread, den jeder Tick aus dem Schlaf weckt (Idle-Thread
            // ohne echten Wechsel), bekommt sonst bei jedem Tick eine volle Scheibe und wird nie verdraengt.
            (next.SchedulerData as SchedulerTimeSlice)?.Reset();
#endif
            selectedThreads[traceNext] = next.Id;
            traceNext = (traceNext + 1) % selectedThreads.Length;
            if (traceCount < selectedThreads.Length) traceCount++;
        }
        return next;
    }
    public void OnPickFailed(PerCpuState state, SchedulerThread thread) => (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.AddFirst(thread);
    public bool OnTick(PerCpuState state, SchedulerThread current, ulong elapsedNs)
    {
#if ZEHOS_IRQ_COUNT
        ProjektZeh.Runtime.BurstCounters.Ticks++;
        if (current != null && current.Id < ProjektZeh.Runtime.BurstCounters.TicksByThread.Length)
            ProjektZeh.Runtime.BurstCounters.TicksByThread[current.Id]++;
#endif
        var queue = state.SchedulerData as RoundRobinQueue<SchedulerThread>;
        if (queue is null || current is null) return false;
#if ZEHOS_SCHED_FIX
        // Cosmos parkt den Idle-Thread ohne Wechsel (nur Halt); wartet etwas, gehoert die CPU ihm.
        if (current.IsIdle && queue.Count > 0) { preemptions++; return true; }
#endif
        current.TotalRuntime += elapsedNs;
        var slice = current.SchedulerData as SchedulerTimeSlice;
        if (slice != null && !slice.Charge(elapsedNs)) return false;
        if (queue.Count == 0) { slice?.Reset(); return false; }
        preemptions++;
        return true;
    }
    // Cosmos 3.0.94 verwendet nur eine CPU; feste Platzierung respektiert Pinning.
    public uint SelectCpu(SchedulerThread thread, uint currentCpu, uint cpuCount) => currentCpu;
    public void OnThreadMigrate(SchedulerThread thread, PerCpuState fromState, PerCpuState toState)
    {
        OnThreadBlocked(fromState, thread);
        OnThreadReady(toState, thread);
    }
    public void Balance(PerCpuState state, PerCpuState[] allCpuStates) { }
    public void SetPriority(PerCpuState state, SchedulerThread thread, long priority) { }
    public long GetPriority(SchedulerThread thread) => 0;
    public int GetRunQueueCount(PerCpuState state)
    {
        var mask = SchedulerManager.MaskInterrupts();
        try { return (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.Count ?? 0; }
        finally { mask.Dispose(); }
    }
    public SchedulerThread? GetRunQueueThread(PerCpuState state, int index)
    {
        var mask = SchedulerManager.MaskInterrupts();
        try { return (state.SchedulerData as RoundRobinQueue<SchedulerThread>)?.At(index); }
        finally { mask.Dispose(); }
    }
    public (ulong Preemptions, uint[] ThreadIds) Snapshot()
    {
        // Nicht unter der Maske allokieren: seit Cosmos 3.0.97 sperrt der Heap statt zu maskieren, und Parken mit
        // maskierten Interrupts loest eine Panic aus.
        var buffer = new uint[selectedThreads.Length];
        int count;
        ulong taken;
        var mask = SchedulerManager.MaskInterrupts();
        try
        {
            count = traceCount;
            for (int i = 0; i < count; i++) buffer[i] = selectedThreads[(traceNext - count + i + selectedThreads.Length) % selectedThreads.Length];
            taken = preemptions;
        }
        finally { mask.Dispose(); }
        return (taken, count == buffer.Length ? buffer : buffer[..count]);
    }
}
