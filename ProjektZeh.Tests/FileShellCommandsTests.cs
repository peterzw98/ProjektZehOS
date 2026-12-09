using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class FileShellCommandsTests
{
    private string directory = null!;
    private ShellService shell = null!;
    private Mock<ITextOutput> output = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var files = new FileService(directory);
        shell = new ShellService(new FileShellCommands(files).Commands, files: files);
        output = new Mock<ITextOutput>(MockBehavior.Strict);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(directory, true);
    }

    [TestMethod]
    public void ExecuteLine_QuotedFileName_PreservesTextAndEmptyContent()
    {
        var written = shell.ExecuteLine("write \"meine datei.txt\" \"Hallo  ZehOS\"", output.Object);
        output.Setup(target => target.WriteLine("Hallo  ZehOS"));
        var read = shell.ExecuteLine("cat \"meine datei.txt\"", output.Object);
        var emptied = shell.ExecuteLine("write \"meine datei.txt\" \"\"", output.Object);

        Assert.IsTrue(written.IsOK(), written.ToString());
        Assert.IsTrue(read.IsOK(), read.ToString());
        Assert.IsTrue(emptied.IsOK(), emptied.ToString());
        Assert.AreEqual(string.Empty, File.ReadAllText(Path.Combine(directory, "meine datei.txt")),
            "Ein ausdruecklich leerer Inhalt muss die Datei leeren.");
        output.Verify(target => target.WriteLine("Hallo  ZehOS"), Times.Once, "Cat muss den Inhalt genau einmal ausgeben.");
        output.VerifyNoOtherCalls();
    }

    private sealed class Collected : ITextOutput
    {
        public readonly System.Collections.Generic.List<string> Lines = [];
        public void WriteLine(string text) => Lines.Add(text);
        public void Clear() => Lines.Clear();
    }

    private string Run(string line)
    {
        var collected = new Collected();
        var result = shell.ExecuteLine(line, collected);
        Assert.IsTrue(result.IsOK(), line + ": " + result);
        return string.Join("\n", collected.Lines);
    }

    [TestMethod]
    [DataRow("a\nb\n")]
    [DataRow("a\nb")]
    [DataRow("")]
    [DataRow("a\n\n")]
    public void Pipe_CatWc_MatchesWcOfFile(string content)
    {
        File.WriteAllText(Path.Combine(directory, "f.txt"), content);
        Assert.AreEqual(Run("wc f.txt"), Run("cat f.txt | wc"), "Die Pipe darf den Inhalt nicht veraendern.");
        Assert.AreEqual(Run("wc -c f.txt"), Run("cat f.txt | wc -c"));
    }

    [TestMethod]
    [DataRow("a\nb\n")]
    [DataRow("a\nb")]
    public void Pipe_CatHeadAndGrep_WorkWithAndWithoutFinalNewline(string content)
    {
        File.WriteAllText(Path.Combine(directory, "f.txt"), content);
        Assert.AreEqual("a", Run("cat f.txt | head -n 1"));
        Assert.AreEqual("b", Run("cat f.txt | grep b"));
    }

    [TestMethod]
    public void Redirect_Cat_CopiesContentUnchanged()
    {
        File.WriteAllText(Path.Combine(directory, "f.txt"), "a\nb");
        Run("cat f.txt > g.txt");
        Assert.AreEqual("a\nb", File.ReadAllText(Path.Combine(directory, "g.txt")));
    }

    [TestMethod]
    public void ExecuteLine_DirectoryCommands_UseSameWorkingDirectory()
    {
        Assert.IsTrue(shell.ExecuteLine("mkdir texte", output.Object).IsOK(), "Mkdir muss einen Ordner erstellen.");
        Assert.IsTrue(shell.ExecuteLine("cd texte", output.Object).IsOK(), "Cd muss den neuen Ordner erreichen.");
        string expectedDirectory = Path.Combine(directory, "texte");
        output.Setup(target => target.WriteLine(expectedDirectory));
        Assert.IsTrue(shell.ExecuteLine("pwd", output.Object).IsOK(), "Pwd muss verfuegbar sein.");
        Assert.IsTrue(shell.ExecuteLine("write brief.txt mehrere Worte", output.Object).IsOK(), "Write muss Textargumente verbinden.");
        string expectedFile = Path.Combine(expectedDirectory, "brief.txt");
        output.Setup(target => target.WriteLine(expectedFile));

        var listed = shell.ExecuteLine("ls", output.Object);

        Assert.IsTrue(listed.IsOK(), listed.ToString());
        Assert.AreEqual("mehrere Worte", File.ReadAllText(expectedFile), "Write muss im Arbeitsverzeichnis speichern.");
        output.Verify(target => target.WriteLine(expectedDirectory), Times.Once, "Pwd muss den gewechselten Pfad ausgeben.");
        output.Verify(target => target.WriteLine(expectedFile), Times.Once, "Ls muss den relativen Arbeitsordner verwenden.");
        output.VerifyNoOtherCalls();
    }

    [TestMethod]
    public void ExecuteLine_IoFailure_ReportsOnceThroughResultAndAllowsNextCommand()
    {
        var failed = shell.ExecuteLine("cat fehlt.txt", output.Object);

        Assert.IsFalse(failed.IsOK(), "Ein Dateifehler muss beim Kernel ankommen.");
        Assert.IsNotNull(failed.ExceptionDetails, "Die urspruengliche Diagnose darf nicht verloren gehen.");
        output.VerifyNoOtherCalls();
        Assert.IsTrue(shell.ExecuteLine("write weiter.txt weiter", output.Object).IsOK(),
            "Nach dem Fehler muss die Shell weiterarbeiten.");
    }

    [DataTestMethod]
    [DataRow("cat")]
    [DataRow("cat a b")]
    [DataRow("write datei.txt")]
    [DataRow("mkdir")]
    [DataRow("cd")]
    [DataRow("cd a b")]
    [DataRow("ls a b")]
    [DataRow("pwd extra")]
    public void ExecuteLine_InvalidArguments_DoesNotChangeFileSystem(string input)
    {
        var result = shell.ExecuteLine(input, output.Object);

        Assert.AreEqual(ResultCode.InvalidArgument, result.Code, "Falsche Argumente muessen erkennbar sein.");
        StringAssert.Contains(result.Message, "Verwendung:", "Die richtige Verwendung muss genannt werden.");
        Assert.AreEqual(0, Directory.GetFileSystemEntries(directory).Length, "Fehlerhafte Befehle duerfen nichts anlegen.");
        output.VerifyNoOtherCalls();
    }

    private void Tree()
    {
        Directory.CreateDirectory(Path.Combine(directory, "d", "u"));
        File.WriteAllText(Path.Combine(directory, "d", "a.txt"), "a");
        File.WriteAllText(Path.Combine(directory, "d", "u", "b.txt"), "b");
    }

    [TestMethod]
    public void RmR_DeletesTree_PrintsCount()
    {
        Tree();
        output.Setup(target => target.WriteLine("4 Eintraege geloescht."));
        Assert.IsTrue(shell.ExecuteLine("rm -r d", output.Object).IsOK());
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "d")));
        output.Verify(target => target.WriteLine("4 Eintraege geloescht."), Times.Once);
    }

    [TestMethod]
    public void Rm_WithoutR_OnDirectory_StillFails()
    {
        Tree();
        Assert.IsFalse(shell.ExecuteLine("rm d", output.Object).IsOK());
        Assert.IsTrue(File.Exists(Path.Combine(directory, "d", "a.txt")));
    }

    [TestMethod]
    public void RmR_OnFile_Fails()
    {
        Tree();
        Assert.IsFalse(shell.ExecuteLine("rm -r d/a.txt", output.Object).IsOK());
        Assert.IsTrue(File.Exists(Path.Combine(directory, "d", "a.txt")));
    }

    [DataTestMethod]
    [DataRow("rm -rf d")]
    [DataRow("rm -f d/a.txt")]
    [DataRow("rm -r")]
    [DataRow("cp -rf d e")]
    [DataRow("cp -r d")]
    public void RmRf_UnknownSwitch_Rejected(string input)
    {
        Tree();
        var result = shell.ExecuteLine(input, output.Object);
        Assert.AreEqual(ResultCode.InvalidArgument, result.Code);
        Assert.IsTrue(File.Exists(Path.Combine(directory, "d", "a.txt")));
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "e")));
    }

    [TestMethod]
    public void CpR_CopiesTree()
    {
        Tree();
        output.Setup(target => target.WriteLine("4 Eintraege kopiert."));
        Assert.IsTrue(shell.ExecuteLine("cp -r d e", output.Object).IsOK());
        Assert.AreEqual("b", File.ReadAllText(Path.Combine(directory, "e", "u", "b.txt")));
        output.Verify(target => target.WriteLine("4 Eintraege kopiert."), Times.Once);
    }

    [TestMethod]
    public void CpR_TargetExists_Fails()
    {
        Tree();
        Directory.CreateDirectory(Path.Combine(directory, "e"));
        Assert.IsFalse(shell.ExecuteLine("cp -r d e", output.Object).IsOK());
        Assert.AreEqual(0, Directory.GetFileSystemEntries(Path.Combine(directory, "e")).Length);
    }

    [TestMethod]
    public void ExecuteLine_Help_IncludesFileCommands()
    {
        output.Setup(target => target.WriteLine(It.IsAny<string>()));

        var result = shell.ExecuteLine("help", output.Object);

        Assert.IsTrue(result.IsOK(), result.ToString());
        foreach (string command in new[] { "pwd", "cd", "ls", "cat", "mkdir", "write" })
        {
            output.Verify(target => target.WriteLine(It.Is<string>(text => text.StartsWith(command, StringComparison.Ordinal))),
                Times.Once, $"Die Hilfe muss {command} erklaeren.");
        }
    }
}
