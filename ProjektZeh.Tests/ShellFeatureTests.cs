using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Storage;
using ProjektZeh.Shell;
using ProjektZeh.Shared;
namespace ProjektZeh.Tests;
[TestClass]
[DoNotParallelize]
public sealed class ShellFeatureTests
{
    private sealed class Output : ITextOutput
    {
        public readonly List<string> Lines = [];
        public void WriteLine(string text) => Lines.Add(text);
        public void Clear() => Lines.Clear();
    }
    [TestMethod]
    public void Pipeline_QuotedOperatorAndFilters()
    {
        var shell = new ShellService(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("echo \"a|b > c\" | grep b | wc -l", output).IsOK());
        CollectionAssert.AreEqual(new[] { "1" }, output.Lines);
    }
    [TestMethod]
    public void Pipeline_StopsOnDeniedStage()
    {
        var shell = new ShellService([], authorize: name => name == "grep"
            ? ResultErr.CreateFailure(ResultCode.Failure, "denied") : ResultErr.CreateSuccess());
        var output = new Output();
        Assert.IsFalse(shell.ExecuteLine("echo a | grep a | wc", output).IsOK());
        Assert.AreEqual(0, output.Lines.Count);
    }
    [TestMethod]
    public void Alias_IsLocalAndCycleFails()
    {
        var shell = new ShellService(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias a=echo hello", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("a", output).IsOK());
        Assert.AreEqual("hello", output.Lines[0]);
        Assert.IsFalse(new ShellService().ExecuteLine("a", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("alias a=b", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("alias b=a", output).IsOK());
        Assert.IsFalse(shell.ExecuteLine("a", output).IsOK());
    }
    // Schickt die Zeile ueber den Editor ab und prueft am Verlauf, ob Pfeil hoch sie zurueckholt.
    private static bool Remembers(ShellService shell, string line)
    {
        var editor = new LineEditor { HistoryFilter = shell.CanRemember };
        editor.SetText(line);
        editor.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter), out _);
        editor.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Up), out _);
        return editor.Text == line;
    }
    [TestMethod]
    public void History_NormalCommand_IsRemembered()
    {
        Assert.IsTrue(Remembers(new ShellService(), "echo hallo"));
    }
    [TestMethod]
    public void History_DuringSecretInput_RemembersNothing()
    {
        var shell = new ShellService();
        shell.BeginSecretInput(_ => () => () => ResultErr.CreateSuccess());
        Assert.IsTrue(shell.IsSecretInput);
        Assert.IsFalse(shell.IsBusy);
        Assert.IsFalse(Remembers(shell, "echo hallo"));
    }
    [TestMethod]
    public void History_WhilePasswordWorkIsBusy_RemembersNothing()
    {
        var shell = new ShellService(); var output = new Output();
        using var release = new ManualResetEvent(false);
        shell.BeginSecretInput(_ => () => { release.WaitOne(); return () => ResultErr.CreateSuccess(); });
        try
        {
            Assert.IsTrue(shell.ExecuteLine("secret", output).IsOK());
            Assert.IsTrue(shell.IsBusy);
            Assert.IsFalse(shell.IsSecretInput);
            Assert.IsFalse(Remembers(shell, "echo hallo"));
        }
        finally
        {
            release.Set();
            SpinWait.SpinUntil(() => { shell.Poll(output); return !shell.IsBusy; }, 5000);
        }
    }
    [DataTestMethod]
    [DataRow("passwd")]
    [DataRow("login gast")]
    [DataRow("echo x | user list")]
    public void History_SensitiveCommand_IsNotRemembered(string line)
    {
        Assert.IsFalse(Remembers(new ShellService(), line));
    }
    [TestMethod]
    public void History_AliasDefinition_IsNotRemembered()
    {
        Assert.IsFalse(Remembers(new ShellService(), "alias g=echo geheim"));
    }

    private sealed class AliasHome : IDisposable
    {
        private readonly FileAccessControl access;
        public string Root { get; } = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public UserSession Identity { get; }
        public FileService Files { get; }

        public AliasHome(Func<string, bool, ResultErr>? guard = null)
        {
            Directory.CreateDirectory(Root);
            access = new FileAccessControl(Root);
            access.Initialize();
            access.Assign(Root, "1");
            access.Grant(Root, "*", FilePermission.Read);
            access.Persist = ResultErr.CreateSuccess;
            Identity = new UserSession("1", "alice", false, Root);
            Files = new FileService(Root, access: access, session: Identity, pathGuard: guard);
        }

        public ShellService Shell(Func<string, ResultErr>? authorize = null) =>
            new([], authorize: authorize, files: Files, getSessionGeneration: () => Identity.Generation);

        public void LoginBob()
        {
            string home = Path.Combine(Root, "bob");
            Directory.CreateDirectory(home);
            access.Assign(home, "2");
            Identity.Login("2", "bob", false, home);
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [TestMethod]
    public void Unalias_RemovesAlias()
    {
        using var home = new AliasHome();
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias a=echo hello", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("unalias A", output).IsOK());
        Assert.AreEqual(ResultCode.NotFound, shell.ExecuteLine("a", output).Code);
        Assert.AreEqual(ResultCode.NotFound, home.Shell().ExecuteLine("a", output).Code);
    }

    [TestMethod]
    public void Unalias_CannotBeShadowedByPersistedOrInteractiveAlias()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "unalias=echo verdeckt\na=echo hallo\n").IsOK());
        var shell = home.Shell(); var output = new Output();
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("alias Unalias=echo verdeckt", output).Code);
        Assert.IsTrue(shell.ExecuteLine("unalias a", output).IsOK());
        Assert.AreEqual(ResultCode.NotFound, shell.ExecuteLine("a", output).Code);
        Assert.AreEqual(0, output.Lines.Count);
    }

    [TestMethod]
    public void SystemCommand_SkipsAliasLoadAndCannotBeShadowed()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "exit=echo verdeckt\n").IsOK());
        var shell = home.Shell(); var output = new Output();
        // Erste Zeile einer frischen Shell: kein Aliasladen, exit bleibt exit.
        Assert.IsTrue(shell.ExecuteLine("exit", output).IsOK());
        Assert.IsTrue(shell.ExitRequested);
        Assert.AreEqual(0, output.Lines.Count);
    }

    [TestMethod]
    public void SystemCommand_AliasRejectedAndExitStillExitsAfterOtherLines()
    {
        using var home = new AliasHome();
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("echo x", output).IsOK());
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("alias exit=echo verdeckt", output).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("alias Logout=echo x", output).Code);
        Assert.IsTrue(shell.ExecuteLine("exit", output).IsOK());
        Assert.IsTrue(shell.ExitRequested);
        Assert.AreEqual(1, output.Lines.Count);
    }

    [TestMethod]

    public void Unalias_Unknown_Fails()
    {
        var shell = new ShellService(); var output = new Output();
        Assert.AreEqual(ResultCode.NotFound, shell.ExecuteLine("unalias fehlt", output).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("unalias", output).Code);
    }

    [TestMethod]
    public void Alias_PersistsAcrossShellRestart()
    {
        using var home = new AliasHome();
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias a=echo \"a b\" \"|\"", output).IsOK());
        Assert.IsTrue(home.Shell().ExecuteLine("a", output).IsOK());
        CollectionAssert.AreEqual(new[] { "a b |" }, output.Lines);
    }

    [TestMethod]
    public void Alias_File_InvalidLines_Skipped()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "# leer\r\n!name=echo falsch\r\nleer=\r\noffen=echo \"\r\na=echo richtig\r\n").IsOK());
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias", output).IsOK());
        CollectionAssert.AreEqual(new[] { "a=echo richtig" }, output.Lines);
    }

    [TestMethod]
    public void Alias_File_MoreThan32_OnlyFirst32()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", string.Join('\n', Enumerable.Range(1, 33).Select(i => $"a{i}=echo {i}"))).IsOK());
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("a32", output).IsOK());
        Assert.AreEqual(ResultCode.NotFound, shell.ExecuteLine("a33", output).Code);
        Assert.AreEqual(2, output.Lines.Count);
        StringAssert.Contains(output.Lines[0], "mehr als 32");
        Assert.AreEqual("32", output.Lines[1]);
    }

    [TestMethod]
    public void Unalias_KeepsCommentsAndInvalidLines()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "# Notiz\n!x=echo\na=echo 1\nb=echo 2\n").IsOK());
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("unalias a", output).IsOK());
        var read = home.Files.ReadText(".aliases", allowMissing: false);
        Assert.AreEqual("# Notiz\n!x=echo\nb=echo 2\n", read.Value);
    }

    [TestMethod]
    public void Unalias_KeepsHandWrittenSensitiveLine()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "x=passwd\na=echo hallo\n").IsOK());
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("unalias a", output).IsOK());
        Assert.AreEqual("x=passwd", home.Files.ReadText(".aliases").Value!.TrimEnd());
    }

    [TestMethod]
    public void AliasFile_MissingDirectory_IsErrorNotEmpty()
    {
        using var home = new AliasHome();
        Assert.IsFalse(home.Files.ReadText("fehlt/.aliases", allowMissing: true).IsOK(), "fehlendes Verzeichnis ist ein Fehler, nicht leer");
    }

    [TestMethod]
    public void AliasFile_MissingDirectory_AllowedOnlyWithSwitch()
    {
        using var home = new AliasHome();
        var files = new FileService(home.Root);
        Assert.IsFalse(files.ReadText("fehlt/.aliases", allowMissing: true).IsOK());
        var read = files.ReadText("fehlt/.aliases", allowMissing: true, allowMissingDirectory: true);
        Assert.IsTrue(read.IsOK());
        Assert.IsNull(read.Value);
    }

    [TestMethod]
    public void Alias_WriteFails_WarnsButKeepsSessionAlias()
    {
        using var home = new AliasHome();
        home.Files.OpenTemporary = _ => throw new IOException("Datentraeger voll");
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias a=echo hello", output).IsOK());
        Assert.AreEqual(1, output.Lines.Count);
        StringAssert.Contains(output.Lines[0], "Datentraeger voll");
        output.Clear();
        Assert.IsTrue(shell.ExecuteLine("a", output).IsOK());
        CollectionAssert.AreEqual(new[] { "hello" }, output.Lines);
    }

    [TestMethod]
    public void Alias_OtherUser_DoesNotSeeIt()
    {
        using var home = new AliasHome();
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias privat=echo Alice", output).IsOK());
        home.LoginBob();
        Assert.AreEqual(ResultCode.NotFound, shell.ExecuteLine("privat", output).Code);
        Assert.IsTrue(shell.ExecuteLine("alias privat=echo Bob", output).IsOK());
        home.Identity.Login("1", "alice", false, home.Root);
        Assert.IsTrue(shell.ExecuteLine("privat", output).IsOK());
        CollectionAssert.AreEqual(new[] { "Alice" }, output.Lines);
    }

    [TestMethod]
    public void Alias_ToSensitiveCommand_NotPersisted()
    {
        using var home = new AliasHome();
        var shell = home.Shell(); var output = new Output();
        foreach (string line in new[] { "alias a=echo frueher", "alias a=passwd", "alias b=a geheim", "alias c=echo drin" })
            Assert.IsTrue(shell.ExecuteLine(line, output).IsOK());
        var saved = home.Files.ReadText(".aliases");
        Assert.IsTrue(saved.IsOK());
        Assert.AreEqual("c=echo drin", saved.Value!.TrimEnd());
        Assert.IsFalse(shell.CanRemember("b"));
    }

    [TestMethod]
    public void Alias_ToDeniedCommand_StillDenied()
    {
        using var home = new AliasHome();
        var output = new Output();
        Assert.IsTrue(home.Shell().ExecuteLine("alias a=echo verborgen", output).IsOK());
        var shell = home.Shell(name => name == "echo" ? ResultErr.CreateFailure(ResultCode.Failure, "verweigert") : ResultErr.CreateSuccess());
        Assert.AreEqual("verweigert", shell.ExecuteLine("a", output).Message);
        Assert.AreEqual(0, output.Lines.Count);
    }

    [TestMethod]
    public void History_OnWorker_DoesNotReadAliasFile()
    {
        int accessCount = 0;
        using var home = new AliasHome((path, _) =>
        {
            if (Path.GetFileName(path) == ".aliases") Interlocked.Increment(ref accessCount);
            return ResultErr.CreateSuccess();
        });
        var shell = home.Shell(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("alias a=echo hello", output).IsOK());
        home.Identity.Logout();
        home.Identity.Login("1", "alice", false, home.Root);
        int before = accessCount;
        Assert.AreEqual(0, Task.Run(() => shell.History.Count).GetAwaiter().GetResult());
        Assert.AreEqual(before, accessCount);
        Assert.IsTrue(shell.ExecuteLine("a", output).IsOK());
        Assert.IsTrue(accessCount > before);
        CollectionAssert.AreEqual(new[] { "hello" }, output.Lines);
    }

    [TestMethod]
    public void Alias_SavingFromTwoShellsPreservesBothAliases()
    {
        using var home = new AliasHome();
        var first = home.Shell(); var second = home.Shell(); var output = new Output();
        Assert.IsTrue(first.ExecuteLine("alias", output).IsOK());
        Assert.IsTrue(second.ExecuteLine("alias", output).IsOK());
        Assert.IsTrue(first.ExecuteLine("alias a=echo eins", output).IsOK());
        Assert.IsTrue(second.ExecuteLine("alias b=echo zwei", output).IsOK());
        var restarted = home.Shell();
        Assert.IsTrue(restarted.ExecuteLine("a", output).IsOK());
        Assert.IsTrue(restarted.ExecuteLine("b", output).IsOK());
        CollectionAssert.AreEqual(new[] { "eins", "zwei" }, output.Lines);
    }

    [TestMethod]
    public void Help_WithCommand_PrintsOnlyThatCommand()
    {
        var shell = new ShellService(); var output = new Output();
        Assert.IsTrue(shell.ExecuteLine("help EcHo", output).IsOK());
        CollectionAssert.AreEqual(new[] { "echo [Text ...] - Gibt die Argumente als Text aus." }, output.Lines);
    }

    [TestMethod]
    public void Help_UnknownCommand_NotFound()
    {
        var shell = new ShellService(); var output = new Output();
        var result = shell.ExecuteLine("help fehlt", output);
        Assert.AreEqual(ResultCode.NotFound, result.Code);
        Assert.AreEqual("Unbekannter Befehl: fehlt", result.Message);
        Assert.AreEqual(0, output.Lines.Count);
    }

    [TestMethod]
    public void Help_TwoArguments_UsageError()
    {
        var shell = new ShellService(); var output = new Output();
        var result = shell.ExecuteLine("help echo date", output);
        Assert.AreEqual(ResultCode.InvalidArgument, result.Code);
        StringAssert.Contains(result.Message, "help [Befehl]");
    }

    [TestMethod]
    public void Alias_PrivateSensitiveAliasDoesNotRemoveAnotherShellsSavedAlias()
    {
        using var home = new AliasHome();
        var first = home.Shell(); var second = home.Shell(); var output = new Output();
        Assert.IsTrue(first.ExecuteLine("alias helper=passwd", output).IsOK());
        Assert.IsTrue(second.ExecuteLine("alias helper=echo", output).IsOK());
        Assert.IsTrue(second.ExecuteLine("alias greeting=helper hallo", output).IsOK());
        Assert.IsTrue(first.ExecuteLine("alias other=echo anderes", output).IsOK());
        Assert.IsTrue(home.Shell().ExecuteLine("greeting", output).IsOK());
        CollectionAssert.AreEqual(new[] { "hallo" }, output.Lines);
    }

    [TestMethod]

    public void Alias_QuotedAndEmptyArgumentsKeepTheirBoundaries()
    {
        using var home = new AliasHome();
        var output = new Output();
        Assert.IsTrue(home.Shell().ExecuteLine("alias a=args \"a b\" \"\" \"|\"", output).IsOK());
        var shell = new ShellService([new ShellCommand("args", "args", "", true, (args, target) =>
            target.WriteLine(string.Join(";", args)))], files: home.Files);
        Assert.IsTrue(shell.ExecuteLine("a", output).IsOK());
        CollectionAssert.AreEqual(new[] { "a b;;|" }, output.Lines);
    }

    [TestMethod]
    public void Alias_File_SensitiveTargetsAreIgnored()
    {
        using var home = new AliasHome();
        Assert.IsTrue(home.Files.WriteText(".aliases", "a=passwd\nb=a geheim\nc=echo sicher\n").IsOK());
        var output = new Output();
        Assert.IsTrue(home.Shell().ExecuteLine("alias", output).IsOK());
        CollectionAssert.AreEqual(new[] { "c=echo sicher" }, output.Lines);
    }
}
