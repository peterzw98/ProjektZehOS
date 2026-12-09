using System;
using System.IO;
using System.Threading;
using System.Diagnostics;

// Probe fuer N1: eine Stufe je Aufruf, genau eine Ergebniszeile.
string stage = args.Length > 0 ? args[0] : "hello";
try
{
    string extra = Run(stage);
    if (extra.Length > 0) Console.WriteLine(extra);
    Console.WriteLine($"AOTPROBE {stage} OK");
    if (stage == "idle") Thread.Sleep(60000);
    return 0;
}
catch (Exception e)
{
    Console.WriteLine($"AOTPROBE {stage} FAIL {e.GetType().Name}: {e.Message}");
    return 1;
}

static string Run(string stage)
{
    switch (stage)
    {
        case "hello": case "idle": return "";
        case "mem":
        {
            Thread.Sleep(2000);
            var keep = new System.Text.StringBuilder();
            foreach (var l in File.ReadAllLines("/proc/self/status"))
                if (l.StartsWith("Threads") || l.StartsWith("Vm") || l.StartsWith("Rss")) keep.Append(l.Replace('\t', ' ')).Append("; ");
            return $"{keep} ws={Environment.WorkingSet} heap={GC.GetTotalMemory(false)}";
        }
        case "gc":
        {
            var keep = new object[1];
            for (int i = 1; i <= 2000; i++)
            {
                var l = new byte[64][];
                for (int j = 0; j < 64; j++) l[j] = new byte[16384];
                keep[0] = l;
                if (i % 100 == 0) GC.Collect();
            }
            return $"gen0={GC.CollectionCount(0)} gen2={GC.CollectionCount(2)} heap={GC.GetTotalMemory(false)}";
        }
        case "threads":
        {
            long sum = 0; object? sink = null;
            var ts = new Thread[8];
            for (int t = 0; t < 8; t++)
            {
                ts[t] = new Thread(() => { for (int i = 0; i < 1_000_000; i++) { Interlocked.Increment(ref sum); if (i % 1000 == 0) sink = new byte[256]; } });
                ts[t].Start();
            }
            for (int i = 0; i < 50; i++) { GC.Collect(); Thread.Sleep(1); }
            foreach (var t in ts) t.Join();
            GC.KeepAlive(sink);
            if (sum != 8_000_000) throw new Exception($"sum={sum}");
            return $"sum={sum}";
        }
        case "timer":
        {
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) Thread.Sleep(200);
            int fired = 0;
            using var done = new ManualResetEventSlim();
            using var tm = new Timer(_ => { if (Interlocked.Increment(ref fired) == 10) done.Set(); }, null, 50, 50);
            if (!done.Wait(10000)) throw new Exception($"timer fired={fired}");
            return $"ms={sw.ElapsedMilliseconds}";
        }
        case "file":
        {
            var p = Environment.ProcessPath ?? throw new Exception("ProcessPath null");
            var b = new byte[4];
            using (var f = File.OpenRead(p)) f.ReadExactly(b);
            string elf = Convert.ToHexString(b);
            if (elf != "7F454C46") throw new Exception($"elf={elf}");
            File.WriteAllText("probe.txt", "probe");
            if (File.ReadAllText("probe.txt") != "probe") throw new Exception("readback");
            File.Delete("probe.txt");
            return $"elf={elf}";
        }
        case "throw":
        {
            int fin = 0;
            try { L1(ref fin); } catch (InvalidOperationException) { }
            if (fin != 3) throw new Exception($"finally={fin}");
            return $"finally={fin}";
        }
        case "env":
            return $"{Environment.ProcessorCount}\n{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes}\n{Environment.Version}";
        default: throw new Exception("unbekannte Stufe");
    }
}

static void L1(ref int f) { try { L2(ref f); } finally { f++; } }
static void L2(ref int f) { try { L3(ref f); } finally { f++; } }
static void L3(ref int f) { try { throw new InvalidOperationException("x"); } finally { f++; } }
