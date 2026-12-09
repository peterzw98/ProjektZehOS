using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FileManagerCreateTests
{
    // Layout wie FileManagerTests: erste Zeile ab y 148 bei 796 x 526 und 8 x 16-Schrift.
    private const int FirstRowY = 148;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string root = "";

    [TestInitialize]
    public void Create()
    {
        root = Path.Combine(Path.GetTempPath(), "zehos-fm-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(root, true);

    private FileManagerApp Start()
    {
        var app = new FileManagerApp(new FileService(root), painter, _ => true);
        app.Start();
        app.Update(1000);
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        return app;
    }

    private static void Click(FileManagerApp app, int x, int y)
    {
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private static void Key(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    // Rechtsklick auf die erste Zeile und den Eintrag mit dieser Beschriftung waehlen.
    private static void Menu(FileManagerApp app, string label)
    {
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        int index = Array.IndexOf(app.MenuLabels, label);
        Assert.IsTrue(index >= 0, $"Menue ohne \"{label}\": {string.Join(", ", app.MenuLabels)}");
        // Das Menue wird in den Fensterinhalt (526 hoch) geschoben: Padding 4, Zeilenhoehe 36.
        int top = Math.Min(FirstRowY, 526 - (app.MenuLabels.Length * 36 + 8));
        Click(app, 310, top + 4 + index * 36 + 10);
        app.Update(2000);
    }

    // Dateinamen in der Reihenfolge der Liste: der Reihe nach die Auswahl per Pfeil nach unten abfahren.
    private static string[] Order(FileManagerApp app, int count)
    {
        Click(app, 300, FirstRowY);
        var names = new string[count];
        for (int index = 0; index < count; index++)
        {
            names[index] = Path.GetFileName(app.SelectedPath!);
            Key(app, PhysicalKey.Down);
        }
        return names;
    }

    private void Seed()
    {
        Directory.CreateDirectory(Path.Combine(root, "zdir"));
        File.WriteAllText(Path.Combine(root, "big.txt"), new string('x', 500));
        File.WriteAllText(Path.Combine(root, "small.zip"), "x");
        File.WriteAllText(Path.Combine(root, "mid.bmp"), new string('x', 50));
    }


    [TestMethod]
    public void NewFile_CreatesEmptyFile_SelectsIt()
    {
        Seed();
        var app = Start();
        Menu(app, "Neue Datei");
        Key(app, PhysicalKey.Enter);
        app.Update(3000);
        string created = Path.Combine(root, "Neue Datei.txt");
        Assert.IsTrue(File.Exists(created));
        Assert.AreEqual(0, new FileInfo(created).Length);
        Assert.AreEqual(created, app.SelectedPath);
    }

    [TestMethod]
    public void NewFile_ExistingName_Rejected_ContentKept()
    {
        File.WriteAllText(Path.Combine(root, "Neue Datei.txt"), "inhalt");
        var app = Start();
        Menu(app, "Neue Datei");
        Key(app, PhysicalKey.Enter);
        app.Update(3000);
        StringAssert.Contains(app.Status, "schon vergeben");
        Assert.AreEqual("inhalt", File.ReadAllText(Path.Combine(root, "Neue Datei.txt")));
    }

    [TestMethod]
    public void NewFile_InvalidName_Rejected()
    {
        Seed();
        var app = Start();
        Menu(app, "Neue Datei");
        // Alles auswaehlen ist aktiv; ein Schraegstrich ersetzt den Namen.
        app.Handle(new(InputEventType.Text, Character: '/'));
        Key(app, PhysicalKey.Enter);
        app.Update(3000);
        StringAssert.Contains(app.Status, "Ungueltiger Name");
        Assert.IsFalse(File.Exists(Path.Combine(root, "Neue Datei.txt")));
    }

    [TestMethod]
    public void Sort_BySize_FoldersFirst_ThenAscending()
    {
        Seed();
        var app = Start();
        Menu(app, "Sortieren: Groesse");
        CollectionAssert.AreEqual(new[] { "zdir", "small.zip", "mid.bmp", "big.txt" }, Order(app, 4));
    }

    [TestMethod]
    public void Sort_ByType_GroupsByExtension()
    {
        Seed();
        var app = Start();
        Menu(app, "Sortieren: Typ");
        CollectionAssert.AreEqual(new[] { "zdir", "mid.bmp", "big.txt", "small.zip" }, Order(app, 4));
    }

    [TestMethod]
    public void Sort_KeepsSelectionOnSameEntry()
    {
        Seed();
        var app = Start();
        Click(app, 300, FirstRowY + 3 * 36);
        string before = app.SelectedPath!;
        Menu(app, "Sortieren: Groesse");
        Assert.AreEqual(before, app.SelectedPath);
    }

    [TestMethod]
    public void Properties_File_ShowsSize()
    {
        File.WriteAllText(Path.Combine(root, "a.txt"), new string('x', 500));
        var app = Start();
        Menu(app, "Eigenschaften");
        StringAssert.Contains(app.Status, "Datei");
        StringAssert.Contains(app.Status, "500 B");
        StringAssert.Contains(app.Status, Path.GetFileName(app.SelectedPath!));
    }

    [TestMethod]
    public void Properties_Folder_ShowsCountAndSum()
    {
        string folder = Path.Combine(root, "baum");
        Directory.CreateDirectory(Path.Combine(folder, "a"));
        File.WriteAllText(Path.Combine(folder, "a", "x.txt"), new string('x', 100));
        File.WriteAllText(Path.Combine(folder, "b.txt"), new string('x', 28));
        var app = Start();
        Menu(app, "Eigenschaften");
        app.Update(3000);
        StringAssert.Contains(app.Status, "Ordner | 3 Eintraege | 128 B");
    }
}
