using System;
using System.Collections.Generic;
using System.Threading;
using ProjektZeh.Shared;

namespace ProjektZeh.Packages;

// Plansignaturen (S7) haben das optionale progress hinter dem token.
#pragma warning disable CA1068

/// <summary>Ein installiertes Paket; Native = v2, false = altes Wasm-Paket (startet nicht mehr).</summary>
internal sealed record InstalledItem(string Id, string Version, bool Native);

/// <summary>
/// Typisierter Kern der pkg-Befehle fuer Shell und das Programm „Apps“ (Bedienbarkeit S6/S7). Rechte prueft der Aufrufer (SE1);
/// hier stehen nur die Pruefungen, die heute im Shellbefehl standen (SE2). Gleichzeitige Auftraege lehnt PackageService2 ab.
/// </summary>
internal sealed class PackageOperations(PackageStore store, PackageService2 native, Func<ResultObject<IPackageSource>> openSource, bool linuxRun)
{
    internal PackageStore Store => store;
    internal PackageService2 Native => native;
    internal Func<ResultObject<IPackageSource>> OpenSource => openSource;
    internal bool LinuxRun => linuxRun;

    /// <summary>Beide Bestaende (v2 und alte Wasm-Pakete), ordinal nach Kennung, nativ vor Wasm bei gleicher Kennung.
    /// Ist einer der Bestaende nicht lesbar, scheitert die ganze Liste: eine halbe Liste saehe wie ein vollstaendiger Bestand aus.</summary>
    public ResultObject<InstalledItem[]> Installed()
    {
        var wasm = store.ReadInstalled();
        if (!wasm.IsOK()) return ResultObjectFactory.CreateFailure<InstalledItem[]>(wasm.Status);
        var index = native.CurrentIndex();
        if (!index.IsOK()) return ResultObjectFactory.CreateFailure<InstalledItem[]>(index.Status);
        var items = new List<InstalledItem>(index.Value!.Packages.Length + wasm.Value!.Length);
        foreach (var package in index.Value.Packages) items.Add(new(package.Manifest.Id, package.Manifest.Version.ToString(), true));
        foreach (var package in wasm.Value) items.Add(new(package.Manifest.Id, package.Manifest.Version.ToString(), false));
        items.Sort((left, right) => left.Id != right.Id ? string.CompareOrdinal(left.Id, right.Id) : right.Native.CompareTo(left.Native));
        return ResultObjectFactory.CreateSuccess(items.ToArray());
    }

    /// <summary>true, wenn die id im Bestand v2 liegt: Dann braucht Remove einen Hintergrundauftrag (die Shell entfernt ein altes
    /// Wasm-Paket allein synchron). Fehler: Bestand v2 nicht lesbar.</summary>
    public ResultObject<bool> IsNative(string id) => native.IsInstalled(id);

    /// <summary>Wie pkg remove &lt;id&gt;: aus jedem Bestand, in dem die id liegt, nativ zuerst (haengt ein anderes natives Paket davon
    /// ab, bleibt auch die Wasm-Version liegen). Liefert den Meldungstext der Shell (Zeilen mit \n getrennt).</summary>
    public ResultObject<string> Remove(string id, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!PackageManifest.IsValidId(id)) return ResultObjectFactory.CreateFailure<string>(ResultCode.InvalidArgument, "Ungueltige Paketkennung.");
        var installed2 = native.IsInstalled(id);
        string note = "";
        if (!installed2.IsOK())
        {
            // Bestand nativ nicht lesbar: nicht still nur v1 entfernen. Ohne Wasm-Version gilt der Fehler, sonst steht er vor der Meldung.
            if (!IsWasmInstalled(id)) return ResultObjectFactory.CreateFailure<string>(installed2.Status);
            note = installed2.Status.Message + " Nur die Wasm-Version wird entfernt.\n";
        }
        if (!installed2.IsOK() || !installed2.Value)
        {
            var removed = store.Remove(id);
            return removed.IsOK() ? ResultObjectFactory.CreateSuccess(note + $"Paket {id} entfernt.")
                : ResultObjectFactory.CreateFailure<string>(removed.Code, note + removed.Message);
        }
        var change = native.Remove(id, token);
        if (!change.IsOK()) return ResultObjectFactory.CreateFailure<string>(change.Status);
        string line = DescribeChange(change.Value!, "entfernt", []);
        var installed1 = store.ReadActive(id);
        if (!installed1.IsOK()) return ResultObjectFactory.CreateSuccess(line + "\n" + installed1.Status.Message);
        if (installed1.Value == null) return ResultObjectFactory.CreateSuccess(line);
        var removed1 = store.Remove(id);
        return ResultObjectFactory.CreateSuccess(line + "\n" + (removed1.IsOK() ? $"Paket {id} entfernt (Wasm)." : removed1.Message));
    }

    /// <summary>Katalog der gesetzten Quelle ohne die schon installierten v2-Pakete (Bedienbarkeit S7). Fehlt catalog2 auf der Quelle,
    /// ist die Liste leer; ein nicht ladbarer Katalog ist ein Fehler.</summary>
    public ResultObject<CatalogEntry2[]> Available(CancellationToken token)
    {
        var opened = openSource();
        if (!opened.IsOK()) return ResultObjectFactory.CreateFailure<CatalogEntry2[]>(opened.Status);
        var loaded = LoadCatalog(opened.Value!, token, null);
        if (loaded.Failed) return ResultObjectFactory.CreateFailure<CatalogEntry2[]>(ResultCode.Failure, loaded.Report);
        if (loaded.Catalog == null) return ResultObjectFactory.CreateSuccess(Array.Empty<CatalogEntry2>());
        var index = native.CurrentIndex();
        if (!index.IsOK()) return ResultObjectFactory.CreateFailure<CatalogEntry2[]>(index.Status);
        var have = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in index.Value!.Packages) have.Add(package.Manifest.Id);
        var rest = new List<CatalogEntry2>();
        foreach (var entry in loaded.Catalog.Entries) if (!have.Contains(entry.Id)) rest.Add(entry);
        return ResultObjectFactory.CreateSuccess(rest.ToArray());
    }

    public ResultObject<string> Install(string[] ids, CancellationToken token, Action<PackageProgress>? progress)
    {
        var opened = openSource();
        return opened.IsOK() ? Install(opened.Value!, ids, token, progress) : ResultObjectFactory.CreateFailure<string>(opened.Status);
    }

    public ResultObject<string> UpgradeAll(CancellationToken token, Action<PackageProgress>? progress)
    {
        var opened = openSource();
        return opened.IsOK() ? Upgrade(opened.Value!, "", token, progress) : ResultObjectFactory.CreateFailure<string>(opened.Status);
    }

    internal readonly record struct LoadedCatalog(PackageCatalog2? Catalog, bool Failed, string Report);

    // Fehlt catalog2 auf der Quelle (NotFound), ist das kein Fehler, sondern "keine Pakete"; ein catalog (v1) daneben wird nicht gelesen.
    internal LoadedCatalog LoadCatalog(IPackageSource source, CancellationToken token, Action<PackageProgress>? progress)
    {
        progress?.Invoke(new("Paketliste laden", "catalog2", 0, 0));
        var loaded = native.Update(source, token);
        if (loaded.IsOK()) return new(loaded.Value!, false, $"Katalog geladen (Generation {loaded.Value!.Generation}, {loaded.Value.Entries.Length} Pakete).");
        if (loaded.Status.Code == ResultCode.NotFound) return new(null, false, "Keine Pakete auf dieser Quelle.");
        return new(null, true, "Katalog nicht geladen: " + loaded.Status.Message);
    }

    // Erst alle ids pruefen (eine unbekannte bricht vor jeder Aenderung ab), dann alle in einem Wechsel. Fehlertexte sind die der Shell.
    internal ResultObject<string> Install(IPackageSource source, string[] ids, CancellationToken token, Action<PackageProgress>? progress)
    {
        var loaded = LoadCatalog(source, token, progress);
        if (loaded.Failed) return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, loaded.Report);
        foreach (string id in ids)
            if (loaded.Catalog?.Find(id) == null) return ResultObjectFactory.CreateFailure<string>(ResultCode.NotFound, $"Paket {id} ist nicht im Katalog.");
        // Ohne LinuxRun startet kein natives Programm; ein Download waere nur toter Platz.
        if (!linuxRun) return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "Dieser Kernel startet keine nativen Pakete (Bau ohne LinuxRun); nichts installiert.");
        return Describe(native.Install(source, ids, token, progress), "installiert", [.. ids]);
    }

    // Ohne id der ganze Bestand, mit id nur dieses Paket.
    internal ResultObject<string> Upgrade(IPackageSource source, string id, CancellationToken token, Action<PackageProgress>? progress)
    {
        var loaded = LoadCatalog(source, token, progress);
        if (loaded.Failed) return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, loaded.Report);
        if (id.Length > 0)
        {
            var installed = native.IsInstalled(id);
            if (!installed.IsOK()) return ResultObjectFactory.CreateFailure<string>(installed.Status);
            if (!installed.Value)
                return ResultObjectFactory.CreateFailure<string>(ResultCode.NotFound, IsWasmInstalled(id)
                    ? $"Paket {id} ist nur als Wasm-Paket installiert; Wasm-Pakete starten nicht mehr, pkg remove {id} entfernt es."
                    : $"Paket {id} ist nicht installiert.");
        }
        if (loaded.Catalog == null) return ResultObjectFactory.CreateSuccess(loaded.Report);
        var change = id.Length > 0 ? native.UpgradeOne(source, id, token, progress) : native.Upgrade(source, token, progress);
        if (change.IsOK() && !change.Value!.Changed) return ResultObjectFactory.CreateSuccess("Alle Pakete sind aktuell.");
        return Describe(change, "aktualisiert", []);
    }

    private static ResultObject<string> Describe(ResultObject<PackageChange2> change, string verb, List<string> requested) =>
        change.IsOK() ? ResultObjectFactory.CreateSuccess(DescribeChange(change.Value!, verb, requested)) : ResultObjectFactory.CreateFailure<string>(change.Status);

    /// <summary>
    /// Wie pkg rollback: nimmt den letzten Wechsel des nativen Bestands zurueck und liefert den Meldungstext der Shell. rescue: Aufruf aus
    /// dem Recovery-Bau (P4c), der kein pkg upgrade hat; der Hinweis nennt dann das normale System.
    /// </summary>
    public ResultObject<string> Rollback(CancellationToken token, bool rescue = false)
    {
        var rolled = native.Rollback(token);
        if (!rolled.IsOK()) return ResultObjectFactory.CreateFailure<string>(rolled.Status);
        string state = rolled.Value!.Length == 0 ? "keine Pakete aktiv" : string.Join(", ", rolled.Value);
        string hint = rescue ? "Im normalen System wuerde pkg upgrade" : "pkg upgrade wuerde";
        return ResultObjectFactory.CreateSuccess($"Paketstand zurueckgesetzt (nativ): {state}. {hint} die zurueckgenommenen Versionen erneut installieren.");
    }

    internal bool IsWasmInstalled(string id) => store.ReadActive(id) is { } active && active.IsOK() && active.Value != null;

    // Ohne Praefix v2 (Entwurf 3.2): "doom 1.10-r3 installiert (nativ, mit musl 1.2.5)." Angeforderte ids vorn, Abhaengigkeiten hinten.
    internal static string DescribeChange(PackageChange2 change, string verb, List<string> requested)
    {
        if (!change.Changed) return "Nichts zu tun (nativ).";
        var main = new List<string>();
        var with = new List<string>();
        foreach (var entry in change.Staged)
            (requested.Count == 0 || requested.Contains(entry.Id) ? main : with).Add(entry.Id + " " + entry.Version);
        main.AddRange(change.Removed);
        if (main.Count == 0 && with.Count == 0) return "Bestand gewechselt (nativ).";
        if (main.Count == 0) return $"{string.Join(", ", with)} {verb} (nativ).";
        return with.Count == 0 ? $"{string.Join(", ", main)} {verb} (nativ)." : $"{string.Join(", ", main)} {verb} (nativ, mit {string.Join(", ", with)}).";
    }
}
