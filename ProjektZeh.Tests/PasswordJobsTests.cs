using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit SK: gemeinsamer Kennwortbaustein. Jeder Test nutzt eine eigene Instanz, damit Shell-Tests mit
/// <see cref="PasswordJobs.Shared"/> die Grenze nicht beeinflussen.</summary>
[TestClass]
public sealed class PasswordJobsTests
{
    private const string Secret = "geheim-Kennwort-123";

    private static ResultErr WaitFor(PasswordJob job)
    {
        ResultErr result = ResultErr.CreateSuccess();
        Assert.IsTrue(SpinWait.SpinUntil(() => job.Poll(out result), 5000), "Kennwortauftrag wurde nicht fertig.");
        return result;
    }

    private static string Text(TerminalBuffer buffer)
    {
        var lines = new List<string>();
        for (int index = 0; index < buffer.Count; index++) lines.Add(buffer.GetLine(index));
        return string.Join("\n", lines);
    }

    [TestMethod]
    public void Post_RunsWork_PollDeliversCompletionResult()
    {
        var jobs = new PasswordJobs();
        int workerThread = -1, applyThread = -1;
        var posted = jobs.Post(() =>
        {
            workerThread = Environment.CurrentManagedThreadId;
            return () => { applyThread = Environment.CurrentManagedThreadId; return ResultErr.CreateFailure(ResultCode.InvalidArgument, "uebernommen"); };
        });
        Assert.IsTrue(posted.IsOK());
        var result = WaitFor(posted.Value!);
        Assert.AreEqual("uebernommen", result.Message);
        Assert.AreNotEqual(Environment.CurrentManagedThreadId, workerThread, "Gerechnet wird auf dem Worker.");
        Assert.AreEqual(Environment.CurrentManagedThreadId, applyThread, "Uebernommen wird im Poll des Aufrufers.");
        Assert.IsFalse(posted.Value!.Poll(out _), "Das Ergebnis wird genau einmal geliefert.");
    }

    [TestMethod]
    public void Post_ThirdWhileTwoRunning_Rejected()
    {
        var jobs = new PasswordJobs();
        using var release = new ManualResetEvent(false);
        bool thirdRan = false;
        try
        {
            var first = jobs.Post(() => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
            var second = jobs.Post(() => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
            Assert.IsTrue(first.IsOK() && second.IsOK());
            var third = jobs.Post(() => { thirdRan = true; return () => ResultErr.CreateSuccess(); });
            Assert.IsFalse(third.IsOK());
            Assert.AreEqual(PasswordJobs.BusyMessage, third.Status.Message);
            release.Set();
            Assert.IsTrue(WaitFor(first.Value!).IsOK());
            Assert.IsTrue(WaitFor(second.Value!).IsOK());
            Assert.IsFalse(thirdRan, "Eine abgelehnte Arbeit wird nicht gerechnet.");
            Assert.IsTrue(jobs.Post(() => () => ResultErr.CreateSuccess()).IsOK(), "Nach Abschluss ist wieder Platz.");
        }
        finally { release.Set(); }
    }

    [TestMethod]
    public void Work_Throws_GenericMessageWithoutDetails()
    {
        var logged = new List<string>();
        var jobs = new PasswordJobs(new DedicatedWorker(logged.Add));
        var posted = jobs.Post(() => throw new ArgumentException("Kennwort " + Secret + " ist zu kurz"));
        var result = WaitFor(posted.Value!);
        Assert.IsFalse(result.IsOK());
        Assert.AreEqual(PasswordJobs.FailedMessage, result.Message);
        Assert.IsFalse(result.Message!.Contains(Secret, StringComparison.Ordinal));
        Assert.IsFalse(jobs.HasRunning);
        // Der Baustein faengt selbst; das Protokoll des Workers sieht weder Text noch Typ der Ausnahme.
        Assert.AreEqual(0, logged.Count);
    }

    [TestMethod]
    public void Work_HardwareRandomUnavailable_SpecificMessage()
    {
        var jobs = new PasswordJobs();
        var result = WaitFor(jobs.Post(() => throw new HardwareRandomUnavailableException()).Value!);
        Assert.AreEqual(PasswordJobs.NoHardwareRandomMessage, result.Message);
    }

    [TestMethod]
    public void Prepare_Throws_RejectedWithoutDetails_NothingRuns()
    {
        var jobs = new PasswordJobs();
        var posted = jobs.PostPrepared(() => throw new InvalidOperationException(Secret));
        Assert.IsFalse(posted.IsOK());
        Assert.AreEqual(PasswordJobs.PrepareFailedMessage, posted.Status.Message);
        Assert.IsFalse(jobs.HasRunning, "Die Grenze wird wieder freigegeben.");
    }

    [TestMethod]
    public void WorkerStartFails_RejectedAndLimitFreed()
    {
        var jobs = new PasswordJobs(new DedicatedWorker(startThread: _ => ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Thread")));
        var posted = jobs.Post(() => () => ResultErr.CreateSuccess());
        Assert.IsFalse(posted.IsOK());
        StringAssert.Contains(posted.Status.Message, "konnte nicht gestartet werden");
        Assert.IsFalse(jobs.HasRunning);
    }

    /// <summary>HasRunning sperrt Energieaktionen, solange gerechnet wird, und faellt mit dem Ende der Berechnung, nicht erst
    /// beim Abholen: Eine geschlossene Sitzung holt nie ab und darf Energieaktionen nicht dauerhaft sperren.</summary>
    [TestMethod]
    public void HasRunning_TrueWhileComputing_FalseBeforePoll()
    {
        var jobs = new PasswordJobs();
        using var release = new ManualResetEvent(false);
        try
        {
            Assert.IsFalse(jobs.HasRunning);
            var posted = jobs.Post(() => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
            Assert.IsTrue(jobs.HasRunning);
            Assert.IsFalse(posted.Value!.Poll(out _));
            Assert.IsTrue(jobs.HasRunning);
            release.Set();
            Assert.IsTrue(SpinWait.SpinUntil(() => posted.Value!.IsComplete, 5000));
            Assert.IsFalse(jobs.HasRunning);
            Assert.IsTrue(posted.Value!.Poll(out var result) && result.IsOK());
        }
        finally { release.Set(); }
    }

    [TestMethod]
    public void Discard_DropsResultWithoutApplying()
    {
        var jobs = new PasswordJobs();
        bool applied = false;
        var job = jobs.Post(() => () => { applied = true; return ResultErr.CreateSuccess(); }).Value!;
        Assert.IsTrue(SpinWait.SpinUntil(() => job.IsComplete, 5000));
        Assert.IsTrue(job.Discard());
        Assert.IsFalse(job.Poll(out _));
        Assert.IsFalse(applied);
    }

    [TestMethod]
    public void Shell_And_Page_ShareTheLimit()
    {
        var jobs = new PasswordJobs();
        using var release = new ManualResetEvent(false);
        var output = new TerminalBuffer(80);
        var shell = new ShellService { Passwords = jobs };
        try
        {
            shell.BeginSecretInput(_ => () => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
            Assert.IsTrue(shell.ExecuteLine(Secret, output).IsOK());
            // Die Seite (etwa „Benutzer“, S2) bekommt dieselbe Instanz ueber SettingsServices.Passwords.
            var page = jobs.Post(() => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
            Assert.IsTrue(page.IsOK());
            var pageAgain = jobs.Post(() => () => ResultErr.CreateSuccess());
            Assert.AreEqual(PasswordJobs.BusyMessage, pageAgain.Status.Message);
            var shell2 = new ShellService { Passwords = jobs };
            shell2.BeginSecretInput(_ => () => () => ResultErr.CreateSuccess());
            var rejected = shell2.ExecuteLine(Secret, output);
            Assert.AreEqual(PasswordJobs.BusyMessage, rejected.Message);
            Assert.IsTrue(shell2.IsSecretInput, "Bei voller Grenze bleibt die Kennwortabfrage offen.");
            release.Set();
            Assert.IsTrue(WaitFor(page.Value!).IsOK());
            Assert.IsTrue(SpinWait.SpinUntil(() => { shell.Poll(output); return !shell.IsBusy; }, 5000));
            StringAssert.Contains(Text(output), "Vorgang abgeschlossen.");
            Assert.IsFalse(Text(output).Contains(Secret, StringComparison.Ordinal), "Das Kennwort erscheint nie in der Ausgabe.");
        }
        finally { release.Set(); shell.Close(); }
    }
}
