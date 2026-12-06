using System;

namespace ProjektZeh.Input;

internal static class UsbTabletReport
{
    internal static bool TryDecode(ReadOnlySpan<byte> report, int width, int height,
        out int x, out int y, out byte buttons, out int wheel)
    {
        x = y = 0;
        buttons = 0;
        wheel = 0;
        if (report.Length < 6) return false;

        int rawX = report[1] | (report[2] << 8);
        int rawY = report[3] | (report[4] << 8);
        x = (int)((long)rawX * width / 0x8000);
        y = (int)((long)rawY * height / 0x8000);
        buttons = (byte)(report[0] & 7);
        wheel = unchecked((sbyte)report[5]);
        return true;
    }

    // VMware Virtual USB Mouse 0e0f:0003, Schnittstelle 0 (Report-Deskriptor im Gast gelesen): 16 Tastenbits,
    // X und Y je 16 Bit absolut 0..0x7FFF, Rad und Querrad je 8 Bit mit Vorzeichen. Das Querrad wird nicht ausgewertet.
    internal static bool TryDecodeVmware(ReadOnlySpan<byte> report, int width, int height,
        out int x, out int y, out byte buttons, out int wheel)
    {
        x = y = 0;
        buttons = 0;
        wheel = 0;
        if (report.Length < 7) return false;

        // Klemmen statt verwerfen: eine Tastenaenderung (z. B. losgelassen) darf nie verloren gehen.
        int rawX = Math.Min(report[2] | (report[3] << 8), 0x7FFF);
        int rawY = Math.Min(report[4] | (report[5] << 8), 0x7FFF);
        x = (int)((long)rawX * width / 0x8000);
        y = (int)((long)rawY * height / 0x8000);
        buttons = (byte)(report[0] & 7);
        wheel = unchecked((sbyte)report[6]);
        return true;
    }
}
