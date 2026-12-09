using System;
using System.Collections.Generic;
using System.IO;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;

namespace ProjektZeh.Apps.FileManager;

// Papierkorb (Bedienbarkeit F4): Entf legt Dateien im Benutzerverzeichnis dorthin, Umschalt+Entf loescht wie bisher zweistufig.
// Der Papierkorb ist ein normaler Ordner; angezeigt wird er ueber seinen Index, sobald der angezeigte Ort sein Ordner ist.
internal sealed partial class FileManagerApp
{
    private const string TrashPlace = "trash";
    // Index des angezeigten Papierkorbs; null an jedem anderen Ort.
    private TrashEntry[]? trashed;

    // Je Aufruf neu: Das Benutzerverzeichnis gehoert der aktuellen Anmeldung.
    private Trash? CurrentTrash => files.Session?.HomeDirectory is { Length: > 0 } home ? new Trash(files, home) : null;

    /// <summary>Zusaetzliche Orte der Seitenleiste; Id geht an LoadExtraPlace.</summary>
    private (string Label, string Id)[] ExtraPlaces() => CurrentTrash != null ? [("Papierkorb", TrashPlace)] : [];

    private void LoadExtraPlace(string id)
    {
        if (id == TrashPlace && CurrentTrash is { } trash) LoadDirectory(trash.Directory, true);
    }

    /// <summary>Auf dem Worker: der Papierkorb als Ansicht seines Index (ohne index.txt und verwaiste Dateien); null an anderen Orten.</summary>
    private ResultObject<DirectoryView>? FetchTrash(Trash? trash, string destination)
    {
        // Leer bleibt leer (meldet der Dienst). Normalisiert: "home//.Papierkorb" oder "home/./.Papierkorb" zeigt sonst den rohen Ordner samt index.txt.
        if (trash == null || !Path.IsPathRooted(destination) || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)), Path.GetFullPath(trash.Directory), StringComparison.Ordinal)) return null;
        var listed = trash.List();
        if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<DirectoryView>(listed.Status);
        var found = listed.Value!;
        var view = new FileEntry[found.Length];
        var lengths = new long[found.Length];
        for (int index = 0; index < found.Length; index++)
        {
            view[index] = new(Path.Combine(trash.Directory, found[index].Name), false);
            var size = files.GetFileSize(view[index].Path);
            lengths[index] = size.IsOK() ? size.Value : -1;
        }
        return ResultObjectFactory.CreateSuccess(new DirectoryView(trash.Directory, view, lengths, " | Papierkorb", found));
    }

    // Zeile im Papierkorb: Name und alter Ordner, Loeschzeit in Ortszeit statt Groesse und Typ.
    private string TrashRow(FileEntry entry, int columns)
    {
        string title = Path.GetFileName(entry.Path);
        if (Array.Find(trashed!, item => item.Name == title) is not { Name: not null } item) return Row(entry, -1, columns);
        string time = LocalTime.FromUtc(item.DeletedUtc).Time.ToString("dd.MM.yy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return Columns($"{title}  aus {Path.GetDirectoryName(item.OriginalPath)}", time, "", columns);
    }

    /// <summary>true, wenn der Eintrag in den Papierkorb gelegt wurde (oder der Fehler gemeldet ist); false: bisheriger Weg.</summary>
    private bool TryDeleteToTrash(FileEntry entry, bool shift)
    {
        if (trashed != null)
        {
            if (entry.IsDirectory) return false;
            AskDeleteFromTrash(entry);
            return true;
        }
        string title = Path.GetFileName(entry.Path);
        // Ein anders geschriebener Pfad (auf FAT auch Gross/Klein) zeigt den rohen Ordner; sein Index bleibt trotzdem stehen.
        if (!entry.IsDirectory && string.Equals(title, Trash.IndexName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(Path.GetDirectoryName(entry.Path)), Trash.FolderName, StringComparison.OrdinalIgnoreCase))
        {
            status = "Der Index des Papierkorbs laesst sich nicht loeschen.";
            return true;
        }
        // Die zweite Stufe einer Umschalt+Entf-Rueckfrage bestaetigt, auch ohne Umschalt.
        if (shift || entry.IsDirectory || string.Equals(pendingDelete, entry.Path, StringComparison.Ordinal)) return false;
        if (CurrentTrash is not { } trash || !trash.Covers(entry.Path)) return false;
        if (!Trash.Storable(entry.Path))
        {
            // Erste Stufe der bisherigen Rueckfrage; das zweite Loeschen derselben Datei loescht endgueltig.
            pendingDelete = entry.Path;
            status = $"{Trash.NotStorableMessage} \"{title}\" endgueltig loeschen? Erneut Loeschen waehlen.";
            return true;
        }
        // Scheitert Put, meldet Write den Fehler; ersatzweise endgueltig loeschen waere Datenverlust ohne Rueckfrage.
        Write($"Lege {title} in den Papierkorb ...", "In den Papierkorb gelegt: " + title, () => trash.Put(entry.Path));
        return true;
    }

    private void AskDeleteFromTrash(FileEntry entry)
    {
        if (CurrentTrash is not { } trash) return;
        string title = Path.GetFileName(entry.Path);
        confirm.Ask("Endgueltig loeschen", $"\"{title}\" wird endgueltig geloescht und laesst sich nicht wiederherstellen.", "Loeschen",
            () => Write($"Loesche {title} ...", "Endgueltig geloescht: " + title, () => trash.Delete(title)), danger: true);
    }

    private void TrashContextItems(List<(string Label, Action Run)> items)
    {
        if (trashed == null) return;
        // Im Papierkorb gibt es nur seine eigenen Aktionen; Umbenennen, neue Eintraege, Ausschneiden oder Einfuegen gingen am Index
        // vorbei (eingefuegte Dateien waeren im Papierkorb unsichtbar, ausgeschnittene verloeren ihre Wiederherstellen-Zeile).
        items.RemoveAll(item => item.Label is "Bearbeiten" or "Umbenennen" or "Loeschen" or "Ordner neu" or "Neue Datei" or "Ausschneiden" or "Einfuegen");
        if (Busy || CurrentTrash is not { } trash) return;
        if (Selected is { IsDirectory: false } entry)
        {
            string title = Path.GetFileName(entry.Path);
            items.Add(("Wiederherstellen", () => Write($"Stelle {title} wieder her ...", "Wiederhergestellt: " + title, () => trash.Restore(title))));
            items.Add(("Endgueltig loeschen", () => AskDeleteFromTrash(entry)));
        }
        if (entries.Length > 0)
            items.Add(("Papierkorb leeren", () => confirm.Ask("Papierkorb leeren", $"{entries.Length} Dateien werden endgueltig geloescht.", "Leeren",
                () => Write("Leere den Papierkorb ...", "Papierkorb geleert.", () => trash.Empty().Status), danger: true)));
    }
}
