using System.Threading;
using ProjektZeh.Shared;

namespace ProjektZeh.Network;

internal interface INetworkService
{
    NetworkStatus Status { get; }
    ResultObject<string> Execute(string operation, string[] arguments, CancellationToken cancellation);
    /// <summary>Angaben des ersten Adapters fuer die Seite „Netzwerk“; null ohne Adapter oder ohne Angaben (Test-Fakes).</summary>
    NetworkDetails? Details => null;
}

/// <summary>Unveraenderlicher Schnappschuss des ersten Adapters; Address bis Gateway null, solange keine IPv4 konfiguriert ist.</summary>
internal sealed record NetworkDetails(string Adapter, string Mac, string? Address, string? Mask, string? Gateway, string[] Dns);
