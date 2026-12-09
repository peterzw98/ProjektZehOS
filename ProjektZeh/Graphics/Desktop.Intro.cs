using ProjektZeh.Apps.Intro;

namespace ProjektZeh.Graphics;

// Bedienbarkeit D9: Einfuehrung nach der Anmeldung.
internal sealed partial class Desktop
{
    /// <summary>Laeuft einmal je Anmeldung; nur der normale Kernel setzt introduce (DisplayService).</summary>
    private void ShowIntroIfNeeded()
    {
        if (!introduce) return;
        if (!Preferences.Settings.IntroShown) OpenIntro();
    }

    public bool OpenIntro()
    {
        if (ActivateExisting<IntroApp>()) return true;
        var (preferredWidth, preferredHeight) = IntroApp.PreferredSize(painter);
        return CanOpenWindow() && OpenApplication("Einfuehrung", AppIcon.Menu,
            new IntroApp(painter, again => Preferences.Apply(Preferences.Settings with { IntroShown = !again })), 640, 480,
            preferredWidth, preferredHeight);
    }
}
