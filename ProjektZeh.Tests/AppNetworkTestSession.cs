using System;
using System.Collections.Generic;
using ProjektZeh.Network;

namespace ProjektZeh.Tests;

/// <summary>
/// Testhelfer: die Handle-Sitzung der frueheren Wasm-Netzschnittstelle (Runtime/Wasm/WasmNetwork.cs, mit Wasm in N5-K Stufe 2 entfernt).
/// Die Tests des Connectors, den native Laeufe weiter nutzen (LinuxInetRemote), laufen weiter ueber sie.
/// </summary>
internal sealed class AppNetworkTestSession(IAppNetworkConnector connector, bool allowed)
{
    internal const int MaximumConnections = 4;
    internal const int MaximumTransferBytes = 64 * 1024;
    // Grenze 4 gilt fuer alle Sitzungen zusammen.
    internal static readonly AppNetworkQuota Quota = new(MaximumConnections, MaximumTransferBytes);
    internal const int FlagTls = 1;
    private readonly Dictionary<int, IAppNetworkConnection> connections = [];
    private int nextHandle;
    private bool closed;

    public int Open(string host, int port, int flags, out int handle)
    {
        handle = 0;
        if (closed || !allowed) return AppNetworkError.Access;
        if ((flags & ~FlagTls) != 0) return AppNetworkError.NotSupported;
        if (port is < 1 or > 65535 || host == null) return AppNetworkError.Invalid;
        try { NetworkTarget.ValidateHost(host); }
        catch (ArgumentException) { return AppNetworkError.Invalid; }
        if (connections.Count >= MaximumConnections || nextHandle == int.MaxValue) return AppNetworkError.TooManyFiles;
        try
        {
            IAppNetworkConnection connection = connector.Open(host, port, (flags & FlagTls) != 0);
            handle = ++nextHandle;
            connections.Add(handle, connection);
            return AppNetworkError.Success;
        }
        catch (AppNetworkCapacityException) { return AppNetworkError.TooManyFiles; }
        catch (AppNetworkUnavailableException) { return AppNetworkError.NoSystem; }
        catch (Exception) { return AppNetworkError.Io; }
    }

    public int Status(int handle) => connections.TryGetValue(handle, out var connection) ? connection.Status() : AppNetworkError.BadHandle;

    public int Send(int handle, ReadOnlySpan<byte> data, out int written)
    {
        written = 0;
        if (!connections.TryGetValue(handle, out var connection)) return AppNetworkError.BadHandle;
        if (data.Length > MaximumTransferBytes) return AppNetworkError.Invalid;
        return connection.Send(data, out written);
    }

    public int Receive(int handle, Span<byte> data, out int read)
    {
        read = 0;
        if (!connections.TryGetValue(handle, out var connection)) return AppNetworkError.BadHandle;
        if (data.Length > MaximumTransferBytes) return AppNetworkError.Invalid;
        return connection.Receive(data, out read);
    }

    public int Close(int handle)
    {
        if (!connections.Remove(handle, out var connection)) return AppNetworkError.BadHandle;
        try { connection.Close(); }
        catch (Exception) { return AppNetworkError.Io; }
        return AppNetworkError.Success;
    }

    public int CloseAll()
    {
        int result = AppNetworkError.Success;
        closed = true;
        foreach (var connection in connections.Values)
        {
            try { connection.Close(); }
            catch (Exception) { result = AppNetworkError.Io; }
        }
        connections.Clear();
        return result;
    }
}
