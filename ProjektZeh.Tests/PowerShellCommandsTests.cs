using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using ProjektZeh.Shared;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PowerShellCommandsTests
{
    [DataTestMethod]
    [DataRow("reboot", "reboot")]
    [DataRow("ReBoOt", "reboot")]
    [DataRow("shutdown", "shutdown")]
    [DataRow("SHUTDOWN", "shutdown")]
    public void ExecuteLine_PowerCommand_PreparesBeforeRequestedAction(string input, string expectedAction)
    {
        var calls = new List<string>();
        var output = new Mock<ITextOutput>(MockBehavior.Strict);
        output.Setup(target => target.WriteLine(It.IsAny<string>())).Callback(() => calls.Add("output"));
        var commands = new PowerShellCommands((_, _) =>
        {
            calls.Add("prepare");
            return ResultErr.CreateSuccess();
        }, () => calls.Add("reboot"), () => calls.Add("shutdown"));
        var shell = new ShellService(commands.Commands);

        var result = shell.ExecuteLine(input, output.Object);

        CollectionAssert.AreEqual(new[] { "prepare", "output", expectedAction }, calls,
            "Nur die angeforderte Energieaktion darf nach der Vorbereitung ausgefuehrt werden.");
        Assert.AreEqual(ResultCode.Failure, result.Code,
            "Eine zurueckkehrende Energieaktion muss als fehlgeschlagen gemeldet werden.");
    }

    [DataTestMethod]
    [DataRow("reboot")]
    [DataRow("shutdown")]
    public void ExecuteLine_PreparationFails_DoesNotInvokePowerAction(string input)
    {
        var expected = ResultErr.CreateFailure(ResultCode.Failure, "UnmountRefused");
        var output = new Mock<ITextOutput>(MockBehavior.Strict);
        int powerCalls = 0;
        var shell = new ShellService(new PowerShellCommands((_, _) => expected,
            () => powerCalls++, () => powerCalls++).Commands);

        var result = shell.ExecuteLine(input, output.Object);

        Assert.AreSame(expected, result, "Ein Fehler beim Aushaengen muss zur Shell zurueckkommen.");
        Assert.AreEqual(0, powerCalls, "Bei fehlgeschlagener Vorbereitung darf keine Energieaktion erfolgen.");
        output.VerifyNoOtherCalls();
    }

    [DataTestMethod]
    [DataRow("reboot now")]
    [DataRow("shutdown extra")]
    [DataRow("reboot --forced")]
    [DataRow("shutdown -f")]
    [DataRow("shutdown --force now")]
    [DataRow("reboot --FORCE")]
    public void ExecuteLine_ExtraArguments_DoesNotPrepareOrInvokePowerAction(string input)
    {
        int calls = 0;
        var output = new Mock<ITextOutput>(MockBehavior.Strict);
        var shell = new ShellService(new PowerShellCommands((_, _) =>
        {
            calls++;
            return ResultErr.CreateSuccess();
        }, () => calls++, () => calls++).Commands);

        var result = shell.ExecuteLine(input, output.Object);

        Assert.AreEqual(ResultCode.InvalidArgument, result.Code, "Energieaktionen akzeptieren keine Argumente.");
        Assert.AreEqual(0, calls, "Ungueltige Befehle duerfen keine Nebenwirkungen haben.");
        output.VerifyNoOtherCalls();
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExecuteLine_Exception_ReturnsFailure(bool failPreparation)
    {
        int powerCalls = 0;
        var output = new Mock<ITextOutput>();
        var shell = new ShellService(new PowerShellCommands((_, _) =>
        {
            if (failPreparation)
            {
                throw new InvalidOperationException("Preparation failed");
            }
            return ResultErr.CreateSuccess();
        }, () =>
        {
            powerCalls++;
            throw new InvalidOperationException("Power failed");
        }, () => Assert.Fail("Shutdown wurde nicht angefordert.")).Commands);

        var result = shell.ExecuteLine("reboot", output.Object);

        Assert.AreEqual(ResultCode.Exception, result.Code, "Eine Exception muss als Shellfehler zurueckkommen.");
        Assert.AreEqual(failPreparation ? 0 : 1, powerCalls, "Fehlgeschlagene Vorbereitung muss den Neustart verhindern.");
    }

    [TestMethod]
    public void ExecuteLine_Help_ListsPowerCommands()
    {
        var output = new Mock<ITextOutput>();
        var shell = new ShellService(new PowerShellCommands((_, _) => ResultErr.CreateSuccess(),
            () => Assert.Fail("Help darf keinen Neustart ausloesen."),
            () => Assert.Fail("Help darf nicht ausschalten.")).Commands);

        Assert.IsTrue(shell.ExecuteLine("help", output.Object).IsOK(), "Help muss verfuegbar bleiben.");

        output.Verify(target => target.WriteLine(It.Is<string>(line => line.StartsWith("reboot [--force] -", StringComparison.Ordinal))), Times.Once);
        output.Verify(target => target.WriteLine(It.Is<string>(line => line.StartsWith("shutdown [--force] -", StringComparison.Ordinal))), Times.Once);
    }

    [TestMethod]
    public void ExecuteLine_PowerActionThrows_RestoresAndReportsRestoreFailure()
    {
        var calls = new List<string>();
        var output = new Mock<ITextOutput>();
        var shell = new ShellService(new PowerShellCommands((_, _) => ResultErr.CreateSuccess(),
            () => { calls.Add("reboot"); throw new InvalidOperationException("Power failed"); },
            () => Assert.Fail("Shutdown wurde nicht angefordert."),
            () => { calls.Add("restore"); return ResultErr.CreateFailure(ResultCode.Failure, "Root schreibgesperrt"); }).Commands);

        var result = shell.ExecuteLine("reboot", output.Object);

        CollectionAssert.AreEqual(new[] { "reboot", "restore" }, calls, "Auch nach einer Ausnahme muss zurueckgenommen werden.");
        StringAssert.Contains(result.Message, "Power failed", StringComparison.Ordinal);
        StringAssert.Contains(result.Message, "Root schreibgesperrt", StringComparison.Ordinal);
    }

    // Zweitreview AUD-2 P2: Kehrt die Energieaktion zurueck, muss restore laufen (Kernel: audio.Resume in jedem Bau);
    // ein erfolgreiches restore laesst die Fehlermeldung der Energieaktion unveraendert.
    [DataTestMethod]
    [DataRow("reboot")]
    [DataRow("shutdown")]
    public void ExecuteLine_PowerActionReturns_RestoresAndReportsReturn(string input)
    {
        var calls = new List<string>();
        var shell = new ShellService(new PowerShellCommands((_, _) => ResultErr.CreateSuccess(),
            () => calls.Add("reboot"), () => calls.Add("shutdown"),
            () => { calls.Add("restore"); return ResultErr.CreateSuccess(); }).Commands);

        var result = shell.ExecuteLine(input, new Mock<ITextOutput>().Object);

        CollectionAssert.AreEqual(new[] { input, "restore" }, calls);
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, "PowerActionReturned", StringComparison.Ordinal);
    }

    [TestMethod]
    public void ExecuteLine_PreparationFails_DoesNotRestore()
    {
        var shell = new ShellService(new PowerShellCommands((_, _) => ResultErr.CreateFailure(ResultCode.Failure, "PowerBusy"),
            () => Assert.Fail("Kein Neustart."), () => Assert.Fail("Kein Ausschalten."),
            () => { Assert.Fail("Nichts vorbereitet, nichts zurueckzunehmen."); return ResultErr.CreateSuccess(); }).Commands);

        Assert.IsFalse(shell.ExecuteLine("shutdown", new Mock<ITextOutput>().Object).IsOK());
    }

    [DataTestMethod]
    [DataRow("reboot", false, "reboot")]
    [DataRow("reboot --force", true, "reboot")]
    [DataRow("shutdown", false, "shutdown")]
    [DataRow("shutdown --force", true, "shutdown")]
    public void ExecuteLine_ForceFlag_ReachesPrepare(string input, bool expectedForce, string expectedAction)
    {
        bool? seen = null;
        var calls = new List<string>();
        var shell = new ShellService(new PowerShellCommands((force, _) => { seen = force; return ResultErr.CreateSuccess(); },
            () => calls.Add("reboot"), () => calls.Add("shutdown")).Commands);

        shell.ExecuteLine(input, new Mock<ITextOutput>().Object);

        Assert.AreEqual(expectedForce, seen);
        CollectionAssert.AreEqual(new[] { expectedAction }, calls);
    }

    [TestMethod]
    public void ExecuteLine_ForcedLoss_IsPrintedBeforeTheActionAndNotWhenPrepareFails()
    {
        var calls = new List<string>();
        var output = new Mock<ITextOutput>();
        output.Setup(target => target.WriteLine(It.IsAny<string>())).Callback<string>(line => calls.Add("out:" + line));
        var shell = new ShellService(new PowerShellCommands((_, loss) => { loss("Vormerkung geht verloren"); return ResultErr.CreateSuccess(); },
            () => calls.Add("reboot"), () => calls.Add("shutdown")).Commands);

        shell.ExecuteLine("shutdown --force", output.Object);

        CollectionAssert.AreEqual(new[] { "out:Vormerkung geht verloren", "out:ZehOS wird ausgeschaltet.", "shutdown" }, calls);

        // Scheitert die Vorbereitung danach noch (etwa Aushaengen verweigert), laeuft das System weiter: kein Verlust melden.
        var failing = new Mock<ITextOutput>(MockBehavior.Strict);
        var refused = new ShellService(new PowerShellCommands((_, loss) => { loss("x"); return ResultErr.CreateFailure(ResultCode.Failure, "UnmountRefused"); },
            () => Assert.Fail("Kein Neustart."), () => Assert.Fail("Kein Ausschalten.")).Commands);
        Assert.IsFalse(refused.ExecuteLine("reboot --force", failing.Object).IsOK());
        failing.VerifyNoOtherCalls();
    }

    [TestMethod]
    public void ShutdownNow_PreparesThenPowersOff()
    {
        var calls = new List<string>();
        var commands = new PowerShellCommands((force, _) => { calls.Add("prepare" + force); return ResultErr.CreateSuccess(); },
            () => Assert.Fail("Neustart wurde nicht angefordert."), () => calls.Add("shutdown"));

        commands.ShutdownNow(new Mock<ITextOutput>().Object);
        CollectionAssert.AreEqual(new[] { "prepareFalse", "shutdown" }, calls);
    }

    [TestMethod]
    public void ShutdownNow_PreparationFails_DoesNotPowerOff()
    {
        var commands = new PowerShellCommands((_, _) => ResultErr.CreateFailure(ResultCode.Failure, "PowerBusy"),
            () => Assert.Fail("Neustart"), () => Assert.Fail("Ausschalten trotz fehlgeschlagener Vorbereitung."));

        Assert.IsFalse(commands.ShutdownNow(new Mock<ITextOutput>().Object).IsOK());
    }

    [TestMethod]
    public void ShutdownNow_PowerActionReturns_RestoresAndFails()
    {
        var calls = new List<string>();
        var commands = new PowerShellCommands((_, _) => ResultErr.CreateSuccess(), () => Assert.Fail("Neustart"),
            () => calls.Add("shutdown"), () => { calls.Add("restore"); return ResultErr.CreateSuccess(); });

        Assert.IsFalse(commands.ShutdownNow(new Mock<ITextOutput>().Object).IsOK());
        CollectionAssert.AreEqual(new[] { "shutdown", "restore" }, calls);
    }
}
