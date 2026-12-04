using System;
using System.Collections.Generic;

namespace ProjektZeh.Processes.Vfs;

/// <summary>
/// Review #862, Befund 6: Namen (relativ zur Wurzel eines <see cref="DirectoryFileStore"/>, mit '/'), die ein Programm angelegt,
/// entfernt oder umbenannt hat (bei Umbenennen alter und neuer Name, auch ein dabei ersetztes Ziel). Das Programm ändert Namen an der
/// Rechteverwaltung vorbei; der Kernel setzt danach die Rechteeinträge dieser Namen zurück, damit eine neue Datei nicht die Freigaben
/// einer entfernten erbt. Die Speicher schreiben unter <see cref="StorageLock"/> auf Programmthreads, gelesen wird erst nach dem Lauf.
/// Begrenzt: Darüber hinaus wird nichts mehr gemerkt, <see cref="Overflowed"/> steht dann und der Leser behandelt jeden Namen als betroffen.
/// </summary>
internal sealed class NameJournal
{
    public const int MaximumNames = 4096;

    private readonly object gate = new();
    private readonly HashSet<string> names;
    private bool overflowed;

    public NameJournal(StringComparison comparison)
    {
        names = new HashSet<string>(comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
    }

    public bool Overflowed
    {
        get { lock (gate) return overflowed; }
    }

    public void Add(string name)
    {
        lock (gate)
        {
            if (!overflowed && !names.Contains(name) && names.Count >= MaximumNames) overflowed = true;
            else if (!overflowed) names.Add(name);
        }
    }

    public string[] Names()
    {
        lock (gate) return [.. names];
    }
}
