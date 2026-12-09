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

// L0: Teil von CosmosLinuxRun (Diagnoseprobe (nur mit ZEHOS_LINUX_KILL_PROBE)). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
#if ZEHOS_LINUX_KILL_PROBE
    /// <summary>
    /// N6-G Gastprobe (nur Testbau <c>-p:ZehOSLinuxKillProbe=true</c>): <c>lbprobe ps</c> listet die lebenden Prozesse des laufenden Laufs,
    /// <c>lbprobe kill &lt;name&gt;</c> schickt SIGKILL an jeden, dessen Programmdatei so heißt (Ladybird-Dienst). Die Zeilen gehen auch an die
    /// serielle Schnittstelle, die Gastprobe wertet sie dort aus. Läuft im Shellthread; das Signal geht wie kill(2) über den Prozessbaum.
    /// </summary>
    internal static ResultErr Probe(string[] words, ITextOutput output)
    {
        bool kill = words.Length == 2 && words[0] == "kill";
        bool pss = words.Length == 1 && words[0] == "pss";
        if (!kill && !pss && !(words.Length == 1 && words[0] == "ps"))
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: lbprobe ps | lbprobe pss | lbprobe kill <name>");
        }

        if (Volatile.Read(ref current) is not Running run || Volatile.Read(ref run.Process) is not LinuxUserProcess first)
        {
            // N6-H2: freie Frames auch ohne Lauf, als Ausgangswert für den Frame-Verbrauch des nächsten Laufs.
            Serial("LBPROBE NORUN" + FreeFrames());
            return ResultErr.CreateFailure(ResultCode.Failure, "lbprobe: kein Linux-Lauf aktiv");
        }

        var live = new System.Collections.Generic.List<(int Pid, string? Exe)>();
        first.ListLiveInRun(live);
        if (pss)
        {
            return ProbePss(first, live, output);
        }

        if (!kill)
        {
            foreach ((int pid, string? exe) in live)
            {
                string line = "LBPROBE PS pid=" + pid.ToString() + " exe=" + (exe ?? "?");
                Serial(line);
                output.WriteLine(line);
            }

            Serial("LBPROBE PS END n=" + live.Count.ToString());
            output.WriteLine("LBPROBE PS END n=" + live.Count.ToString());
            return ResultErr.CreateSuccess();
        }

        string killed = string.Empty;
        int count = 0;
        foreach ((int pid, string? exe) in live)
        {
            if (exe == null || !(exe == words[1] || exe.EndsWith("/" + words[1], StringComparison.Ordinal)))
            {
                continue;
            }

            long result = first.KillProcess(pid, 9);
            killed += " " + pid.ToString() + "=" + result.ToString();
            count++;
        }

        string done = "LBPROBE KILL " + words[1] + " n=" + count.ToString() + killed;
        Serial(done);
        output.WriteLine(done);
        return count > 0 ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.NotFound, "lbprobe: kein Prozess " + words[1]);
    }

    /// <summary>
    /// N6-H2 Messung: je lebendem Prozess des Laufs Rss und die Pss-Zeilen aus demselben Text wie <c>/proc/&lt;pid&gt;/smaps_rollup</c>
    /// (N6-H1). Ein Leseprogramm bräuchte einen Platz im Prozessbaum des Laufs, weil /proc nur den eigenen Lauf zeigt. Die Werte sind
    /// nacheinander genommene Momentwerte, keine gemeinsame Aufnahme; die Summe bildet der Host.
    /// </summary>
    private static ResultErr ProbePss(LinuxUserProcess first, System.Collections.Generic.List<(int Pid, string? Exe)> live, ITextOutput output)
    {
        int count = 0;
        foreach ((int pid, string? exe) in live)
        {
            LinuxProcSnapshot? snapshot = first.ProcSnapshot(pid, usage: true);
            string? rollup = snapshot == null ? null : LinuxProcFiles.SmapsRollup(snapshot);
            if (rollup == null)
            {
                // Zwischen Liste und Aufnahme beendet: zählt nicht mit, die Zeile macht das sichtbar.
                Serial("LBPROBE PSS pid=" + pid.ToString() + " weg");
                continue;
            }

            var line = new StringBuilder("LBPROBE PSS pid=").Append(pid).Append(" exe=").Append(exe ?? "?");
            foreach (string row in rollup.Split('\n'))
            {
                int colon = row.IndexOf(':');
                if (colon <= 0 || !row.EndsWith(" kB", StringComparison.Ordinal))
                {
                    continue;
                }

                string name = row[..colon];
                if (name == "Rss" || name.StartsWith("Pss", StringComparison.Ordinal))
                {
                    line.Append(' ').Append(name).Append('=').Append(row[(colon + 1)..^3].Trim());
                }
            }

            Serial(line.ToString());
            output.WriteLine(line.ToString());
            count++;
        }

        string end = "LBPROBE PSS END n=" + count.ToString() + FreeFrames();
        Serial(end);
        output.WriteLine(end);
        return ResultErr.CreateSuccess();
    }

    // Freie und gesamte Benutzerframes (wie die Zeile "Kernel-Reserve ... frei"); PSS enthält Seitentabellen und Kernelpuffer nicht.
    private static string FreeFrames() =>
        " frei_mib=" + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20).ToString() + " gesamt_mib="
        + (UserPageTable.TotalPages * AddressSpaceMap.PageSize >> 20).ToString();
#endif
}
#endif
