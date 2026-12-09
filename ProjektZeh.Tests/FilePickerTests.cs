using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Dateidialog (Bedienbarkeit F10). Ohne Hintergrunddienst laeuft der FileJob synchron in Start.</summary>
[TestClass]
public sealed class FilePickerTests : IDisposable
{
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private readonly string root = Directory.CreateTempSubdirectory("zehos-picker-").FullName;
    private string? chosen;
    private int calls;

    public FilePickerTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "zordner"));
        Directory.CreateDirectory(Path.Combine(root, "aordner"));
        File.WriteAllText(Path.Combine(root, "b.txt"), "b");
        File.WriteAllText(Path.Combine(root, "a.bmp"), "a");
        File.WriteAllText(Path.Combine(root, "zordner", "innen.txt"), "i");
    }

    public void Dispose() => Directory.Delete(root, true);

    private FilePicker Picker(FileService? files = null)
    {
        files ??= new FileService(root);
        return new FilePicker(files, new FileJob(files, null), painter);
    }

    private void Chosen(string path) { chosen = path; calls++; }

    private static string[] Names(FilePicker picker)
    {
        var names = new string[picker.List.Count];
        var surface = new PixelSurface(800, 560, new int[800 * 560]);
        picker.Draw(surface, 0, 0, 796, 526, true);
        for (int index = 0; index < names.Length; index++)
        {
            picker.List.Select(index);
            names[index] = Selected(picker);
        }
        return names;
    }

    private static string Selected(FilePicker picker) => picker.SelectedName ?? "";

    private static void Key(FilePicker picker, PhysicalKey key)
    {
        picker.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));
        picker.Handle(new(InputEventType.KeyUp, KeyCode: (byte)key));
    }

    private static void Type(FilePicker picker, string text)
    {
        foreach (char character in text) picker.Handle(new(InputEventType.Text, Character: character));
    }

    [TestMethod]
    public void Open_ListsFoldersFirst()
    {
        var picker = Picker();
        picker.Open(root, false, "", null, Chosen);
        Assert.IsTrue(picker.IsOpen);
        CollectionAssert.AreEqual(new[] { "aordner/", "zordner/", "a.bmp", "b.txt" }, Names(picker));
    }

    [TestMethod]
    public void Open_PreselectsSuggestedName()
    {
        var picker = Picker();
        picker.Open(root, false, "b.txt", null, Chosen);
        Assert.AreEqual("b.txt", Selected(picker));
    }

    [TestMethod]
    public void Enter_OnFolder_Navigates()
    {
        var picker = Picker();
        picker.Open(root, false, "", null, Chosen);
        Key(picker, PhysicalKey.Down); // zordner/
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(Path.Combine(root, "zordner"), picker.Directory);
        CollectionAssert.AreEqual(new[] { "innen.txt" }, Names(picker));
        Assert.AreEqual(0, calls);
        Assert.IsTrue(picker.IsOpen);
    }

    [TestMethod]
    public void Backspace_GoesUp_SelectsFolderComingFrom()
    {
        var picker = Picker();
        picker.Open(Path.Combine(root, "zordner"), false, "", null, Chosen);
        Key(picker, PhysicalKey.Backspace);
        Assert.AreEqual(root, picker.Directory);
        Assert.AreEqual("zordner/", Selected(picker));
    }

    [TestMethod]
    public void Up_AtRoot_Stays()
    {
        string top = Path.GetPathRoot(root)!;
        var picker = Picker(new FileService(top));
        picker.Open(top, false, "", null, Chosen);
        Key(picker, PhysicalKey.Backspace);
        Assert.AreEqual(top, picker.Directory);
        Assert.IsTrue(picker.IsOpen);
    }

    [TestMethod]
    public void Filter_Bmp_HidesOtherFiles_KeepsFolders()
    {
        var picker = Picker();
        picker.Open(root, false, "", ".BMP", Chosen);
        CollectionAssert.AreEqual(new[] { "aordner/", "zordner/", "a.bmp" }, Names(picker));
    }

    [TestMethod]
    public void Choose_File_CallsBackWithFullPath_Closes()
    {
        var picker = Picker();
        picker.Open(root, false, "", null, Chosen);
        Key(picker, PhysicalKey.End); // b.txt
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(Path.Combine(root, "b.txt"), chosen);
        Assert.AreEqual(1, calls);
        Assert.IsFalse(picker.IsOpen);
    }

    [TestMethod]
    public void Save_EmptyName_Disabled()
    {
        var picker = Picker();
        picker.Open(root, true, "neu.txt", null, Chosen);
        Assert.AreEqual("neu.txt", picker.NameBox.Text);
        Key(picker, PhysicalKey.Backspace); // markierter Vorschlag wird geloescht
        Assert.AreEqual("", picker.NameBox.Text);
        Assert.IsFalse(picker.ConfirmButton.Enabled);
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(0, calls);
        Assert.IsTrue(picker.IsOpen);
        Type(picker, "x.txt");
        Assert.IsTrue(picker.ConfirmButton.Enabled);
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(Path.Combine(root, "x.txt"), chosen);
        Assert.IsFalse(picker.IsOpen);
    }

    [TestMethod]
    public void Save_TabIntoList_KeepsTypedName_ArrowTakesFileName()
    {
        var picker = Picker();
        picker.Open(root, true, "neu.txt", null, Chosen);
        Type(picker, "eigen.txt");
        Key(picker, PhysicalKey.Tab); // Abbrechen
        Key(picker, PhysicalKey.Tab); // Speichern
        Key(picker, PhysicalKey.Tab); // Hoch
        Key(picker, PhysicalKey.Tab); // Liste
        Assert.AreEqual("eigen.txt", picker.NameBox.Text);
        Key(picker, PhysicalKey.End);
        Assert.AreEqual("b.txt", picker.NameBox.Text);
    }

    [TestMethod]
    public void Save_NameOfFolder_NavigatesInstead()
    {
        var picker = Picker();
        picker.Open(root, true, "zordner", null, Chosen);
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(0, calls);
        Assert.AreEqual(Path.Combine(root, "zordner"), picker.Directory);
    }

    [TestMethod]
    [DataRow("..")]
    [DataRow("../")]
    [DataRow("../.")]
    public void Save_ParentInNameField_NavigatesWithoutChoosing(string name)
    {
        var picker = Picker();
        picker.Open(Path.Combine(root, "zordner"), true, name, null, Chosen);
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(root, picker.Directory);
        Assert.AreEqual("zordner/", Selected(picker));
        Assert.IsTrue(picker.IsOpen);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void Save_NormalizedCurrentDirectoryDoesNotChooseAFile()
    {
        var picker = Picker();
        picker.Open(root, true, "zordner/..", null, Chosen);
        Key(picker, PhysicalKey.Enter);
        Assert.AreEqual(root, picker.Directory);
        Assert.IsTrue(picker.IsOpen);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void Cancel_CallsNothing()
    {
        var picker = Picker();
        picker.Open(root, false, "b.txt", null, Chosen);
        Key(picker, PhysicalKey.Escape);
        Assert.IsFalse(picker.IsOpen);
        Assert.AreEqual(0, calls);
        picker.Open(root, false, "b.txt", null, Chosen);
        var surface = new PixelSurface(800, 560, new int[800 * 560]);
        picker.Draw(surface, 0, 0, 796, 526, true);
        Click(picker, picker.CancelButton.Bounds);
        Assert.IsFalse(picker.IsOpen);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void WhileOpen_ConsumesInput()
    {
        var picker = Picker();
        Assert.IsFalse(picker.Handle(new(InputEventType.Text, Character: 'x')), "geschlossen verbraucht der Dialog nichts");
        picker.Open(root, false, "", null, Chosen);
        Assert.IsTrue(picker.Handle(new(InputEventType.Text, Character: 'x')));
        Assert.IsTrue(picker.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F2)));
        Assert.IsTrue(picker.Handle(new(InputEventType.PointerDown, X: 1, Y: 1, Button: PointerButtons.Left)));
        Assert.IsFalse(picker.Handle(new(InputEventType.Reset)), "Reset geht auch an den Besitzer");
        Assert.IsTrue(picker.IsOpen);
    }

    [TestMethod]
    public void DoubleClick_OnFile_Chooses()
    {
        var picker = Picker();
        picker.Open(root, false, "", null, Chosen);
        var surface = new PixelSurface(800, 560, new int[800 * 560]);
        picker.Draw(surface, 0, 0, 796, 526, true);
        var bounds = picker.List.Bounds;
        int row = painter.GlyphHeight + picker.List.RowPadding;
        int y = bounds.Y + 4 + 3 * row + row / 2; // b.txt
        Click(picker, new(bounds.X + 20, y, 1, 1));
        Assert.AreEqual(0, calls);
        Click(picker, new(bounds.X + 20, y, 1, 1));
        Assert.AreEqual(Path.Combine(root, "b.txt"), chosen);
    }

    [TestMethod]
    public void UnreadableFolder_ShowsError_StaysInPlace()
    {
        var picker = Picker();
        picker.Open(root, false, "", null, Chosen);
        // Der Ordner verschwindet nach dem Auflisten: Hineinwechseln scheitert beim Lesen.
        Directory.Delete(Path.Combine(root, "aordner"));
        Key(picker, PhysicalKey.Enter); // aordner/
        Assert.AreEqual(root, picker.Directory);
        Assert.AreNotEqual("", picker.Error);
        Assert.AreEqual(4, picker.List.Count);
        Assert.AreEqual("aordner/", picker.SelectedName);
        Assert.IsTrue(picker.IsOpen);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void BusyJob_ShowsError_NoList()
    {
        var files = new FileService(root);
        var job = new FileJob(files, null);
        job.Close();
        var picker = new FilePicker(files, job, painter);
        picker.Open(root, false, "", null, Chosen);
        Assert.AreEqual("Sitzung geschlossen.", picker.Error);
        Assert.AreEqual(0, picker.List.Count);
    }

    [TestMethod]
    public void Personalization_Browse_FiltersBmp_UsesChosenImage()
    {
        var services = new SettingsServices { CreateFiles = () => new FileService(root) };
        var preferences = new DesktopPreferences(new FileService(root));
        var app = new SettingsApp(painter, preferences, null, () => 0, services, "personalisierung");
        var page = app.PageOf<PersonalizationPage>();
        page.ImagePath.SetText(Path.Combine(root, "a.bmp"));
        var bounds = page.BrowseButton!.Bounds;
        int x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
        Assert.IsTrue(page.Picker!.IsOpen);
        Assert.IsTrue(app.CapturesEscape);
        CollectionAssert.AreEqual(new[] { "aordner/", "zordner/", "a.bmp" }, Names(page.Picker));
        page.Picker.List.Select(2);
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.IsFalse(page.Picker.IsOpen);
        Assert.IsFalse(app.CapturesEscape);
        Assert.AreEqual(Path.Combine(root, "a.bmp"), page.ImagePath.Text);
        // Die Datei ist kein gueltiges BMP: Die Seite meldet den Fehler von UseImage, der Hintergrund bleibt.
        Assert.IsTrue(page.StatusIsError);
        StringAssert.StartsWith(page.Status, "Bild nicht übernommen");
    }

    // Schrift 16x32: 1006 und 1198 sind die Inhaltsbreiten bei 1024x768 und 1920x1080.
    [TestMethod]
    [DataRow(1006, 655)]
    [DataRow(1198, 780)]
    public void Personalization_ButtonLabelsFit(int width, int height)
    {
        var large = Golden.Painter();
        foreach (bool withFiles in new[] { true, false })
        {
            var services = withFiles ? new SettingsServices { CreateFiles = () => new FileService(root) } : null;
            var app = new SettingsApp(large, new DesktopPreferences(new FileService(root)), null, () => 0, services, "personalisierung");
            app.Draw(new PixelSurface(width, height, new int[width * height]), 0, 0, width, height, true);
            var page = app.PageOf<PersonalizationPage>();
            int right = 0, row = -1;
            foreach (var control in page.Controls)
            {
                var b = control.Bounds;
                Assert.IsTrue(b.X + b.Width <= width - 24, $"{b} ragt ueber den Seitenrand.");
                if (b.Y == row) Assert.IsTrue(b.X >= right, $"{b} ueberlappt den Nachbarn.");
                row = b.Y;
                right = b.X + b.Width;
                if (control is UiButton { Swatch: null } button)
                    Assert.IsTrue(button.Label.Length * large.GlyphWidth <= b.Width - 16, $"{button.Label} ist bei {width} abgeschnitten ({b.Width} px).");
            }
        }
    }

    // Kleinstes Fenster (640): Knoepfe gedeckelt, das Pfadfeld bleibt bedienbar und nichts ueberlappt.
    [TestMethod]
    public void Personalization_SmallestWindow_KeepsPathField()
    {
        var services = new SettingsServices { CreateFiles = () => new FileService(root) };
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "personalisierung");
        app.Resize(638, 400);
        var page = app.PageOf<PersonalizationPage>();
        Assert.IsTrue(page.ImagePath.Bounds.Width >= 64, $"{page.ImagePath.Bounds}");
        Assert.IsTrue(page.ImagePath.Bounds.X + page.ImagePath.Bounds.Width < page.BrowseButton!.Bounds.X);
    }

    [TestMethod]
    public void Personalization_WithoutFileService_HasNoBrowseButton()
    {
        var app = new SettingsApp(painter, new DesktopPreferences(new FileService(root)), null, () => 0, null, "personalisierung");
        var page = app.PageOf<PersonalizationPage>();
        Assert.IsNull(page.BrowseButton);
        Assert.IsNull(page.Picker);
    }

    private static void Click(FilePicker picker, UiRect bounds)
    {
        int x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        picker.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        picker.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }
}
