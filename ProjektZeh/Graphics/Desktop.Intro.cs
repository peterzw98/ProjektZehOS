namespace ProjektZeh.Graphics;

// Bedienbarkeit D9: Einfuehrung nach der Anmeldung. Huelle aus D0.
internal sealed partial class Desktop
{
    /// <summary>Laeuft einmal je Anmeldung; nur der normale Kernel setzt introduce (DisplayService).</summary>
    private void ShowIntroIfNeeded()
    {
        if (!introduce) return;
    }
}
