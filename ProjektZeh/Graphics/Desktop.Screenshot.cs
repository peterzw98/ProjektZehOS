using ProjektZeh.Input;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

// Bedienbarkeit D8: Bildschirmfoto mit Strg+Alt+P. Huelle aus D0.
internal sealed partial class Desktop
{
    /// <summary>Wird nur bei gedruecktem Strg und Alt mit KeyDown gerufen; true, wenn die Taste das Foto ausgeloest hat.</summary>
    private bool HandleScreenshotKey(InputEvent value) => false;

    /// <summary>Nach dem Kopieren des frisch gezeichneten Bilds nach scene; speichert ein angefordertes Foto.</summary>
    private void FinishScreenshot() { }
}
