using System;

namespace ProjektZeh.Graphics;

/// <summary>Liest aus der EDID, die Limine zum Bildpuffer mitgibt, die bevorzugte (native) Aufloesung des Bildschirms.</summary>
internal static class ScreenEdid
{
    /// <summary>Erster Detailed Timing Descriptor (Byte 54) gilt nach EDID 1.3 als bevorzugter Modus; nur Basisblock, keine Erweiterungen.</summary>
    public static bool TryNativeSize(ReadOnlySpan<byte> edid, out int width, out int height)
    {
        width = height = 0;
        // Kopf 00 FF FF FF FF FF FF 00; ein Pixeltakt von 0 kennzeichnet keinen Zeitgeber, sondern eine Textbeschreibung.
        if (edid.Length < 128 || edid[0] != 0 || edid[7] != 0) return false;
        for (int i = 1; i < 7; i++) if (edid[i] != 0xFF) return false;
        if (edid[54] == 0 && edid[55] == 0) return false;
        width = edid[56] | (edid[58] & 0xF0) << 4;
        height = edid[59] | (edid[61] & 0xF0) << 4;
        return width > 0 && height > 0;
    }
}
