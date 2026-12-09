using ProjektZeh.Input;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

// Bedienbarkeit D2: Win-Kuerzel. Huelle aus D0.
internal sealed partial class Desktop
{
    /// <summary>true, wenn der Desktop die Taste als Win-Kuerzel verbraucht hat; dann bekommt kein Fenster sie.</summary>
    private bool HandleWinKey(InputEvent value) => false;
}
