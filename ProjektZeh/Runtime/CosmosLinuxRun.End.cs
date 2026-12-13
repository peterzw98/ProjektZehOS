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

// L0: Teil von CosmosLinuxRun (Ende eines Laufs: Abbruch, Verlassen, Freigabe, Ergebnis). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>Lässt das Programm den Ring 3 verlassen (Zeitlimit oder Strg+C); Schlafen und Lesen im Kernel enden mit der nächsten Scheibe.</summary>
    private static void Abort(Running run, ulong result)
    {
        run.Cancelled = true;
        Interlocked.MemoryBarrier();
        SchedulerThread? target = Volatile.Read(ref run.Thread);
        if (target != null)
        {
            UserMode.RequestLeave(target, result);
        }

        LeaveAll(run, null, result);
    }

    /// <summary>
    /// Alle Kernelthreads des Programms außer <paramref name="except"/> verlassen den Ring 3 (exit_group, Absturz eines Threads,
    /// Abbruch). Wartende in futex kehren zurück, ein Lesen auf fd 0 bekommt Dateiende; ein Thread, der noch nicht im Ring 3
    /// ist, sieht <see cref="Running.Cancelled"/> und betritt ihn nicht.
    /// </summary>
    private static void LeaveAll(Running run, Bridge? except, ulong result)
    {
        run.Cancelled = true;
        Interlocked.MemoryBarrier();
        foreach (Bridge? b in run.Threads)
        {
            SchedulerThread? sched = b == null || b == except ? null : Volatile.Read(ref b.Sched);
            if (sched != null)
            {
                UserMode.RequestLeave(sched, result);
            }
        }

        // Alle Prozesse des Laufs (V15): Kinder enden mit dem ersten Prozess.
        run.Process?.Futexes.Abort();
        for (int i = 0; i < run.Threads.Length; i++)
        {
            Volatile.Read(ref run.Threads[i])?.Process.Futexes.Abort();
        }

        if (Volatile.Read(ref run.KernelThreads) > 1)
        {
            run.Session?.EndInput();
        }
    }

    /// <summary>
    /// V15: Nur die Threads von <paramref name="process"/> verlassen den Ring 3 (exit_group oder Absturz in einem Kindprozess); für den
    /// ersten Prozess des Laufs wie <see cref="LeaveAll"/>.
    /// </summary>
    private static void LeaveProcess(Running run, LinuxUserProcess process, Bridge? except, ulong result)
    {
        if (ReferenceEquals(process, run.Process))
        {
            LeaveAll(run, except, result);
            return;
        }

        foreach (Bridge? b in run.Threads)
        {
            SchedulerThread? sched = b == null || b == except || !ReferenceEquals(b.Process, process) ? null : Volatile.Read(ref b.Sched);
            if (sched != null)
            {
                UserMode.RequestLeave(sched, result);
            }
        }

        process.Futexes.Abort();
    }

    /// <summary>Ende eines Vordergrundprogramms: letzte Zeile, Statuszeile für die Shell, Spiegel ins serielle Protokoll.</summary>
    private static void Report(Running run)
    {
        run.Terminal.Flush();
        Outcome outcome = Describe(run, false);
        Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
        run.Session!.Finish(outcome.Ran
            ? "[" + outcome.Status + (outcome.Detail.Length > 0 ? ", " + outcome.Detail : string.Empty) + "]"
            : "run: " + outcome.Detail);
    }

    /// <summary>Gibt den Laufplatz frei, wenn der andere Beteiligte schon fertig ist (oder es keinen Programmthread gab).</summary>
    /// <param name="startOwner">Besitzer der /data-Lease des Starts, für den Fall ohne <paramref name="run"/> (Start vor dem Running gescheitert).</param>
    private static void Release(Running? run, object? startOwner = null)
    {
        if (run == null || Interlocked.Decrement(ref run.Owners) == 0)
        {
            // N5-A-Review P3(b): Verbindungen, die keine fd-Tabelle geschlossen hat, schließt das Laufende beim Connector. Eine Zahl über 0 ist
            // ein Leck im Schließweg; die Zeile macht es im Gast sichtbar.
            int leaked = run?.Process?.UnixNames.Net?.CloseAll() ?? 0;
            if (leaked > 0)
            {
                Serial("LINUXRUN NET CLOSEALL " + leaked);
            }

            if (run?.Home is { } finished)
            {
                finishedHomes.Post(finished); // die Hauptschleife ordnet die neuen Einträge zu (PollFinishedHome)
            }

            // Erst nach dem Ende aller Threads und Destroy: kein Prozess des Laufs liest danach noch Paketdateien dieses Stands.
            try
            {
                run?.Save?.CloseAll(); // N5-B: noch offene /save-Dateien zurueckschreiben, Puffer freigeben
            }
            finally
            {
                // Auch wenn das Zurueckschreiben wirft, darf der Laufplatz nicht stehen bleiben.
                run?.Lease?.Dispose();
                FreeRun(run?.DataOwner ?? startOwner);
            }
        }
    }

    private static Outcome Describe(Running run, bool timedOut)
    {
        if (!run.Started)
        {
            return new Outcome(false, string.Empty, run.Error ?? "nicht gestartet");
        }

        if (run.Process?.TerminatedBySignal is int signal)
        {
            return new Outcome(true, "signal " + signal, "tgkill");
        }

        if (run.Process?.ExitCode is int code)
        {
            return new Outcome(true, "exit " + code, string.Empty);
        }

        if (run.Fault)
        {
            return new Outcome(true, "signal " + run.FaultSignal, "Ausnahme " + run.FaultVector + " Fehlercode 0x" + run.FaultError.ToString("X")
                + " Adresse 0x" + run.FaultAddress.ToString("X") + " RIP 0x" + run.FaultRip.ToString("X")
                + (run.Error != null ? " " + run.Error : string.Empty));
        }

        if (run.Result == Interrupted)
        {
            return new Outcome(true, "signal 2", "abgebrochen (Strg+C)");
        }

        if (timedOut || run.Result == Killed)
        {
            return new Outcome(true, "signal 9", timedOut ? "Zeitlimit" : "abgebrochen: " + run.Error);
        }

        string reason = run.Result == UserMode.InvalidReturn ? "ungültige Register für die Rückkehr in den Ring 3"
            : run.Result == UserMode.EnterRefused ? "Ring 3 abgelehnt" : "Ende ohne exit (0x" + run.Result.ToString("X") + ")";
        return new Outcome(true, "signal 11", reason);
    }

    private static void Body(Running run, UserImage image, byte[] elf)
    {
        try
        {
            Execute(run, image, elf);
        }
        finally
        {
            if (run.Session != null)
            {
                try
                {
                    Report(run);
                }
                catch (Exception exception)
                {
                    // Ohne Statuszeile bliebe das Terminal beim Programm; dann wenigstens den Fehler melden.
                    run.Session.Finish("run: " + exception.GetType().Name + ": " + exception.Message);
                }
            }

            if (run.Session == null && run.Hub != null)
            {
                // N3-F: Start aus dem Desktop ohne Terminalsitzung; das Ende steht nur im seriellen Protokoll.
                Outcome outcome = Describe(run, false);
                Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
            }

            run.Finished = true;

            // Zuletzt: danach darf ein neues run beginnen.
            Release(run);
        }
    }

    /// <summary>
    /// Der Hauptthread hat den Ring 3 verlassen. Mit exit (pthread_exit in main) laufen die anderen weiter, bis der letzte endet;
    /// sonst (exit_group, Absturz, Abbruch, Fehler) beendet er sie. Gewartet wird in Scheiben, der Abbruch wird je Scheibe erneuert.
    /// </summary>
    private static void WaitForThreads(Running run, LinuxUserProcess process, Bridge main)
    {
        while (Volatile.Read(ref run.KernelThreads) > 1)
        {
            if (process.ExitCode.HasValue || run.Cancelled || !main.Linux.Exited)
            {
                LeaveAll(run, main, Killed);
            }

            Thread.Sleep(SleepSlice);
        }

        process.ThreadGone(main.Linux);
    }
}
#endif
