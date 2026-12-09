using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Apps.FileManager;

/// <summary>Ein Eintrag im Papierkorb: Name im Ordner .Papierkorb, urspruenglicher Pfad, Zeitpunkt des Loeschens.</summary>
internal readonly record struct TrashEntry(string Name, string OriginalPath, DateTime DeletedUtc);

/// <summary>
/// Papierkorb je Benutzer unter &lt;home&gt;/.Papierkorb (Bedienbarkeit F4, FE4): nur Dateien, hoechstens 400, Index als Textdatei.
/// Jeder Schritt laeuft ueber den FileService; Verschieben nimmt damit die Rechte mit. Aufruf nur auf dem Worker eines Dateiauftrags.
/// </summary>
/// <remarks>
/// Lesen, Aendern und Schreiben des Index laufen je unter StorageLock (reentrant), damit zwei Dateimanager-Fenster keine Zeile verlieren.
/// Der Index ist durch FileService.MaximumTextLength begrenzt; '|' ist in Benutzerpfaden gesperrt und trennt deshalb die Felder.
/// </remarks>
internal sealed class Trash(FileService files, string home)
{
    public const string FolderName = ".Papierkorb", IndexName = "index.txt";
    public const int MaximumEntries = 400;
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

    /// <summary>Uhr fuer den Loeschzeitpunkt; Tests setzen eine feste.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => SystemServices.SystemClock.UtcNow;

    public string Directory { get; } = Path.Combine(home, FolderName);
    private string IndexPath => Path.Combine(Directory, IndexName);

    /// <summary>Datei unterhalb von home, nicht im Papierkorb selbst. Prueft nur den Pfad; Ordner schliesst der Aufrufer aus.</summary>
    public bool Covers(string path) => IsBelow(path, home) && !IsBelow(path, Directory) && !Same(path, Directory);

    public ResultErr Put(string path) => StorageLock.Run(() =>
    {
        var names = Names(create: true);
        if (!names.IsOK()) return names.Status;
        var lines = ReadIndex(names.Value);
        if (!lines.IsOK()) return lines.Status;
        if (lines.Value!.Count >= MaximumEntries) return ResultErr.CreateFailure(ResultCode.Failure, "Papierkorb voll, bitte leeren.");
        var taken = names.Value!;
        foreach (var line in lines.Value) taken.Add(line.Name);
        string? name = FreeName(Path.GetFileName(path), taken);
        if (name == null) return ResultErr.CreateFailure(ResultCode.Failure, "Kein freier Name im Papierkorb.");
        var entry = new TrashEntry(name, path, UtcNow());
        if (!Storable(entry)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, NotStorableMessage);
        lines.Value.Add(entry);
        var written = WriteIndex(lines.Value);
        if (!written.IsOK()) return written;
        var moved = files.MoveFile(path, Path.Combine(Directory, name));
        if (moved.IsOK()) return moved;
        // Zeile zuruecknehmen; scheitert auch das, zeigt List sie nicht (Datei fehlt im Papierkorb).
        lines.Value.Remove(entry);
        _ = WriteIndex(lines.Value);
        return moved;
    });

    /// <summary>Index ohne defekte Zeilen und ohne Eintraege, deren Datei fehlt.</summary>
    public ResultObject<TrashEntry[]> List() => StorageLock.Run(() =>
    {
        var names = Names(create: false);
        if (!names.IsOK()) return ResultObjectFactory.CreateFailure<TrashEntry[]>(names.Status);
        var lines = ReadIndex(names.Value);
        if (!lines.IsOK()) return ResultObjectFactory.CreateFailure<TrashEntry[]>(lines.Status);
        return ResultObjectFactory.CreateSuccess(lines.Value!.FindAll(line => names.Value?.Contains(line.Name) == true).ToArray());
    });

    /// <summary>Verschiebt zurueck; MoveFile lehnt einen belegten alten Ort und einen fehlenden Ordner ab, die Datei bleibt dann hier.</summary>
    public ResultErr Restore(string name) => Change(name, entry => files.MoveFile(Path.Combine(Directory, entry.Name), entry.OriginalPath));

    public ResultErr Delete(string name) => Change(name, entry =>
    {
        var deleted = files.DeleteFile(Path.Combine(Directory, entry.Name));
        if (deleted.IsOK()) return deleted;
        // Fehlt die Datei schon, ist nur noch die Zeile zu entfernen.
        var names = Names(create: false);
        return names.IsOK() && names.Value?.Contains(entry.Name) != true ? ResultErr.CreateSuccess() : deleted;
    });

    /// <summary>Loescht alle Dateien endgueltig; die Sperre wird je Datei abgegeben, damit der Hauptthread nicht auf 400 Loeschungen wartet.</summary>
    public ResultObject<int> Empty()
    {
        var listed = List();
        if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<int>(listed.Status);
        int count = 0;
        ResultErr? failure = null;
        foreach (var entry in listed.Value!)
        {
            var deleted = Delete(entry.Name);
            if (deleted.IsOK()) count++;
            else failure ??= deleted;
        }
        return failure == null ? ResultObjectFactory.CreateSuccess(count)
            : ResultObjectFactory.CreateFailure<int>(ResultCode.Failure, $"{failure.Message} (nach {count} Dateien)");
    }

    public const string NotStorableMessage = "Pfad mit | oder Zeilenumbruch passt nicht in den Papierkorb.";

    /// <summary>Liest die Indexzeile genau so zurueck? Sonst laege die Datei ohne Zeile im Papierkorb und waere nicht wiederherstellbar.</summary>
    public static bool Storable(string path) => Storable(new TrashEntry(Path.GetFileName(path), path, default));

    // ReadIndex trennt an '\n', ParseLine an '|': beides muss die Zeile unveraendert lassen.
    private static bool Storable(TrashEntry entry) =>
        Format(entry) is var line && !line.Contains('\n') && ParseLine(line) is { } back && back.Name == entry.Name && back.OriginalPath == entry.OriginalPath;

    /// <summary>name|urspruenglicher Pfad|UTC-Zeit (ISO 8601); defekte Zeilen null.</summary>
    internal static TrashEntry? ParseLine(string line)
    {
        var parts = line.Split('|');
        if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0 || parts[0].IndexOfAny(['/', '\\']) >= 0) return null;
        if (!DateTime.TryParseExact(parts[2], TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)) return null;
        return new TrashEntry(parts[0], parts[1], time);
    }

    private static string Format(TrashEntry entry) =>
        entry.Name + "|" + entry.OriginalPath + "|" + entry.DeletedUtc.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private ResultErr Change(string name, Func<TrashEntry, ResultErr> step) => StorageLock.Run(() =>
    {
        var names = Names(create: false);
        if (!names.IsOK()) return names.Status;
        var lines = ReadIndex(names.Value);
        if (!lines.IsOK()) return lines.Status;
        int index = lines.Value!.FindIndex(line => string.Equals(line.Name, name, StringComparison.Ordinal));
        if (index < 0) return ResultErr.CreateFailure(ResultCode.NotFound, "Nicht im Papierkorb: " + name);
        var done = step(lines.Value[index]);
        if (!done.IsOK()) return done;
        lines.Value.RemoveAt(index);
        return WriteIndex(lines.Value);
    });

    // Namen im Ordner (ohne Pfad), IndexName immer dabei; fehlt der Ordner: null, mit create wird er angelegt.
    // Ob er fehlt, zeigt die Liste des Benutzerverzeichnisses: Alles laeuft ueber den FileService und damit unter StorageLock.
    private ResultObject<HashSet<string>?> Names(bool create)
    {
        var listed = files.ListEntries(Directory);
        if (!listed.IsOK())
        {
            var homeEntries = files.ListEntries(home);
            if (!homeEntries.IsOK() || Array.Exists(homeEntries.Value!, entry => Path.GetFileName(entry) == FolderName))
                return ResultObjectFactory.CreateFailure<HashSet<string>?>(listed.Status);
            if (!create) return ResultObjectFactory.CreateSuccess<HashSet<string>?>(null);
            var created = files.CreateDirectory(Directory);
            if (!created.IsOK()) return ResultObjectFactory.CreateFailure<HashSet<string>?>(created);
            listed = ResultObjectFactory.CreateSuccess(Array.Empty<string>());
        }
        var names = new HashSet<string>(StringComparer.FromComparison(files.PathComparison)) { IndexName };
        foreach (string entry in listed.Value!) names.Add(Path.GetFileName(entry));
        return ResultObjectFactory.CreateSuccess<HashSet<string>?>(names);
    }

    private ResultObject<List<TrashEntry>> ReadIndex(HashSet<string>? names)
    {
        if (names == null) return ResultObjectFactory.CreateSuccess(new List<TrashEntry>());
        var text = files.ReadText(IndexPath, allowMissing: true);
        if (!text.IsOK()) return ResultObjectFactory.CreateFailure<List<TrashEntry>>(text.Status);
        var lines = new List<TrashEntry>();
        foreach (string line in (text.Value ?? "").Split('\n'))
            if (ParseLine(line.TrimEnd('\r')) is { } entry) lines.Add(entry);
        return ResultObjectFactory.CreateSuccess(lines);
    }

    private ResultErr WriteIndex(List<TrashEntry> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(Format(line)).Append('\n');
        return files.WriteText(IndexPath, text.ToString());
    }

    // "a.txt", "a (2).txt" ... "a (99).txt"; IndexName ist immer belegt.
    private static string? FreeName(string name, HashSet<string> taken)
    {
        if (!taken.Contains(name)) return name;
        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        for (int number = 2; number < 100; number++)
        {
            string candidate = $"{stem} ({number.ToString(CultureInfo.InvariantCulture)}){extension}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.Ordinal);

    private static bool IsBelow(string path, string folder)
    {
        string prefix = Path.TrimEndingDirectorySeparator(folder);
        return path.Length > prefix.Length + 1 && path.StartsWith(prefix, StringComparison.Ordinal)
            && (path[prefix.Length] == '/' || path[prefix.Length] == Path.DirectorySeparatorChar);
    }
}
