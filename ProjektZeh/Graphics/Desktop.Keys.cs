using ProjektZeh.Input;

namespace ProjektZeh.Graphics;

// Bedienbarkeit D2: Win-Kuerzel.
internal sealed partial class Desktop
{
    // Scancodes aus Cosmos DEStandardLayout.
    private const byte KeyE = 18, KeyD = 32, KeyI = 23;

    private bool winDown;
    // Waehrend Win gedrueckt kam eine andere Taste; Loslassen oeffnet dann kein Menue.
    private bool winUsed;
    // Kuerzeltaste, deren KeyUp noch verbraucht wird (auch nach dem Loslassen von Win); 0 = keine.
    private byte winConsumedKey;
    // Text-Ereignisse der Kuerzeltaste bis zum naechsten KeyDown verwerfen.
    private bool winSwallowText;

    /// <summary>true, wenn der Desktop die Taste als Win-Kuerzel verbraucht hat; dann bekommt kein Fenster sie.</summary>
    private bool HandleWinKey(InputEvent value)
    {
        // DE2: im Vollbild geht alles an das Fenster; ein dort gehaltenes Win darf danach kein Kuerzel ausloesen.
        // Gesperrt erreicht HandleInput diese Stelle nicht; den Sitzungswechsel setzt ClearOverlays zurueck.
        if (Windows.FullscreenWindow != null) { ResetWinKey(); return false; }
        // Auch Win+unbekannte Taste tippt kein Zeichen (das KeyDown laeuft nach DE3 weiter).
        if (value.Type == InputEventType.Text) return winSwallowText || winDown;
        if (value.Type is not (InputEventType.KeyDown or InputEventType.KeyUp)) return false;
        bool down = value.Type == InputEventType.KeyDown;
        if (down) winSwallowText = false;
        if (value.KeyCode is (byte)PhysicalKey.LeftWin or (byte)PhysicalKey.RightWin)
        {
            if (down)
            {
                if (!winDown) winUsed = false;
                winDown = true;
                return true;
            }
            bool alone = winDown && !winUsed;
            winDown = winUsed = false;
            if (alone) ToggleMenu();
            return true;
        }
        if (winConsumedKey != 0 && value.KeyCode == winConsumedKey)
        {
            // Wiederholung haelt das Kuerzel fest, ohne es erneut auszuloesen (Win+D wuerde sonst hin und her schalten).
            if (!down) { winConsumedKey = 0; return true; }
            if (value.IsRepeat) { winSwallowText = true; return true; }
            // Neuer Druck: das KeyUp gehoert wieder dem, der dieses KeyDown bekommt.
            winConsumedKey = 0;
        }
        if (!winDown) return false;
        // DE3: Modifier und unbekannte Tasten zaehlen nur als andere Taste und laufen weiter.
        winUsed = true;
        if (!down || !RunWinShortcut(value.KeyCode)) return false;
        winConsumedKey = value.KeyCode;
        winSwallowText = true;
        return true;
    }

    private bool RunWinShortcut(byte key)
    {
        Window? active = Windows.ActiveWindow is { IsMinimized: false } shown ? shown : null;
        switch (key)
        {
            case KeyE: CloseMenu(); OpenFiles(); return true;
            case KeyI: CloseMenu(); OpenSettings(); return true;
            case KeyD: CloseMenu(); Windows.ToggleShowDesktop(); return true;
            case (byte)PhysicalKey.Left or (byte)PhysicalKey.Right:
                if (active != null) Windows.SnapWindow(active, key == (byte)PhysicalKey.Left ? SnapZone.Left : SnapZone.Right);
                return true;
            case (byte)PhysicalKey.Up:
                if (active is { IsMaximized: false }) Windows.ToggleMaximize(active);
                return true;
            case (byte)PhysicalKey.Down:
                if (active == null) return true;
                if (active.Snap != SnapZone.None) Windows.SnapWindow(active, SnapZone.None);
                else if (active.IsMaximized) Windows.ToggleMaximize(active);
                else Windows.Minimize(active);
                return true;
            default:
                return false;
        }
    }

    // Reset (auch F4/Esc ueber Suspend): ein Loslassen danach oeffnet kein Menue.
    private void ResetWinKey()
    {
        winDown = winUsed = winSwallowText = false;
        winConsumedKey = 0;
    }
}
