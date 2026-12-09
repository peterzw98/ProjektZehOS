using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>
/// Dateimanager mit Dateiauftraegen (#926). Der Pfadwaechter haelt die Arbeit an einem Pfad fest, und zwar unter der Speicher-Sperre:
/// Griffe die Schleife waehrenddessen selbst auf die Platte zu, bliebe der Test bis zum Zeitlimit stehen.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class FileManagerJobTests : IDisposable
{
    private const int Limit = 30000;
    private const int ActionY = 80;
    private const int FirstRowY = 148;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private readonly BackgroundTaskService tasks = new();
    private readonly ManualResetEventSlim reached = new();
    private readonly ManualResetEventSlim release = new();
    private readonly UserSession session = new("2", "bob", false, "/data/bob");
    private string root = "";
    private string? held;
    // true: haelt erst beim freien Platz, also nach dem Ordnerwechsel des Dienstes, und endet dort wie ein Abbruch.
    private bool heldIsCancelled;
    private FileService files = null!;

    [TestInitialize]
    public void Create()
    {
        root = Path.Combine(Path.GetTempPath(), "zehos-dateiauftrag-" + Guid.NewGuid().ToString("N"));
        foreach (string folder in new[] { "a", "b", "c" }) Directory.CreateDirectory(Path.Combine(root, folder));
        files = new FileService(root, session: session,
            pathGuard: (path, _) => { if (!heldIsCancelled) Wait(path); return ResultErr.CreateSuccess(); },
            diskSpace: path => heldIsCancelled && Wait(path) ? throw new OperationCanceledException()
                : ResultObjectFactory.CreateSuccess((2048L, 1024L)));
    }

    private bool Wait(string path)
    {
        if (!string.Equals(path, Volatile.Read(ref held), StringComparison.Ordinal)) return false;
        Volatile.Write(ref held, null);
        reached.Set();
        release.Wait(CancellationToken.None);
        return true;
    }

    [TestCleanup]
    public void Remove()
    {
        release.Set();
        Assert.IsTrue(tasks.StopAll(5000));
        Directory.Delete(root, true);
    }

    public void Dispose()
    {
        reached.Dispose();
        release.Dispose();
    }

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private FileManagerApp Start(int width = 796)
    {
        var app = new FileManagerApp(files, painter, _ => true, tasks);
        app.Resize(width, 526);
        app.Start();
        Finish(app);
        Assert.AreEqual(root, app.Location);
        return app;
    }

    /// <summary>Haelt die naechste Arbeit an diesem Pfad an, bis <see cref="Release"/> sie freigibt.</summary>
    private void Hold(string path, bool cancelled = false)
    {
        reached.Reset();
        release.Reset();
        heldIsCancelled = cancelled;
        Volatile.Write(ref held, path);
    }

    private void Reached() => Assert.IsTrue(reached.Wait(5000), "der Auftrag laeuft nicht auf einem Worker");

    private void Release(FileManagerApp app)
    {
        release.Set();
        Finish(app);
    }

    // Beendet auch Folgeauftraege (Neuladen, Vorschau, vorgemerktes Ziel): fertig, wenn eine Runde nichts Neues mehr startet.
    private void Finish(FileManagerApp app)
    {
        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            if (!Idle()) return false;
            app.Update(0);
            return Idle() && !app.CapturesEscape && !PollAgain(app);
        }, 10000), "Auftrag endet nicht");
    }

    private bool PollAgain(FileManagerApp app)
    {
        int before = tasks.Snapshot().Length == 0 ? 0 : tasks.Snapshot()[^1].Id;
        app.Update(0);
        return before != (tasks.Snapshot().Length == 0 ? 0 : tasks.Snapshot()[^1].Id);
    }

    private bool Idle() => Array.TrueForAll(tasks.Snapshot(), job => job.State is BackgroundTaskState.Completed or BackgroundTaskState.Cancelled);

    private static void Click(FileManagerApp app, int x, int y)
    {
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private static void Back(FileManagerApp app) => Click(app, 30, 30);
    private static void Forward(FileManagerApp app) => Click(app, 80, 30);
    private static void Key(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));
    private static void Type(FileManagerApp app, string text)
    {
        foreach (char c in text) app.Handle(new(InputEventType.Text, Character: c));
    }

    private void Go(FileManagerApp app, string path)
    {
        app.LoadDirectory(path, true);
        Finish(app);
        Assert.AreEqual(path, app.Location);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void NewFileSelectionSurvivesAReplacedReload()
    {
        var app = Start();
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        int item = Array.IndexOf(app.MenuLabels, "Neue Datei");
        Assert.IsTrue(item >= 0);
        Click(app, 310, app.MenuBounds.Y + 14 + item * 36);

        Hold(root, cancelled: true);
        Key(app, PhysicalKey.Enter);
        Assert.IsTrue(SpinWait.SpinUntil(() => { app.Update(0); return reached.IsSet; }, 5000));
        app.LoadDirectory(root, false);
        Release(app);

        string created = In("Neue Datei.txt");
        Assert.IsTrue(File.Exists(created));
        Assert.AreEqual(created, app.SelectedPath);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void WhileLoadingTheOldViewStaysAndWriteActionsAreOff()
    {
        var app = Start();
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Reached();
        app.Update(0);
        Assert.AreEqual($"Lade {In("a")} ... (Esc bricht ab)", app.Status);
        Assert.AreEqual(root, app.Location);
        Assert.IsTrue(app.CapturesEscape);

        // Zeichnen, Blaettern und Schreibaktionen: nichts davon greift zu oder merkt etwas vor.
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        Key(app, PhysicalKey.Down);
        Key(app, PhysicalKey.Up);
        Key(app, PhysicalKey.Delete);
        Key(app, PhysicalKey.Delete);
        Key(app, PhysicalKey.F2);
        Key(app, PhysicalKey.F5);
        Click(app, 400, ActionY);
        Type(app, "nein");
        Key(app, PhysicalKey.Enter);
        StringAssert.StartsWith(app.Status, "Lade ");

        Release(app);
        Assert.AreEqual(In("a"), app.Location);
        Assert.IsFalse(app.CapturesEscape);
        CollectionAssert.AreEquivalent(new[] { In("a"), In("b"), In("c") }, Directory.GetFileSystemEntries(root));
        Assert.IsTrue(app.NeedsAnimation, "das Ergebnis erscheint ohne Warten auf das naechste Halbsekundenbild");
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        Assert.IsFalse(app.NeedsAnimation);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void EscapeCancelsAndTheViewStaysUsable()
    {
        var app = Start();
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        // Der Dienst steht beim Abbruch schon im neuen Ordner, die Ansicht nicht.
        Hold(In("b"), cancelled: true);
        app.LoadDirectory("b", true);
        Reached();
        Key(app, PhysicalKey.Escape);
        Assert.AreEqual("Wird abgebrochen ...", app.Status);
        Release(app);
        Assert.AreEqual("Abgebrochen.", app.Status);
        Assert.AreEqual(root, app.Location);

        Key(app, PhysicalKey.Delete);
        Finish(app);
        Assert.IsTrue(Directory.Exists(In("a")), "Die Loeschrueckfrage von vor dem Laden gilt nicht mehr.");
        Click(app, 400, ActionY);
        Type(app, "neu");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.IsTrue(Directory.Exists(In("neu")), "Neue Ordner entstehen im angezeigten Ort, nicht im abgebrochenen.");
        app.LoadDirectory("c", true);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    [DataRow(true)]
    [DataRow(false)]
    public void LastNavigationWins(bool cancelled)
    {
        var app = Start();
        Hold(In("a"), cancelled);
        app.LoadDirectory("a", true);
        Reached();
        app.LoadDirectory("b", true);
        app.LoadDirectory("c", true);
        Assert.AreEqual($"Lade {In("c")} ... (Esc bricht ab)", app.Status);
        Release(app);
        Assert.AreEqual(In("c"), app.Location);
        Assert.AreEqual("", app.Status);
        Back(app);
        Finish(app);
        Assert.AreEqual(root, app.Location, "Uebersprungene Ziele stehen nicht im Verlauf.");
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void VirtualPlaceWaitsForTheRunningJob()
    {
        var app = Start();
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Reached();
        app.LoadDirectory("/sys", true);
        Assert.AreEqual(root, app.Location, "Der Dateidienst gehoert noch dem Auftrag.");
        Release(app);
        Assert.AreEqual("/sys", app.Location);
        app.LoadDirectory("..", true);
        Finish(app);
        Assert.AreEqual(root, app.Location, "Zurueck zum letzten angezeigten Ort.");
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void HistorySurvivesErrorsAndCountsStepsWhileLoading()
    {
        var app = Start();
        Go(app, In("a"));
        Go(app, In("b"));
        Go(app, In("c"));
        Directory.Delete(In("b"));
        Back(app);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location);
        Assert.AreNotEqual("", app.Status);
        Forward(app);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location, "Nach dem Fehler steht der Verlauf wieder am Ende.");

        Hold(In("b"));
        Back(app);
        Reached();
        Back(app);
        Release(app);
        Assert.AreEqual(In("a"), app.Location, "Zweimal Zurueck geht auch waehrend des Ladens zwei Schritte.");

        Directory.CreateDirectory(In("b"));
        Hold(In("b"), cancelled: true);
        Forward(app);
        Reached();
        Key(app, PhysicalKey.Escape);
        Release(app);
        Forward(app);
        Finish(app);
        Assert.AreEqual(In("b"), app.Location, "Abbruch stellt die Verlaufsstelle zurueck.");
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void PathTypedWhileLoadingOrWritingSurvivesTheResult()
    {
        var app = Start();
        Click(app, 300, 30);
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Reached();
        TypePath(app, In("b")[..^1]);
        Release(app);
        Assert.AreEqual(In("a"), app.Location);
        Type(app, "b");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.AreEqual(In("b"), app.Location, app.Status);

        // Ohne neue Eingabe zeigt das Feld wieder den geladenen Ort: Enter laedt ihn erneut.
        Go(app, root);
        Click(app, 300, 30);
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.AreEqual(root, app.Location);

        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Hold(In("a"));
        Key(app, PhysicalKey.Delete);
        Reached();
        Click(app, 300, 30);
        TypePath(app, In("c")[..^1]);
        Release(app);
        Type(app, "c");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location, app.Status);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void UpCountsLevelsWhileLoading()
    {
        string deep = In("a", "x", "y");
        Directory.CreateDirectory(deep);
        var app = Start();
        Go(app, deep);
        Click(app, 300, 400);
        Hold(In("a", "x"));
        Key(app, PhysicalKey.Backspace);
        Reached();
        Key(app, PhysicalKey.Backspace);
        Release(app);
        Assert.AreEqual(In("a"), app.Location);

        // Nach Esc zaehlt wieder der angezeigte Ort.
        Go(app, deep);
        Hold(In("a", "x"));
        Key(app, PhysicalKey.Backspace);
        Reached();
        Key(app, PhysicalKey.Escape);
        Key(app, PhysicalKey.Backspace);
        Release(app);
        Assert.AreEqual(In("a", "x"), app.Location);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void FinishedNamingLeavesThePathFieldAlone()
    {
        var app = Start();
        Click(app, 400, ActionY);
        Type(app, "neu");
        Hold(In("neu"));
        Key(app, PhysicalKey.Enter);
        Reached();
        Click(app, 300, 30);
        TypePath(app, In("c")[..^1]);
        Release(app);
        Assert.AreEqual("Ordner angelegt: neu", app.Status);
        for (int count = 0; count < 3; count++) app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Delete));
        Finish(app);
        Assert.IsTrue(Directory.Exists(In("a")), "Entf gilt dem Pfadfeld");
        Type(app, "c");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location, app.Status);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void NavigationEndingTheNamingLeavesThePathFieldAlone()
    {
        var app = Start();
        Click(app, 400, ActionY);
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Reached();
        Click(app, 300, 30);
        TypePath(app, In("c")[..^1]);
        Release(app);
        Assert.AreEqual(In("a"), app.Location);
        Type(app, "c");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.AreEqual(In("c"), app.Location, app.Status);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    [DataRow(PhysicalKey.Delete)]
    [DataRow(PhysicalKey.Backspace)]
    public void KeyHeldInTheNameFieldDoesNotReachTheList(object key)
    {
        var app = Start();
        Click(app, 400, ActionY);
        Type(app, "neu");
        Hold(In("neu"));
        Key(app, PhysicalKey.Enter);
        Reached();
        Key(app, (PhysicalKey)key);
        Release(app);
        for (int count = 0; count < 3; count++) app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)(PhysicalKey)key, IsRepeat: true));
        Finish(app);
        Assert.AreEqual(root, app.Location);
        Assert.AreEqual("Ordner angelegt: neu", app.Status);
        Assert.IsTrue(Directory.Exists(In("a")));
        // Der Fokus steht trotzdem auf der Liste: Neue Tastendruecke fragen nach und loeschen.
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Assert.IsFalse(Directory.Exists(In("a")));
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void EntryChosenWhileWritingOrReloadingStaysSelected()
    {
        var app = Start();
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Hold(In("a"));
        Key(app, PhysicalKey.Delete);
        Reached();
        Key(app, PhysicalKey.Down);
        Key(app, PhysicalKey.Down);
        Release(app);
        Assert.AreEqual("Geloescht: a", app.Status);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        StringAssert.StartsWith(app.Status, "\"c\" wirklich loeschen?");
    }

    private static void TypePath(FileManagerApp app, string path)
    {
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        app.Handle(new(InputEventType.KeyDown, KeyCode: 30));
        app.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
        Type(app, path);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void OnlyThePreviewOfTheLastSelectionAppears()
    {
        foreach (string name in new[] { "1", "2", "3" }) File.WriteAllText(In("a", name), "Inhalt " + name);
        var app = Start(1500);
        Go(app, In("a"));
        Assert.AreEqual("Inhalt 1", app.PreviewText);
        Click(app, 500, FirstRowY);
        Hold(In("a", "2"));
        Key(app, PhysicalKey.Down);
        Reached();
        Assert.AreEqual("", app.PreviewText);
        Assert.IsFalse(app.CapturesEscape, "Eine Vorschau sperrt nichts.");
        Key(app, PhysicalKey.Down);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(Idle, 5000));
        app.Update(0);
        Assert.AreNotEqual("Inhalt 2", app.PreviewText);
        Finish(app);
        Assert.AreEqual("Inhalt 3", app.PreviewText);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void LoadingAndWritingTakePrecedenceOverThePreview()
    {
        File.WriteAllText(In("a", "1"), "eins");
        File.WriteAllText(In("a", "2"), "zwei");
        var app = Start(1500);
        Go(app, In("a"));
        Click(app, 500, FirstRowY);
        Hold(In("a", "2"));
        Key(app, PhysicalKey.Down);
        Reached();
        // Loeschen wartet auf die Vorschau; ein Ordnerwechsel verdraengt es nicht.
        Key(app, PhysicalKey.Delete);
        Key(app, PhysicalKey.Delete);
        Assert.AreEqual("Loesche 2 ...", app.Status);
        app.LoadDirectory(In("b"), true);
        Release(app);
        Assert.IsFalse(File.Exists(In("a", "2")));
        Assert.AreEqual(In("a"), app.Location);
        Assert.AreEqual("Geloescht: 2", app.Status);
        Assert.AreEqual("eins", app.PreviewText);

        Hold(In("a"), cancelled: true);
        Key(app, PhysicalKey.F5);
        Reached();
        Key(app, PhysicalKey.Escape);
        Release(app);
        Assert.AreEqual("Abgebrochen.", app.Status);
        Assert.AreEqual("eins", app.PreviewText);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void WriteActionsRunAsJobsAndReportTheirResult()
    {
        File.WriteAllText(In("c", "x"), "inhalt");
        var app = Start();
        Go(app, In("c"));
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.F2);
        Type(app, "y");
        Hold(In("c", "y"));
        Key(app, PhysicalKey.Enter);
        Reached();
        Assert.AreEqual("Benenne um ...", app.Status);
        Key(app, PhysicalKey.Enter);
        // Esc haelt begonnenes Schreiben nicht auf.
        Key(app, PhysicalKey.Escape);
        Release(app);
        Assert.AreEqual("Umbenannt in y", app.Status);
        Assert.AreEqual("inhalt", File.ReadAllText(In("c", "y")));

        Click(app, 400, ActionY);
        Type(app, "y");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        StringAssert.DoesNotMatch(app.Status, new("^(Ordner angelegt|$)"));
        Type(app, "2");
        Key(app, PhysicalKey.Enter);
        Finish(app);
        Assert.IsTrue(Directory.Exists(In("c", "y2")), "Nach dem Fehler bleibt das Namensfeld zum Korrigieren offen.");
        Assert.AreEqual("Ordner angelegt: y2", app.Status);

        // Ein waehrend des Loeschens gewaehltes Ziel ersetzt das Neuladen; das Ergebnis bleibt trotzdem sichtbar.
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Hold(In("c", "y2"));
        Key(app, PhysicalKey.Delete);
        Reached();
        app.LoadDirectory(In("a"), true);
        Release(app);
        Assert.IsFalse(Directory.Exists(In("c", "y2")));
        Assert.AreEqual(In("a"), app.Location);
        Assert.AreEqual("Geloescht: y2", app.Status);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void ClosingLetsStartedWritingFinishAndDropsTheResult()
    {
        var app = Start();
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Finish(app);
        Hold(In("a"));
        Key(app, PhysicalKey.Delete);
        Reached();
        app.LoadDirectory("b", true);
        app.Close();
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(Idle, 5000));
        app.Update(0);
        Assert.IsFalse(Directory.Exists(In("a")));
        Assert.AreEqual(root, app.Location);
        Assert.IsFalse(app.CapturesEscape);
        Assert.AreEqual(BackgroundTaskState.Cancelled, tasks.Snapshot()[^1].State);
    }

    [TestMethod, Timeout(Limit, CooperativeCancellation = true)]
    public void AccountChangeDropsResultAndPendingNavigation()
    {
        var app = Start();
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Reached();
        app.LoadDirectory("b", true);
        session.Login("3", "eve", false, "/data/eve");
        Release(app);
        Assert.AreEqual(root, app.Location);
        Assert.IsFalse(app.CapturesEscape);
        Assert.AreEqual(2, tasks.Snapshot().Length, "nur Start und a; b lief nie an");
    }

    [TestMethod]
    public void MissingWorkerIsReportedInsteadOfLoadingOnTheLoop()
    {
        var limited = new BackgroundTaskService(_ => ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Stack"));
        var app = new FileManagerApp(files, painter, _ => true, limited);
        Hold(In("a"));
        app.LoadDirectory("a", true);
        Assert.AreEqual("kein Stack", app.Status);
        Assert.IsFalse(reached.IsSet);
        Assert.IsFalse(app.CapturesEscape);
    }
}
