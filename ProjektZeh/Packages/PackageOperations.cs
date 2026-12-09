using System;
using System.Collections.Generic;
using System.Threading;
using ProjektZeh.Shared;

namespace ProjektZeh.Packages;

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
