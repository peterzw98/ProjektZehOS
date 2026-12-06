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
internal sealed class PackageShellCommands(PackageStore store, Func<string, IPackageSource> remote,
    Func<string, ResultObject<string>> resolvePath, BackgroundTaskService tasks, Func<bool> isAdministrator,
    Action<string>? log = null, Func<int>? getSessionGeneration = null, PackageService2? native = null, bool? nativeRunBuiltIn = null)
{
    // PKG-B (Entwurf docs/superpowers/specs/2026-12-06-pkg-vereinheitlichen.md): eine Oberflaeche fuer Wasm (Format 1, store) und
    // nativ (Format 2, native); welches Format eine id bekommt, entscheidet PackageChoice. pkg native gibt es nicht mehr (ohne Alias).
    private const string Usage = "pkg list|source [<https-URL>]|update [--from <Verzeichnis>]|install [--from <Verzeichnis>] <id>...|install-local <Verzeichnis>"
        + "|upgrade [--from <Verzeichnis>] [<id>]|remove <id>|cancel";
    private const string NativeUsage = Usage + "|remove --unused|resolve <pfad>";
    // Testnaht wie WasmEngineSelection.WithoutAotMessage: Der Hostbuild hat kein ZEHOS_LINUX_RUN (wie -p:ZehOSLinuxRun=false), die Tests pruefen beide Kernelvarianten.
    private readonly bool nativeRun = nativeRunBuiltIn ?? Runtime.Wasm.WasmEngineSelection.NativeRunBuiltIn;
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

    public ShellCommand[] Commands => [new("pkg", native != null ? NativeUsage : Usage,
        "Installiert und verwaltet signierte App-Pakete (Wasm und nativ); pkg waehlt das Format selbst.", true, Execute)];

    private ResultErr Execute(string[] arguments, ITextOutput output)
    {
        string command = arguments.Length > 0 ? arguments[0] : "";
        var rest = new List<string>(arguments.Length);
        for (int index = 1; index < arguments.Length; index++) rest.Add(arguments[index]);
        switch (command)
        {
            case "list" when rest.Count == 0: return List(output);
            case "resolve" when native != null && rest.Count == 1: return Resolve(rest[0], output);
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
            "source" or "install-local" => rest.Count == 1,
            "remove" => rest.Count == 1 && (rest[0] != "--unused" || native != null),
            "install" => rest.Count >= 1,
            "update" => rest.Count == 0,
            "upgrade" => rest.Count <= 1,
            _ => false
        };
        if (!known) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: " + (native != null ? NativeUsage : Usage));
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
            case "install-local":
                var directory = resolvePath(argument);
                if (!directory.IsOK()) return directory.Status;
                return Start(output, token => Describe(store.Install(new DirectoryPackageSource(directory.Value!), "", null, token, ReportProgress), "installiert"));
        }
        var opened = OpenSource(from);
        if (!opened.IsOK()) return opened.Status;
        var packageSource = opened.Value!;
        string[] ids = Distinct(rest);
        return command switch
        {
            "install" => Start(output, token => Install(packageSource, ids, token)),
            "upgrade" => Start(output, token => Upgrade(packageSource, argument, token)),
            _ => Start(output, token => LoadCatalogs(packageSource, token).Report),
        };
    }

    private static string[] Distinct(List<string> ids)
    {
        var seen = new List<string>(ids.Count);
        foreach (string id in ids) if (!seen.Contains(id)) seen.Add(id);
        return [.. seen];
    }

    // Quelle fuer beide Kataloge: die gesetzte HTTPS-Quelle oder mit --from ein lokales Verzeichnis im Repo-Layout (catalog und/oder
    // catalog2, je was da ist); vertraut wird in beiden Faellen nur der Signatur, nicht der Herkunft.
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

    /// <summary>Beide Kataloge der Quelle; null heisst: auf der Quelle nicht vorhanden. Failed: einer liess sich nicht laden.</summary>
    private readonly record struct Catalogs(PackageCatalog? Wasm, PackageCatalog2? Native, bool Failed, string Report);

    // pkg update und der Anfang von install/upgrade: beide Kataloge nacheinander, ein Fehler beim einen haelt den anderen nicht auf.
    // Fehlt eine Art auf der Quelle (HTTP 404, Datei fehlt), ist das kein Fehler, sondern "keine Pakete dieser Art".
    private Catalogs LoadCatalogs(IPackageSource source, CancellationToken token)
    {
        var parts = new List<string>(2);
        bool failed = false;
        PackageCatalog? wasm = null;
        var loaded = LoadCatalog(source, token);
        if (loaded.IsOK()) wasm = loaded.Value!;
        if (loaded.IsOK()) parts.Add($"Katalog geladen (Generation {wasm!.Generation}, {wasm.Entries.Length} Pakete)");
        else if (loaded.Status.Code == ResultCode.NotFound) parts.Add("keine Wasm-Pakete auf dieser Quelle");
        else
        {
            failed = true;
            parts.Add("Katalog nicht geladen: " + Clause(loaded.Status.Message));
        }
        PackageCatalog2? nativeCatalog = null;
        if (native != null)
        {
            token.ThrowIfCancellationRequested();
            ReportProgress(new("Paketliste laden", "catalog2", 0, 0));
            var loaded2 = native.Update(source, token);
            if (loaded2.IsOK()) nativeCatalog = loaded2.Value!;
            if (loaded2.IsOK()) parts.Add($"nativer Katalog geladen (Generation {nativeCatalog!.Generation}, {nativeCatalog.Entries.Length} Pakete)");
            else if (loaded2.Status.Code == ResultCode.NotFound) parts.Add("keine nativen Pakete auf dieser Quelle");
            else
            {
                failed = true;
                parts.Add("nativer Katalog nicht geladen: " + Clause(loaded2.Status.Message));
            }
        }
        return new Catalogs(wasm, nativeCatalog, failed, string.Join("; ", parts) + ".");
    }

    private static string Clause(string message) => message.EndsWith('.') ? message[..^1] : message;

    // Nur das Fehlen von catalog selbst heisst "keine Wasm-Pakete"; eine fehlende Signatur neben einem Katalog ist ein Fehler.
    private ResultObject<PackageCatalog> LoadCatalog(IPackageSource source, CancellationToken token)
    {
        ReportProgress(new("Paketliste laden", "catalog", 0, 0));
        var catalog = source.Read("catalog", PackageCatalog.MaximumBytes, token);
        if (!catalog.IsOK()) return ResultObjectFactory.CreateFailure<PackageCatalog>(catalog.Status);
        ReportProgress(new("Katalogsignatur laden", "catalog.sig", 0, 0));
        var signature = source.Read("catalog.sig", PackageTrust.SignatureBytes, token);
        if (!signature.IsOK()) return ResultObjectFactory.CreateFailure<PackageCatalog>(ResultCode.Failure, signature.Status.Message);
        ReportProgress(new("Katalog pruefen", "", 0, 0));
        return store.AcceptCatalog(catalog.Value!, signature.Value!);
    }

    // Entwurf 3.2: Erst alle ids zuordnen (eine unbekannte bricht vor jeder Aenderung ab), dann alle nativen in einem Wechsel,
    // danach jede Wasm-id einzeln. Nativ zuerst, weil der Wechsel atomar ist und seine Fehler vor dem ersten v1-Schreibvorgang kommen.
    private string Install(IPackageSource source, string[] ids, CancellationToken token)
    {
        var catalogs = LoadCatalogs(source, token);
        if (catalogs.Failed) return catalogs.Report;
        var nativeIds = new List<string>(ids.Length);
        var wasm = new List<CatalogEntry>(ids.Length);
        foreach (string id in ids)
        {
            switch (PackageChoice.Select(id, catalogs.Wasm, catalogs.Native, nativeRun))
            {
                case PackageChoiceKind.Native: nativeIds.Add(id); break;
                case PackageChoiceKind.Wasm: wasm.Add(catalogs.Wasm!.Find(id)!); break;
                case PackageChoiceKind.NativeNotRunnable: return $"{id} gibt es nur als natives Paket; dieser Kernel startet keine nativen Pakete.";
                default: return $"Paket {id} ist nicht im Katalog.";
            }
        }
        var report = new StringBuilder();
        if (nativeIds.Count > 0)
        {
            var change = native!.Install(source, nativeIds, token, ReportProgress);
            Append(report, DescribeChange(change, "installiert", nativeIds));
            if (!change.IsOK()) return report.ToString();
        }
        foreach (var entry in wasm)
        {
            token.ThrowIfCancellationRequested();
            Append(report, Describe(store.Install(source, $"{entry.Id}/{entry.Version}/", entry.ManifestSha256, token, ReportProgress), "installiert"));
        }
        return report.ToString();
    }

    // Entwurf 3.3 und Abschnitt 7: ohne id beide Bestaende ganz, mit id nur in den Bestaenden, in denen sie liegt. Kein Formatwechsel.
    private string Upgrade(IPackageSource source, string id, CancellationToken token)
    {
        var catalogs = LoadCatalogs(source, token);
        if (catalogs.Failed) return catalogs.Report;
        var formats = PackageFormats.Wasm | (native != null ? PackageFormats.Native : PackageFormats.None);
        if (id.Length > 0)
        {
            var installed1 = store.ReadActive(id);
            if (!installed1.IsOK()) return installed1.Status.Message;
            var installed2 = native?.IsInstalled(id);
            if (installed2 != null && !installed2.IsOK()) return installed2.Status.Message;
            formats = PackageChoice.Installed(installed1.Value != null, installed2?.Value == true);
            if (formats == PackageFormats.None) return $"Paket {id} ist nicht installiert.";
        }
        var report = new StringBuilder();
        if ((formats & PackageFormats.Native) != 0 && catalogs.Native != null)
        {
            var change = id.Length > 0 ? native!.UpgradeOne(source, id, token, ReportProgress) : native!.Upgrade(source, token, ReportProgress);
            if (!change.IsOK() || change.Value!.Changed) Append(report, DescribeChange(change, "aktualisiert", []));
        }
        if ((formats & PackageFormats.Wasm) != 0 && catalogs.Wasm != null)
        {
            var installed = store.ReadInstalled();
            if (!installed.IsOK()) Append(report, installed.Status.Message);
            // Jedes Paket einzeln; ein Fehler bei einem Paket haelt die uebrigen nicht auf.
            else foreach (var package in installed.Value!)
            {
                token.ThrowIfCancellationRequested();
                if (id.Length > 0 && package.Manifest.Id != id) continue;
                var entry = catalogs.Wasm.Find(package.Manifest.Id);
                if (entry == null || entry.Version.CompareTo(package.Manifest.Version) <= 0) continue;
                Append(report, Describe(store.Install(source, $"{entry.Id}/{entry.Version}/", entry.ManifestSha256, token, ReportProgress), "aktualisiert"));
            }
        }
        return report.Length > 0 ? report.ToString() : "Alle Pakete sind aktuell.";
    }

    // Entwurf 5: aus jedem Bestand, in dem die id liegt. Nur Wasm bleibt synchron wie bisher; mit nativ laeuft es als Auftrag, nativ
    // zuerst: Haengt ein anderes natives Paket davon ab, bleibt auch die Wasm-Version liegen.
    private ResultErr Remove(string id, ITextOutput output)
    {
        if (id == "--unused") return Start(output, token => DescribeChange(native!.RemoveUnused(token), "entfernt", []));
        var installed2 = native?.IsInstalled(id);
        if (installed2 != null && !installed2.IsOK())
        {
            // Bestand nativ nicht lesbar: nicht still auf Wasm ausweichen. Ohne Wasm-Version gilt der Fehler, sonst wird er vorher gemeldet.
            var active1 = store.ReadActive(id);
            if (!active1.IsOK() || active1.Value == null) return installed2.Status;
            output.WriteLine(installed2.Status.Message + " Nur die Wasm-Version wird entfernt.");
        }
        if (installed2 == null || !installed2.IsOK() || !installed2.Value)
        {
            var removed = store.Remove(id);
            if (removed.IsOK()) output.WriteLine($"Paket {id} entfernt.");
            return removed;
        }
        return Start(output, token =>
        {
            var change = native!.Remove(id, token);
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

    // Entwurf 3.4: eine Zeile je id und Bestand, das Format als Hinweis; ordinal nach id, Hinweise zu den Katalogen danach.
    private ResultErr List(ITextOutput output)
    {
        var installed = store.ReadInstalled();
        if (!installed.IsOK()) return installed.Status;
        var catalog = store.ReadCatalog();
        var catalog1 = catalog.IsOK() ? catalog.Value : null;
        var lines = new List<string>();
        var notes = new List<string>();
        if (!catalog.IsOK()) notes.Add(catalog.Status.Message);
        PackageCatalog2? catalog2 = null;
        ActivePackageLine[] active2 = [];
        if (native != null)
        {
            var read2 = native.ReadCatalog();
            if (read2.IsOK()) catalog2 = read2.Value;
            else notes.Add(read2.Status.Message);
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
        }
        string notRunnable = nativeRun ? "" : ", startet in diesem Kernel nicht";
        foreach (var package in active2)
        {
            var available = catalog2?.Find(package.Id);
            string update = available != null && available.Version.CompareTo(package.Version) > 0 ? $", Update {available.Version}" : "";
            lines.Add($"{package.Id} {package.Version} installiert (nativ, {(package.Requested ? "angefordert" : "automatisch")}{update}{notRunnable})");
        }
        foreach (var package in installed.Value!)
        {
            string id = package.Manifest.Id;
            var available = catalog1?.Find(id);
            string update = available != null && available.Version.CompareTo(package.Manifest.Version) > 0 ? $", Update {available.Version}" : "";
            // Hinweis auf die native Version nur, wo pkg install <id> sie auch waehlen wuerde und sie noch nicht installiert ist.
            var other = nativeRun && Array.FindIndex(active2, item => item.Id == id) < 0 ? catalog2?.Find(id) : null;
            string hint = other != null ? $"; nativ {other.Version} verfuegbar" : "";
            lines.Add($"{id} {package.Manifest.Version} installiert (Wasm{update}{hint})");
        }
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in active2) listed.Add(package.Id);
        foreach (var package in installed.Value!) listed.Add(package.Manifest.Id);
        // Verfuegbar: je id die Version, die pkg install waehlen wuerde.
        if (catalog2 != null)
            foreach (var entry in catalog2.Entries)
                if (!listed.Contains(entry.Id) && PackageChoice.Select(entry.Id, catalog1, catalog2, nativeRun) != PackageChoiceKind.Wasm)
                {
                    listed.Add(entry.Id);
                    lines.Add($"{entry.Id} {entry.Version} verfuegbar (nativ{notRunnable})");
                }
        if (catalog1 != null)
            foreach (var entry in catalog1.Entries)
                if (listed.Add(entry.Id)) lines.Add($"{entry.Id} {entry.Version} verfuegbar (Wasm)");
        if (catalog.IsOK() && catalog1 == null && catalog2 == null) notes.Add("Noch kein Katalog geladen; pkg update laedt ihn (pkg install und pkg upgrade auch).");
        lines.Sort(StringComparer.Ordinal);
        foreach (string line in lines) Emit(output, line);
        foreach (string note in notes) Emit(output, note);
        if (lines.Count == 0 && notes.Count == 0) Emit(output, "Keine Pakete.");
        return ResultErr.CreateSuccess();
    }

    private readonly record struct ActivePackageLine(string Id, PackageVersion2 Version, bool Requested);

    private ResultErr Resolve(string path, ITextOutput output)
    {
        var index = native!.CurrentIndex();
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

    private static string Describe(ResultObject<PackageManifest> installed, string verb) =>
        installed.IsOK() ? $"{installed.Value!.Id} {installed.Value.Version} {verb}." : installed.Status.Message;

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
