using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

/// <summary>
/// Review #862 (Nachreview d0251df64), Befund 1: Energieaktion und Aushaengen duerfen nicht erfolgreich vorbereitet werden, solange
/// vorgemerkte Ruecknahmen nicht gespeichert sind. Eigener Aufbau ohne DirectoryFileStore (laeuft auch unter Windows); Revoke wird
/// direkt aufgerufen, wie es die Kernelverdrahtung aus NameChanged tut.
/// </summary>
[TestClass]
public sealed class RevocationSaveGateTests
{
    private sealed class Setup : IDisposable
    {
        public string Root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public string Downloads, Shared;
        public FileAccessControl Access;
        public string Saved = "";
        public bool SaveFails;

        public Setup()
        {
            string home = Path.Combine(Root, "home", "alice");
            Downloads = Path.Combine(home, "Downloads");
            Shared = Path.Combine(Downloads, "shared.txt");
            Directory.CreateDirectory(Downloads);
            File.WriteAllText(Shared, "x");
            Access = new FileAccessControl(Root, StringComparison.OrdinalIgnoreCase);
            Access.Initialize();
            Access.Persist = () =>
            {
                if (SaveFails) return ResultErr.CreateFailure(ResultCode.Failure, "Platte voll");
                Saved = Access.Serialize();
                return ResultErr.CreateSuccess();
            };
            Access.Assign(Root, "0");
            Access.Grant(Root, "*", FilePermission.Read);
            foreach (string folder in new[] { Path.Combine(Root, "home"), home, Downloads })
            {
                Access.Assign(folder, "1");
                Access.Grant(folder, "2", FilePermission.Read); // sonst scheiterte Bob schon am Ordner und die Prüfungen unten sagten nichts
            }
            Access.Assign(Shared, "1");
            Access.Grant(Shared, "2", FilePermission.Read);
            Saved = Access.Serialize();
            Access.Revoke(Downloads, Shared);
        }

        public bool BobPasses(FileAccessControl access) =>
            access.Check(new UserSession("2", "bob", false, Root), Shared, FilePermission.Read).IsOK();

        public FileAccessControl Reload(string text)
        {
            var other = new FileAccessControl(Root, StringComparison.OrdinalIgnoreCase);
            Assert.IsTrue(other.Restore(text).IsOK());
            return other;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [TestMethod]
    public void FailedSaveRefusesPowerActionAndUnmountAndKeepsTheSetUntilASaveSucceeds()
    {
        using var s = new Setup();
        s.SaveFails = true;
        Assert.IsFalse(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        Assert.IsFalse(s.Access.SavePendingRevocations(mounted(), required: false).IsOK());
        Assert.IsTrue(s.Access.HasPendingRevocations);
        Assert.IsFalse(s.BobPasses(s.Access), "bis zum Speichern bleibt es gesperrt");

        s.SaveFails = false;
        Assert.IsTrue(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        Assert.IsFalse(s.Access.HasPendingRevocations);
        // ReviewFailedRevocationSaveMustNotReopenAfterRestart: nach dem Neustart gilt die alte Freigabe nicht mehr.
        Assert.IsFalse(s.BobPasses(s.Reload(s.Saved)), "der gespeicherte Stand enthaelt die Freigabe nicht mehr");
    }

    [TestMethod]
    public void UnmountedDriveOrLockedRegistryRefusesOnlyRequiredAndKeepsHonouringTheSetAfterRestore()
    {
        using var s = new Setup();
        string old = s.Saved;
        Assert.IsFalse(s.Access.SavePendingRevocations(dataMounted: false, required: true).IsOK());
        Assert.IsTrue(s.Access.SavePendingRevocations(dataMounted: false, required: false).IsOK());
        Assert.IsTrue(s.Access.HasPendingRevocations);

        s.Access.Lock();
        Assert.IsFalse(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        Assert.IsTrue(s.Access.SavePendingRevocations(mounted(), required: false).IsOK());
        Assert.IsTrue(s.Access.HasPendingRevocations, "die Menge ueberlebt Lock");

        // Wiedereinhaengen laedt den ALTEN Text; die Menge haelt die alte Freigabe trotzdem zurueck.
        Assert.IsTrue(s.Access.Restore(old).IsOK());
        Assert.IsFalse(s.BobPasses(s.Access));
        Assert.IsTrue(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        Assert.IsFalse(s.BobPasses(s.Reload(s.Saved)));
    }

    [TestMethod]
    public void PowerSaveWithoutForceRefusesAndNamesTheWayOut()
    {
        using var s = new Setup();
        s.SaveFails = true;
        var result = s.Access.SavePendingRevocationsForPower(mounted(), force: false, out string? lost);
        Assert.IsFalse(result.IsOK());
        Assert.IsNull(lost);
        StringAssert.Contains(result.Message, "--force", StringComparison.Ordinal);
        Assert.IsTrue(s.Access.HasPendingRevocations);
    }

    [TestMethod]
    public void PowerSaveWithForceContinuesAndReportsTheLossForFailingSaveAndMissingData()
    {
        using var s = new Setup();
        s.SaveFails = true;
        Assert.IsTrue(s.Access.SavePendingRevocationsForPower(mounted(), force: true, out string? lost).IsOK());
        StringAssert.Contains(lost, "Platte voll", StringComparison.Ordinal);
        Assert.IsFalse(s.BobPasses(s.Access), "bis zum Ausschalten bleibt es gesperrt");
        Assert.IsTrue(s.BobPasses(s.Reload(s.Saved)), "nach dem Neustart gilt die alte Freigabe");

        s.SaveFails = false;
        Assert.IsTrue(s.Access.SavePendingRevocationsForPower(dataMounted: false, force: true, out lost).IsOK());
        Assert.IsNotNull(lost, "/data fehlt: ebenfalls ein Verlust");
    }

    [TestMethod]
    public void PowerSaveKeepsTheForceHintInsideTheQuoteAndReportsTheLossWithoutCauseHull()
    {
        using var s = new Setup();
        s.SaveFails = true;
        var refused = s.Access.SavePendingRevocationsForPower(dataMounted: false, force: false, out _);
        Assert.IsFalse(refused.IsOK());
        StringAssert.StartsWith(refused.Message, "cause='RevocationsUnsaved' message='", StringComparison.Ordinal);
        StringAssert.EndsWith(refused.Message, "die alte Freigabe gilt nach dem Neustart.'", StringComparison.Ordinal);
        Assert.AreEqual(4, refused.Message.Split('\'').Length - 1, "genau zwei Anfuehrungen, der Hinweis steht in der zweiten");

        Assert.IsTrue(s.Access.SavePendingRevocationsForPower(dataMounted: false, force: true, out string? lost).IsOK());
        Assert.IsNotNull(lost);
        Assert.IsFalse(lost.Contains("cause=", StringComparison.Ordinal), lost);
        StringAssert.StartsWith(lost, "Zurueckgenommene Freigaben in Downloads sind noch nicht gespeichert", StringComparison.Ordinal);

        var failed = s.Access.SavePendingRevocationsForPower(mounted(), force: false, out _);
        Assert.IsFalse(failed.Message.StartsWith("cause=", StringComparison.Ordinal), "Speicherfehler ohne Huelle bleibt ohne Huelle");
        StringAssert.EndsWith(failed.Message, "nach dem Neustart.", StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("cause='X' message='Text.'", "X", "Text.")]
    [DataRow("cause='X' message=''", "X", "")]
    [DataRow("Ohne Huelle.", null, "Ohne Huelle.")]
    [DataRow("cause='X' kaputt", null, "cause='X' kaputt")]
    [DataRow("cause='X' message='offen", null, "cause='X' message='offen")]
    public void SplitCauseSeparatesHullAndText(string message, string? cause, string text)
    {
        var split = FileAccessControl.SplitCause(message);
        Assert.AreEqual(cause, split.Cause);
        Assert.AreEqual(text, split.Text);
    }

    [TestMethod]
    public void PowerSaveWithForceReportsNoLossWhenNothingIsPendingOrTheSaveWorks()
    {
        using var s = new Setup();
        Assert.IsTrue(s.Access.SavePendingRevocationsForPower(mounted(), force: true, out string? lost).IsOK());
        Assert.IsNull(lost);
        Assert.IsTrue(s.Access.SavePendingRevocationsForPower(dataMounted: false, force: true, out lost).IsOK());
        Assert.IsNull(lost, "nichts vorgemerkt");
    }

    [TestMethod]
    public void NothingPendingSucceedsWithoutSaving()
    {
        using var s = new Setup();
        Assert.IsTrue(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        s.Saved = "";
        s.SaveFails = true; // ein Speichern wuerde scheitern
        Assert.IsTrue(s.Access.SavePendingRevocations(mounted(), required: true).IsOK());
        Assert.IsTrue(s.Access.SavePendingRevocations(dataMounted: false, required: true).IsOK());
        Assert.AreEqual("", s.Saved, "ohne Vormerkung wird nicht gespeichert");
    }

    private static bool mounted() => true;
}
