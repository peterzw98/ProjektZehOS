#if ZEHOS_LINUX_RUN_PROBE
using System.Threading;
using Cosmos.Kernel.Core.Scheduler;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // SchedulerThread (StackBase, StackSize) gilt als Vorschau.

/// <summary>
/// Nur im Probe-Bau (N5-J F1): Wächtermuster am Boden des Kernelstapels eines Linux-Threads. Cosmos legt Threadstapel ohne Schutzseite an
/// (Thread-Stapel vom Heap, SchedulerThread.InitializeStack; IST- und RSP0-Stapel laut Cosmos.Kernel.Core.X64/Cpu/Gdt.cs:67-68 ebenso), ein Überlauf schreibt deshalb still in fremden Speicher und fällt erst viel später oder nie auf.
/// Der Gastlauf soll ihn sehen: Der erste Aufruf eines Threads legt das Muster an, jeder Aufruf prüft es nach dem Verteilen. Ein tiefer
/// Rekursionspfad (etwa rekursives Freigeben einer SCM_RIGHTS-Kette) überschreibt es mit Rücksprungadressen.
/// </summary>
internal static unsafe class CosmosKernelStackCanary
{
    // Abstand vom Stapelboden: Dort liegt der Start-ThreadContext (Cosmos 5f4a517, Pin der Story, SchedulerThread.cs:342-351, contextAddr = StackBase,
    // ThreadContext.X64.cs:64 Size = 704 Byte), darüber bleibt Luft bis 4 KiB. Der Stapel selbst kommt aus MemoryOp.Alloc (SchedulerThread.cs:316),
    // also vom Heap ohne Schutzseite: Unter StackBase liegen fremde Heapobjekte.
    private const nuint Offset = 4096;
    private const int Words = 128; // 1 KiB: größer als jeder Stapelrahmen, ein Überlauf hinterlässt darin sicher Rücksprungadressen
    private const ulong Pattern = 0x5A65684F53436E79;

    /// <summary>
    /// Threads mit angelegtem Muster und Threads, bei denen das Anlegen scheiterte, seit dem Boot (Review F1 P3: Die Probe meldet beide
    /// Zahlen je Programm und gilt als rot, wenn kein Thread gesichert war; sonst wäre sie grün, ohne geprüft zu haben).
    /// </summary>
    public static int Armed, Failed;

    /// <summary>
    /// Legt das Muster an; false, wenn der Aufruf nicht auf dem Stapel von <paramref name="thread"/> läuft (dann keine Prüfung). Der Grund
    /// steht dann in <paramref name="reason"/> (0 kein Thread oder Stapel, 1 Stapelzeiger außerhalb oder zu nah am Boden).
    /// </summary>
    public static bool Arm(SchedulerThread? thread, out int reason, out nuint sp)
    {
        ulong here = 0;
        sp = (nuint)(&here);
        if (thread == null || thread.StackBase == 0)
        {
            reason = 0;
            return false;
        }

        nuint low = thread.StackBase + Offset;
        if (sp < low + 32768 || sp > thread.StackBase + thread.StackSize)
        {
            reason = 1;
            return false;
        }

        ulong* p = (ulong*)low;
        for (int i = 0; i < Words; i++)
        {
            p[i] = Pattern ^ (ulong)i;
        }

        reason = -1;
        Interlocked.Increment(ref Armed);
        return true;
    }

    /// <summary>true, solange das Muster unverändert ist.</summary>
    public static bool Intact(SchedulerThread thread)
    {
        ulong* p = (ulong*)(thread.StackBase + Offset);
        for (int i = 0; i < Words; i++)
        {
            if (p[i] != (Pattern ^ (ulong)i))
            {
                return false;
            }
        }

        return true;
    }
}
#endif
