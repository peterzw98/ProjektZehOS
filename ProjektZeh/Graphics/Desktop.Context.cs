using System;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Bedienbarkeit D4: Rechtsklickmenues auf Leiste und freier Flaeche.
internal sealed partial class Desktop
{
    // Eigene Instanz: Das Startmenue-Popup gehoert dem Startmenue und wird von dessen Zustand mitgeschlossen.
    private UiPopupMenu? contextMenu;

    internal bool VolumeOpen => volumeOpen;
    internal bool HistoryOpen => notices.IsHistoryOpen;
    internal DesktopNotices Notices => notices;
    internal bool ContextOpen => contextMenu?.IsOpen == true;
    internal UiRect ContextBounds => contextMenu?.Bounds ?? default;

    private UiRect ContextArea => new(0, 0, width, height);

    private bool HandleContext(InputEvent value)
    {
        if (contextMenu is { IsOpen: true })
        {
            contextMenu.Handle(value);
            if (value.Type is InputEventType.KeyDown or InputEventType.PointerDown or InputEventType.PointerScroll) sceneDirty = true;
            return true;
        }
        if (value.Type != InputEventType.PointerDown || value.Button != PointerButtons.Right || menuOpen) return false;
        (string, Action)[]? items = null;
        if (value.Y >= height - BarHeight)
        {
            TaskWindows();
            for (int index = 0; index < tasks.Count && items == null; index++)
            {
                if (!TaskBounds(index).Contains(value.X, value.Y)) continue;
                Window window = tasks[index];
                items =
                [
                    window.IsMinimized ? ("Wiederherstellen", () => Windows.ToggleTask(window)) : ("Minimieren", () => Windows.Minimize(window)),
                    ("Schließen", () => Windows.RequestClose(window))
                ];
            }
            for (int index = 0; index < pinned.Length && items == null; index++)
                if (PinnedBounds(index).Contains(value.X, value.Y)) { var entry = pinned[index]; items = [("Öffnen", () => entry.Launch())]; }
            if (items == null) return false;
        }
        else if (Windows.HitTest(value.X, value.Y) != null) return false;
        else
        {
            int icon = desktopIcons.IndexAt(value.X, value.Y);
            if (icon >= 0 && icon < shortcuts.Count)
            {
                var entry = shortcuts[icon];
                items = [("Öffnen", () => entry.Launch()), ("Vom Desktop entfernen", () => ToggleShortcut(entry.Name))];
            }
            else
                items =
                [
                    ("Hintergrund ändern", () => OpenSettings("personalisierung")),
                    ("Einstellungen", () => OpenSettings()),
                    ("Terminal öffnen", () => OpenTerminal())
                ];
        }
        CloseNetworkFlyout();
        contextMenu ??= new(painter);
        contextMenu.Open(items, value.X, value.Y, ContextArea);
        sceneDirty = true;
        return true;
    }

    private void CloseContext()
    {
        if (contextMenu?.Close() == true) sceneDirty = true;
    }
}
