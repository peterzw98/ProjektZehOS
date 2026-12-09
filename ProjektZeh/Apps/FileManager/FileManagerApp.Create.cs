using System;
using System.IO;
using ProjektZeh.Storage;

namespace ProjektZeh.Apps.FileManager;

// Neue Datei, Sortierung und Eigenschaften (Bedienbarkeit F5).
internal sealed partial class FileManagerApp
{
    internal enum SortKey { Name, Size, Type }

    /// <summary>Sortierung der Ansicht (gilt fuer das Fenster), fuer Tests.</summary>
    internal SortKey Sort { get; private set; }

    // Pfad, den der naechste Apply auswaehlt (neu angelegte Datei); gilt einmal.
    private string? selectAfterLoad;

    private static string Leaf(FileEntry entry) => Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));

    /// <summary>Sortiert die geladene Ansicht ohne Plattenzugriff; Eintraege und Groessen bleiben parallel. Ordner zuerst.</summary>
    private void OrderEntries(ref FileEntry[] entries, ref long[] sizes)
    {
        // Der Papierkorb hat eine eigene parallele Liste und bleibt in seiner Reihenfolge.
        if (trashed != null) return;
        var order = new int[entries.Length];
        for (int index = 0; index < order.Length; index++) order[index] = index;
        var source = entries;
        var lengths = sizes;
        Array.Sort(order, (a, b) =>
        {
            int result = source[b].IsDirectory.CompareTo(source[a].IsDirectory);
            if (result == 0 && !source[a].IsDirectory)
                result = Sort == SortKey.Size ? lengths[a].CompareTo(lengths[b])
                    : Sort == SortKey.Type ? string.Compare(Path.GetExtension(Leaf(source[a])), Path.GetExtension(Leaf(source[b])), StringComparison.OrdinalIgnoreCase) : 0;
            if (result == 0) result = string.Compare(Leaf(source[a]), Leaf(source[b]), StringComparison.OrdinalIgnoreCase);
            // Gleiche Namen (nur Gross/Klein verschieden) bleiben in der Dienstreihenfolge.
            return result != 0 ? result : a.CompareTo(b);
        });
        entries = Array.ConvertAll(order, index => source[index]);
        sizes = Array.ConvertAll(order, index => lengths[index]);
    }

    private void SortBy(SortKey key)
    {
        Sort = key;
        string? selected = Selected?.Path;
        OrderEntries(ref entries, ref sizes);
        listColumns = -1;
        RefreshLabels();
        list.Select(Math.Max(Array.FindIndex(entries, entry => string.Equals(entry.Path, selected, StringComparison.Ordinal)), entries.Length == 0 ? -1 : 0));
        ShowPreview();
        redraw = true;
    }

    private void CommitNewFile(string target)
    {
        string value = Path.GetFileName(target);
        // Touch liesse den Inhalt einer vorhandenen Datei still stehen; geprueft gegen die geladene Ansicht, der Dienst legt mit CreateNew an.
        if (Array.Exists(entries, entry => string.Equals(Leaf(entry), value, files.PathComparison))) { status = "Der Name ist schon vergeben."; return; }
        selectAfterLoad = target;
        Write("Lege Datei an ...", "Datei angelegt: " + value, () => files.Touch(target, createNew: true));
    }

    private void ShowProperties()
    {
        if (Selected is not { } entry) { status = "Kein Eintrag ausgewaehlt."; return; }
        pendingDelete = null;
        string folder = entry.Path;
        string head = folder + " | " + (entry.IsDirectory ? "Ordner" : "Datei");
        long known = sizes[list.SelectedIndex];
        // Virtuelle Orte und bekannte Dateigroessen brauchen keinen Plattenzugriff.
        if (virtualLocation != null || (!entry.IsDirectory && known >= 0))
        {
            status = known >= 0 ? head + " | " + FormatSize(known) : head;
            return;
        }
        string text = $"Berechne {Leaf(entry)} ... (Esc bricht ab)";
        Request(false, text, () => Run(Work.Load, text,
            () => entry.IsDirectory ? (Count: files.CountTree(folder), Size: files.GetDirectorySize(folder)) : (Count: null, Size: files.GetFileSize(folder)),
            found =>
            {
                if (next != null) return;
                if (found.Count is { } count && !count.IsOK()) { LoadFailed(count.Status); return; }
                if (!found.Size.IsOK()) { LoadFailed(found.Size.Status); return; }
                status = head + (found.Count is { } n ? $" | {n.Value} Eintraege" : "") + " | " + FormatSize(found.Size.Value);
            }, LoadFailed), historyIndex, Location);
    }
}
