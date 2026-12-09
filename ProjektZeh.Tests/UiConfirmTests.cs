using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G5: modale Rueckfrage im Fenster. Die Tests lesen Farben aus dem gemeinsamen Thema, deshalb nicht parallel.</summary>
[TestClass]
[DoNotParallelize]
public sealed class UiConfirmTests
{
    private const int Width = 800;
    private const int Height = 600;
    private static readonly InputEvent Enter = new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter);
    private static readonly InputEvent Tab = new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab);
    private static readonly InputEvent Escape = new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape);

    [TestInitialize]
    public void Theme() => UiPainter.SetTheme(true, 0);

    // Volle Glyphen: jedes Zeichen fuellt seine Zelle, damit Text als Pixel sichtbar wird.
    private static UiPainter Painter(int glyphWidth = 8, int glyphHeight = 16)
    {
        var font = new byte[(glyphWidth + 7) / 8 * glyphHeight * 256];
        Array.Fill(font, (byte)0xff);
        return new UiPainter(font, glyphWidth, glyphHeight);
    }

    private static (UiConfirm Confirm, Func<int> Calls) Open(UiPainter? painter = null, bool danger = false)
    {
        var confirm = new UiConfirm(painter ?? Painter());
        int calls = 0;
        confirm.Ask("Loeschen?", "Die Datei wird entfernt.", "Loeschen", () => calls++, danger);
        return (confirm, () => calls);
    }

    private static int[] Draw(UiConfirm confirm, int x = 0, int y = 0, int width = Width, int height = Height, bool active = true)
    {
        var pixels = new int[Width * Height];
        confirm.Draw(new PixelSurface(Width, Height, pixels), x, y, width, height, active);
        return pixels;
    }

    // Knoepfe liegen rechtsbuendig 16 px ueber dem unteren Kartenrand: "Abbrechen" links, die Bestaetigung rechts.
    private static (int CancelX, int ConfirmX, int Y) Buttons(UiConfirm confirm)
    {
        var card = confirm.Card;
        int buttonsWidth = 2 * 160 + UiLayout.Gap;
        int cancelX = card.X + card.Width - 20 - buttonsWidth;
        return (cancelX, cancelX + 160 + UiLayout.Gap, card.Y + card.Height - 16 - UiLayout.ToolbarHeight);
    }

    [TestMethod]
    public void Ask_FocusesCancel()
    {
        var (confirm, calls) = Open();
        Assert.IsTrue(confirm.IsOpen);
        var pixels = Draw(confirm);
        var (cancelX, confirmX, y) = Buttons(confirm);
        int middle = (y + 22) * Width;
        // Der fokussierte Knopf hat einen zwei Pixel breiten Rand in Akzentfarbe, der andere einen einfachen Rand.
        Assert.AreEqual(UiPainter.Accent, pixels[middle + cancelX + 1]);
        Assert.AreEqual(UiPainter.Border, pixels[middle + confirmX]);
        Assert.AreEqual(0, calls());
    }

    [TestMethod]
    public void Enter_OnCancel_ClosesWithoutCallback()
    {
        var (confirm, calls) = Open();
        Assert.IsTrue(confirm.Handle(Enter));
        Assert.IsFalse(confirm.IsOpen);
        Assert.AreEqual(0, calls());
    }

    [TestMethod]
    public void Tab_Enter_Confirms_Once()
    {
        var (confirm, calls) = Open();
        Assert.IsTrue(confirm.Handle(Tab));
        Assert.IsTrue(confirm.Handle(Enter with { IsRepeat = true }), "Eine Wiederholung loest nichts aus.");
        Assert.AreEqual(0, calls());
        Assert.IsTrue(confirm.Handle(Enter));
        Assert.AreEqual(1, calls());
        Assert.IsFalse(confirm.IsOpen);
        Assert.IsFalse(confirm.Handle(Enter));
        Assert.AreEqual(1, calls());
    }

    [TestMethod]
    public void Tab_MovesFocusToConfirm_ShiftTabBack()
    {
        var (confirm, _) = Open();
        confirm.Handle(Tab);
        var pixels = Draw(confirm);
        var (cancelX, confirmX, y) = Buttons(confirm);
        int middle = (y + 22) * Width;
        Assert.AreEqual(UiPainter.Border, pixels[middle + cancelX]);
        Assert.AreEqual(UiPainter.Accent, pixels[middle + confirmX]);
        confirm.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        confirm.Handle(Tab);
        confirm.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
        confirm.Handle(Enter);
        Assert.IsFalse(confirm.IsOpen);
    }

    [TestMethod]
    public void Escape_Cancels()
    {
        var (confirm, calls) = Open();
        confirm.Handle(Tab);
        Assert.IsTrue(confirm.Handle(Escape));
        Assert.IsFalse(confirm.IsOpen);
        Assert.AreEqual(0, calls());
        // Nach dem Schliessen gehoert Esc wieder dem Besitzer.
        Assert.IsFalse(confirm.Handle(Escape));
    }

    [TestMethod]
    public void Click_OnConfirm_RunsCallback_ClickOnCancel_DoesNot()
    {
        // Zeigerereignisse sind relativ zum Inhalt; Draw liegt bei (30, 40).
        static void Click(UiConfirm target, int x, int y)
        {
            target.Handle(new(InputEventType.PointerDown, X: x - 30, Y: y - 40, Button: PointerButtons.Left));
            target.Handle(new(InputEventType.PointerUp, X: x - 30, Y: y - 40, Button: PointerButtons.Left));
        }
        var (confirm, calls) = Open();
        Draw(confirm, 30, 40);
        var (cancelX, confirmX, y) = Buttons(confirm);
        Click(confirm, confirmX + 20, y + 10);
        Assert.AreEqual(1, calls());
        Assert.IsFalse(confirm.IsOpen);

        var (again, againCalls) = Open();
        Draw(again, 30, 40);
        Click(again, cancelX + 20, y + 10);
        Assert.AreEqual(0, againCalls());
        Assert.IsFalse(again.IsOpen);
    }

    [TestMethod]
    public void WhileOpen_ConsumesAllInput()
    {
        var (confirm, calls) = Open();
        Draw(confirm);
        InputEvent[] events =
        [
            new(InputEventType.Text, Character: 'x'),
            new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Space, IsRepeat: true),
            new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Enter),
            new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down),
            new(InputEventType.PointerMove, X: 5, Y: 5),
            new(InputEventType.PointerDown, X: 5, Y: 5, Button: PointerButtons.Left),
            new(InputEventType.PointerUp, X: 5, Y: 5, Button: PointerButtons.Left),
            new(InputEventType.PointerDown, X: 5, Y: 5, Button: PointerButtons.Right),
            new(InputEventType.PointerScroll, X: 5, Y: 5, ScrollDelta: 1),
            Escape with { IsRepeat = true },
        ];
        foreach (var value in events) Assert.IsTrue(confirm.Handle(value), value.ToString());
        Assert.IsTrue(confirm.IsOpen);
        Assert.AreEqual(0, calls());
        // Reset verbraucht sie nicht: Der Besitzer setzt seine eigenen Steuerelemente ebenfalls zurueck.
        Assert.IsFalse(confirm.Handle(new(InputEventType.Reset)));
        Assert.IsTrue(confirm.IsOpen);
    }

    [TestMethod]
    public void Closed_ConsumesNothing()
    {
        var confirm = new UiConfirm(Painter());
        Assert.IsFalse(confirm.IsOpen);
        Assert.IsFalse(confirm.Handle(Escape));
        Assert.IsFalse(confirm.Handle(Enter));
        Assert.IsFalse(confirm.Handle(new(InputEventType.Text, Character: 'x')));
        CollectionAssert.AreEqual(new int[Width * Height], Draw(confirm), "Geschlossen zeichnet sie nichts.");

        var (cancelled, _) = Open();
        cancelled.Cancel();
        Assert.IsFalse(cancelled.Handle(new(InputEventType.PointerDown, X: 5, Y: 5, Button: PointerButtons.Left)));
        CollectionAssert.AreEqual(new int[Width * Height], Draw(cancelled));
    }

    [TestMethod]
    public void LongMessage_WrapsInsideCard()
    {
        var confirm = new UiConfirm(Painter());
        string message = string.Concat(Enumerable.Repeat("wort ", 24));
        Assert.AreEqual(120, message.Length);
        confirm.Ask("Titel", message, "OK", () => { });
        var pixels = Draw(confirm, 10, 20, 700, 500);
        var card = confirm.Card;
        Assert.AreEqual(420, card.Width);
        // 380 px Textbreite = 47 Spalten: drei Zeilen zu je 16 + 4 px; Titel 16 + 8 px; dazu 96 px.
        Assert.AreEqual(16 + 8 + 3 * 20 + 96, card.Height);
        Assert.AreEqual(10 + (700 - 420) / 2, card.X);
        Assert.AreEqual(20 + (500 - card.Height) / 2, card.Y);
        int textBottom = card.Y + 20 + 16 + 8 + 3 * 20;
        int foreground = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (pixels[y * Width + x] != UiPainter.Foreground) continue;
                // Der Meldungstext ist die einzige Flaeche in Vordergrundfarbe oberhalb der Knoepfe.
                if (y >= textBottom) continue;
                foreground++;
                Assert.IsTrue(x >= card.X + 20 && x < card.X + card.Width - 20 && y >= card.Y + 20, $"Text ausserhalb der Karte bei {x},{y}");
            }
        // Umbruch an den Leerzeichen 44 und 89: Zeilen mit 44, 44 und 30 Zeichen (die Testschrift fuellt auch Leerzeichen).
        Assert.AreEqual((44 + 44 + 30) * 8 * 16, foreground);
        // Hinter der Karte deckt Panel das Fenster ab; ausserhalb des Fensters bleibt alles unberuehrt.
        Assert.AreEqual(UiPainter.Panel, pixels[25 * Width + 15]);
        Assert.AreEqual(0, pixels[5 * Width + 5]);
        Assert.AreEqual(0, pixels[(20 + 500) * Width + 300]);
    }

    [TestMethod]
    public void LargeFont_CardIs640Wide()
    {
        var (confirm, _) = Open(Painter(16, 32));
        Draw(confirm);
        Assert.AreEqual(640, confirm.Card.Width);
        Assert.AreEqual((Width - 640) / 2, confirm.Card.X);
    }

    [TestMethod]
    public void LargeFont_LongConfirmLabelIsNotCut()
    {
        // S2: "Rolle aendern" (13 Zeichen) passte mit 16-px-Glyphen nicht in 160 px und wurde zu "Rolle aen" gekappt.
        var confirm = new UiConfirm(Painter(16, 32));
        confirm.Ask("Rolle aendern", "Text", "Rolle aendern", () => { }, danger: true);
        var pixels = Draw(confirm);
        Assert.AreEqual(13 * 16 * 32, pixels.Count(pixel => pixel == UiPainter.Danger));
        Assert.IsTrue(confirm.Card.Width >= 2 * (13 * 16 + 32) + UiLayout.Gap + 40);
    }

    [TestMethod]
    public void NarrowWindow_CardShrinksToWidthMinus32()
    {
        var (confirm, _) = Open();
        var pixels = Draw(confirm, 100, 50, 300, 400);
        Assert.AreEqual(300 - 32, confirm.Card.Width);
        Assert.AreEqual(100 + 16, confirm.Card.X);
        // Nichts ragt ueber das Fenster hinaus, auch nicht die Knoepfe.
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (x < 100 || x >= 400 || y < 50 || y >= 450) Assert.AreEqual(0, pixels[y * Width + x], $"{x},{y}");
    }

    [TestMethod]
    public void Danger_ColorsConfirmLabelOnly()
    {
        var (plain, _) = Open();
        var normal = Draw(plain);
        var (danger, _) = Open(danger: true);
        var warned = Draw(danger);
        var (cancelX, confirmX, y) = Buttons(danger);
        int dangerPixels = 0;
        for (int row = 0; row < Height; row++)
            for (int x = 0; x < Width; x++)
            {
                int index = row * Width + x;
                bool inConfirm = x >= confirmX && x < confirmX + 160 && row >= y && row < y + UiLayout.ToolbarHeight;
                if (!inConfirm) Assert.AreEqual(normal[index], warned[index], $"{x},{row}");
                if (warned[index] == UiPainter.Danger) { dangerPixels++; Assert.IsTrue(inConfirm); }
            }
        // "Loeschen": acht volle Glyphen in Warnfarbe, nicht mehr und nicht weniger (deckt sich mit der Lage in UiButton).
        Assert.AreEqual(8 * 8 * 16, dangerPixels);
        Assert.AreNotEqual(UiPainter.Accent, warned[(y + 22) * Width + confirmX + 4], "Gefaehrlich ist keine Hauptaktion in Akzentfarbe.");
        Assert.IsTrue(cancelX < confirmX);
    }

    [TestMethod]
    public void Owner_CapturesEscapeWhileOpen_EscapeCancelsViaDesktop()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var owner = new ConfirmOwner(Painter());
        var window = new Window("Probe", 20, 30, 600, 400, owner);
        desktop.Windows.Add(window);
        int calls = 0;
        owner.Confirm.Ask("Wirklich?", "Probe", "Ja", () => calls++);
        Assert.IsTrue(owner.CapturesEscape);

        var pixels = new int[1024 * 768];
        desktop.Render(new PixelSurface(1024, 768, pixels), 1000, 900, 700, PointerButtons.None);
        var card = owner.Confirm.Card;
        Assert.IsTrue(card.X > window.ContentX && card.X + card.Width < window.ContentX + window.ContentWidth, card.ToString());
        Assert.IsTrue(card.Y > window.ContentY && card.Y + card.Height < window.ContentY + window.ContentHeight, card.ToString());

        Assert.IsTrue(desktop.HandleEscape(Escape));
        Assert.IsFalse(owner.Confirm.IsOpen);
        Assert.AreEqual(0, calls);
        Assert.AreEqual(0, owner.Forwarded, "Esc erreicht nur die Rueckfrage, nicht den Fensterinhalt.");
        Assert.IsFalse(owner.CapturesEscape);
        Assert.IsFalse(desktop.HandleEscape(Escape), "Ohne Rueckfrage fuehrt Esc wieder zur Textshell.");
    }

    // Besitzer nach dem Muster aus dem Plan: zuerst die Rueckfrage, zuletzt zeichnen, CapturesEscape solange offen.
    private sealed class ConfirmOwner(UiPainter painter) : IApplication
    {
        public UiConfirm Confirm { get; } = new(painter);
        public int Forwarded { get; private set; }
        public bool CapturesEscape => Confirm.IsOpen;
        public void Start() { }
        public void Handle(InputEvent value)
        {
            if (Confirm.Handle(value)) return;
            if (value.Type == InputEventType.KeyDown) Forwarded++;
        }
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active)
        {
            surface.FillRectangle(x, y, width, height, UiPainter.Background);
            Confirm.Draw(surface, x, y, width, height, active);
        }
        public void Close() => Confirm.Cancel();
    }
}
