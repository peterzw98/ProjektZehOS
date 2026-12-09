using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// Papierkorb (Bedienbarkeit F4). Die Huellen aus F0 tun nichts.
// Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; F4 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
internal sealed partial class FileManagerApp
{
    /// <summary>Zusaetzliche Orte der Seitenleiste; Id geht an LoadExtraPlace.</summary>
    private (string Label, string Id)[] ExtraPlaces() => [];

    private void LoadExtraPlace(string id) { }

    /// <summary>true, wenn der Eintrag in den Papierkorb gelegt wurde (oder der Fehler gemeldet ist); false: bisheriger Weg.</summary>
    private bool TryDeleteToTrash(FileEntry entry, bool shift) => false;
}
