#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

// L0: Teil von CosmosLinuxRun (Netzanbindung eines Laufs). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>
    /// N5-A: Netz eines Paketlaufs. TCP nach außen nur mit capability=net (sonst -EACCES), DNS über den Dienst unter 127.0.0.53 und
    /// <c>/etc/resolv.conf</c> im Arbeitsspeicher der Wurzel. Läufe von der Datenplatte haben kein Manifest und bleiben bei Loopback (V27).
    /// </summary>
    private static void AttachNetwork(Running run, LinuxUserProcess process)
    {
        if (run.Lease == null)
        {
            return;
        }

        bool allowed = PackageOf(run.ExePath, run.Lease)?.AllowsNetwork == true;
        var connector = new ProjektZeh.Network.CosmosAppNetworkConnector(LinuxInetNet.NewQuota());
        process.UnixNames.Net = new LinuxInetNet(connector, allowed, new LinuxDnsService(ResolveForLinux, allowed));

        // Liefert das Paket selbst /etc/resolv.conf, gilt dessen Datei (schreibgeschützt); dann nur eine Warnung.
        ILinuxFile? file = null;
        long r = process.FileSystem.Mkdir("/etc", 0x1ED);
        if (r >= 0 || r == -LinuxErrno.EEXIST)
        {
            r = process.FileSystem.Open("/etc/resolv.conf", LinuxFileSystem.OWrOnly | LinuxFileSystem.OCreat | LinuxFileSystem.OTrunc, 0x1A4, out file);
        }

        if (r >= 0 && file != null)
        {
            r = file.Write(Encoding.ASCII.GetBytes("nameserver 127.0.0.53\n"));
            file.Close();
        }

        if (r < 0)
        {
            run.Terminal.Write(Encoding.UTF8.GetBytes("run: Warnung: /etc/resolv.conf nicht angelegt (errno " + (-r) + ")\n"));
        }
    }

    /// <summary>
    /// N5-A: Name zu IPv4 (Rechnerreihenfolge) für den DNS-Dienst, im Worker des Dienstes. Wie der Connector unter CosmosNetworkService.Gate, das
    /// Kernel-DNS hält dort seinen Client; die Frist setzt Resolve selbst.
    /// </summary>
    private static uint ResolveForLinux(string name)
    {
        while (!Monitor.TryEnter(ProjektZeh.Network.CosmosNetworkService.Gate, 50))
        {
        }

        string text;
        try
        {
            ProjektZeh.Network.CosmosNetworkService.EnsureAddress();
            text = ProjektZeh.Network.CosmosNetworkService.Resolve(name, CancellationToken.None).ToString()!;
        }
        finally
        {
            Monitor.Exit(ProjektZeh.Network.CosmosNetworkService.Gate);
        }

        byte[] b = ProjektZeh.Network.Ipv4Configuration.ParseAddress(text);
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }
}
#endif
