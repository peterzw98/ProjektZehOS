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

// L0: Teil von CosmosLinuxRun (Fensterfristen und Ausgabe fuer Starts aus dem Startmenue). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>N3-F: Frist nach dem Schließen eines Fensters durch den Benutzer, bis SIGTERM an alle Prozesse des Laufs (Vertrag im N5-Plan).</summary>
    internal const int WindowCloseGraceMs = 5000;

    /// <summary>N3-F: weitere Frist nach SIGTERM bis SIGKILL.</summary>
    internal const int WindowKillGraceMs = 2000;

    private const int SigTerm = 15, SigKill = 9;

    /// <summary>Ausgabe eines Laufs ohne Terminal: Zeilen ins serielle Protokoll (die Rohbytes spiegelt Mirror schon).</summary>
    private sealed class SerialOutput : ITextOutput
    {
        public void WriteLine(string text)
        {
        }

        public void Clear()
        {
        }
    }

    /// <summary>
    /// N3-F: Der Benutzer hat ein Fenster geschlossen (Desktopthread). Ein eigener Kernelthread wartet <see cref="WindowCloseGraceMs"/>; ist der
    /// Lauf dann nicht zu Ende und hält noch ein Prozess das Gerät (auch ein Kind, das den fd über fork, dup oder SCM_RIGHTS teilt) oder lebt
    /// der Öffner noch, bekommen alle Prozesse des Laufs SIGTERM und nach <see cref="WindowKillGraceMs"/> SIGKILL. Sonst blieben
    /// Hilfsprozesse (Ladybird-Dienste) ohne Fenster zurück.
    /// </summary>
    private static void StartCloseDeadline(Running run, LinuxZehosDevice device)
    {
        Serial("LINUXRUN WINDOW CLOSED pid=" + device.OwnerPid);
        new Thread(() => CloseDeadline(run, device)).Start();
    }

    private static void CloseDeadline(Running run, LinuxZehosDevice device)
    {
        if (WaitFinished(run, WindowCloseGraceMs) || Volatile.Read(ref run.Process) is not LinuxUserProcess first
            || (!device.Held && !first.IsLiveInRun(device.OwnerPid)))
        {
            return;
        }

        Serial("LINUXRUN WINDOW SIGTERM " + first.SignalWholeRun(SigTerm));
        if (WaitFinished(run, WindowKillGraceMs) || Volatile.Read(ref run.Process) is not LinuxUserProcess still)
        {
            return;
        }

        Serial("LINUXRUN WINDOW SIGKILL " + still.SignalWholeRun(SigKill));
    }

    /// <summary>
    /// Lars-Review #862 P7: Ein Menülauf, der nach <see cref="LinuxStartDeadline.WindowMs"/> noch kein Fenster angelegt hat und nicht zu
    /// Ende ist, wird wie beim Zeitlimit abgebrochen; sonst hielte ein Hänger vor dem ersten Fenster den Laufplatz bis zum Neustart.
    /// </summary>
    private static void StartDeadline(Running run)
    {
        ZehosDeviceHub hub = run.Hub!;
        if (LinuxStartDeadline.Expired(() => run.Finished, () => hub.WindowCreated, LinuxStartDeadline.WindowMs, SleepSlice, Thread.Sleep))
        {
            Serial("LINUXRUN START DEADLINE no window");
            Abort(run, Killed);
        }
    }

    /// <summary>Wartet in Scheiben bis zum Ende des Laufs; true, wenn er innerhalb von <paramref name="ms"/> endete.</summary>
    private static bool WaitFinished(Running run, int ms)
    {
        for (int waited = 0; waited < ms; waited += SleepSlice)
        {
            if (run.Finished)
            {
                return true;
            }

            Thread.Sleep(SleepSlice);
        }

        return run.Finished;
    }
}
#endif
