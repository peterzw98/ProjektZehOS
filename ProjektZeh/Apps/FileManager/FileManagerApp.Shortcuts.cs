using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// Tastenkuerzel des Dateimanagers (Bedienbarkeit F3: Strg+C, Strg+X, Strg+V). Die Huelle aus F0 tut nichts.
// Huelle ohne Instanzzugriff: Sie bleibt Instanzmitglied, weil der Vertrag sie so festlegt; F3 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
internal sealed partial class FileManagerApp
{
    /// <summary>true, wenn das Kuerzel verbraucht wurde. Aufruf nur fuer KeyDown ohne Textzeichen, vor dem Panel.</summary>
    private bool HandleShortcut(InputEvent value, bool control, bool shift) => false;

    /// <summary>Haengt Menueeintraege der Teilpakete an (F3 Kopieren/Einfuegen, F4 Papierkorb, F5 Neue Datei/Sortieren/Eigenschaften); je Paket ein Abschnitt.</summary>
    private void MoreContextItems(List<(string Label, Action Run)> items) { }
}
