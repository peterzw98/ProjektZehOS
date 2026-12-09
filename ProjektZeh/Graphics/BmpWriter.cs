using System;
using System.Buffers.Binary;
using ProjektZeh.Shared;

namespace ProjektZeh.Graphics;

/// <summary>Bildschirmfoto als BMP (Bedienbarkeit D8).</summary>
internal static class BmpWriter
{
    /// <summary>
    /// 24-Bit-BMP ohne Kompression, Zeilen von unten nach oben, auf 4 Byte aufgefuellt; pixels als 0xAARRGGBB in Zeilenreihenfolge von oben.
    /// Null, wenn der Heap keinen Puffer liefert.
    /// </summary>
    public static byte[]? Encode(ReadOnlySpan<int> pixels, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length < (long)width * height) throw new ArgumentException("Zu wenige Pixel.", nameof(pixels));
        int stride = (width * 3 + 3) & ~3;
        // Cosmos liefert bei erschoepftem Heap null statt OutOfMemoryException: null heisst "zu wenig Speicher".
        var data = BufferAllocation.TryAllocate(54 + stride * height);
        if (data is null) return null;
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        data[26] = 1;
        data[28] = 24;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), stride * height);
        for (int y = 0; y < height; y++)
        {
            int target = 54 + (height - 1 - y) * stride;
            for (int x = 0; x < width; x++)
            {
                int color = pixels[y * width + x];
                data[target++] = (byte)color;
                data[target++] = (byte)(color >> 8);
                data[target++] = (byte)(color >> 16);
            }
        }
        return data;
    }
}
