using System;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G3: Hintergrundarbeit fuer Fenster, Ergebnis nur ueber Poll auf dem Schleifenthread.</summary>
[TestClass]
public sealed class UiJobTests
{
    private readonly BackgroundTaskService tasks = new();

    [TestMethod]
    public void Start_WithoutService_RunsSynchronously_DoneInsideStart()
    {
        var job = new UiJob(null);
        int workThread = 0, doneThread = 0, value = 0;
        string nameDuringWork = "";
        var result = job.Start("Probe", _ =>
        {
            workThread = Environment.CurrentManagedThreadId;
            nameDuringWork = job.Name;
            return 5;
        }, done =>
        {
            value = done;
            doneThread = Environment.CurrentManagedThreadId;
            Assert.IsFalse(job.IsBusy);
            Assert.AreEqual("", job.Name);
        }, _ => Assert.Fail());
        Assert.IsTrue(result.IsOK());
        Assert.AreEqual(5, value, "Rueckruf lief schon in Start");
        Assert.AreEqual(Environment.CurrentManagedThreadId, workThread);
        Assert.AreEqual(workThread, doneThread);
        Assert.AreEqual("Probe", nameDuringWork);
        Assert.IsFalse(job.IsBusy);
        Assert.IsFalse(job.Poll());

        // Der Rueckruf darf sofort neu starten.
        int second = 0;
        Assert.IsTrue(job.Start("Probe", _ => 1, first => Assert.IsTrue(job.Start("Probe", _ => first + 1, next => second = next, _ => Assert.Fail()).IsOK()),
            _ => Assert.Fail()).IsOK());
        Assert.AreEqual(2, second);
    }

    [TestMethod]
    public void Start_WhileBusy_Fails_NoCallback()
    {
        var job = new UiJob(tasks);
        using var release = new ManualResetEventSlim();
        int value = 0;
        Assert.IsTrue(job.Start("Erste", _ => { release.Wait(CancellationToken.None); return 1; }, result => value = result, _ => Assert.Fail()).IsOK());
        bool secondRan = false;
        var refused = job.Start("Zweite", _ => secondRan = true, _ => Assert.Fail(), _ => Assert.Fail());
        Assert.IsFalse(refused.IsOK());
        Assert.AreEqual("Erste", job.Name);

        release.Set();
        WaitForWork(tasks);
        // Auch ein fertiges, noch nicht abgeholtes Ergebnis belegt den Auftrag.
        Assert.IsFalse(job.Start("Zweite", _ => secondRan = true, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        Assert.IsTrue(job.Poll());
        Assert.AreEqual(1, value);
        Assert.IsFalse(secondRan);
    }

    [TestMethod]
    public void Poll_DeliversResultOnLoopThread()
    {
        var job = new UiJob(tasks);
        int workThread = 0, doneThread = 0, delivered = 0;
        using var release = new ManualResetEventSlim();
        Assert.IsTrue(job.Start("Probe", _ => { release.Wait(CancellationToken.None); workThread = Environment.CurrentManagedThreadId; return 42; },
            value =>
            {
                Assert.AreEqual(42, value);
                Assert.IsFalse(job.IsBusy);
                Assert.AreEqual("", job.Name);
                doneThread = Environment.CurrentManagedThreadId;
                delivered++;
            }, _ => Assert.Fail()).IsOK());
        Assert.IsTrue(job.IsBusy);
        Assert.AreEqual("Probe", job.Name);
        Assert.IsFalse(job.Poll(), "noch nicht fertig");
        release.Set();
        WaitForWork(tasks);
        Assert.AreEqual(0, delivered, "ohne Poll kein Ergebnis");

        Assert.IsTrue(job.Poll());
        Assert.IsFalse(job.Poll());
        Assert.AreEqual(1, delivered);
        Assert.AreEqual(Environment.CurrentManagedThreadId, doneThread);
        Assert.AreNotEqual(doneThread, workThread);
    }

    [TestMethod]
    public void Work_Throws_BecomesFailureResult()
    {
        var job = new UiJob(tasks);
        ResultErr? error = null;
        Assert.IsTrue(job.Start<int>("Probe", _ => throw new InvalidOperationException("kaputt"), _ => Assert.Fail(), failure => error = failure).IsOK());
        Finish(job);
        Assert.IsNotNull(error);
        Assert.IsFalse(error.IsOK());
        Assert.AreEqual("kaputt", error.Message);
        Assert.AreNotSame(FileJob.Cancelled, error);

        // Ohne Dienst derselbe Weg, schon in Start.
        ResultErr? synchronous = null;
        Assert.IsTrue(new UiJob(null).Start<int>("Probe", _ => throw new InvalidOperationException("auch"), _ => Assert.Fail(), failure => synchronous = failure).IsOK());
        Assert.AreEqual("auch", synchronous!.Message);
    }

    [TestMethod]
    public void Cancel_DeliversFileJobCancelled()
    {
        var job = new UiJob(tasks);
        using var started = new ManualResetEventSlim();
        int failures = 0;
        ResultErr? error = null;
        Assert.IsTrue(job.Start("Probe", context =>
        {
            started.Set();
            context.Token.WaitHandle.WaitOne();
            context.Token.ThrowIfCancellationRequested();
            return 1;
        }, _ => Assert.Fail(), failure => { error = failure; failures++; }).IsOK());
        Assert.IsTrue(started.Wait(5000));
        job.Cancel();
        Finish(job);
        Assert.AreSame(FileJob.Cancelled, error);
        Assert.AreEqual(1, failures);
        Assert.IsFalse(job.Poll(), "keine zweite Meldung");
        Assert.AreEqual(1, failures);
        Assert.IsFalse(job.IsBusy);
    }

    [TestMethod]
    public void Close_DiscardsResult()
    {
        var job = new UiJob(tasks);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        // Arbeit, die den Abbruch nicht beachtet: Ihr Ergebnis kommt trotzdem nicht mehr an.
        Assert.IsTrue(job.Start("Probe", _ => { started.Set(); release.Wait(CancellationToken.None); return 1; }, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        Assert.IsTrue(started.Wait(5000));
        job.Close();
        release.Set();
        WaitForWork(tasks);
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.IsBusy);
        Assert.AreEqual("", job.Name);
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.Start("Probe", _ => 1, _ => Assert.Fail(), _ => Assert.Fail()).IsOK(), "nach Close kein neuer Start");
    }

    [TestMethod]
    public void GenerationChanged_DiscardsResult()
    {
        int generation = 1;
        var job = new UiJob(tasks, () => generation);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Assert.IsTrue(job.Start("Probe", _ => { started.Set(); release.Wait(CancellationToken.None); return 1; }, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        Assert.IsTrue(started.Wait(5000));
        generation = 2;
        Assert.IsFalse(job.Poll());
        Assert.IsTrue(job.IsBusy, "belegt, bis die Arbeit wirklich endet");
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Cancelled, 5000), "Poll bricht selbst ab");
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.IsBusy);

        // Unter der neuen Generation laeuft der naechste Auftrag normal.
        int value = 0;
        Assert.IsTrue(job.Start("Probe", _ => 3, result => value = result, _ => Assert.Fail()).IsOK());
        Finish(job);
        Assert.AreEqual(3, value);
    }

    [TestMethod]
    public void Report_UpdatesProgress()
    {
        var job = new UiJob(tasks);
        using var reported = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Assert.IsTrue(job.Start("Probe", context =>
        {
            context.Report(37);
            reported.Set();
            release.Wait(CancellationToken.None);
            return 0;
        }, _ => { }, _ => Assert.Fail()).IsOK());
        Assert.IsTrue(reported.Wait(5000));
        Assert.AreEqual(37, job.Progress);
        Assert.AreEqual(37, tasks.Snapshot()[0].Progress, "die Aufgabenliste des Dienstes sieht den Wert weiterhin");
        release.Set();
        Finish(job);
        Assert.AreEqual(37, job.Progress, "zuletzt gemeldeter Wert");

        // Ein neuer Start beginnt wieder bei 0; ohne Dienst zaehlt Report genauso.
        var synchronous = new UiJob(null);
        long during = -1;
        Assert.IsTrue(synchronous.Start("Probe", context => { context.Report(5); return 0; }, _ => during = synchronous.Progress, _ => Assert.Fail()).IsOK());
        Assert.AreEqual(5, during);
        Assert.IsTrue(synchronous.Start("Probe", _ => 0, _ => during = synchronous.Progress, _ => Assert.Fail()).IsOK());
        Assert.AreEqual(0, during);
    }

    [TestMethod]
    public void ServiceFull_StartReturnsError()
    {
        using var release = new ManualResetEventSlim();
        for (int i = 0; i < BackgroundTaskService.Capacity; i++)
            Assert.IsTrue(tasks.Start("Belegt", _ => release.Wait(CancellationToken.None)).IsOK());
        var job = new UiJob(tasks);
        int callbacks = 0;
        var refused = job.Start("Probe", _ => 1, _ => callbacks++, _ => callbacks++);
        Assert.IsFalse(refused.IsOK());
        StringAssert.Contains(refused.Message, "Aufgabenlimit");
        Assert.IsFalse(job.IsBusy);
        Assert.AreEqual("", job.Name);
        Assert.IsFalse(job.Poll());
        Assert.AreEqual(0, callbacks);

        release.Set();
        WaitForWork(tasks);
        Assert.IsTrue(job.Start("Probe", _ => 1, _ => callbacks++, _ => Assert.Fail()).IsOK(), "nach freiem Platz wieder bereit");
        Finish(job);
        Assert.AreEqual(1, callbacks);
    }

    [TestMethod]
    public void Name_LongerThan40_StartReturnsError()
    {
        string tooLong = new('x', 41);
        foreach (var job in new[] { new UiJob(tasks), new UiJob(null) })
        {
            int callbacks = 0;
            var refused = job.Start(tooLong, _ => 1, _ => callbacks++, _ => callbacks++);
            Assert.IsFalse(refused.IsOK());
            Assert.AreEqual(ResultCode.InvalidArgument, refused.Code);
            Assert.AreEqual(0, callbacks);
            Assert.IsFalse(job.IsBusy);
            Assert.AreEqual("", job.Name);
            Assert.IsFalse(job.Start("", _ => 1, _ => callbacks++, _ => callbacks++).IsOK());

            Assert.IsTrue(job.Start(new string('x', 40), _ => 1, _ => callbacks++, _ => Assert.Fail()).IsOK(), "40 Zeichen sind erlaubt");
            if (job.IsBusy) Finish(job);
            Assert.AreEqual(1, callbacks);
        }
        Assert.AreEqual(1, tasks.Snapshot().Length, "nur der gueltige Name hat eine Aufgabe angelegt");
    }

    private static void WaitForWork(BackgroundTaskService service) => Assert.IsTrue(SpinWait.SpinUntil(
        () => Array.TrueForAll(service.Snapshot(), task => task.State >= BackgroundTaskState.Completed), 5000));

    private static void Finish(UiJob job) => Assert.IsTrue(SpinWait.SpinUntil(job.Poll, 5000));
}
