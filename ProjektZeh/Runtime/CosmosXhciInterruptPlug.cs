using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.HAL.DriverKit.Interrupts;
using Cosmos.Kernel.HAL.DriverKit.Resources;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001, COSMOS0003, NAOT0007 // Versionsgebundene Korrektur am internen xHCI-Treiber (Driver Kit experimentell).
// shortcut: XhciState.DrainEvents in Cosmos 3.0.97 schreibt die ERDP nur, wenn es Ereignisse fand. Hat der vorige Interrupt das
// Ereignis schon mitgenommen, bleibt Event Handler Busy (EHB) gesetzt, und der Controller meldet nie wieder etwas (#989, belegt unter
// VMware). Entfernen, sobald Cosmos die ERDP nach jedem Interrupt schreibt.
[Plug(TargetName = "Cosmos.Kernel.Drivers.Pci.Bus.Xhci.XhciState")]
public static class CosmosXhciInterruptPlug
{
    [PlugMember]
    public static void OnInterrupt(object aThis, InterruptContext context) => CosmosXhciInterrupt.Handle(aThis, context);
}

// Getrennt, weil der Patcher den Rumpf des Plugs in den Cosmos-Treiber kopiert.
public static class CosmosXhciInterrupt
{
    private const string State = "Cosmos.Kernel.Drivers.Pci.Bus.Xhci.XhciState, Cosmos.Kernel.Drivers";

    // Laeuft im Interrupt: ohne Allokation und ohne Sperre, wie das Original.
    public static void Handle(object state, InterruptContext context)
    {
        RegisterWindow registers = Registers(state);
        ulong interrupter = RuntimeBase(state) + 0x20;
        ulong erdp = interrupter + 0x18;
        registers.Write32(OperationalBase(state) + 0x04, 1u << 3); // USBSTS.EINT
        registers.Write32(interrupter, 0b11); // IMAN: IP quittieren, IE erhalten
        InterruptCount(state)++;

        uint before = registers.Read32(erdp);
        DrainEvents(state, context);
        uint after = registers.Read32(erdp);
        if (!XhciEventHandler.IsLeftBusy(before, after)) return;
        // Wie Cosmos: unteres Wort zuerst. Kam inzwischen ein Ereignis, loest der Controller danach erneut aus.
        uint high = registers.Read32(erdp + 4);
        registers.Write32(erdp, after | XhciEventHandler.Busy);
        registers.Write32(erdp + 4, high);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_registers")]
    private static extern ref RegisterWindow Registers([UnsafeAccessorType(State)] object state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_operationalBase")]
    private static extern ref ulong OperationalBase([UnsafeAccessorType(State)] object state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_runtimeBase")]
    private static extern ref ulong RuntimeBase([UnsafeAccessorType(State)] object state);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_interruptCount")]
    private static extern ref int InterruptCount([UnsafeAccessorType(State)] object state);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DrainEvents")]
    private static extern void DrainEvents([UnsafeAccessorType(State)] object state, InterruptContext? context);
}
#pragma warning restore COSMOS0001, COSMOS0003, NAOT0007
