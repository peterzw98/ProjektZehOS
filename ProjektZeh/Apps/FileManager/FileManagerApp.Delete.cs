using System;
using System.IO;
using ProjektZeh.Storage;

namespace ProjektZeh.Apps.FileManager;

// Volle Ordner loeschen (Bedienbarkeit F6): erst zaehlen, dann mit Zahl nachfragen, dann DeleteTree als eigener Auftrag.
// Leere Ordner nehmen weiter den bisherigen zweistufigen Weg ueber DeleteDirectory.
internal sealed partial class FileManagerApp
{
    /// <summary>Text der letzten Rueckfrage vor dem Loeschen eines vollen Ordners, fuer Tests.</summary>
    internal string TreePrompt { get; private set; } = "";

    /// <summary>true, wenn der Ordner ueber den Baumweg behandelt wird; false: bisheriger Weg (DeleteDirectory).</summary>
    private bool TryDeleteTree(FileEntry entry)
    {
        // Zweite Stufe der bisherigen Rueckfrage: Das Zaehlen hat den Ordner schon als leer gemeldet.
        if (!entry.IsDirectory || string.Equals(pendingDelete, entry.Path, StringComparison.Ordinal)) return false;
        string folder = entry.Path;
        string title = Path.GetFileName(folder);
        string text = $"Zaehle {title} ... (Esc bricht ab)";
        // Lesen wie Laden: Esc oder ein Ordnerwechsel bricht ab, ohne dass etwas geaendert ist.
        Request(false, text, () => Run(Work.Load, text, () => files.CountTree(folder, countLinkRootAsEmpty: true), counted =>
        {
            if (next != null) return;
            if (!counted.IsOK()) { LoadFailed(counted.Status); return; }
            if (counted.Value == 0)
            {
                // Leer: erste Stufe des bisherigen Wegs; das naechste Loeschen desselben Ordners nimmt DeleteDirectory.
                pendingDelete = folder;
                status = $"\"{title}\" wirklich loeschen? Erneut Loeschen waehlen.";
                return;
            }
            // Wie der Index: Den Papierkorb samt Inhalt nimmt nur "Papierkorb leeren", nie ein Ordnerloeschen.
            if (string.Equals(title, Trash.FolderName, StringComparison.OrdinalIgnoreCase))
            {
                status = "Der Papierkorb laesst sich nicht als Ordner loeschen; dafuer \"Papierkorb leeren\" waehlen.";
                return;
            }
            status = "";
            TreePrompt = $"Ordner {title} mit {counted.Value} Eintraegen endgueltig loeschen? Das laesst sich nicht rueckgaengig machen.";
            confirm.Ask("Ordner loeschen", TreePrompt, "Loeschen", () => DeleteTreeConfirmed(folder, title), danger: true);
        }, LoadFailed), historyIndex, Location);
        return true;
    }

    /// <summary>DeleteTree prueft Grenzen und Rechte selbst erneut; der Baum kann seit dem Zaehlen gewachsen sein.</summary>
    private void DeleteTreeConfirmed(string folder, string title)
    {
        string text = $"Loesche {title} ...";
        Request(true, text, () => Run(Work.Write, text, () => files.DeleteTree(folder),
            // Dieselbe Zahl wie in der Rueckfrage und in Teilfehlern ("nach N Eintraegen"): der Inhalt, ohne den Ordner selbst.
            deleted => Finish(deleted.IsOK() ? $"Geloescht: {title} mit {deleted.Value - 1} Eintraegen" : Describe(deleted.Status)),
            failed => Finish(Describe(failed))), historyIndex, Location);

        // Anders als Write auch nach einem Fehler neu laden: Ein Teilerfolg (FE2) hat schon Eintraege entfernt.
        void Finish(string result)
        {
            outcome = result;
            if (next != null) return;
            LoadDirectory(directory, false);
            pathRevision = -1;
        }
    }
}
