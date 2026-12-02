using System;

namespace ProjektZeh.Network;

// Numerische Werte nach WASI Preview 1, damit Gastschnittstellen einheitliche Fehler melden. Wasm reicht sie unveraendert
// an die App weiter; ein nativer Lauf uebersetzt sie in errno (N5-A).
internal static class AppNetworkError
{
    public const int Success = 0;
    public const int Access = 2;
    public const int Again = 6;
    public const int BadHandle = 8;
    public const int ConnectionRefused = 14;
    public const int ConnectionReset = 15;
    public const int HostUnreachable = 23;
    public const int Invalid = 28;
    public const int Io = 29;
    public const int TooManyFiles = 33;
    public const int NameNotFound = 44;
    public const int NoSystem = 52;
    public const int NotSupported = 58;
    public const int NotPermitted = 63;
    public const int Protocol = 65;
    public const int TimedOut = 73;
}

/// <summary>Das Kontingent des Aufrufers (<see cref="AppNetworkQuota"/>) ist ausgeschoepft.</summary>
internal sealed class AppNetworkCapacityException : Exception;

/// <summary>TLS ist im Gast nicht nutzbar: Uhr, Hardwarezufall oder Wurzelbundle fehlen.</summary>
internal sealed class AppNetworkUnavailableException(Exception inner) : Exception("TLS-Voraussetzung fehlt.", inner);

internal interface IAppNetworkConnection
{
    int Status();
    int Send(ReadOnlySpan<byte> data, out int written);
    int Receive(Span<byte> data, out int read);
    void Close();
}

internal interface IAppNetworkConnector
{
    IAppNetworkConnection Open(string host, int port, bool tls);
}

/// <summary>
/// Grenzen einer Art von App-Verbindungen. Der Connector zaehlt offene Verbindungen je Kontingent, damit Wasm (4) und
/// spaeter native Laeufe eigene Grenzen haben, obwohl alle denselben Netzworker teilen. Die Werte legt die Laufzeit fest.
/// </summary>
internal sealed class AppNetworkQuota(int maximumConnections, int maximumBufferedBytes)
{
    /// <summary>Hoechstzahl gleichzeitig offener Verbindungen dieses Kontingents, ueber alle Sitzungen.</summary>
    public int MaximumConnections { get; } = maximumConnections;
    /// <summary>Hoechstens so viele Bytes puffert eine Verbindung je Richtung.</summary>
    public int MaximumBufferedBytes { get; } = maximumBufferedBytes;
}
