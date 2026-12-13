using System;
using System.IO;
using System.Threading;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Packages;

/// <summary>
/// Herkunft eines Pakets: lokales Verzeichnis oder HTTPS-Repository. Pfade sind relativ und bereits geprueft
/// (Kennung/Version/Manifestpfad); die Quelle prueft keine Inhalte, das uebernimmt PackageStore.
/// </summary>
internal interface IPackageSource
{
    /// <summary>Liest eine kleine Datei vollstaendig; groessere als <paramref name="maximumBytes"/> sind ein Fehler.</summary>
    ResultObject<byte[]> Read(string path, int maximumBytes, CancellationToken cancellation);

    /// <summary>
    /// Kopiert die Bytes [offset, size) der Datei nach <paramref name="target"/>, ohne sie im Speicher zu sammeln. size ist immer
    /// die ganze Dateilaenge laut Manifest; offset ist die Zahl der Bytes, die das Ziel schon hat (0 = ganze Datei).
    /// </summary>
    ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation, long offset = 0);
}

internal sealed class DirectoryPackageSource(string directory) : IPackageSource
{
    private const int BufferBytes = 64 * 1024;

    public ResultObject<byte[]> Read(string path, int maximumBytes, CancellationToken cancellation)
    {
        try
        {
            // Nur kleine Dateien (Manifest, Signatur, Katalog); sie werden in einem gesperrten Abschnitt gelesen.
            return StorageLock.Run(() => ReadStorageLocked(path, maximumBytes));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ResultObjectFactory.CreateFromException<byte[]>(exception);
        }
    }

    private ResultObject<byte[]> ReadStorageLocked(string path, int maximumBytes)
    {
        // Wie HTTP 404 (CosmosHttpsPackageSource): pkg update --from liest catalog und catalog2, je was da ist. Vorab geprueft,
        // weil der Kernel fuer eine fehlende Datei nicht verlaesslich FileNotFoundException wirft.
        if (!File.Exists(Path.Combine(directory, path))) return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.NotFound, path + ": nicht vorhanden.");
        using var stream = new FileStream(Path.Combine(directory, path), FileMode.Open, FileAccess.Read);
        if (stream.Length > maximumBytes) return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, path + " ist zu gross.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return ResultObjectFactory.CreateSuccess(bytes);
    }

    public ResultErr Copy(string path, long size, Stream target, CancellationToken cancellation, long offset = 0)
    {
        if (offset != 0 && (offset < 0 || offset >= size)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, path + ": Ungueltiger Versatz.");
        try
        {
            // Paketdateien koennen gross sein: Oeffnen, jeder Leseblock und Schliessen sperren einzeln (siehe CopyExactly).
            var stream = StorageLock.Run(() => new FileStream(Path.Combine(directory, path), FileMode.Open, FileAccess.Read));
            try
            {
                return StorageLock.Run(() => { stream.Seek(offset, SeekOrigin.Begin); return stream.Length; }) == size
                    ? CopyExactly(stream, path, size - offset, target, cancellation)
                    : ResultErr.CreateFailure(ResultCode.InvalidArgument, path + ": Groesse passt nicht zum Manifest.");
            }
            finally { StorageLock.Run(() => stream.Dispose()); }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ResultErr.CreateFailure(ResultCode.Failure, path + ": " + exception.Message);
        }
    }

    private static ResultErr CopyExactly(FileStream stream, string path, long size, Stream target, CancellationToken cancellation)
    {
        byte[] buffer = new byte[BufferBytes];
        for (long left = size; left > 0;)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, left);
            int read = StorageLock.Run(() => stream.Read(buffer, 0, count));
            if (read <= 0) throw new EndOfStreamException(path + " ist unvollstaendig.");
            // Das Ziel sperrt selbst (Paketdatei ueber HashingStream); hier nicht unter der Sperre schreiben.
            target.Write(buffer, 0, read);
            left -= read;
        }
        return ResultErr.CreateSuccess();
    }
}
