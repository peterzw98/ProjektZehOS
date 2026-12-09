using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>Dateibefehle als Auftrag neben der Ereignisschleife (#926): Ausgabe, Vorauspuffer, Abbruch, Abmeldung, Tab.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ShellFileWorkTests : IDisposable
{
    private readonly BackgroundTaskService tasks = new();
    private readonly ManualResetEventSlim started = new();
    private readonly ManualResetEventSlim release = new();
    private readonly UserSession session = new("u1", "anna", false, "/anna");
    private string directory = "";
    private bool cancelWork;
    private string? password;
    private FileService files = null!;
    private ShellService shell = null!;
    private TerminalApp terminal = null!;

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-filework-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        files = new FileService(directory, session: session);
        shell = CreateShell(files);
        terminal = new TerminalApp(shell, new byte[4096], 8, 16, 120);
    }

    public void Dispose()
    {
        release.Set();
        Assert.IsTrue(tasks.StopAll(5000));
        Directory.Delete(directory, true);
        started.Dispose();
        release.Dispose();
    }

    [TestMethod]
    public void OtherTerminalAndEditorStayUsableWhileCopyHangs()
    {
        Assert.IsTrue(shell.ExecuteLine("echo", new Output()).IsOK());
        File.WriteAllText(Path.Combine(directory, "a"), "inhalt");
        var slow = new FileService(directory, isRegularFile: _ => { started.Set(); release.Wait(CancellationToken.None); return true; });
        var copying = new TerminalApp(CreateShell(slow), new byte[4096], 8, 16, 120);
        Enter(copying, "cp a b");
        Assert.IsTrue(started.Wait(5000));
        copying.Update(0);
        Type(copying, "echo halb");
        Assert.AreEqual("echo halb", copying.Editor.Text);
        Assert.IsTrue(copying.CapturesEscape);

        Enter(terminal, "echo frei");
        Assert.AreEqual("zehos> echo frei\nfrei", Text(terminal));

        release.Set();
        Wait(copying);
        Assert.AreEqual("inhalt", File.ReadAllText(Path.Combine(directory, "b")));
        Assert.AreEqual("echo halb", copying.Editor.Text);
        Assert.AreEqual("zehos> cp a b", Text(copying));
    }

    [TestMethod]
    public void RmR_RunsAsFileWork_ShellStaysResponsive()
    {
        Assert.IsTrue(shell.ExecuteLine("echo", new Output()).IsOK());
        Directory.CreateDirectory(Path.Combine(directory, "d"));
        File.WriteAllText(Path.Combine(directory, "d", "a"), "x");
        var slow = new FileService(directory, isRegularFile: _ => { started.Set(); release.Wait(CancellationToken.None); return true; });
        var removing = new TerminalApp(CreateShell(slow), new byte[4096], 8, 16, 120);
        Enter(removing, "rm -r d");
        Assert.IsTrue(started.Wait(5000));
        Enter(terminal, "echo frei");
        Assert.AreEqual("zehos> echo frei\nfrei", Text(terminal));
        release.Set();
        Wait(removing);
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "d")));
    }

    [TestMethod]
    public void OutputComesOnlyFromPollAndKeepsCommandOrder()
    {
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        foreach (string line in new[] { "echo eins", "write f zwei", "cat f", "echo drei" }) Enter(terminal, line);
        release.Set();
        SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Completed, 5000);
        Assert.AreEqual("zehos> hang", Text(terminal), "nur Poll schreibt");
        Wait(terminal);
        Assert.AreEqual("zehos> hang\nfertig\nzehos> echo eins\neins\nzehos> write f zwei\nzehos> cat f\nzwei\nzehos> echo drei\ndrei", Text(terminal));
        CollectionAssert.AreEqual(new[] { "hang", "echo eins", "write f zwei", "cat f", "echo drei" }, new List<string>(shell.History));
        // Auch der Zeileneditor kennt die vorausgetippten Zeilen.
        Key(terminal, PhysicalKey.Up);
        Assert.AreEqual("echo drei", terminal.Editor.Text);
    }

    [TestMethod]
    public void QueueIsBoundedAndReportsTheRejectedLine()
    {
        Enter(terminal, "hang");
        for (int index = 0; index < ShellService.MaximumQueuedLines; index++) Enter(terminal, "echo n" + index);
        Enter(terminal, "echo zuviel");
        Assert.AreEqual("zehos> hang\nEingabepuffer voll.", Text(terminal));
        release.Set();
        Wait(terminal);
        Assert.IsFalse(Text(terminal).Contains("zuviel", StringComparison.Ordinal));
        Assert.IsTrue(Text(terminal).EndsWith("zehos> echo n15\nn15", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("login anna")]
    [DataRow("LOGIN anna")]
    [DataRow("passwd")]
    [DataRow("user add bert user")]
    [DataRow("security setup anna")]
    [DataRow("logout")]
    [DataRow("p")]
    [DataRow("alias l=login")]
    [DataRow("alias \"l=login anna\"")]
    [DataRow("alias m=alias")]
    [DataRow("alias q=p")]
    [DataRow("run prog")]
    [DataRow("RUN prog")]
    [DataRow("r prog")]
    [DataRow("alias x=run")]
    public void LineAfterAPasswordCommandIsNeverQueuedOrShown(string command)
    {
        Enter(terminal, "alias p=passwd anna");
        Enter(terminal, "alias r=run");
        Enter(terminal, "hang");
        Enter(terminal, command);
        terminal.Update(0);
        Type(terminal, "geheim");
        Assert.AreEqual("******", terminal.Editor.DisplayText);
        Key(terminal, PhysicalKey.Enter);
        Assert.IsFalse(Text(terminal).Contains("geheim", StringComparison.Ordinal));
        Assert.IsTrue(Text(terminal).Contains("Eingabe verworfen", StringComparison.Ordinal));
        release.Set();
        Wait(terminal);
        Assert.IsFalse(Text(terminal).Contains("geheim", StringComparison.Ordinal));
        Assert.IsFalse(string.Join('\n', shell.History).Contains("geheim", StringComparison.Ordinal));
        Assert.IsNull(terminal.Editor.Suggestion);
    }

    [TestMethod]
    [DataRow("security adopt a anna")]
    [DataRow("user list")]
    [DataRow("alias ll=ls")]
    [DataRow("echo login")]
    public void HarmlessCommandsKeepTheQueueOpen(string command)
    {
        Enter(terminal, "hang");
        Enter(terminal, command);
        Enter(terminal, "echo danach");
        release.Set();
        Wait(terminal);
        Assert.IsTrue(Text(terminal).EndsWith("zehos> echo danach\ndanach", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HalfTypedPasswordContinuesWhenTheQueuedLoginAsks()
    {
        Enter(terminal, "hang");
        Enter(terminal, "login anna");
        terminal.Update(0);
        Type(terminal, "gehe");
        release.Set();
        Wait(terminal);
        Assert.IsTrue(shell.IsSecretInput);
        Type(terminal, "im");
        Key(terminal, PhysicalKey.Enter);
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return !shell.IsBusy; }, 5000));
        Assert.AreEqual("geheim", password);
        Assert.IsTrue(Text(terminal).Contains("zehos> ********", StringComparison.Ordinal));
        Assert.IsFalse(Text(terminal).Contains("gehe", StringComparison.Ordinal));
    }

    [TestMethod]
    public void InterruptClearsTheQueueKeepsTheShellOccupiedAndDropsHalfTypedPasswords()
    {
        cancelWork = true;
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        Enter(terminal, "echo verworfen");
        Enter(terminal, "login anna");
        terminal.Update(0);
        Type(terminal, "gehe");
        Interrupt(terminal);
        terminal.Update(0);
        Assert.AreEqual("", terminal.Editor.Text, "ein angefangenes Kennwort darf nicht sichtbar werden");
        Interrupt(terminal);
        Assert.IsTrue(shell.HasForeground, "der Dateidienst ist noch in Benutzung");
        Enter(terminal, "echo danach");
        release.Set();
        Wait(terminal);
        Assert.AreEqual("zehos> hang\n^C\nWird noch beendet ...\nAbgebrochen.\nzehos> echo danach\ndanach", Text(terminal));
    }

    [TestMethod]
    public void EscapeInterruptsLikeControlC()
    {
        cancelWork = true;
        Enter(terminal, "hang");
        Key(terminal, PhysicalKey.Escape);
        release.Set();
        Wait(terminal);
        StringAssert.StartsWith(Text(terminal), "zehos> hang\n^C\n");
    }

    [TestMethod]
    public void ForeignCancellationDropsFollowingLines()
    {
        cancelWork = true;
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        Enter(terminal, "echo quelle-loeschen");
        release.Set();
        Wait(terminal);
        Assert.AreEqual("zehos> hang\nAbgebrochen.", Text(terminal));
    }

    [TestMethod]
    public void LogoutDropsResultAndQueueButTheNextLoginNeedsNoWaiting()
    {
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        Enter(terminal, "echo alt");
        session.Logout();
        terminal.Update(0);
        Assert.IsFalse(shell.HasForeground);
        var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("login bert", output).IsOK());
        Assert.IsTrue(shell.IsSecretInput, "die Anmeldung wartet nicht auf den alten Auftrag");
        Assert.IsFalse(shell.WillQueue("geheim"));
        Assert.IsTrue(shell.ExecuteLine("geheim", output).IsOK());
        Assert.IsTrue(SpinWait.SpinUntil(() => { shell.Poll(output); return !shell.IsBusy; }, 5000));
        session.Login("u2", "bert", false, directory);
        // Der Dateidienst rechnet noch mit dem alten Konto: Befehle des neuen warten auf dessen Ende.
        Assert.IsTrue(shell.WillQueue("pwd"));
        files.ResetDirectory("/verspaetetes-cd");
        Enter(terminal, "pwd");
        release.Set();
        Wait(terminal);
        Assert.AreEqual("zehos> pwd\n" + directory, Text(terminal));
    }

    [TestMethod]
    public void CloseDropsEverything()
    {
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        Enter(terminal, "write danach x");
        terminal.Close();
        release.Set();
        Assert.IsTrue(tasks.StopAll(5000));
        terminal.Update(0);
        Assert.AreEqual(0, terminal.Buffer.Count);
        Assert.IsFalse(File.Exists(Path.Combine(directory, "danach")));
    }

    [TestMethod]
    public void ErrorsAreShownAndTheTerminalStaysUsable()
    {
        Enter(terminal, "cat fehlt");
        Wait(terminal);
        Enter(terminal, "boom");
        Wait(terminal);
        Enter(terminal, "echo ok");
        string text = Text(terminal);
        StringAssert.Contains(text, "fehlt");
        StringAssert.Contains(text, "zehos> boom\nkaputt\nzehos> echo ok\nok");
    }

    [TestMethod]
    public void WorkerStartFailureIsReportedAndNothingRuns()
    {
        var refusing = new BackgroundTaskService(_ => ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Thread"));
        var own = new ShellService(new FileShellCommands(files).Commands, files: files, fileTasks: refusing);
        Assert.AreEqual("kein Thread", own.ExecuteLine("write f x", new Output()).Message);
        Assert.IsFalse(own.HasForeground);
        Assert.IsFalse(File.Exists(Path.Combine(directory, "f")));
        Assert.IsTrue(own.ExecuteLine("echo ok", new Output()).IsOK());
    }

    [TestMethod]
    public void DeniedLaterStageStopsThePipelineBeforeItsFirstStage()
    {
        int executed = 0;
        var own = new ShellService([new("find", "find", "Test", true, (_, _) => executed++) { UsesFiles = true }],
            authorize: name => name == "sort" ? ResultErr.CreateFailure(ResultCode.Failure, "verboten") : ResultErr.CreateSuccess(),
            files: files, fileTasks: tasks);
        Assert.AreEqual("verboten", own.ExecuteLine("find | sort", new Output()).Message);
        Assert.IsFalse(own.HasForeground);
        Assert.AreEqual(0, executed);
    }

    /// <summary>Pipes, Umleitungen und Anzeige liefern dasselbe wie ohne Worker, auch rohe Inhalte ohne Schlussumbruch (#947).</summary>
    [TestMethod]
    [DataRow("a\nb")]
    [DataRow("b\na\n")]
    [DataRow("\n\n")]
    [DataRow("")]
    [DataRow("x\r\ny\r\n")]
    public void PipesAndRedirectionsMatchTheSynchronousShell(string content)
    {
        string[] lines =
        [
            "cat in", "cat in > copy", "cat in >> copy", "cat copy | cat in", "cat in | sort | uniq", "cat in | wc", "wc -l in", "grep a in > hit",
            "echo x >> hit", "ls", "history | tail -n 2", "cat in > /dev/null", "echo x > /proc/version", "cat fehlt | sort", "find . in", "cd .."
        ];
        string Run(BackgroundTaskService? worker, out string copy, out string hit)
        {
            string root = Path.Combine(directory, "lauf");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "in"), content);
            var own = new FileService(root, session: session);
            var view = new TerminalApp(new ShellService(new FileShellCommands(own).Commands, files: own, fileTasks: worker), new byte[4096], 8, 16, 200);
            foreach (string line in lines) { Enter(view, line); Wait(view); }
            copy = File.ReadAllText(Path.Combine(root, "copy"));
            hit = File.ReadAllText(Path.Combine(root, "hit"));
            Directory.Delete(root, true);
            return Text(view) + "\n" + own.CurrentDirectory;
        }
        string expected = Run(null, out string expectedCopy, out string expectedHit);
        Assert.AreEqual(expected, Run(tasks, out string copy, out string hit));
        Assert.AreEqual(content + content, expectedCopy);
        Assert.AreEqual(expectedCopy, copy);
        Assert.AreEqual(expectedHit, hit);
    }

    [TestMethod]
    public void AppendingFromTwoShellsLosesNoLine()
    {
        var first = CreateShell(new FileService(directory));
        var second = CreateShell(new FileService(directory));
        var output = new Output();
        for (int index = 0; index < 40; index++)
        {
            Assert.IsTrue(first.ExecuteLine("echo a >> log", output).IsOK());
            Assert.IsTrue(second.ExecuteLine("echo b >> log", output).IsOK());
            Assert.IsTrue(SpinWait.SpinUntil(() => { first.Poll(output); second.Poll(output); return !first.HasForeground && !second.HasForeground; }, 5000));
        }
        Assert.AreEqual(80, File.ReadAllLines(Path.Combine(directory, "log")).Length);
        Assert.AreEqual("", output.Text);
    }

    [TestMethod]
    public void PagerOpensFromPollAndQueuedLinesWaitForItsEnd()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        // Den Alias gibt es erst beim Ausfuehren; nur deshalb warten hier noch Zeilen hinter less.
        Enter(terminal, "hang");
        Enter(terminal, "alias l=less");
        Enter(terminal, "l f");
        Enter(terminal, "echo danach");
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return shell.PagerText != null; }, 5000));
        Assert.AreEqual("seite", shell.PagerText);
        terminal.Update(0);
        Assert.IsTrue(Text(terminal).EndsWith("zehos> l f", StringComparison.Ordinal));
        Type(terminal, "q");
        // Noch vor dem naechsten Poll getippt: darf die wartende Zeile nicht ueberholen.
        Enter(terminal, "echo zuletzt");
        Wait(terminal);
        Assert.IsTrue(Text(terminal).EndsWith("zehos> l f\nzehos> echo danach\ndanach\nzehos> echo zuletzt\nzuletzt", StringComparison.Ordinal));
    }

    [TestMethod]
    public void InterruptUnderThePagerDropsWaitingLines()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        File.WriteAllText(Path.Combine(directory, "opfer"), "bleibt");
        Enter(terminal, "hang");
        Enter(terminal, "alias l=less");
        Enter(terminal, "l f");
        Enter(terminal, "rm opfer");
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return shell.PagerText != null; }, 5000));
        Interrupt(terminal);
        Assert.IsNotNull(shell.PagerText);
        Type(terminal, "q");
        Wait(terminal);
        Assert.IsTrue(File.Exists(Path.Combine(directory, "opfer")));
        Assert.IsTrue(Text(terminal).EndsWith("zehos> l f\n^C", StringComparison.Ordinal));
    }

    [TestMethod]
    public void InterruptDropsLinesWaitingForAStaleJobOrACompletion()
    {
        Enter(terminal, "hang");
        Assert.IsTrue(started.Wait(5000));
        session.Login("u2", "bert", false, directory);
        terminal.Update(0);
        Enter(terminal, "echo alt");
        Interrupt(terminal);
        release.Set();
        Wait(terminal);
        Assert.AreEqual("^C", Text(terminal));

        Type(terminal, "echo al");
        Key(terminal, PhysicalKey.Tab);
        Key(terminal, PhysicalKey.Enter);
        Interrupt(terminal);
        Wait(terminal);
        Assert.AreEqual("^C\n^C", Text(terminal));
    }

    [TestMethod]
    public void EditorDropsAHalfTypedPasswordWithTheInterruptItself()
    {
        // Wie die Textshell: Strg+C und Enter koennen in derselben Schleifenrunde liegen, ohne Poll dazwischen.
        var output = new Output();
        var editor = new LineEditor();
        Assert.IsTrue(shell.ExecuteLine("hang", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("login anna", output).IsOK());
        editor.IsSecret = shell.MasksInput;
        Assert.IsTrue(editor.IsSecret);
        editor.Handle(new(InputEventType.Text, Character: 'g'), out _);
        Assert.IsTrue(editor.TryInterrupt(shell, output));
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter), out string? command);
        Assert.AreEqual("", command);
    }

    [TestMethod]
    public void KeysTypedWhileLessLoadsGoToThePager()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        Enter(terminal, "less f");
        // Enter blaettert nur, q schliesst; erst danach gilt wieder die Eingabezeile.
        Key(terminal, PhysicalKey.Enter);
        Type(terminal, "q");
        Enter(terminal, "echo danach");
        Wait(terminal);
        Assert.IsNull(shell.PagerText);
        Assert.AreEqual("", terminal.Editor.Text);
        Assert.AreEqual("zehos> less f\nzehos> echo danach\ndanach", Text(terminal));
    }

    [TestMethod]
    [DataRow("less f")]
    [DataRow("cat f | less")]
    [DataRow("l f")]
    public void KeysTypedWhileLessWaitsInTheQueueGoToThePager(string command)
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        Enter(terminal, "alias l=less");
        Enter(terminal, "hang");
        Enter(terminal, command);
        Type(terminal, "q");
        Enter(terminal, "echo danach");
        Assert.AreEqual("", terminal.Editor.Text);
        release.Set();
        Wait(terminal);
        Assert.IsNull(shell.PagerText);
        Assert.AreEqual("", terminal.Editor.Text);
        Assert.IsTrue(Text(terminal).EndsWith($"fertig\nzehos> {command}\nzehos> echo danach\ndanach", StringComparison.Ordinal), Text(terminal));
    }

    [TestMethod]
    public void OpenPagerStaysUsableWhileAnotherLessWaits()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "eins");
        File.WriteAllText(Path.Combine(directory, "g"), "zwei");
        foreach (string line in new[] { "hang", "alias l=less", "l f", "less g" }) Enter(terminal, line);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return shell.PagerText == "eins"; }, 5000));
        Type(terminal, "q");
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return shell.PagerText == "zwei"; }, 5000));
        Type(terminal, "q");
        Wait(terminal);
        Assert.IsNull(shell.PagerText);
    }

    [TestMethod]
    public void InterruptKeepsAnAlreadyLoadedPagerClosed()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        Enter(terminal, "less f");
        Assert.IsTrue(SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Completed, 5000));
        Interrupt(terminal);
        Wait(terminal);
        Assert.IsNull(shell.PagerText);
        Enter(terminal, "echo danach");
        Assert.AreEqual("zehos> less f\n^C\nzehos> echo danach\ndanach", Text(terminal));
    }

    [TestMethod]
    public void ResultsRequestAFrameOnlyInTheVisibleTab()
    {
        var workspace = new TerminalWorkspaceApp(() => CreateShell(files), new byte[4096], 8, 16);
        workspace.Start();
        workspace.Resize(800, 500);
        var surface = new PixelSurface(800, 500, new int[800 * 500]);
        workspace.Draw(surface, 0, 0, 800, 500, true);
        var first = workspace.ActiveTerminal;
        Enter(first, "hang");
        Assert.IsTrue(started.Wait(5000));
        workspace.Update(0);
        Assert.IsFalse(workspace.NeedsAnimation);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { workspace.Update(0); return !first.Shell.HasForeground; }, 5000));
        Assert.IsTrue(workspace.NeedsAnimation, "das Ergebnis erscheint ohne Warten auf das naechste Halbsekundenbild");
        Assert.IsTrue(workspace.NewTab());
        Assert.IsFalse(workspace.NeedsAnimation, "der verdeckte Tab wird nicht gezeichnet");
        workspace.SelectTab(0);
        workspace.Draw(surface, 0, 0, 800, 500, true);
        Assert.IsFalse(workspace.NeedsAnimation);
        workspace.Close();
    }

    [TestMethod]
    public void KeysHeldForAFailedLessReachTheShellInOrder()
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        Enter(terminal, "less fehlt");
        Enter(terminal, "less f");
        Type(terminal, "q");
        Enter(terminal, "login anna");
        Enter(terminal, "geheim");
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return password != null; }, 5000));
        Assert.AreEqual("geheim", password);
        Assert.IsFalse(Text(terminal).Contains("geheim", StringComparison.Ordinal));
        Assert.IsTrue(Text(terminal).Contains("zehos> less f\nzehos> login anna\nzehos> ********", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InterruptAndLogoutDropKeysHeldForThePager(bool interrupt)
    {
        File.WriteAllText(Path.Combine(directory, "f"), "seite");
        Enter(terminal, "less f");
        Enter(terminal, "write neu x");
        if (interrupt) Interrupt(terminal);
        else session.Login("u2", "bert", false, directory);
        shell.DismissPager();
        Wait(terminal);
        shell.DismissPager();
        Wait(terminal);
        Assert.AreEqual("", terminal.Editor.Text);
        Assert.IsFalse(File.Exists(Path.Combine(directory, "neu")));
        Assert.IsFalse(Text(terminal).Contains("write", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HeldShiftIsNotReplayed()
    {
        Assert.IsTrue(shell.ExecuteLine("less f", new Output()).IsOK());
        Assert.IsFalse(shell.HoldPagerKey(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift)));
        Assert.IsTrue(shell.HoldPagerKey(new(InputEventType.Text, Character: 'q')));
        Assert.IsFalse(shell.TakePagerKey(out _), "erst nach dem Ende des Auftrags");
    }

    [TestMethod]
    public void LaterTabReplacesTheRunningSearch()
    {
        File.WriteAllText(Path.Combine(directory, "alpha.txt"), "a");
        File.WriteAllText(Path.Combine(directory, "beta.txt"), "b");
        Type(terminal, "cat ");
        Key(terminal, PhysicalKey.Tab);
        Type(terminal, "al");
        Key(terminal, PhysicalKey.Tab);
        Key(terminal, PhysicalKey.Tab);
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return terminal.Editor.Text != "cat al"; }, 5000));
        Assert.AreEqual("cat alpha.txt", terminal.Editor.Text);
        Assert.AreEqual("", Text(terminal));
    }

    [TestMethod]
    public void QueuedProgramGetsOnlyWhatIsTypedWhileItRuns()
    {
        var program = new Program();
        ShellService? own = null;
        own = new ShellService([Hang(), new("run", "run", "Test", true, (_, _) => own!.AttachForeground(program))], files: files, fileTasks: tasks);
        var view = new TerminalApp(own, new byte[4096], 8, 16, 120);
        foreach (string line in new[] { "hang", "run", "geheim" }) Enter(view, line);
        Type(view, "halb");
        Assert.AreEqual("****", view.Editor.DisplayText);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { view.Update(0); return own.HasForeground && own.FileWorkPrompt == null; }, 5000));
        Assert.AreEqual("", view.Editor.Text, "verdeckt Getipptes wird nicht sichtbar");
        Enter(view, "eingabe");
        CollectionAssert.AreEqual(new[] { "eingabe" }, program.Lines);
        Assert.AreEqual("zehos> hang\nEingabe verworfen: erst warten, bis das Programm laeuft oder das Kennwort gefragt wird.\nfertig\nzehos> run\n> eingabe", Text(view));
    }

    [TestMethod]
    public void AliasListAndUnaliasAreRejectedWhileAliasesAreNotLoaded()
    {
        var identity = new UserSession("u1", "anna", false, directory);
        var own = new ShellService([], files: new FileService(directory, session: identity), fileTasks: tasks);
        File.WriteAllText(Path.Combine(directory, ".aliases"), "a=echo beleg\n");
        var output = new Output();
        ResultErr? list = null, remove = null;
        var blocker = new Thread(() => StorageLock.Run(() => { started.Set(); release.Wait(); })) { IsBackground = true };
        blocker.Start();
        try
        {
            Assert.IsTrue(started.Wait(5000));
            var input = new Thread(() => { list = own.ExecuteLine("alias", output); remove = own.ExecuteLine("unalias a", output); }) { IsBackground = true };
            input.Start();
            Assert.IsTrue(input.Join(1000));
        }
        finally { release.Set(); blocker.Join(); }
        Assert.IsFalse(list!.IsOK());
        Assert.IsFalse(remove!.IsOK());
        StringAssert.Contains(list!.Message, "geladen");
    }

    [TestMethod]
    public void FirstLineRunsUnaliasedWhenStorageLockIsHeldAndAliasesLoadLater()
    {
        var identity = new UserSession("u1", "anna", false, directory);
        var withHome = new FileService(directory, session: identity);
        File.WriteAllText(Path.Combine(directory, ".aliases"), "a=echo beleg\n");
        var own = new ShellService([], files: withHome, fileTasks: tasks);
        var output = new Output();
        var blocker = new Thread(() => StorageLock.Run(() => { started.Set(); release.Wait(); })) { IsBackground = true };
        var input = new Thread(() => own.ExecuteLine("a", output)) { IsBackground = true };
        blocker.Start();
        try
        {
            Assert.IsTrue(started.Wait(5000));
            input.Start();
            Assert.IsTrue(input.Join(1000), "Die erste Zeile darf nie am Dateispeicher warten.");
            Assert.IsFalse(own.Poll(output), "Nichts wird vorgemerkt.");
        }
        finally
        {
            release.Set();
            blocker.Join();
            if (input.IsAlive) input.Join();
        }
        output.Clear();
        Assert.IsTrue(own.ExecuteLine("a", output).IsOK());
        Assert.IsTrue(own.Poll(output) || output.Text.Contains("beleg"));
        StringAssert.Contains(output.Text, "beleg");
    }

    [TestMethod]
    public void UnloadedAliasesCloseTheQueueAfterTheFirstLine()
    {
        var identity = new UserSession("u1", "anna", false, directory);
        var withHome = new FileService(directory, session: identity);
        File.WriteAllText(Path.Combine(directory, ".aliases"), "lr=run\n");
        var own = new ShellService([new("run", "run", "Test", true, (_, _) => { })], files: withHome, fileTasks: tasks);
        var view = new TerminalApp(own, new byte[4096], 8, 16, 120);
        own.Complete("cat al", 6, (_, _) => { });
        Assert.IsTrue(own.WillQueue("lr"));
        Enter(view, "lr");
        Assert.IsTrue(own.MasksInput, "Ein gespeicherter Alias wird erst beim Abarbeiten der Zeile geladen.");
    }

    [TestMethod]
    public void QueuedUnaliasCanRevealAProgramAndClosesQueue()
    {
        var own = new ShellService([Hang(), new("run", "run", "Test", true, (_, _) => { })], files: files, fileTasks: tasks);
        var view = new TerminalApp(own, new byte[4096], 8, 16, 120);
        Enter(view, "alias run=echo");
        Enter(view, "hang");
        Assert.IsTrue(started.Wait(5000));
        Enter(view, "unalias run");
        Assert.IsTrue(own.MasksInput, "Die Entfernung kann run oder einen Kontobefehl wieder erreichbar machen.");
    }

    [TestMethod]

    public void ProgramStartWaitsForARunningCompletion()
    {
        Type(terminal, "cat al");
        Key(terminal, PhysicalKey.Tab);
        Assert.IsTrue(shell.WillQueue("run prog"), "der Dateidienst ist noch belegt");
        Wait(terminal);
    }

    [TestMethod]
    public void TabCompletesPathsFromPollOnlyIfTheLineIsUnchanged()
    {
        File.WriteAllText(Path.Combine(directory, "alpha.txt"), "a");
        Type(terminal, "cat al");
        Key(terminal, PhysicalKey.Tab);
        Assert.AreEqual("cat al", terminal.Editor.Text);
        Assert.IsTrue(SpinWait.SpinUntil(() => { terminal.Update(0); return terminal.Editor.Text != "cat al"; }, 5000));
        Assert.AreEqual("cat alpha.txt", terminal.Editor.Text);
        Assert.AreEqual(terminal.Editor.Text.Length, terminal.Editor.Cursor);

        terminal.Editor.SetText("cat al");
        Key(terminal, PhysicalKey.Tab);
        Type(terminal, "x");
        Wait(terminal);
        Assert.AreEqual("cat alx", terminal.Editor.Text);

        // Enter direkt nach Tab fuehrt die sichtbare Zeile aus, genau einmal.
        terminal.Editor.SetText("echo al");
        Key(terminal, PhysicalKey.Tab);
        Key(terminal, PhysicalKey.Enter);
        Wait(terminal);
        Assert.AreEqual("zehos> echo al\nal", Text(terminal));
        Assert.AreEqual("", terminal.Editor.Text);
    }

    [TestMethod]
    public void PromptNamesCommandProgressAndWaitingLines()
    {
        var job = new FileJob(files, tasks);
        int waiting = 0;
        var foreground = new ShellFileForeground(files, job, "cp", () => waiting);
        Assert.AreEqual("", foreground.Prompt, "kurze Befehle zeigen nichts");
        Assert.AreEqual("cp, Strg+C bricht ab ", foreground.Describe());
        files.ReportCopied(12 << 20, 64 << 20);
        waiting = 2;
        Assert.AreEqual("cp 12/64 MiB, Strg+C bricht ab (2 wartend) ", foreground.Describe());
        foreground.Interrupt();
        files.EndOperation();
        Assert.AreEqual("cp, wird beendet (2 wartend) ", foreground.Describe());
    }

    private ShellCommand Hang() => new("hang", "hang", "Test", true, (_, output) =>
    {
        started.Set();
        release.Wait(CancellationToken.None);
        if (cancelWork) throw new OperationCanceledException();
        output.WriteLine("fertig");
    }) { UsesFiles = true };

    private ShellService CreateShell(FileService service)
    {
        ShellService? created = null;
        ResultErr Ask(string[] arguments, ITextOutput output)
        {
            created!.BeginSecretInput(text => () => () => { password = text; return ResultErr.CreateSuccess(); });
            return ResultErr.CreateSuccess();
        }
        created = new ShellService(
        [
            .. new FileShellCommands(service).Commands, Hang(),
            new("boom", "boom", "Test", true, (_, _) => throw new InvalidOperationException("kaputt")) { UsesFiles = true },
            new("login", "login", "Test", true, Ask), new("passwd", "passwd", "Test", true, Ask),
            new("user", "user", "Test", true, (_, _) => { }), new("security", "security", "Test", true, (_, _) => { }),
            new("logout", "logout", "Test", true, (_, _) => { })
        ], files: service, getSessionGeneration: () => session.Generation, fileTasks: tasks);
        return created;
    }

    private static void Type(TerminalApp target, string text)
    {
        foreach (char character in text) target.Handle(new(InputEventType.Text, Character: character));
    }

    private static void Key(TerminalApp target, PhysicalKey key) => target.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    private static void Enter(TerminalApp target, string line)
    {
        Type(target, line);
        Key(target, PhysicalKey.Enter);
    }

    private static void Interrupt(TerminalApp target)
    {
        Key(target, PhysicalKey.Control);
        target.Handle(new(InputEventType.KeyDown, KeyCode: 46));
        target.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
    }

    private static void Wait(TerminalApp target) =>
        Assert.IsTrue(SpinWait.SpinUntil(() => { target.Update(0); return !target.Shell.HasForeground && !target.Shell.WillQueue("x"); }, 5000));

    private static string Text(TerminalApp target)
    {
        var lines = new List<string>();
        for (int index = 0; index < target.Buffer.Count; index++) lines.Add(target.Buffer.GetLine(index));
        return string.Join('\n', lines);
    }

    private sealed class Output : ITextOutput
    {
        public string Text { get; private set; } = "";
        public void WriteLine(string text) => Text += text + "\n";
        public void Clear() => Text = "";
    }

    private sealed class Program : IShellForeground
    {
        public List<string> Lines { get; } = [];
        public string Prompt => "> ";
        public bool IsInterrupted => false;
        public void Submit(string line) => Lines.Add(line);
        public bool RawInput => false;
        public int PromptCursor => -1;
        public bool SignalKeys => true;
        public void SubmitRaw(byte[] bytes) { }
        public void EndInput() { }
        public void Interrupt() { }
        public void Detach() { }
        public bool Drain(ITextOutput output) => false;
        public bool IsDone => false;
    }
}
