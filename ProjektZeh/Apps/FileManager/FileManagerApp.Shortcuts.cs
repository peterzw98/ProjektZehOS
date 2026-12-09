using System;
using System.Collections.Generic;
using System.IO;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Apps.FileManager;

// Tastenkuerzel des Dateimanagers (Bedienbarkeit F3): Strg+C, Strg+X, Strg+V und dieselben Aktionen im Rechtsklickmenue.
internal sealed partial class FileManagerApp
{
    // Scancodes (Plan F, Befund „Tastenbelegung“): C = 46, X = 45, V = 47; mit Strg entsteht kein Textzeichen.
    private const byte CopyKey = 46, CutKey = 45, PasteKey = 47;
    private const int MaximumCopyNumber = 99;

    /// <summary>true, wenn das Kuerzel verbraucht wurde. Aufruf nur fuer KeyDown ohne Textzeichen, vor dem Panel.</summary>
    private bool HandleShortcut(InputEvent value, bool control, bool shift)
    {
        // In Textfeldern (Pfad, Name) gehoeren Strg+C/X/V dem Feld (G7); dorthin reicht das Panel sie weiter.
        if (!control || panel.Focused != list || value.KeyCode is not (CopyKey or CutKey or PasteKey)) return false;
        // Gehaltenes Strg+V legte sonst je Wiederholung eine weitere Kopie an.
        if (value.IsRepeat) return true;
        // Im Papierkorb nur Kopieren, wie im Menue (TrashContextItems): Ausschneiden und Einfuegen gingen am Index vorbei.
        if (trashed != null && value.KeyCode != CopyKey) return true;
        switch (value.KeyCode)
        {
            case CopyKey: CopySelected(false); break;
            case CutKey: CopySelected(true); break;
            default: PasteClipboard(); break;
        }
        return true;
    }

    /// <summary>Haengt Menueeintraege der Teilpakete an (F3 Kopieren/Einfuegen, F4 Papierkorb, F5 Neue Datei/Sortieren/Eigenschaften); je Paket ein Abschnitt.</summary>
    private void MoreContextItems(List<(string Label, Action Run)> items)
    {
        // F3: dieselben Sperren wie die Kuerzel; was dort nur eine Meldung ergaebe, fehlt im Menue.
        bool writable = virtualLocation == null && !Busy;
        if (virtualLocation == null && Selected is { } entry)
        {
            items.Add(("Kopieren", () => CopySelected(false)));
            if (writable && !entry.IsDirectory) items.Add(("Ausschneiden", () => CopySelected(true)));
        }
        if (writable && FileClipboard.Get(Generation) != null) items.Add(("Einfuegen", PasteClipboard));
        // F5: Sortieren und Eigenschaften.
        // Der Papierkorb behaelt seine Reihenfolge (OrderEntries), also kein wirkungsloser Eintrag.
        if (trashed == null)
        {
            items.Add(("Sortieren: Name", () => SortBy(SortKey.Name)));
            items.Add(("Sortieren: Groesse", () => SortBy(SortKey.Size)));
            items.Add(("Sortieren: Typ", () => SortBy(SortKey.Type)));
        }
        if (Selected != null) items.Add(("Eigenschaften", ShowProperties));
    }

    // Kennung der Anmeldung: Ab- und Anmelden aendern sie, damit ein gemerkter Pfad nicht ins naechste Konto wandert.
    private int Generation => files.Session?.Generation ?? 0;

    private void CopySelected(bool cut)
    {
        // Virtuelle Dateien liefert nur ReadTextOrVirtual; CopyFile und MoveFile kennen sie nicht.
        if (virtualLocation != null) { status = ReadOnlyMessage; return; }
        if (Selected is not { } entry) { status = "Kein Eintrag ausgewaehlt."; return; }
        // Ordner verschieben kann der Dateidienst nicht (Plan F, Grenzen).
        if (cut && entry.IsDirectory) { status = "Ordner lassen sich nicht ausschneiden, nur kopieren."; return; }
        pendingDelete = null;
        FileClipboard.Set(entry.Path, entry.IsDirectory, cut, Generation);
        string title = Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));
        status = (cut ? "Ausgeschnitten: " : "Kopiert: ") + title + " (Strg+V fuegt ein)";
    }

    private void PasteClipboard()
    {
        if (virtualLocation != null) { status = ReadOnlyMessage; return; }
        if (Busy) return;
        if (FileClipboard.Get(Generation) is not { } clip) { status = "Nichts zum Einfuegen."; return; }
        pendingDelete = null;
        string target = directory;
        string title = Path.GetFileName(Path.TrimEndingDirectorySeparator(clip.Path));
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(clip.Path));
        // Ausschneiden und im selben Ordner einfuegen aendert nichts; FreeName machte daraus sonst ein Umbenennen in „(Kopie)“.
        // Vergleich wie das Dateisystem: Auf ext2 sind /x/A und /x/a verschiedene Ordner.
        if (clip.Cut && parent != null && string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(target), files.PathComparison))
        {
            status = "Die Datei liegt schon in diesem Ordner.";
            return;
        }
        if (clip.Cut)
        {
            // Erst nach dem Verschieben leeren: Scheitert es, bleibt der Eintrag fuer einen zweiten Versuch.
            Write($"Verschiebe {title} ...", "Verschoben: " + title, () => Paste(clip.Path, target, title, PasteKind.Move));
            return;
        }
        Write($"Kopiere {title} ...", "Eingefuegt: " + title, () => Paste(clip.Path, target, title, clip.IsDirectory ? PasteKind.Tree : PasteKind.File));
    }

    private enum PasteKind { File, Move, Tree }

    /// <summary>Laeuft auf dem Worker des FileJob: freien Namen aus der aktuellen Auflistung suchen, dann kopieren oder verschieben.</summary>
    private ResultErr Paste(string source, string targetDirectory, string title, PasteKind kind)
    {
        var listed = files.ListDirectory(targetDirectory);
        if (!listed.IsOK()) return listed.Status;
        // FAT vergleicht ohne Gross-/Kleinschreibung („a.txt“ und „A.txt“ gelten dort als belegt), ext2 mit.
        var taken = new HashSet<string>(StringComparer.FromComparison(files.PathComparison));
        foreach (var item in listed.Value!) taken.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path)));
        string? free = FreeName(targetDirectory, title, candidate => taken.Contains(Path.GetFileName(candidate)));
        if (free == null) return ResultErr.CreateFailure(ResultCode.Failure, $"Kein freier Name fuer {title} (hoechstens {MaximumCopyNumber} Kopien).");
        string destination = Path.Combine(targetDirectory, free);
        switch (kind)
        {
            case PasteKind.File: return files.CopyFile(source, destination);
            case PasteKind.Tree: return files.CopyTree(source, destination).Status;
            default:
                var moved = files.MoveFile(source, destination);
                // Nur den verschobenen Eintrag leeren: Hat der Benutzer inzwischen etwas anderes gemerkt, bleibt das stehen.
                if (moved.IsOK()) FileClipboard.ClearMoved(source);
                return moved;
        }
    }

    /// <summary>
    /// Freier Name im Zielordner: „name.txt“, „name (Kopie).txt“, „name (Kopie 2).txt“ … bis 99; null, wenn alle belegt sind.
    /// Namen mit fuehrendem Punkt („.profil“) behalten ihn vorn; der Zusatz kommt ans Ende.
    /// </summary>
    internal static string? FreeName(string directory, string name, Func<string, bool> exists)
    {
        if (!exists(Path.Combine(directory, name))) return name;
        string extension = Path.GetExtension(name);
        string stem = name[..^extension.Length];
        if (stem.Length == 0) { stem = name; extension = ""; }
        for (int number = 1; number <= MaximumCopyNumber; number++)
        {
            string candidate = stem + (number == 1 ? " (Kopie)" : $" (Kopie {number})") + extension;
            if (!exists(Path.Combine(directory, candidate))) return candidate;
        }
        return null;
    }
}
