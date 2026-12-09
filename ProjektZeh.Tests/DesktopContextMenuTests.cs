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
}
