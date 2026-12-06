using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Scheduler;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // Cosmos-Scheduler-Typen gelten als Vorschau.

/// <summary>
/// Rest der Ausnahme-Isolation des Wasm-Workers (Roadmap 12.4-I1, mit Wasm in N5-K Stufe 2 entfernt): nur noch der Zugriff auf den
/// laufenden Scheduler-Thread, den Linux-Laeufe, Proben und <c>ThreadStarter.ApplyClass</c> brauchen. Kernelausnahmen halten
/// seitdem ohne ZehOS-Hook an; Ausnahmen im Ring 3 behandelt <c>UserMode.FaultHandler</c>.
/// </summary>
internal static class FaultIsolation
{
    // In a6bd07d8 intern; oeffentlich gibt es nur GetCpuState(cpu), das ohne Maske nicht wanderungssicher ist.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "get_CurrentThread")]
    private static extern SchedulerThread? CurrentThread(
        [UnsafeAccessorType("Cosmos.Kernel.Core.Scheduler.SchedulerManager, Cosmos.Kernel.Core")] object? owner);

    /// <summary>Thread dieser CPU, CPU und Thread unter Maske in einem Schritt gelesen (auch fuer ThreadStarter.ApplyClass).</summary>
    internal static SchedulerThread? CurrentSchedulerThread() => CurrentThread(null);
}
