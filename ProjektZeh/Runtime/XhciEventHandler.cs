namespace ProjektZeh.Runtime;

internal static class XhciEventHandler
{
    internal const uint Busy = 1u << 3; // ERDP.EHB: der Controller setzt es mit jedem Interrupt, eine geschriebene 1 loescht es
    private const uint PointerMask = ~0xFu; // Bits 0 bis 3 der ERDP sind DESI und EHB

    // Ein Interrupt ohne neue Ereignisse: der Lesezeiger steht noch, EHB auch. Wandert der Zeiger, hat der Treiber EHB schon
    // geloescht; ein dann gesetztes EHB gehoert zum naechsten, noch anstehenden Interrupt.
    internal static bool IsLeftBusy(uint before, uint after) =>
        (after & Busy) != 0 && (before & PointerMask) == (after & PointerMask);
}
