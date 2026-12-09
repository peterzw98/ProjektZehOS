using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// Neue Datei und Sortierung (Bedienbarkeit F5). Die Huellen aus F0 tun nichts.
// Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; F5 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
internal sealed partial class FileManagerApp
{
    /// <summary>Sortiert die geladene Ansicht ohne Plattenzugriff; Eintraege und Groessen bleiben parallel.</summary>
    private void OrderEntries(ref FileEntry[] entries, ref long[] sizes) { }

    private void CommitNewFile(string target) { }
}
