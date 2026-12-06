using System;
using Cosmos.Kernel.HAL.Devices.Input;
using Cosmos.Kernel.HAL.DriverKit;
using Cosmos.Kernel.HAL.DriverKit.Buses.Usb;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Input;
using KitPointerButtons = Cosmos.Kernel.HAL.Devices.Input.PointerButtons;
#pragma warning disable COSMOS0001 // IrqSpinLock (ZehOS-Patch irq-mask-scope, #473) ist als COSMOS0001 markiert; die Nutzung ist bewusst.

namespace ProjektZeh.Input;

#pragma warning disable COSMOS0003 // Das in Cosmos 3.0.94 experimentelle Driver Kit bindet die USB-Schnittstelle und verwaltet ihre Ressourcen.
[Driver(Feature = DriverFeature.Mouse)]
public sealed class CosmosUsbTabletDriver : Driver
{
    private readonly DeviceMatch[] matches =
    [
        new UsbMatch(vendorId: 0x0627, interfaceClass: 3, interfaceSubclass: 0, interfaceProtocol: 0),
        // VMware Virtual USB Mouse im Absolutmodus (mouse.vusb.useBasicMouse = "FALSE", #879); als Boot-Maus
        // (Unterklasse 1) bindet weiter Cosmos' UsbMouseDriver. Die Hersteller-ID 0e0f gibt es nur unter VMware.
        new UsbMatch(vendorId: VmwareVendorId, productId: 0x0003, interfaceClass: 3, interfaceSubclass: 0)
    ];

    private const ushort VmwareVendorId = 0x0e0f;

    public override string Name => "UsbTablet";
    public override ReadOnlySpan<DeviceMatch> Matches => matches;

    public override ProbeResult Probe(DeviceBinding binding)
    {
        if (!KernelFeatures.Mouse) return ProbeResult.Declined("mouse support is compiled out");
        var usb = binding.Node.Access<UsbAccess>();
        bool vmware = binding.Node.Identity is UsbIdentity { VendorId: VmwareVendorId };
        // Die VMware-Maus meldet auf Schnittstelle 0 absolut, auf 1 relativ (Report-Deskriptoren im Gast gelesen).
        // War Schnittstelle 1 offen, kamen unter Workstation nach dem ersten VNC-Klick gar keine Berichte mehr; deshalb
        // nur die absolute binden. Tasten meldet sie nur mit mouse.vusb.alwaysSendButtonsThroughRel = "FALSE"
        // (docs/COSMOS_SUPPORT.md).
        if (vmware && usb.InterfaceNumber != 0) return ProbeResult.Declined("relative interface");
        var endpoint = usb.FindEndpoint(UsbEndpointType.Interrupt, true);
        if (endpoint is null) return ProbeResult.Declined("no interrupt IN endpoint");

        // Das Tablet liefert seinen absoluten Bericht nur im voreingestellten Report-Protokoll.
        var state = new TabletState(vmware);
        binding.DriverState = state;
        state.Sink = binding.PublishPointer(state);
        if (!usb.OpenInterruptPipe(binding, endpoint, state.OnReport, out _))
            return ProbeResult.Failed("could not open the report pipe");
        binding.Log("ready");
        return ProbeResult.Bound;
    }

    private sealed class TabletState(bool vmware) : IPointer
    {
        public string Name => vmware ? "vmware-usb-mouse" : "qemu-usb-tablet";
        internal PointerSink? Sink { get; set; }

        // Der Handler kann im Interrupt laufen und darf daher nicht allokieren.
        internal void OnReport(ReadOnlySpan<byte> report)
        {
            int x, y, wheel;
            byte buttons;
            bool decoded = vmware
                ? UsbTabletReport.TryDecodeVmware(report, MouseManager.ScreenWidth, MouseManager.ScreenHeight,
                    out x, out y, out buttons, out wheel)
                : UsbTabletReport.TryDecode(report, MouseManager.ScreenWidth, MouseManager.ScreenHeight,
                    out x, out y, out buttons, out wheel);
            if (!decoded) return;

            // Ein PS/2-Interrupt oder eine zweite CPU darf die Paketfolge waehrend des Tabletberichts nicht unterbrechen.
            using (CosmosMousePlug.PointerLock.Acquire())
            {
                CosmosMousePlug.ApplyPending();
                CosmosMousePlug.RecordTabletMotion(x - MouseManager.X, y - MouseManager.Y);
                // HandleAbsolute in Cosmos 3.0.94 übernimmt nur die Tasten, nicht die Position.
                MouseManager.SetPosition(x, y);
                Sink?.ReportAbsolute(x, y, (KitPointerButtons)buttons);
                // Nicht ueber Sink.ReportRelative: das endet in CosmosMousePlug.HandleRelative und naehme PointerLock
                // ein zweites Mal (Selbstblockade). Dasselbe Paket direkt unter der gehaltenen Sperre einreihen; anders als
                // der Sink-Weg auch bei zurueckgezogenem Geraet, wie SetPosition und RecordTabletMotion oben.
                if (wheel != 0) CosmosMousePlug.AddLocked(0, 0, (KitPointerButtons)buttons, wheel);
            }
        }
    }
}
#pragma warning restore COSMOS0003
#pragma warning restore COSMOS0001
