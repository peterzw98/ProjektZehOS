using System;

namespace ProjektZeh.Graphics;

/// <summary>Bildschirmfoto als BMP (Bedienbarkeit D8). Huelle aus D0.</summary>
internal static class BmpWriter
{
    /// <summary>
    /// 24-Bit-BMP ohne Kompression, Zeilen von unten nach oben, auf 4 Byte aufgefuellt; pixels als 0xAARRGGBB in Zeilenreihenfolge von oben.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<int> pixels, int width, int height) => [];
}
