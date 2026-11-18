#if ZEHOS_QUIET_MONITOR
using System;
using Cosmos.Build.API.Attributes;

namespace ProjektZeh.Runtime;

// Nur Diagnose (nie mergen): Cosmos 3.0.97 schreibt in InteropSysPlug.LowLevelMonitor_* bei jeder Monitor-Operation ueber
// Log.Write/Log.WriteNumber(int) auf die serielle Schnittstelle. ZehOS selbst schreibt nur ueber Log.WriteString; dieser Plug
// verwirft deshalb Write und WriteNumber(int) ganz (Serial ist internal), um deren Anteil an der Bildzeit zu messen.
[Plug(typeof(Cosmos.Kernel.System.Diagnostics.Log))]
public static class QuietMonitorLogPlug
{
    [PlugMember]
    public static void Write(ReadOnlySpan<object?> args)
    {
    }

    [PlugMember]
    public static void WriteNumber(int number)
    {
    }
}
#endif
