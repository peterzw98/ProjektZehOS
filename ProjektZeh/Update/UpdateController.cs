using System;
using System.IO;
using System.Threading;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Update;

/// <summary>Haelt einen geprueften Stand an derselben Quelle fest; ein Quellenwechsel verwirft ihn.</summary>
/// <param name="configPath">Root-Profil: /etc/zehos/update.conf; ohne Angabe wie bisher root/.zehos-update.conf.</param>
/// <param name="offlineExcluded">Systembereiche unter root, aus denen kein Offline-Kernel gelesen wird (Spec 7b §1).</param>
internal sealed class UpdateController(UpdateVersion currentVersion, Func<UpdateEndpoint, IUpdateSource> createSource,
    IUpdateTarget target, string root = "/data", Func<string, int?>? directoryEntryLimit = null,
    Func<IDisposable?>? tryBeginWrite = null, string? configPath = null, string[]? offlineExcluded = null)
{
    private readonly FileService files = new(root, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
    private UpdateService? service;
    private string? activeSource;
    private bool restartRequired;
    // Shell (Hauptschleife) und Einstellungsseite (Worker) teilen den Controller; service und activeSource aendert nur, wer busy haelt.
    private int busy;
    private string ConfigPath => configPath ?? System.IO.Path.Combine(root, ".zehos-update.conf");
    public string CurrentVersion => currentVersion.ToString();
    /// <summary>true, solange Check, Install, InstallOffline oder SetSource laeuft; ein zweiter Aufruf wird abgelehnt (Bedienbarkeit S8).</summary>
    public bool IsBusy => Volatile.Read(ref busy) != 0;
    internal static ResultErr Busy => ResultErr.CreateFailure(ResultCode.Failure, "Update laeuft bereits.");

    private bool TryBegin() => Interlocked.CompareExchange(ref busy, 1, 0) == 0;
    private void End() => Volatile.Write(ref busy, 0);

    public ResultObject<string> GetSource()
    {
        var endpoint = GetEndpoint();
        return endpoint.IsOK() ? ResultObjectFactory.CreateSuccess(endpoint.Value!.ToString()) : ResultObjectFactory.CreateFailure<string>(endpoint.Status);
    }

    private ResultObject<UpdateEndpoint> GetEndpoint()
    {
        var config = files.ReadText(ConfigPath, true);
        if (!config.IsOK()) return ResultObjectFactory.CreateFailure<UpdateEndpoint>(config.Status);
        string text = config.Value == null ? UpdateEndpoint.DefaultSource : config.Value.TrimEnd('\r', '\n');
        return UpdateEndpoint.TryParse(text, out var endpoint)
            ? ResultObjectFactory.CreateSuccess(endpoint)
            : ResultObjectFactory.CreateFailure<UpdateEndpoint>(ResultCode.InvalidArgument, "Ungueltige Updatequelle in " + ConfigPath);
    }

    public ResultErr SetSource(string text)
    {
        if (!TryBegin()) return Busy;
        try { return SetSourceCore(text); }
        finally { End(); }
    }

    private ResultErr SetSourceCore(string text)
    {
        if (!UpdateEndpoint.TryParse(text, out var endpoint))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Updatequelle muss host[:port] sein (Port 1–65535).");
        var saved = files.WriteText(ConfigPath, endpoint + "\n");
        if (saved.IsOK()) { service = null; activeSource = null; }
        return saved;
    }

    public ResultObject<UpdateManifest> Check()
    {
        if (!TryBegin()) return ResultObjectFactory.CreateFailure<UpdateManifest>(Busy);
        try { return CheckCore(); }
        finally { End(); }
    }

    private ResultObject<UpdateManifest> CheckCore()
    {
        if (restartRequired) return ResultObjectFactory.CreateFailure<UpdateManifest>(ResultCode.Failure, "Die Kernelersetzung wurde bereits versucht. Zuerst neu starten.");
        var ready = Prepare();
        return ready.IsOK() ? service!.Check() : ResultObjectFactory.CreateFailure<UpdateManifest>(ready);
    }

    public ResultErr Install(byte[]? kernel = null)
    {
        if (!TryBegin()) return Busy;
        try { return InstallCore(kernel); }
        finally { End(); }
    }

    private ResultErr InstallCore(byte[]? kernel)
    {
        if (restartRequired) return ResultErr.CreateFailure(ResultCode.Failure, "Die Kernelersetzung wurde bereits versucht. Zuerst neu starten.");
        var ready = Prepare();
        if (!ready.IsOK()) return ready;
        var result = service!.Install(kernel);
        // Nach Beginn des Dateiaustauschs kann auch ein Bereinigungsfehler einen bereits ersetzten Kernel melden.
        if (service.RequiresRestart) restartRequired = true;
        return result;
    }

    public ResultErr InstallOffline(string file)
    {
        if (!TryBegin()) return Busy;
        try { return InstallOfflineCore(file); }
        finally { End(); }
    }

    private ResultErr InstallOfflineCore(string file)
    {
        if (restartRequired) return ResultErr.CreateFailure(ResultCode.Failure, "Die Kernelersetzung wurde bereits versucht. Zuerst neu starten.");
        try
        {
            string path = Path.GetFullPath(file, root);
            if (!IsBelow(path, root))
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Offline-Kernel muss unter " + root + " liegen.");
            foreach (string excluded in offlineExcluded ?? [])
                if (IsBelow(path, excluded))
                    return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Offline-Kernel darf nicht unter " + excluded + " liegen.");
            var source = new FileUpdateSource(Path.GetDirectoryName(path)!);
            var offline = new UpdateService(source, target, currentVersion);
            var check = offline.Check();
            if (!check.IsOK()) return check.Status;
            var kernel = source.Read(Path.GetFileName(path), (int)check.Value!.Size);
            if (!kernel.IsOK()) return kernel.Status;
            var result = offline.Install(kernel.Value!);
            if (offline.RequiresRestart) restartRequired = true;
            return result;
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultErr.CreateFromException(exception); }
    }

    // Die Wurzel "/" behaelt ihren Schraegstrich; sonst verlangte der Vergleich im Root-Profil ein Praefix "//".
    private static bool IsBelow(string path, string directory)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string prefix = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private ResultErr Prepare()
    {
        var source = GetEndpoint();
        if (!source.IsOK()) { service = null; activeSource = null; return source.Status; }
        if (service == null || !string.Equals(activeSource, source.Value!.ToString(), StringComparison.Ordinal))
        {
            service = new UpdateService(createSource(source.Value!), target, currentVersion);
            activeSource = source.Value!.ToString();
        }
        return ResultErr.CreateSuccess();
    }
}
