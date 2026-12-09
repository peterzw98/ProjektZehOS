using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.Apps;

internal interface IApplication
{
    void Start();
    void Handle(InputEvent value);
    void Update(long milliseconds);
    void Resize(int width, int height) { }
    void Draw(PixelSurface surface, int x, int y, int width, int height, bool active);
    bool IsCloseRequested => false;
    /// <summary>true, solange die Anwendung als aktives Fenster fortlaufend neue Bilder liefert.</summary>
    bool NeedsAnimation => false;
    /// <summary>true, solange die Anwendung den Zeiger eingefangen hat; dann erhaelt sie alle Zeigerereignisse.</summary>
    bool CapturesPointer => false;
    /// <summary>true, solange die Anwendung Esc selbst braucht (etwa zum Abbruch eines Programms); dann verlaesst Esc den Desktop nicht.</summary>
    bool CapturesEscape => false;
    /// <summary>true, solange das Schliessen Arbeit des Benutzers verwerfen wuerde. Reine Abfrage ohne Nebenwirkung,
    /// anders als RequestClose, das bei nativen Programmen das Schliessen schon meldet. Bedienbarkeit G0; TextEditorApp liefert es ab G1.</summary>
    bool HasUnsavedWork => false;
    bool RequestClose() => true;
    void Close();
}
