using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// Bilder in der Vorschau (Bedienbarkeit F11). Die Huellen aus F0 tun nichts.
// Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; F11 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
internal sealed partial class FileManagerApp
{
    /// <summary>true, wenn der Eintrag als Bild gezeigt wird und die Textvorschau entfaellt.</summary>
    private bool TryShowImage(FileEntry entry) => false;

    /// <summary>Zeichnet das Vorschaubild in bounds (Bildschirmkoordinaten); ohne Bild nichts.</summary>
    private void DrawPreviewImage(PixelSurface surface, UiRect bounds) { }
}
