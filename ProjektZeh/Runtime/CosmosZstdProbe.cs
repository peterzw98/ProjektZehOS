#if ZEHOS_ZSTD_PROBE
using System;
using System.Diagnostics;
using System.IO;
using Org.BouncyCastle.Crypto.Digests;
using Cosmos.Kernel.System.Diagnostics;
using ZstdSharp;

namespace ProjektZeh.Runtime;

/// <summary>N5-Versuch: entpackt /data/n5/*.zst als Strom (64 KiB), bildet SHA-256 und schreibt je Datei eine ZSTDPROBE-Zeile.</summary>
internal static class CosmosZstdProbe
{
    private const int Buffer = 64 * 1024;

    public static void Run()
    {
        Write($"ZSTDPROBE mem-before {Memory()}");
        foreach (string name in new[] { "zufall", "text", "programm" })
        {
            long bytes = Decompress(name);
            Raw(name);
            HashOnly(name, bytes);
        }
        Write($"ZSTDPROBE mem-after {Memory()}");
        Write("ZSTDPROBE DONE");
    }

    private static string Memory()
    {
        var m = CosmosSystemInfo.PhysicalMemory();
        return $"total={m.Total} free={m.Free}";
    }

    private static long Decompress(string name)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            using var file = new FileStream($"/data/n5/{name}.zst", FileMode.Open, FileAccess.Read);
            using var zstd = new DecompressionStream(file);
            var hash = new Sha256Digest();
            var buffer = new byte[Buffer];
            long total = 0;
            int read;
            while ((read = zstd.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.BlockUpdate(buffer, 0, read);
                total += read;
            }
            clock.Stop();
            Write($"ZSTDPROBE {name} sha={Hex(hash)} bytes={total} ms={clock.ElapsedMilliseconds} ok=true");
            return total;
        }
        catch (Exception exception)
        {
            Write($"ZSTDPROBE {name} FAIL {Describe(exception)}");
            return 0;
        }
    }

    // Bezugswert: dieselbe Datei nur lesen und hashen (komprimierte Bytes), ohne Entpacken.
    private static void Raw(string name)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            using var file = new FileStream($"/data/n5/{name}.zst", FileMode.Open, FileAccess.Read);
            var hash = new Sha256Digest();
            var buffer = new byte[Buffer];
            long total = 0;
            int read;
            while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.BlockUpdate(buffer, 0, read);
                total += read;
            }
            clock.Stop();
            Write($"ZSTDPROBE {name} raw bytes={total} ms={clock.ElapsedMilliseconds}");
        }
        catch (Exception exception)
        {
            Write($"ZSTDPROBE {name} raw FAIL {Describe(exception)}");
        }
    }

    // Bezugswert 2: nur SHA-256 ueber dieselbe Zahl Bytes (ein Puffer immer wieder), ohne Lesen und ohne Entpacken.
    private static void HashOnly(string name, long bytes)
    {
        var clock = Stopwatch.StartNew();
        var hash = new Sha256Digest();
        var buffer = new byte[Buffer];
        for (long left = bytes; left > 0; left -= Buffer) hash.BlockUpdate(buffer, 0, (int)Math.Min(Buffer, left));
        clock.Stop();
        Write($"ZSTDPROBE {name} hashonly bytes={bytes} ms={clock.ElapsedMilliseconds}");
    }

    private static string Hex(Sha256Digest hash)
    {
        var result = new byte[32];
        hash.DoFinal(result, 0);
        return Convert.ToHexString(result).ToLowerInvariant();
    }

    private static string Describe(Exception exception) =>
        $"{exception.GetType().Name}: {exception.Message}" + (exception.InnerException is { } inner ? $" <- {Describe(inner)}" : "");

    private static void Write(string text) => Log.WriteString(text + "\n");
}
#endif
