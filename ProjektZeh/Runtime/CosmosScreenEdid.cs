using System;
using ProjektZeh.Graphics;

namespace ProjektZeh.Runtime;

/// <summary>Die EDID des ersten Limine-Bildpuffers (bei UEFI aus GOP, bei BIOS per VBE/DDC); Limine liefert sie nicht immer.</summary>
internal static unsafe class CosmosScreenEdid
{
    /// <summary>Kurzbefund fuer das Protokoll, wenn keine Aufloesung gelesen werden konnte.</summary>
    public static string Detail { get; private set; } = "kein Bildpuffer";

    public static DisplayMode? Native()
    {
        var response = Cosmos.Kernel.Boot.Limine.Limine.Framebuffer.Response;
        if (response == null || response->FramebufferCount == 0 || response->Framebuffers[0] == null) return null;
        var buffer = response->Framebuffers[0];
        Detail = $"EDID {buffer->EdidSize} Byte";
        if (buffer->Edid == null || buffer->EdidSize < 128 || buffer->EdidSize > 4096) return null;
        var edid = new ReadOnlySpan<byte>(buffer->Edid, (int)buffer->EdidSize);
        return ScreenEdid.TryNativeSize(edid, out int width, out int height) ? new DisplayMode(width, height) : null;
    }
}
