using System;
using ProjektZeh.UI;

namespace ProjektZeh.Apps;

/// <summary>
/// Startmenueeintrag einer installierten Paket-App. <see cref="Create"/> liefert null, wenn die App gerade nicht
/// starten kann, etwa weil der gemeinsame Wasm-Worker bereits eine andere App ausfuehrt.
/// </summary>
/// <remarks>
/// N3-F: Native Paket-Apps (Paketformat v2) haben <paramref name="Launch"/> statt eines Fensters: Der Start bekommt den Fensterhost des
/// Desktops und liefert null oder eine Fehlermeldung; Fenster entstehen erst, wenn das Programm <c>/dev/zehos</c> öffnet und ein Bild zeigt.
/// </remarks>
internal sealed record ExternalApplication(string Id, string Name, Func<UiPainter, IApplication?> Create,
    Func<ProjektZeh.Processes.Syscalls.IZehosWindowHost, string?>? Launch = null);
