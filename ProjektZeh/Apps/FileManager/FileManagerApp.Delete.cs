using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// Volle Ordner loeschen (Bedienbarkeit F6). Die Huelle aus F0 tut nichts.
// Huelle ohne Instanzzugriff: Sie bleibt Instanzmitglied, weil der Vertrag sie so festlegt; F6 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
internal sealed partial class FileManagerApp
{
    /// <summary>true, wenn der Ordner ueber den Baumweg behandelt wurde; false: bisheriger Weg (DeleteDirectory).</summary>
    private bool TryDeleteTree(FileEntry entry) => false;
}
