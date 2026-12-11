using System;
using System.Diagnostics;
using System.Text;

namespace ProjektZeh.Graphics;

/// <summary>Messfassung #1173, nicht fuer master: Weg eines Programmbilds von PRESENT bis in den Framebuffer, Bericht alle 5 s.</summary>
internal static class VideoProbe
{
    public const int PresentGap = 0, Convert = 1, Copy = 2, WaitShown = 3, ShownGap = 4, Scale = 5, Fill = 6, Desktop = 7, Display = 8, Loop = 9, LoopWork = 10;
    private static readonly string[] names = ["abgabe-abstand", "umrechnen", "kopie", "abgabe-bis-anzeige", "anzeige-abstand", "skalieren", "draw-rest", "desktop", "framebuffer", "schleife", "schleife-arbeit"];
    private static readonly object gate = new();
    private static readonly int[][] hist = Create();
    private static readonly int[] n = new int[11];
    private static readonly long[] max = new long[11];
    private static long lastPresent, lastShown, presentAt, lastLoop, reportAt;
    private static int presents, shown, overwritten;
    private static bool pending, drawn;
    private static int width, height;
    private static int[][] Create() { var r = new int[11][]; for (int i = 0; i < r.Length; i++) r[i] = new int[2001]; return r; }
    public static Func<long, string>? Threads;
    public static long Now => Stopwatch.GetTimestamp();
    private static long Us(long a, long b) => (b - a) * 1_000_000 / Stopwatch.Frequency;
    private static void Add(int k, long us) { if (us < 0) us = 0; hist[k][Math.Min(us / 100, 2000)]++; n[k]++; if (us > max[k]) max[k] = us; }
    public static void Time(int k, long from) { long t = Now; lock (gate) Add(k, Us(from, t)); }

    public static void Presented(int w, int h)
    {
        long t = Now;
        lock (gate)
        {
            if (lastPresent != 0) Add(PresentGap, Us(lastPresent, t));
            lastPresent = t; presents++; width = w; height = h;
            if (pending) overwritten++; else presentAt = t;
            pending = true;
        }
    }

    /// <summary>Draw hat das neueste Bild uebernommen; sichtbar ist es erst nach Canvas.Display.</summary>
    public static void Drawn() { lock (gate) if (pending) { pending = false; drawn = true; } }

    public static void Displayed()
    {
        long t = Now;
        lock (gate)
        {
            if (!drawn) return;
            drawn = false; shown++;
            Add(WaitShown, Us(presentAt, t));
            if (lastShown != 0) Add(ShownGap, Us(lastShown, t));
            lastShown = t;
        }
    }

    public static void Round()
    {
        long t = Now, span = 0; string? text = null;
        lock (gate)
        {
            if (lastLoop != 0) Add(Loop, Us(lastLoop, t));
            lastLoop = t;
            if (reportAt == 0) reportAt = t;
            if (Us(reportAt, t) >= 5_000_000)
            {
                span = Us(reportAt, t); if (presents > 0) text = Describe(Us(reportAt, t));
                foreach (int[] h in hist) Array.Clear(h);
                Array.Clear(n); Array.Clear(max); presents = shown = overwritten = 0; reportAt = t;
            }
        }
        if (span != 0 && Threads is { } cpu) { string c = cpu(span); if (text != null) text += "\n" + c; }
        if (text != null) FrameProfile.Report?.Invoke(text);
    }

    private static string Describe(long us)
    {
        var b = new StringBuilder("VIDEOPROBE ").Append(width).Append('x').Append(height).Append(" ms=").Append(us / 1000)
            .Append(" abgegeben=").Append(presents).Append(" gezeigt=").Append(shown).Append(" ueberschrieben=").Append(overwritten);
        for (int k = 0; k < names.Length; k++)
        {
            b.Append(" | ").Append(names[k]).Append(' ');
            if (n[k] == 0) { b.Append('-'); continue; }
            b.Append(P(k, 50)).Append('/').Append(P(k, 95)).Append('/').Append(max[k] / 100);
            if (k is PresentGap or ShownGap or Loop)
            {
                b.Append(" [");
                int[] edges = [120, 180, 220, 280, 380, 550, 2001]; int from = 0;
                foreach (int e in edges) { int c = 0; for (int i = from; i < e; i++) c += hist[k][i]; b.Append(c).Append(' '); from = e; }
                b.Append(']');
            }
        }
        return b.ToString();
    }

    private static int P(int k, int p) { int rank = (n[k] * p + 99) / 100, s = 0; for (int i = 0; i <= 2000; i++) { s += hist[k][i]; if (s >= rank) return i; } return 2000; }
}
