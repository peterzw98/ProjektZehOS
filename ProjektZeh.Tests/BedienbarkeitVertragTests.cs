using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>
/// Vertrag Bedienbarkeit G0: Die neuen Huellen sind ohne Wirkung und aendern kein bestehendes Verhalten.
/// Die Tests pruefen nur, was auch nach G1 bis G7 gilt, ausser dem als Huelle benannten Test fuer UiJob, den G3 ersetzt.
/// </summary>
[TestClass]
public sealed class BedienbarkeitVertragTests
{
    // Vorlaeufer von WindowManagerTests.RequestCloseAll_NoUnsavedWork_ReturnsTrue_AsksNoWindow aus G1; G1 entfernt diesen Test,
    // damit derselbe Fall nicht doppelt geprueft wird.
    [TestMethod]
    public void RequestCloseAll_NoUnsavedWork_ReturnsTrue_ClosesNothing()
    {
        var manager = new WindowManager(400, 300);
        var app = new CloseCountingApp();
        manager.Add(new Window("Test", 20, 30, 180, 150, app));
        Assert.IsFalse(((IApplication)app).HasUnsavedWork);
        Assert.IsTrue(manager.RequestCloseAll());
        Assert.AreEqual(1, manager.Count);
        Assert.AreEqual(0, app.CloseRequests);
        Assert.AreEqual(0, app.Closes);
    }

    [TestMethod]
    public void Panel_AddWithView_TakesPartInFocusAndTab()
    {
        var panel = new UiPanel();
        var view = new UiScrollView { Bounds = new(0, 0, 100, 50), ContentHeight = 40 };
        var first = new UiTextBox(10) { Bounds = new(0, 0, 100, 20) };
        var second = new UiTextBox(10) { Bounds = new(0, 20, 100, 20) };
        panel.Add(first, view);
        panel.Add(second, view);
        Assert.AreSame(first, panel.Focused);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(second, panel.Focused);
        Assert.AreEqual(0, view.Offset);
        Assert.ThrowsException<ArgumentNullException>(() => panel.Add(new UiTextBox(10), null!));
    }

    [TestMethod]
    public void PopupMenu_Measure_FollowsLongestLabel_ClosedConsumesNothing()
    {
        var menu = new UiPopupMenu(new UiPainter(new byte[4096], 8, 16));
        var size = menu.Measure([("Vom Desktop entfernen", () => { }), ("Kurz", () => { })]);
        Assert.AreEqual(208, size.Width);
        Assert.AreEqual(2 * (16 + 20) + 8, size.Height);
        Assert.AreEqual(200, menu.Measure([("A", () => { })]).Width);
        Assert.IsFalse(menu.IsOpen);
        Assert.IsFalse(menu.Handle(new(InputEventType.Text, Character: 'x')));
        Assert.IsFalse(menu.Close());
    }

    [TestMethod]
    public void Confirm_Closed_ConsumesNothing()
    {
        var confirm = new UiConfirm(new UiPainter(new byte[4096], 8, 16));
        Assert.IsFalse(confirm.IsOpen);
        Assert.IsFalse(confirm.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
    }

    [TestMethod]
    public void UiJob_Huelle_StartFails_WithoutCallback()
    {
        var job = new UiJob(null);
        int callbacks = 0;
        var result = job.Start("Probe", _ => 1, _ => callbacks++, _ => callbacks++);
        Assert.IsFalse(result.IsOK());
        Assert.AreSame(UiJob.NotImplemented, result);
        Assert.AreEqual(0, callbacks);
        Assert.IsFalse(job.IsBusy);
        Assert.AreEqual("", job.Name);
        Assert.IsFalse(job.Poll());
    }

    [TestMethod]
    public void TextBuffer_WithoutSelection_AnchorFollowsCursor()
    {
        var buffer = new TextBuffer(10);
        buffer.Handle(new(InputEventType.Text, Character: 'a'));
        buffer.Handle(new(InputEventType.Text, Character: 'b'));
        buffer.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Left));
        Assert.AreEqual("ab", buffer.Text);
        Assert.AreEqual(1, buffer.Cursor);
        Assert.AreEqual(buffer.Cursor, buffer.Anchor);
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual((1, 0), buffer.Selection);
        Assert.AreEqual("", buffer.SelectedText);
        Assert.IsFalse(buffer.DeleteSelection());
    }

    // Zaehlt auch RequestClose, das WindowManagerTests.ProbeApp ueber die Standardimplementierung beantwortet.
    private sealed class CloseCountingApp : IApplication
    {
        public int CloseRequests { get; private set; }
        public int Closes { get; private set; }
        public void Start() { }
        public void Handle(InputEvent value) { }
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
        public bool RequestClose()
        {
            CloseRequests++;
            return true;
        }
        public void Close() => Closes++;
    }
}
