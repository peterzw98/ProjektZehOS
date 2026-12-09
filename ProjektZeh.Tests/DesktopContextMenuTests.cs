using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Input;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D4: Rechtsklickmenues.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopContextMenuTests
{
    [TestMethod]
    public void RightClick_Desktop_OpensMenu_AndEscapeClosesIt()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(300, 300);
        Assert.IsTrue(scenario.Desktop.ContextOpen);
        Assert.IsTrue(scenario.Escape());
        Assert.IsFalse(scenario.Desktop.ContextOpen);
    }

    [TestMethod]
    public void RightClick_Desktop_KeepsActiveWindowActive()
    {
        using var scenario = new DesktopScenario();
        Assert.IsTrue(scenario.Desktop.OpenTerminal());
        var window = scenario.Desktop.Windows.ActiveWindow;
        Assert.IsNotNull(window);
        scenario.RightClick(scenario.Desktop.Windows.ActiveWindow!.X + window.Width + 5, 5);
        Assert.IsTrue(scenario.Desktop.ContextOpen);
        Assert.AreSame(window, scenario.Desktop.Windows.ActiveWindow);
    }

    [TestMethod]
    public void RightClick_Window_GoesToWindow_NoMenu()
    {
        using var scenario = new DesktopScenario();
        scenario.Desktop.OpenTerminal();
        var window = scenario.Desktop.Windows.ActiveWindow!;
        scenario.RightClick(window.X + window.Width / 2, window.Y + window.Height / 2);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
    }

    [TestMethod]
    public void RightClick_TaskButton_Minimize_ThenRestore()
    {
        using var scenario = new DesktopScenario();
        scenario.Desktop.OpenTerminal();
        var window = scenario.Desktop.Windows.ActiveWindow!;
        var task = scenario.Desktop.TaskBounds(0);
        scenario.RightClick(task.X + 4, task.Y + 4);
        Assert.IsTrue(scenario.Desktop.ContextOpen);
        var menu = scenario.Desktop.ContextBounds;
        scenario.Click(menu.X + 20, menu.Y + 4 + 10);
        Assert.IsTrue(window.IsMinimized);
        scenario.RightClick(task.X + 4, task.Y + 4);
        scenario.Click(menu.X + 20, menu.Y + 4 + 10);
        Assert.IsFalse(window.IsMinimized);
    }

    [TestMethod]
    public void ClickOutside_ClosesWithoutAction()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(300, 300);
        scenario.Click(5, 5);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
    }

    [TestMethod]
    public void MenuAtScreenEdge_StaysVisible()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(1023, 700);
        var b = scenario.Desktop.ContextBounds;
        Assert.IsTrue(b.X + b.Width <= 1024 && b.Y + b.Height <= 768);
    }

    [TestMethod]
    public void BackgroundEntry_OpensPersonalizationPage()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(300, 300);
        var b = scenario.Desktop.ContextBounds;
        scenario.Click(b.X + 20, b.Y + 4 + 10);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
        Assert.IsNotNull(scenario.Desktop.Windows.ActiveWindow);
    }

    // Zeile n (0-basiert) des offenen Kontextmenues; Zeilenhoehe wie UiPopupMenu (Glyphenhoehe + 20, Rand 4).
    private static void ClickRow(DesktopScenario scenario, int row)
    {
        var b = scenario.Desktop.ContextBounds;
        scenario.Click(b.X + 20, b.Y + 4 + row * (Golden.Font().Height + 20) + 10);
    }

    [TestMethod]
    public void RightClick_IconUnderWindow_GoesToWindow()
    {
        using var scenario = new DesktopScenario();
        scenario.Desktop.OpenTerminal();
        var window = scenario.Desktop.Windows.ActiveWindow!;
        scenario.RightClick(window.X + 20, window.Y + 20);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
    }

    [TestMethod]
    public void RightClick_Icon_Remove_UpdatesShortcuts()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(30, 30);
        Assert.IsTrue(scenario.Desktop.ContextOpen);
        ClickRow(scenario, 1);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
        CollectionAssert.DoesNotContain(scenario.Desktop.Preferences.Settings.Shortcuts!, "Terminal");
    }

    [TestMethod]
    public void RightClick_TaskButton_Close_AsksEditorWithDraft()
    {
        using var scenario = new DesktopScenario();
        Assert.IsTrue(scenario.Desktop.OpenEditor());
        var window = scenario.Desktop.Windows.ActiveWindow!;
        var editor = (Apps.TextEditor.TextEditorApp)window.Application;
        for (int tab = 0; tab < 4; tab++) scenario.Key(PhysicalKey.Tab);
        scenario.Text("x");
        Assert.IsTrue(editor.IsDirty);
        var task = scenario.Desktop.TaskBounds(0);
        scenario.RightClick(task.X + 4, task.Y + 4);
        ClickRow(scenario, 1);
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Assert.AreEqual(1, scenario.Desktop.Windows.Count);
    }

    [TestMethod]
    public void RightClick_TaskButton_Minimize_InactiveWindow_MinimizesIt()
    {
        using var scenario = new DesktopScenario();
        scenario.Desktop.OpenTerminal();
        var first = scenario.Desktop.Windows.ActiveWindow!;
        scenario.Desktop.OpenFiles();
        Assert.AreNotSame(first, scenario.Desktop.Windows.ActiveWindow);
        var task = scenario.Desktop.TaskBounds(0);
        scenario.RightClick(task.X + 4, task.Y + 4);
        ClickRow(scenario, 0);
        Assert.IsTrue(first.IsMinimized);
    }

    [TestMethod]
    public void RightClick_MinimizedTask_OffersRestore()
    {
        using var scenario = new DesktopScenario();
        scenario.Desktop.OpenTerminal();
        var window = scenario.Desktop.Windows.ActiveWindow!;
        scenario.Desktop.Windows.Minimize(window);
        scenario.Frame();
        var task = scenario.Desktop.TaskBounds(0);
        scenario.RightClick(task.X + 4, task.Y + 4);
        ClickRow(scenario, 0);
        Assert.IsFalse(window.IsMinimized);
    }

    [TestMethod]
    public void HandleEscape_ClosesContextMenu_StaysOnDesktop()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(300, 300);
        Assert.IsTrue(scenario.Escape());
        Assert.IsFalse(scenario.Desktop.ContextOpen);
        Assert.IsTrue(scenario.Escape() == false, "Zweites Esc ohne Menue wechselt zur Textshell.");
    }

    [TestMethod]
    public void AltTab_ClosesContextMenu()
    {
        using var scenario = new DesktopScenario();
        scenario.RightClick(300, 300);
        scenario.Chord(PhysicalKey.Alt, PhysicalKey.Tab);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
    }
}
