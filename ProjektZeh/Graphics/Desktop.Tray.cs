using System;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

// Bedienbarkeit D5 (Netzwerk-Ausklapper) und D7 (Meldungen, Verlauf, Ueberlagerungen).
internal sealed partial class Desktop
{
    private const string NetworkSettingsLabel = "Netzwerkeinstellungen";
    // Erst beim ersten Aufklappen angelegt: Feldinitialisierer duerfen keine Instanzmethode binden, und Desktop.cs bleibt unberuehrt.
    private UiButton? networkSettingsButton;
    // Beim Aufklappen bestimmt; ein Sitzungswechsel schliesst den Ausklapper ohnehin.
    private bool networkSettingsShown;

    // Bei 8x16-Schrift wie vor D5 320 x 112 px, mit Knopf 156 px hoch. Groessere Schrift (16x32 ab 1920x1080) braucht mehr Platz:
    // sonst ueberlappen die drei Zeilen und die Knopfbeschriftung wird abgeschnitten (im Gast gesehen).
    private int NetworkFlyoutLine => glyphHeight + 8;
    private int NetworkFlyoutTextHeight => Math.Max(112, 3 * NetworkFlyoutLine + 32);
    private int NetworkFlyoutButtonHeight => Math.Max(36, glyphHeight + 12);

    /// <summary>Flaeche des Ausklappers ueber dem Netzwerksymbol; bei 8x16-Schrift 320 x 156 px mit Knopf, sonst 320 x 112 px.</summary>
    internal UiRect NetworkFlyoutBounds
    {
        get
        {
            int w = Math.Min(width - 16, Math.Max(320, NetworkSettingsLabel.Length * glyphWidth + 64));
            int h = NetworkFlyoutTextHeight + (networkSettingsShown ? NetworkFlyoutButtonHeight + 8 : 0);
            return new(Math.Max(8, TrayBounds.X + TrayBounds.Width - w), height - BarHeight - 8 - h, w, h);
        }
    }

    internal bool IsNetworkFlyoutOpen => networkFlyoutOpen;

    /// <summary>Knopf „Netzwerkeinstellungen“; null, solange der Ausklapper ihn nicht zeigt.</summary>
    internal UiButton? NetworkSettingsButton => networkFlyoutOpen && networkSettingsShown ? networkSettingsButton : null;

    // Gleiche Bedingung wie NetworkPage.Visible mit den Diensten aus CreateSettingsServices: Ohne sie waere die Seite
    // unsichtbar und der Knopf fuehrte nur auf die Startseite.
    private bool NetworkSettingsAvailable()
    {
        var accounts = settings?.Accounts ?? session?.Accounts;
        var actor = settings?.Actor ?? session?.Identity;
        return settings?.Network != null && settings.NetworkPreferences != null && accounts != null && actor != null && accounts.IsAdmin(actor);
    }

    private void OpenNetworkSettings()
    {
        CloseNetworkFlyout();
        OpenSettings("netzwerk");
    }

    // Klick auf das Netzwerksymbol oeffnet oder schliesst den Ausklapper. Klicks im offenen Ausklapper bleiben dort (der Knopf
    // bekommt Druecken und Loslassen); jeder andere Klick schliesst ihn und laeuft weiter.
    private bool HandleTray(InputEvent value)
    {
        if (networkFlyoutOpen && value.Type is InputEventType.PointerDown or InputEventType.PointerUp && NetworkFlyoutBounds.Contains(value.X, value.Y))
        {
            if (networkSettingsShown) networkSettingsButton!.Handle(value);
            sceneDirty = true;
            return true;
        }
        if (value.Type != InputEventType.PointerDown) return false;
        if (value.Button == PointerButtons.Left && ClockBounds.Contains(value.X, value.Y))
        {
            CloseMenu();
            CloseNetworkFlyout();
            CloseContext();
            notices.ToggleHistory();
            sceneDirty = true;
            return true;
        }
        if (getNetwork != null && value.Button == PointerButtons.Left && TrayBounds.Contains(value.X, value.Y))
        {
            CloseMenu();
            bool wasNetwork = networkFlyoutOpen;
            CloseNetworkFlyout();
            if (!wasNetwork) OpenNetworkFlyout();
            sceneDirty = true;
            return true;
        }
        CloseNetworkFlyout();
        if (notices.CloseHistory()) sceneDirty = true;
        return false;
    }

    private void OpenNetworkFlyout()
    {
        networkSettingsShown = NetworkSettingsAvailable();
        if (networkSettingsShown)
        {
            networkSettingsButton ??= new(NetworkSettingsLabel, OpenNetworkSettings);
            networkSettingsButton.Handle(new(InputEventType.Reset));
            var b = NetworkFlyoutBounds;
            networkSettingsButton.Bounds = new(b.X + 16, b.Y + NetworkFlyoutTextHeight - 8, b.Width - 32, NetworkFlyoutButtonHeight);
        }
        networkFlyoutOpen = true;
    }

    private void RenderNetworkFlyout(PixelSurface surface)
    {
        var b = NetworkFlyoutBounds;
        UiPainter.RoundFrame(surface, b.X, b.Y, b.Width, b.Height, 12, 1, UiPainter.Border, UiPainter.Background);
        int line = NetworkFlyoutLine, inner = b.Width - 32;
        painter.Text(surface, "Netzwerk", b.X + 16, b.Y + 16, inner, UiPainter.Foreground);
        painter.Text(surface, networkStatus.Text, b.X + 16, b.Y + 16 + line, inner, UiPainter.Secondary);
        if (networkAddress != null) painter.Text(surface, networkAddress, b.X + 16, b.Y + 16 + 2 * line, inner, UiPainter.Foreground);
        if (networkSettingsShown) networkSettingsButton!.Draw(surface, painter, 0, 0, true);
    }

    /// <summary>Wechsel des Netzwerkzustands, vor dem Uebernehmen von current; Meldung ab D7.</summary>
    private void NetworkChanged(NetworkStatus previous, NetworkStatus current)
    {
        bool wasConnected = previous.Link && previous.Address != null, connected = current.Link && current.Address != null;
        bool first = !networkRead;
        networkRead = true;
        if (first || wasConnected == connected) return;
        if (connected) Notify("Netzwerk: Verbunden, IPv4 " + current.Address);
        else Notify("Netzwerk: Keine Verbindung", error: true);
    }

    private bool networkRead;

    /// <summary>Reset (auch F4/Esc ueber Suspend): Win-Zustand, Tooltip, Kontextmenue und Verlauf.</summary>
    private void ResetOverlays() { tooltip.Hide(); ResetWinKey(); CloseContext(); if (notices.CloseHistory()) sceneDirty = true; }

    /// <summary>Esc: schliesst offene Ueberlagerungen; true, wenn etwas offen war.</summary>
    private bool CloseOverlays()
    {
        bool closed = contextMenu?.Close() == true;
        if (notices.CloseHistory()) closed = true;
        if (closed) sceneDirty = true;
        return closed;
    }

    /// <summary>Sitzungswechsel: Warteschlange, Verlauf und Tooltip leeren.</summary>
    private void ClearOverlays() { tooltip.Hide(); ResetWinKey(); CloseContext(); notices.Clear(); sceneDirty = true; }

    /// <summary>Meldung, Verlauf, Tooltip und Kontextmenue ueber allem anderen ausser dem Zeiger.</summary>
    private void RenderOverlays(PixelSurface surface) { notices.Draw(surface, width, height, ClockBounds); tooltip.Draw(surface, width, height); contextMenu?.Draw(surface); }
}
