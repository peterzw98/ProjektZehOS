using System;
using System.IO;
using System.Threading;
using ProjektZeh.Network;
using ProjektZeh.Shared;
using ProjektZeh.Update;

namespace ProjektZeh.Packages;

/// <summary>
/// HTTPS-Repository mit vorhandener TLS-Pruefung. Jede Datei ist ein eigener GET ohne Umleitungen; Inhalte prueft
/// erst PackageStore ueber Signatur und SHA-256.
/// </summary>
internal sealed class CosmosHttpsPackageSource(string baseUrl) : IPackageSource
{
    private const int BufferBytes = 64 * 1024;

    public ResultObject<byte[]> Read(string path, int maximumBytes, CancellationToken cancellation)
    {
        try
        {
            return ResultObjectFactory.CreateSuccess(NetworkRetry.Run(() => CosmosNetworkService.Download(baseUrl + path, Roots(),
                stream => HttpUpdateResponse.Read(stream, maximumBytes), cancellation), cancellation));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nicht vorhanden (HTTP 404) ist NotFound, damit pkg update einen fehlenden catalog2 nicht als Fehler meldet.
            return ResultObjectFactory.CreateFailure<byte[]>(exception is FileNotFoundException ? ResultCode.NotFound : ResultCode.Failure,
                path + ": " + exception.Message);
        }
    }

    public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation, long offset = 0)
    {
        if (offset != 0 && (offset < 0 || offset >= size)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, path + ": Ungueltiger Versatz.");
        try
        {
            bool wrote = false;
            NetworkRetry.Run(() => CosmosNetworkService.Download(baseUrl + path, Roots(), stream => NetworkRetry.NoRetryAfterWrite(() =>
            {
                // Nach dem ersten geschriebenen Byte nicht wiederholen: das Ziel (HashingStream) laesst sich nicht zuruecksetzen.
                if (offset == 0)
                {
                    if (HttpUpdateResponse.ReadLength(stream, size) != size) throw new InvalidDataException("Groesse passt nicht zum Manifest.");
                }
                else HttpUpdateResponse.ReadRangeHeader(stream, offset, size);
                byte[] buffer = new byte[BufferBytes];
                for (long left = size - offset; left > 0;)
                {
                    int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (read <= 0) throw new EndOfStreamException("Download unvollstaendig.");
                    wrote = true;
                    target.Write(buffer, 0, read);
                    left -= read;
                }
                return true;
            }, () => wrote), cancellation, offset), cancellation);
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ResultErr.CreateFailure(ResultCode.Failure, path + ": " + exception.Message);
        }
    }

    private static byte[]? roots;

    // Dasselbe Array je Start, damit TlsTransport die geparsten Anker wiederverwendet.
    private static byte[] Roots() => roots ??= LoadRoots();

    // Eine Test-CA gelangt nur ueber -p:ZehOSPackageTestCaPath in einen Build und ergaenzt die normalen Wurzeln.
    private static byte[] LoadRoots()
    {
        byte[] roots = TlsRoots.Load();
        using (Stream? probe = typeof(TlsRoots).Assembly.GetManifestResourceStream("ZehOS.PackageTestCa"))
            if (probe == null) return roots;
        byte[] test = TlsRoots.Read("ZehOS.PackageTestCa");
        byte[] combined = new byte[roots.Length + 1 + test.Length];
        roots.CopyTo(combined, 0);
        combined[roots.Length] = (byte)'\n';
        test.CopyTo(combined, roots.Length + 1);
        return combined;
    }
}
