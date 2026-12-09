using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

// Bedienbarkeit D5 (Netzwerk-Ausklapper) und D7 (Meldungen, Verlauf, Ueberlagerungen).
internal sealed partial class Desktop
{
    // Klick auf das Netzwerksymbol oeffnet oder schliesst den Ausklapper; jeder andere Klick schliesst ihn und laeuft weiter.
    private bool HandleTray(InputEvent value)
    {
        if (value.Type != InputEventType.PointerDown) return false;
        if (getNetwork != null && value.Button == PointerButtons.Left && TrayBounds.Contains(value.X, value.Y))
        {
            CloseMenu();
            bool wasNetwork = networkFlyoutOpen;
            CloseNetworkFlyout();
            networkFlyoutOpen = !wasNetwork;
            sceneDirty = true;
            return true;
        }
        CloseNetworkFlyout();
        return false;
    }

    /// <summary>Wechsel des Netzwerkzustands, vor dem Uebernehmen von current; Meldung ab D7.</summary>
    private void NetworkChanged(NetworkStatus previous, NetworkStatus current) { }

    /// <summary>Reset (auch F4/Esc ueber Suspend): Win-Zustand, Tooltip, Kontextmenue und Verlauf.</summary>
    private void ResetOverlays() { tooltip.Hide(); CloseContext(); }

    /// <summary>Esc: schliesst offene Ueberlagerungen; true, wenn etwas offen war.</summary>
    private bool CloseOverlays() => contextMenu?.Close() == true;

    /// <summary>Sitzungswechsel: Warteschlange, Verlauf und Tooltip leeren.</summary>
    private void ClearOverlays() { tooltip.Hide(); CloseContext(); }

    /// <summary>Meldung, Verlauf, Tooltip und Kontextmenue ueber allem anderen ausser dem Zeiger.</summary>
    private void RenderOverlays(PixelSurface surface) { tooltip.Draw(surface, width, height); contextMenu?.Draw(surface); }
}
