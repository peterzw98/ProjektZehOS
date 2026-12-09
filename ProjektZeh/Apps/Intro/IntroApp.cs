using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Intro;

/// <summary>Kurze Einfuehrung nach der ersten Anmeldung (Bedienbarkeit D9); closed(nichtMehrZeigen). Huelle aus D0.</summary>
internal sealed class IntroApp : IApplication
{
    public IntroApp(UiPainter painter, Action<bool> closed)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(closed);
    }

    public void Start() { }
    public void Handle(InputEvent value) { }
    public void Update(long milliseconds) { }
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
    public void Close() { }
}
