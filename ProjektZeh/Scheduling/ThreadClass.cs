namespace ProjektZeh.Scheduling;

/// <summary>Kleinere Zahl = höherer Vorrang.</summary>
internal enum ThreadClass : byte { Interactive = 0, Normal = 1, Background = 2 }

/// <summary>Zustand eines Threads für die Policy; der Adapter legt ihn in SchedulerThread.SchedulerData.</summary>
internal sealed class ClassThreadState
{
    public ThreadClass Class = ThreadClass.Normal;
    /// <summary>Rest der laufenden Zeitscheibe.</summary>
    public ulong RemainingNs;
    /// <summary>CPU der letzten Auswahl, -1 = noch nie.</summary>
    public int LastCpu = -1;
    /// <summary>#674 V2: Stopwatch-Zeitpunkt, seit dem der Thread auf LastCpu läuft.</summary>
    public long OnCpuSince;
    /// <summary>#674 V2: Stopwatch-Zeitpunkt des letzten Umzugs, 0 = nie.</summary>
    public long MovedAt;
    /// <summary>Messung #1173: Zeitpunkt des Bereitwerdens, 0 = nicht wartend.</summary>
    public long ReadyAt;
}
