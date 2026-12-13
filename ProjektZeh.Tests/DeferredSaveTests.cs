using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>#1156: Lautstaerke und Stumm speichern im Hintergrund; die Oberflaeche wartet nicht auf die Platte.</summary>
[TestClass]
[DoNotParallelize] // UiPainter.SetTheme ist statisch
public sealed class DeferredSaveTests
{
    private static readonly ResultErr Rejected = ResultErr.CreateFailure(ResultCode.Failure, "kein Worker");

    [TestMethod]
    public void Run_KeepsOnlyNewestWaitingSave()
    {
        var posted = new List<Action>();
        var written = new List<int>();
        var saver = new DeferredSave(action => { posted.Add(action); return ResultErr.CreateSuccess(); });
        saver.Run(() => written.Add(1));
        saver.Run(() => written.Add(2));
        Assert.AreEqual(0, written.Count);
        Assert.AreEqual(1, posted.Count);
        posted[0]();
        CollectionAssert.AreEqual(new[] { 2 }, written);
        // Nach dem Schreiben reiht der naechste Auftrag wieder ein.
        saver.Run(() => written.Add(3));
        Assert.AreEqual(2, posted.Count);
    }

    [TestMethod]
    public void Flush_WritesOnce_AndWorkerFindsNothingLeft()
    {
        Action? posted = null;
        int written = 0;
        var saver = new DeferredSave(action => { posted = action; return ResultErr.CreateSuccess(); });
        saver.Run(() => written++);
        saver.Flush();
        posted!();
        Assert.AreEqual(1, written);
    }

    [TestMethod]
    public void Run_WithoutWorker_SavesInCaller()
    {
        int written = 0;
        new DeferredSave(_ => Rejected).Run(() => written++);
        Assert.AreEqual(1, written);
    }

    [TestMethod]
    public void ApplyDeferred_AppliesAtOnce_SavesNewestState()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zehos-deferred-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Action? posted = null;
            var preferences = new DesktopPreferences(new FileService(dir), new DeferredSave(action => { posted = action; return ResultErr.CreateSuccess(); }));
            string file = Path.Combine(dir, DesktopPreferences.FileName);
            preferences.ApplyDeferred(preferences.Settings with { Muted = true });
            Assert.IsTrue(preferences.Settings.Muted);
            Assert.AreEqual("Wird gespeichert …", preferences.Status);
            Assert.IsFalse(File.Exists(file));
            // Ein sofortiges Speichern dazwischen wird vom spaeteren Hintergrundlauf nicht mit altem Stand ueberschrieben.
            Assert.IsTrue(preferences.Apply(preferences.Settings with { Volume = 35 }).IsOK());
            posted!();
            var saved = DesktopSettings.Parse(File.ReadAllText(file));
            Assert.IsTrue(saved.Muted);
            Assert.AreEqual(35, saved.Volume);
            Assert.AreEqual(1, preferences.BackgroundSaves);
            StringAssert.StartsWith(preferences.Status, "Gespeichert in ");
        }
        finally { Directory.Delete(dir, true); }
    }
}
