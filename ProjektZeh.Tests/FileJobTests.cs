using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>Auftragsbaustein fuer Dateioperationen (#926): Uebergabe nur ueber Poll, Abbruch, Verfall, Kontomomentaufnahme.</summary>
[TestClass]
public sealed class FileJobTests
{
    private readonly BackgroundTaskService tasks = new();
    private readonly FileService files = new(Path.GetTempPath());

    [TestMethod]
    public void ResultIsDeliveredOnceByPollOnTheCallingThread()
    {
        var job = new FileJob(files, tasks);
        int workThread = 0, doneThread = 0, delivered = 0;
        using var release = new ManualResetEventSlim();
        Start(job, () => { release.Wait(CancellationToken.None); workThread = Environment.CurrentManagedThreadId; return 42; },
            value => { Assert.AreEqual(42, value); Assert.IsFalse(job.IsBusy); doneThread = Environment.CurrentManagedThreadId; delivered++; });
        Assert.IsTrue(job.IsBusy);
        Assert.IsFalse(job.Poll(), "noch nicht fertig");
        release.Set();
        WaitForWork(tasks);
        Assert.AreEqual(0, delivered, "ohne Poll kein Ergebnis");
        Assert.IsTrue(job.IsBusy);

        Assert.IsTrue(job.Poll());
        Assert.IsFalse(job.Poll());
        Assert.AreEqual(1, delivered);
        Assert.AreEqual(Environment.CurrentManagedThreadId, doneThread);
        Assert.AreNotEqual(doneThread, workThread);
    }

    [TestMethod]
    public void ExceptionIsReportedAndTheNextStartWorks()
    {
        var job = new FileJob(files, tasks);
        ResultErr? error = null;
        Assert.IsTrue(job.Start<int>("test", () => throw new InvalidOperationException("kaputt"), _ => Assert.Fail(), failure => error = failure).IsOK());
        Finish(job);
        Assert.AreEqual("kaputt", error!.Message);

        int value = 0;
        Start(job, () => 7, result => value = result);
        Finish(job);
        Assert.AreEqual(7, value);
    }

    [TestMethod]
    public void CallbackMayStartTheNextJob()
    {
        var job = new FileJob(files, tasks);
        int value = 0;
        Start(job, () => 1, _ => Start(job, () => 2, result => value = result));
        Finish(job);
        Assert.IsTrue(job.IsBusy);
        Finish(job);
        Assert.AreEqual(2, value);
    }

    [TestMethod]
    public void SecondStartIsRejectedWhileBusy()
    {
        var job = new FileJob(files, tasks);
        int value = 0;
        Start(job, () => 1, result => value = result);
        WaitForWork(tasks);
        // Auch ein fertiges, noch nicht abgeholtes Ergebnis belegt den Baustein.
        Assert.IsFalse(job.Start("test", () => 2, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        Assert.IsTrue(job.Poll());
        Assert.AreEqual(1, value);
    }

    [TestMethod]
    public void CancelBeforeTheWorkerStartsSkipsTheWork()
    {
        Thread? worker = null;
        var paused = new BackgroundTaskService(body =>
        {
            worker = new Thread(body) { IsBackground = true };
            return ResultObjectFactory.CreateSuccess(worker);
        });
        var job = new FileJob(files, paused);
        bool ran = false;
        ResultErr? error = null;
        Assert.IsTrue(job.Start("test", () => ran = true, _ => Assert.Fail(), failure => error = failure).IsOK());
        job.Cancel();
        worker!.Start();
        Assert.IsTrue(paused.StopAll(5000));
        Assert.IsTrue(job.Poll());
        Assert.IsFalse(ran);
        Assert.AreSame(FileJob.Cancelled, error);
        StringAssert.Contains(error!.Message, "cause='Cancelled'");
    }

    [TestMethod]
    public void CancelDuringTheWorkReportsCancelled()
    {
        var job = new FileJob(files, tasks);
        using var started = new ManualResetEventSlim();
        using var cancelled = new ManualResetEventSlim();
        ResultErr? error = null;
        Assert.IsTrue(job.Start<int>("test", () =>
        {
            started.Set();
            cancelled.Wait(CancellationToken.None);
            throw new OperationCanceledException();
        }, _ => Assert.Fail(), failure => error = failure).IsOK());
        Assert.IsTrue(started.Wait(5000));
        job.Cancel();
        cancelled.Set();
        Finish(job);
        Assert.AreSame(FileJob.Cancelled, error);
    }

    [TestMethod]
    public void CancelAfterTheWorkKeepsItsRealResult()
    {
        var job = new FileJob(files, tasks);
        int value = 0;
        Start(job, () => 5, result => value = result);
        WaitForWork(tasks);
        job.Cancel();
        Assert.IsTrue(job.Poll());
        Assert.AreEqual(5, value);
        job.Cancel(); // ohne Auftrag wirkungslos
    }

    [TestMethod]
    public void CloseDropsTheResultAndRejectsFurtherStarts()
    {
        var job = new FileJob(files, tasks);
        using var release = new ManualResetEventSlim();
        Assert.IsTrue(job.Start("test", () => { release.Wait(CancellationToken.None); return 1; }, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        job.Close();
        release.Set();
        WaitForWork(tasks);
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.IsBusy);
        Assert.IsFalse(job.Start("test", () => 2, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
    }

    [TestMethod]
    public void ChangedGenerationCancelsAndDropsTheResult()
    {
        int generation = 1;
        var job = new FileJob(files, tasks, () => generation);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Assert.IsTrue(job.Start("test", () => { started.Set(); release.Wait(CancellationToken.None); return 1; }, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        Assert.IsTrue(started.Wait(5000));
        generation = 2;
        Assert.IsFalse(job.Poll());
        Assert.IsTrue(job.IsBusy, "der Dateidienst ist bis zum Ende der Arbeit belegt");
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Cancelled, 5000), "Poll bricht selbst ab");
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.IsBusy);

        int value = 0;
        Start(job, () => 3, result => value = result);
        Finish(job);
        Assert.AreEqual(3, value);
    }

    [TestMethod]
    public void FailedThreadStartIsReportedAndLeavesTheJobFree()
    {
        bool fail = true;
        var limited = new BackgroundTaskService(body => fail
            ? ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Stack")
            : ThreadStarter.TryStart(body));
        var job = new FileJob(files, limited);
        bool ran = false;
        var refused = job.Start("test", () => ran = true, _ => Assert.Fail(), _ => Assert.Fail());
        Assert.AreEqual("kein Stack", refused.Message);
        Assert.IsFalse(job.IsBusy);
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(ran, "nicht ersatzweise auf der Schleife");

        fail = false;
        Start(job, () => 1, _ => { });
        WaitForWork(limited);
        Assert.IsTrue(job.Poll());
    }

    [TestMethod]
    public void WithoutTasksEverythingRunsInStart()
    {
        var job = new FileJob(files, null);
        int thread = 0, value = 0;
        ResultErr? error = null;
        Start(job, () => { thread = Environment.CurrentManagedThreadId; return 1; }, first => Start(job, () => first + 1, result => value = result));
        Assert.AreEqual(2, value);
        Assert.AreEqual(Environment.CurrentManagedThreadId, thread);
        Assert.IsFalse(job.IsBusy);
        Assert.IsTrue(job.Start<int>("test", () => throw new IOException("weg"), _ => Assert.Fail(), failure => error = failure).IsOK());
        Assert.AreEqual("weg", error!.Message);
        Assert.IsFalse(job.Poll());
        job.Close();
        Assert.IsFalse(job.Start("test", () => 1, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
    }

    [TestMethod]
    public void RunningJobKeepsTheAccountItStartedWith()
    {
        var session = new UserSession("u1", "anna", false, "/data/anna");
        // /proc ist nur angemeldet lesbar; das prueft die Sitzung, mit der der Dienst gerade rechnet.
        var own = new FileService(Path.GetTempPath(), session: session, virtualSource: _ => ResultObjectFactory.CreateSuccess<byte[]>([65]));
        var job = new FileJob(own, tasks, () => 0);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool allowed = false;
        Start(job, () =>
        {
            started.Set();
            release.Wait(CancellationToken.None);
            return own.ReadTextOrVirtual("/proc/uptime").IsOK() ? 1 : 0;
        }, value => allowed = value == 1);
        Assert.IsTrue(started.Wait(5000));
        session.Logout();
        release.Set();
        Finish(job);
        Assert.IsTrue(allowed, "der Auftrag rechnet mit der Momentaufnahme");
        Assert.AreSame(session, own.Session);
        Assert.IsFalse(own.ReadTextOrVirtual("/proc/uptime").IsOK(), "danach gilt wieder die lebende Sitzung");
    }

    [TestMethod]
    public void SessionChangeOfTheFileServiceDropsTheResultByDefault()
    {
        var session = new UserSession("u1", "anna", false, "/data/anna");
        var job = new FileJob(new FileService(Path.GetTempPath(), session: session), tasks);
        Assert.IsTrue(job.Start("test", () => 1, _ => Assert.Fail(), _ => Assert.Fail()).IsOK());
        session.Login("u2", "bert", false, "/data/bert");
        WaitForWork(tasks);
        Assert.IsFalse(job.Poll());
        Assert.IsFalse(job.IsBusy);
    }

    [TestMethod]
    public void SnapshotIsIndependentAndEmptyWithoutLogin()
    {
        var session = new UserSession("u1", "anna", true, "/data/anna");
        var copy = session.Snapshot();
        session.Logout();
        Assert.AreEqual("u1", copy.UserId);
        Assert.AreEqual("anna", copy.UserName);
        Assert.IsTrue(copy.IsAdministrator);
        Assert.AreEqual("/data/anna", copy.HomeDirectory);
        Assert.IsNull(session.Snapshot().UserId);
    }

    private static void Start(FileJob job, Func<int> work, Action<int> done)
    {
        var started = job.Start("test", work, done, failure => Assert.Fail(failure.Message));
        Assert.IsTrue(started.IsOK(), started.Message);
    }

    // Nicht StopAll: das braeche einen Auftrag ab, den der Worker noch nicht begonnen hat.
    private static void WaitForWork(BackgroundTaskService service) => Assert.IsTrue(SpinWait.SpinUntil(
        () => Array.TrueForAll(service.Snapshot(), task => task.State >= BackgroundTaskState.Completed), 5000));

    private static void Finish(FileJob job) => Assert.IsTrue(SpinWait.SpinUntil(job.Poll, 5000));
}
