using ProjektZeh.Input;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

// Bedienbarkeit D4: Rechtsklickmenues auf Leiste und freier Flaeche. Huelle aus D0.
internal sealed partial class Desktop
{
    private bool HandleContext(InputEvent value) => false;

    private void CloseContext() { }
}
