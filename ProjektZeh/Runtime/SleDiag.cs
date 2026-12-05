using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProjektZeh.Runtime;

// DIAGNOSE (diag/smp-monitor-sle, nie mergen): prueft vor Monitor.Wait/PulseAll, ob die Sperre noch gehalten wird,
// und schreibt Header-Wort (obj-4) und Thread-ID beim Eintritt und jetzt.
internal static class SleDiag
{
    public static Action<string>? Sink;
    public static int Hits;

    public static int Header(object o)
    {
        nint p = Unsafe.As<object, nint>(ref o);
        return Marshal.ReadInt32(p - 4);
    }

    public static void Check(object gate, string where, int header0, int tid0)
    {
        if (Monitor.IsEntered(gate)) return;
        Interlocked.Increment(ref Hits);
        int tid = Environment.CurrentManagedThreadId;
        int h = Header(gate);
        Sink?.Invoke($"SLE_DIAG {where} tid0={tid0} tid={tid} hdr0={header0:X8} hdr={h:X8} obj={Unsafe.As<object, nint>(ref gate):X}");
    }
}
