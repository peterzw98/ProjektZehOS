using System;
using System.Threading;
using ProjektZeh.Shared;

namespace ProjektZeh.Packages;

/// <summary>Ein installiertes Paket; Native = v2, false = altes Wasm-Paket (startet nicht mehr).</summary>
internal sealed record InstalledItem(string Id, string Version, bool Native);

/// <summary>
/// Typisierter Kern der pkg-Befehle fuer Shell und das Programm „Apps“ (Bedienbarkeit S6/S7).
/// Huelle aus S0: Der Kernel verdrahtet sie schon, alle Methoden melden „noch nicht umgesetzt“.
/// </summary>
internal sealed class PackageOperations(PackageStore store, PackageService2 native, Func<ResultObject<IPackageSource>> openSource, bool linuxRun)
{
    internal PackageStore Store => store;
    internal PackageService2 Native => native;
    internal Func<ResultObject<IPackageSource>> OpenSource => openSource;
    internal bool LinuxRun => linuxRun;

    // Huellen ohne Instanzzugriff bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; S6 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
    /// <summary>Beide Bestaende (v2 und alte Wasm-Pakete).</summary>
    public ResultObject<InstalledItem[]> Installed() => NotYet<InstalledItem[]>();

    /// <summary>Wie pkg remove &lt;id&gt;; liefert den Meldungstext der Shell.</summary>
    public ResultObject<string> Remove(string id, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(id);
        return NotYet<string>();
    }
#pragma warning restore CA1822

    private static ResultObject<T> NotYet<T>() => ResultObjectFactory.CreateFailure<T>(ResultCode.Failure, "Paketverwaltung im Fenster ist noch nicht umgesetzt.");
}
