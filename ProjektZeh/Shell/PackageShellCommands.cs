using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using ProjektZeh.Packages;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;

namespace ProjektZeh.Shell;

/// <summary>
/// Paketbefehle der Shell. Aendernde Befehle sind Administratoren vorbehalten und laufen als Hintergrundauftrag je
/// Shellsitzung; das Ergebnis holt die Ereignisschleife ab, wie bei den Netzwerkbefehlen.
/// </summary>
/// <remarks>
/// N5-K Stufe 2 (#867): Wasm ist entfernt, <c>pkg</c> installiert nur noch native Pakete (Format 2, <paramref name="native"/>). Aus dem
/// Bestand v1 (<paramref name="store"/>) liest <c>pkg</c> nur noch: <c>list</c> meldet alte Wasm-Pakete als nicht mehr startbar,
/// <c>remove</c> entfernt sie. Die Paketquelle (<c>pkg source</c>) und der Paketschluessel bleiben dort, wo sie waren.
/// </remarks>
internal sealed class PackageShellCommands(PackageStore store, PackageService2 native, Func<string, IPackageSource> remote,
    Func<string, ResultObject<string>> resolvePath, BackgroundTaskService tasks, Func<bool> isAdministrator,
    Action<string>? log = null, Func<int>? getSessionGeneration = null, bool? nativeRunBuiltIn = null)
{
    private const string Usage = "pkg list|source [<https-URL>]|update [--from <Verzeichnis>]|install [--from <Verzeichnis>] <id>..."
        + "|upgrade [--from <Verzeichnis>] [<id>]|remove <id>|remove --unused|resolve <pfad>|cancel";

    // Native Pakete startet nur ein Bau mit ZEHOS_LINUX_RUN (seit #932 Standard). Testnaht: Der Hostbuild hat kein ZEHOS_LINUX_RUN
    // (wie -p:ZehOSLinuxRun=false), die Tests pruefen beide Kernelvarianten.
#if ZEHOS_LINUX_RUN
    private const bool NativeRunBuiltIn = true;
#else
    private const bool NativeRunBuiltIn = false;
#endif
    private readonly bool nativeRun = nativeRunBuiltIn ?? NativeRunBuiltIn;
    private readonly ShellJob job = new(tasks, "pkg", "Paketauftrag", log, getSessionGeneration);
    private readonly object progressGate = new();
    private PackageProgress? progress;
    private string? lastProgress;
    private int progressGeneration;
    private bool closed;

    public string? TakeResult()
    {
        string? text = job.TakeResult();
        if (text != null) lock (progressGate) progress = null;
        return text;
    }

    public string? TakeProgress()
    {
        PackageProgress? value;
        lock (progressGate)
        {
            value = progressGeneration == (getSessionGeneration?.Invoke() ?? 0) ? progress : null;
            progress = null;
        }
        if (value == null) return null;
        string text;
        if (value.TotalBytes > 0)
        {
            int percent = (int)(value.CompletedBytes * 100 / value.TotalBytes);
            string bar = new string('#', percent / 5).PadRight(20, '-');
            text = $"{value.Phase} {value.Path} [{bar}] {percent}% {value.CompletedBytes}/{value.TotalBytes} B";
        }
        else text = $":: {value.Phase} {value.Path}";
        if (text == lastProgress) return null;
        lastProgress = text;
        return text;
    }

    private void ReportProgress(PackageProgress value)
    {
        lock (progressGate) if (!closed) progress = value;
    }

    public ShellCommand[] Commands => [new("pkg", Usage,
        "Installiert und verwaltet signierte native App-Pakete (Format 2); alte Wasm-Pakete zeigt list, remove entfernt sie.", true, Execute)];

    private ResultErr Execute(string[] arguments, ITextOutput output)
    {
        string command = arguments.Length > 0 ? arguments[0] : "";
        var rest = new List<string>(arguments.Length);
        for (int index = 1; index < arguments.Length; index++) rest.Add(arguments[index]);
        switch (command)
        {
            case "list" when rest.Count == 0: return List(output);
            case "resolve" when rest.Count == 1: return Resolve(rest[0], output);
            case "cancel" when rest.Count == 0:
                return job.Cancel(output);
            case "source" when rest.Count == 0:
                var source = store.ReadSource();
                if (!source.IsOK()) return source.Status;
                output.WriteLine(source.Value!);
                return ResultErr.CreateSuccess();
        }
        if (!store.HasTrust) return ResultErr.CreateFailure(ResultCode.Failure, "Dieser Build enthaelt keinen Paketschluessel; Pakete sind deaktiviert.");
        string? from = null;
        if (command is "update" or "install" or "upgrade" && rest.Count >= 2 && rest[0] == "--from")
        {
            from = rest[1];
            rest.RemoveRange(0, 2);
        }
        bool known = command switch
        {
            "source" => rest.Count == 1,
            "remove" => rest.Count == 1,
            "install" => rest.Count >= 1,
            "update" => rest.Count == 0,
            "upgrade" => rest.Count <= 1,
            _ => false
        };
        if (!known) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: " + Usage);
        if (!isAdministrator()) return ResultErr.CreateFailure(ResultCode.Failure, "pkg " + command + " erfordert Administratorrechte.");
        foreach (string id in command is "install" or "upgrade" || command == "remove" && rest[0] != "--unused" ? rest : [])
            if (!PackageManifest.IsValidId(id)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Ungueltige Paketkennung.");
        string argument = rest.Count == 1 ? rest[0] : "";
        switch (command)
        {
            case "source":
                var written = store.WriteSource(argument);
                if (written.IsOK()) output.WriteLine("Paketquelle gesetzt.");
                return written;
            case "remove":
                return Remove(argument, output);
        }
        var opened = OpenSource(from);
        if (!opened.IsOK()) return opened.Status;
        var packageSource = opened.Value!;
        string[] ids = Distinct(rest);
        return command switch
        {
            "install" => Start(output, token => Install(packageSource, ids, token)),
            "upgrade" => Start(output, token => Upgrade(packageSource, argument, token)),
            _ => Start(output, token => LoadCatalog(packageSource, token).Report),
        };
    }

    private static string[] Distinct(List<string> ids)
    {
        var seen = new List<string>(ids.Count);
        foreach (string id in ids) if (!seen.Contains(id)) seen.Add(id);
        return [.. seen];
    }

    // Quelle des Katalogs: die gesetzte HTTPS-Quelle oder mit --from ein lokales Verzeichnis im Repo-Layout (catalog2); vertraut wird in
    // beiden Faellen nur der Signatur, nicht der Herkunft.
    private ResultObject<IPackageSource> OpenSource(string? from)
    {
        if (from != null)
        {
            var directory = resolvePath(from);
            return directory.IsOK() ? ResultObjectFactory.CreateSuccess<IPackageSource>(new DirectoryPackageSource(directory.Value!))
                : ResultObjectFactory.CreateFailure<IPackageSource>(directory.Status);
        }
        var url = store.ReadSource();
        return url.IsOK() ? ResultObjectFactory.CreateSuccess(remote(url.Value!)) : ResultObjectFactory.CreateFailure<IPackageSource>(url.Status);
    }

    // Synchrone Ausgaben gehen zusaetzlich ins Protokoll (wie Auftragsergebnisse), damit Gastproben sie seriell sehen.
    private void Emit(ITextOutput output, string line)
    {
        output.WriteLine(line);
        log?.Invoke(line);
    }

    /// <summary>Katalog v2 der Quelle; null heisst: auf der Quelle nicht vorhanden. Failed: er liess sich nicht laden.</summary>
    private readonly record struct LoadedCatalog(PackageCatalog2? Catalog, bool Failed, string Report);

    // pkg update und der Anfang von install/upgrade. Fehlt catalog2 auf der Quelle (HTTP 404, Datei fehlt), ist das kein Fehler, sondern
    // "keine Pakete"; ein catalog (v1) daneben wird nicht mehr gelesen.
    private LoadedCatalog LoadCatalog(IPackageSource source, CancellationToken token)
    {
        ReportProgress(new("Paketliste laden", "catalog2", 0, 0));
        var loaded = native.Update(source, token);
        if (loaded.IsOK()) return new(loaded.Value!, false, $"Katalog geladen (Generation {loaded.Value!.Generation}, {loaded.Value.Entries.Length} Pakete).");
        if (loaded.Status.Code == ResultCode.NotFound) return new(null, false, "Keine Pakete auf dieser Quelle.");
        return new(null, true, "Katalog nicht geladen: " + loaded.Status.Message);
    }

    // Erst alle ids pruefen (eine unbekannte bricht vor jeder Aenderung ab), dann alle in einem Wechsel.
    private string Install(IPackageSource source, string[] ids, CancellationToken token)
    {
        var loaded = LoadCatalog(source, token);
        if (loaded.Failed) return loaded.Report;
        foreach (string id in ids)
            if (loaded.Catalog?.Find(id) == null) return $"Paket {id} ist nicht im Katalog.";
        // Ohne LinuxRun startet kein natives Programm und nutzt keines eine native Bibliothek; ein Download waere nur toter Platz.
        if (!nativeRun) return "Dieser Kernel startet keine nativen Pakete (Bau ohne LinuxRun); nichts installiert.";
        return DescribeChange(native.Install(source, ids, token, ReportProgress), "installiert", [.. ids]);
    }

    // Ohne id der ganze Bestand, mit id nur dieses Paket.
    private string Upgrade(IPackageSource source, string id, CancellationToken token)
    {
        var loaded = LoadCatalog(source, token);
        if (loaded.Failed) return loaded.Report;
        if (id.Length > 0)
        {
            var installed = native.IsInstalled(id);
            if (!installed.IsOK()) return installed.Status.Message;
            if (!installed.Value) return IsWasmInstalled(id) ? WasmOnlyNote(id) : $"Paket {id} ist nicht installiert.";
        }
        if (loaded.Catalog == null) return loaded.Report;
        var change = id.Length > 0 ? native.UpgradeOne(source, id, token, ReportProgress) : native.Upgrade(source, token, ReportProgress);
        return !change.IsOK() || change.Value!.Changed ? DescribeChange(change, "aktualisiert", []) : "Alle Pakete sind aktuell.";
    }

    private bool IsWasmInstalled(string id) => store.ReadActive(id) is { } active && active.IsOK() && active.Value != null;

    private static string WasmOnlyNote(string id) => $"Paket {id} ist nur als Wasm-Paket installiert; Wasm-Pakete starten nicht mehr, pkg remove {id} entfernt es.";

    // Aus jedem Bestand, in dem die id liegt; nativ als Auftrag zuerst: Haengt ein anderes natives Paket davon ab, bleibt auch die
    // Wasm-Version liegen. Ein altes Wasm-Paket allein entfernt pkg synchron wie bisher.
    private ResultErr Remove(string id, ITextOutput output)
    {
        if (id == "--unused") return Start(output, token => DescribeChange(native.RemoveUnused(token), "entfernt", []));
        var installed2 = native.IsInstalled(id);
        if (!installed2.IsOK())
        {
            // Bestand nativ nicht lesbar: nicht still nur v1 entfernen. Ohne Wasm-Version gilt der Fehler, sonst wird er vorher gemeldet.
            if (!IsWasmInstalled(id)) return installed2.Status;
            output.WriteLine(installed2.Status.Message + " Nur die Wasm-Version wird entfernt.");
        }
        if (!installed2.IsOK() || !installed2.Value)
        {
            var removed = store.Remove(id);
            if (removed.IsOK()) output.WriteLine($"Paket {id} entfernt.");
            return removed;
        }
        return Start(output, token =>
        {
            var change = native.Remove(id, token);
            string line = DescribeChange(change, "entfernt", []);
            if (!change.IsOK()) return line;
            var installed1 = store.ReadActive(id);
            if (!installed1.IsOK()) return line + "\n" + installed1.Status.Message;
            if (installed1.Value == null) return line;
            var removed = store.Remove(id);
            return line + "\n" + (removed.IsOK() ? $"Paket {id} entfernt (Wasm)." : removed.Message);
        });
    }

    private static void Append(StringBuilder report, string line) => report.Append(report.Length == 0 ? "" : "\n").Append(line);

    // Ohne Praefix v2 (Entwurf 3.2): "doom 1.10-r3 installiert (nativ, mit musl 1.2.5)." Angeforderte ids vorn, Abhaengigkeiten hinten.
    private static string DescribeChange(ResultObject<PackageChange2> change, string verb, List<string> requested)
    {
        if (!change.IsOK()) return change.Status.Message;
        if (!change.Value!.Changed) return "Nichts zu tun (nativ).";
        var main = new List<string>();
        var with = new List<string>();
        foreach (var entry in change.Value.Staged)
            (requested.Count == 0 || requested.Contains(entry.Id) ? main : with).Add(entry.Id + " " + entry.Version);
        main.AddRange(change.Value.Removed);
        if (main.Count == 0 && with.Count == 0) return "Bestand gewechselt (nativ).";
        if (main.Count == 0) return $"{string.Join(", ", with)} {verb} (nativ).";
        return with.Count == 0 ? $"{string.Join(", ", main)} {verb} (nativ)." : $"{string.Join(", ", main)} {verb} (nativ, mit {string.Join(", ", with)}).";
    }

    // Entwurf 3.4: eine Zeile je id und Bestand, ordinal nach id, Hinweise zum Katalog danach. Alte Wasm-Pakete (v1) erscheinen als nicht
    // mehr startbar, bis pkg remove sie entfernt.
    private ResultErr List(ITextOutput output)
    {
        var installed = store.ReadInstalled();
        if (!installed.IsOK()) return installed.Status;
        var lines = new List<string>();
        var notes = new List<string>();
        var read2 = native.ReadCatalog();
        PackageCatalog2? catalog2 = read2.IsOK() ? read2.Value : null;
        if (!read2.IsOK()) notes.Add(read2.Status.Message);
        ActivePackageLine[] active2 = [];
        var index = native.CurrentIndex();
        if (index.IsOK())
        {
            active2 = new ActivePackageLine[index.Value!.Packages.Length];
            for (int at = 0; at < active2.Length; at++)
            {
                var package = index.Value.Packages[at];
                active2[at] = new(package.Manifest.Id, package.Manifest.Version, package.Requested);
            }
        }
        else notes.Add(index.Status.Message);
        string notRunnable = nativeRun ? "" : ", startet in diesem Kernel nicht";
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in active2)
        {
            listed.Add(package.Id);
            var available = catalog2?.Find(package.Id);
            string update = available != null && available.Version.CompareTo(package.Version) > 0 ? $", Update {available.Version}" : "";
            lines.Add($"{package.Id} {package.Version} installiert (nativ, {(package.Requested ? "angefordert" : "automatisch")}{update}{notRunnable})");
        }
        foreach (var package in installed.Value!)
            lines.Add($"{package.Manifest.Id} {package.Manifest.Version} installiert (Wasm, startet nicht mehr; pkg remove {package.Manifest.Id})");
        if (catalog2 != null)
            foreach (var entry in catalog2.Entries)
                if (listed.Add(entry.Id)) lines.Add($"{entry.Id} {entry.Version} verfuegbar (nativ{notRunnable})");
        if (read2.IsOK() && catalog2 == null) notes.Add("Noch kein Katalog geladen; pkg update laedt ihn (pkg install und pkg upgrade auch).");
        lines.Sort(StringComparer.Ordinal);
        foreach (string line in lines) Emit(output, line);
        foreach (string note in notes) Emit(output, note);
        if (lines.Count == 0 && notes.Count == 0) Emit(output, "Keine Pakete.");
        return ResultErr.CreateSuccess();
    }

    private readonly record struct ActivePackageLine(string Id, PackageVersion2 Version, bool Requested);

    private ResultErr Resolve(string path, ITextOutput output)
    {
        var index = native.CurrentIndex();
        if (!index.IsOK()) return index.Status;
        var entry = index.Value!.Resolve(path);
        if (!entry.IsOK())
        {
            Emit(output, "resolve: " + entry.Status.Message);
            return entry.Status;
        }
        var value = entry.Value!;
        Emit(output, value.Kind == PackageIndexKind.Directory ? $"resolve {value.Path}: Ordner"
            : $"resolve {value.Path}: {value.PackageId} {value.Version}, {value.File!.Size} B, {(value.Executable ? "ausfuehrbar" : "nicht ausfuehrbar")}, Index {index.Value.Generation}");
        return ResultErr.CreateSuccess();
    }

    private ResultErr Start(ITextOutput output, Func<CancellationToken, string> work)
    {
        lock (progressGate)
        {
            var started = job.Start("pkg", output, work);
            if (started.IsOK())
            {
                progress = null;
                lastProgress = null;
                progressGeneration = getSessionGeneration?.Invoke() ?? 0;
            }
            return started;
        }
    }

    public void Close()
    {
        lock (progressGate) { closed = true; progress = null; }
        job.Close();
    }
}
