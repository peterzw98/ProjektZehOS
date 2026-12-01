#if ZEHOS_LINUX_RUN_PROBE
using Cosmos.Kernel.Core.Scheduler;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // SchedulerThread (StackBase, StackSize) gilt als Vorschau.

/// <summary>
/// Nur im Probe-Bau (N5-J F1): Wächtermuster am Boden des Kernelstapels eines Linux-Threads. Cosmos legt Threadstapel ohne Schutzseite an
/// (Cosmos.Kernel.Core.X64/Cpu/Gdt.cs), ein Überlauf schreibt deshalb still in fremden Speicher und fällt erst viel später oder nie auf.
/// Der Gastlauf soll ihn sehen: Der erste Aufruf eines Threads legt das Muster an, jeder Aufruf prüft es nach dem Verteilen. Ein tiefer
/// Rekursionspfad (etwa rekursives Freigeben einer SCM_RIGHTS-Kette) überschreibt es mit Rücksprungadressen.
/// </summary>
internal static unsafe class CosmosKernelStackCanary
{
    // Abstand vom Stapelboden: Dort liegt der ThreadContext (Cosmos SchedulerThread.InitializeStack), darüber 4 KiB Luft.
    private const nuint Offset = 4096;
    private const int Words = 128; // 1 KiB: größer als jeder Stapelrahmen, ein Überlauf hinterlässt darin sicher Rücksprungadressen
    private const ulong Pattern = 0x5A65684F53436E79;

    /// <summary>Legt das Muster an; false, wenn der Aufruf nicht auf dem Stapel von <paramref name="thread"/> läuft (dann keine Prüfung).</summary>
    public static bool Arm(SchedulerThread? thread)
    {
        if (thread == null || thread.StackBase == 0)
        {
            return false;
        }

        ulong here = 0;
        nuint sp = (nuint)(&here);
        nuint low = thread.StackBase + Offset;
        if (sp < low + 32768 || sp > thread.StackBase + thread.StackSize)
        {
            return false;
        }

        ulong* p = (ulong*)low;
        for (int i = 0; i < Words; i++)
        {
            p[i] = Pattern ^ (ulong)i;
        }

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
