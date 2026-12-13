using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Native;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests;

/// <summary>N3-F: Desktopfenster für /dev/zehos (unsichtbar bis zum ersten Bild, Warten bei Inaktivität, Eingabe, Schließen).</summary>
[TestClass]
public sealed class NativeWindowAppTests
{
    private sealed class Sink : IZehosWindowSink
    {
        public readonly List<(int Type, int Code)> Events = new();
        public readonly List<(int Type, int Code, int X, int Y)> Full = new();
        public int Closed;

        public void Event(int type, int code, int x, int y)
        {
            lock (Events)
            {
                Events.Add((type, code));
                Full.Add((type, code, x, y));
            }
        }

        void IZehosWindowSink.Closed() => Interlocked.Increment(ref Closed);

        public int Ready;

        void IZehosWindowSink.PresentReady() => Interlocked.Increment(ref Ready);
    }

    private sealed class Abort : ILinuxAbort
    {
        public volatile bool Aborted;
        public bool IsAborted => Aborted;
    }

    private static readonly int[] SurfacePixels = new int[64 * 64];
    private static readonly PixelSurface Surface = new(64, 64, SurfacePixels);

    private static NativeWindowApp Open(NativeWindowHost host, Sink sink) =>
        (NativeWindowApp)host.Open("Probe", 4, 2, sink)!;

    [TestMethod]
    public void FirstPresentQueuesWindowAndWaitsForActiveDraw()
    {
        var host = new NativeWindowHost();
        var sink = new Sink();
        NativeWindowApp app = Open(host, sink);
        Assert.AreEqual(0, host.TakePending().Length, "unsichtbar vor dem ersten Bild");
        Task<long> present = Task.Run(() => app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, true, null));
        NativeWindowApp[] shown = Array.Empty<NativeWindowApp>();
        // Ohne feste Zeitgrenze von 1 s: unter Last startet der Task spät. Ein Zeitfenster von 30 s fängt nur Hänger ab.
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (shown.Length == 0 && DateTime.UtcNow < deadline)
        {
            shown = host.TakePending();
            if (shown.Length == 0) Thread.Sleep(1);
        }

        Assert.AreEqual(1, shown.Length);
        Assert.AreSame(app, shown[0]);
        Assert.IsFalse(present.Wait(150), "Present wartet, bis das Fenster aktiv gezeichnet wird");
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.IsTrue(present.Wait(2000));
        Assert.AreEqual(0L, present.Result);
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.AreEqual(unchecked((int)0xff112233), SurfacePixels[16 * 64], "Bild 4x2 auf 64x32 skaliert, senkrecht mittig");
    }

    [TestMethod]
    public void PresentReturnsEintrOnAbort()
    {
        var app = Open(new NativeWindowHost(), new Sink());
        var abort = new Abort();
        Task<long> present = Task.Run(() => app.Present(new uint[8], 4, 2, true, abort));
        Assert.IsFalse(present.Wait(100));
        abort.Aborted = true;
        Assert.IsTrue(present.Wait(2000));
        Assert.AreEqual(-4L, present.Result);
    }

    [TestMethod]
    public void InputGoesToSinkAndUserCloseHangsUpOnce()
    {
        var sink = new Sink();
        var app = Open(new NativeWindowHost(), sink);
        app.Draw(Surface, 0, 0, 64, 64, true);
        app.Handle(new InputEvent(InputEventType.KeyDown, KeyCode: 30));
        lock (sink.Events) Assert.IsTrue(sink.Events.Exists(e => e.Type == 1 && e.Code == 30), "KeyDown erreicht das Gerät");
        Task<long> waiting = Task.Run(() => { Thread.Sleep(300); return app.Present(new uint[8], 4, 2, true, null); });
        Assert.IsTrue(app.RequestClose());
        app.Close();
        Assert.AreEqual(1, sink.Closed, "einmal, auch nach Close des Desktops");
        Assert.IsTrue(waiting.Wait(2000));
        Assert.AreEqual(-32L, waiting.Result, "nach dem Schließen -EPIPE");
        Assert.IsFalse(app.IsCloseRequested, "das Programm hat das Gerät noch offen");
    }

    [TestMethod]
    public void ProgramReleaseClosesWindowWithoutHangup()
    {
        var sink = new Sink();
        var app = Open(new NativeWindowHost(), sink);
        app.Dispose();
        Assert.IsTrue(app.IsCloseRequested, "der Desktop nimmt das Fenster weg");
        app.Close();
        Assert.AreEqual(0, sink.Closed, "Ende durch das Programm ist kein Schließen durch den Benutzer");
        Assert.AreEqual(-32L, app.Present(new uint[8], 4, 2, true, null));
    }

    [TestMethod]
    public void RefusedWindowCountsAsUserClose()
    {
        var sink = new Sink();
        var app = Open(new NativeWindowHost(), sink);
        app.Refuse();
        Assert.AreEqual(1, sink.Closed);
    }

    [TestMethod]
    public void CaptureNeedsFocus()
    {
        var app = Open(new NativeWindowHost(), new Sink());
        Assert.IsFalse(app.SetPointerCapture(true));
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.IsTrue(app.SetPointerCapture(true));
        Assert.IsTrue(app.CapturesPointer);
        app.Draw(Surface, 0, 0, 64, 64, false);
        Assert.IsFalse(app.CapturesPointer, "Fokusverlust setzt zurück");
    }
    // Fund B4: nach einer Größenänderung muss das Programm erkennen, ab welchem Ereignis die Koordinaten zum neuen Bild gehören.
    [TestMethod]
    public void FrameShownEventSeparatesCoordinatesOfOldAndNewFrameSize()
    {
        var sink = new Sink();
        var app = Open(new NativeWindowHost(), sink);
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.AreEqual(0L, app.Present(new uint[8], 4, 2, true, null));
        app.Draw(Surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.IsTrue(sink.Full.Contains((11, 1, 4, 2)), "erstes gezeigtes Bild: Folge 1, 4x2");

        // Neues Bild angenommen, aber noch nicht gezeichnet: der Klick gilt noch für das gezeigte 4x2-Bild.
        Assert.AreEqual(0L, app.Present(new uint[32], 8, 4, true, null));
        app.Handle(new InputEvent(InputEventType.PointerDown, X: 63, Y: 40, Button: PointerButtons.Left));
        app.Draw(Surface, 0, 0, 64, 64, true);
        app.Handle(new InputEvent(InputEventType.PointerDown, X: 63, Y: 40, Button: PointerButtons.Left));
        List<(int Type, int Code, int X, int Y)> got;
        lock (sink.Events) got = sink.Full.FindAll(e => e.Type is 5 or 11);
        CollectionAssert.AreEqual(new[] { (11, 1, 4, 2), (5, 1, 3, 1), (11, 2, 8, 4), (5, 1, 7, 3) }, got.ToArray(),
            "Klick vor dem Zeichnen in 4x2-Koordinaten, danach Bestätigung 8x4 und Klick in 8x4-Koordinaten");

        // Gleiche Größe: keine weitere Bestätigung (Koordinatensystem unverändert).
        Assert.AreEqual(0L, app.Present(new uint[32], 8, 4, true, null));
        app.Draw(Surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.AreEqual(2, sink.Full.FindAll(e => e.Type == 11).Count);
    }

    [TestMethod]
    public void PresentWithoutWaitShowsWindowAndSignalsReadinessOnce()
    {
        // SDL-K: ohne Warten -EAGAIN, das erste Bild meldet das Fenster trotzdem zum Aufstellen an; Draw meldet nur den Wechsel nach bereit.
        var host = new NativeWindowHost();
        var sink = new Sink();
        NativeWindowApp app = Open(host, sink);
        Assert.AreEqual(-11L, app.Present(new uint[8], 4, 2, false, null));
        Assert.AreEqual(1, host.TakePending().Length, "erstes Bild macht sichtbar");
        Assert.IsFalse(app.CanPresent);
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.AreEqual(1, Volatile.Read(ref sink.Ready));
        Assert.IsTrue(app.CanPresent);
        Assert.AreEqual(0L, app.Present(new uint[8] { 0x445566, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.AreEqual(1, Volatile.Read(ref sink.Ready), "bleibt bereit: kein zweiter Weckruf");

        app.Draw(Surface, 0, 0, 64, 64, false);
        Assert.IsFalse(app.CanPresent, "inaktiv");
        Assert.AreEqual(-11L, app.Present(new uint[8], 4, 2, false, null));
        app.Draw(Surface, 0, 0, 64, 64, true);
        Assert.AreEqual(2, Volatile.Read(ref sink.Ready));

        app.Dispose();
        Assert.IsFalse(app.CanPresent, "nach der Freigabe");
        Assert.AreEqual(-32L, app.Present(new uint[8], 4, 2, false, null));
    }

    [TestMethod]
    public void RejectedPresentWithoutWaitKeepsFrameAndSendsNoFrameEvent()
    {
        // SDL-K: ein abgewiesenes NOWAIT übernimmt nichts: kein neues Bild, keine neue Folge und kein ZEHOS_EV_FRAME beim nächsten Zeichnen.
        var pixels = new int[64 * 64];
        var surface = new PixelSurface(64, 64, pixels);
        var sink = new Sink();
        NativeWindowApp app = Open(new NativeWindowHost(), sink);
        Assert.AreEqual(-11L, app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
        app.Draw(surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.AreEqual(0, sink.Full.FindAll(e => e.Type == 11).Count, "erstes Bild abgewiesen: keine Bestätigung");
        Assert.AreEqual(unchecked((int)0xff000000), pixels[16 * 64], "ohne angenommenes Bild bleibt das Fenster schwarz");

        Assert.AreEqual(0L, app.Present(new uint[8] { 0x445566, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
        app.Draw(surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.IsTrue(sink.Full.Contains((11, 1, 4, 2)), "angenommenes Bild: Folge 1, 4x2");

        // Inaktiv: ein Bild anderer Größe und Farbe wird abgewiesen; nach dem Wechsel zurück bleiben Bild, Folge und Bestätigungen gleich.
        app.Draw(surface, 0, 0, 64, 64, false);
        uint[] other = new uint[32];
        Array.Fill(other, 0x778899u);
        Assert.AreEqual(-11L, app.Present(other, 8, 4, false, null));
        app.Draw(surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.AreEqual(1, sink.Full.FindAll(e => e.Type == 11).Count, "kein ZEHOS_EV_FRAME für das abgewiesene 8x4-Bild");
        Assert.AreEqual(unchecked((int)0xff445566), pixels[16 * 64], "altes Bild bleibt");

        // Gegenprobe: das nächste angenommene Bild zählt als Folge 2.
        Assert.AreEqual(0L, app.Present(other, 8, 4, false, null));
        app.Draw(surface, 0, 0, 64, 64, true);
        lock (sink.Events) Assert.IsTrue(sink.Full.Contains((11, 2, 8, 4)), "Folge 2, 8x4");
        Assert.AreEqual(unchecked((int)0xff778899), pixels[16 * 64]);
    }

    [TestMethod]
    public void DrawDoesNotWaitWhileProgramCopiesFrame()
    {
        // #1034: Mit einer CPU wurde der Programmthread mitten in der Kopie verdrängt; hielt er dabei gate, stand der Desktop in Draw,
        // bis der Scheduler den Thread wieder an die Reihe nahm (gemessen bis 8,7 s). Die Kopie hält hier an, Draw muss trotzdem enden.
        var copying = new ManualResetEventSlim();
        var resume = new ManualResetEventSlim();
        int copies = 0;
        var pixels = new int[64 * 64];
        var surface = new PixelSurface(64, 64, pixels);
        var sink = new Sink();
        // Feste Uhr: Present wartet nur, wenn das letzte Zeichnen länger als 250 ms zurückliegt. Auf einem ausgelasteten Rechner
        // konnte das zwischen erstem Draw und zweitem Present passieren; dann hing Present auf ein Draw, das erst nach der Kopie kommt.
        var app = new NativeWindowApp(new NativeWindowHost(), "Probe", 4, 2, sink, (source, target, count) =>
        {
            Array.Copy(source, target, count);
            if (Interlocked.Increment(ref copies) != 2) return;
            copying.Set();
            resume.Wait(TimeSpan.FromSeconds(30));
        }, () => 0);
        try
        {
            Assert.AreEqual(-11L, app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null), "erstes Bild macht sichtbar");
            app.Draw(surface, 0, 0, 64, 64, true);
            Assert.AreEqual(0L, app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
            Task<long> second = Task.Run(() => app.Present(new uint[8] { 0x445566, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, true, null));
            Assert.IsTrue(copying.Wait(TimeSpan.FromSeconds(30)), "zweites Bild wird kopiert");

            Task draw = Task.Run(() => app.Draw(surface, 0, 0, 64, 64, true));
            Assert.IsTrue(draw.Wait(TimeSpan.FromSeconds(10)), "Draw wartet nicht auf die Kopie des Programms");
            Assert.AreEqual(unchecked((int)0xff112233), pixels[16 * 64], "bis zum Tausch bleibt das alte Bild unversehrt");

            resume.Set();
            Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(30)));
            Assert.AreEqual(0L, second.Result);
            app.Draw(surface, 0, 0, 64, 64, true);
            Assert.AreEqual(unchecked((int)0xff445566), pixels[16 * 64], "nach dem Tausch das neue Bild");
        }
        finally
        {
            resume.Set();
        }
    }

    [TestMethod]
    public void FrameCopiedWhileUserClosesIsDropped()
    {
        // #1034: Die Kopie läuft ohne gate; wird das Fenster währenddessen geschlossen, gilt das Bild nicht mehr (-EPIPE wie vor der Kopie).
        var copying = new ManualResetEventSlim();
        var resume = new ManualResetEventSlim();
        int copies = 0;
        var pixels = new int[64 * 64];
        var surface = new PixelSurface(64, 64, pixels);
        var sink = new Sink();
        var app = new NativeWindowApp(new NativeWindowHost(), "Probe", 4, 2, sink, (source, target, count) =>
        {
            Array.Copy(source, target, count);
            if (Interlocked.Increment(ref copies) != 2) return;
            copying.Set();
            resume.Wait(TimeSpan.FromSeconds(30));
        }, () => 0); // feste Uhr wie in DrawDoesNotWaitWhileProgramCopiesFrame: sonst wartet Present, sobald das letzte Draw über 250 ms zurückliegt
        try
        {
            Assert.AreEqual(-11L, app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
            app.Draw(surface, 0, 0, 64, 64, true);
            Assert.AreEqual(0L, app.Present(new uint[8] { 0x112233, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, false, null));
            Task<long> second = Task.Run(() => app.Present(new uint[8] { 0x445566, 0, 0, 0, 0, 0, 0, 0 }, 4, 2, true, null));
            Assert.IsTrue(copying.Wait(TimeSpan.FromSeconds(30)));
            Assert.IsTrue(app.RequestClose());
            resume.Set();
            Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(30)));
            Assert.AreEqual(-32L, second.Result, "EPIPE nach dem Schließen");
            Assert.AreEqual(1, Volatile.Read(ref sink.Closed));
        }
        finally
        {
            resume.Set();
        }
    }
}
