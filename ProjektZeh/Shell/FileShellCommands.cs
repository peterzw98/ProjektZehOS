using System.Globalization;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Virtual;

namespace ProjektZeh.Shell;

/// <summary>
/// Verbindet Dateibefehle mit dem wiederverwendbaren Dateidienst.
/// </summary>
internal sealed class FileShellCommands
{
    private readonly FileService files;

    public ShellCommand[] Commands { get; }

    public FileShellCommands(FileService files)
    {
        this.files = files;
        Commands =
        [
            new("pwd", "pwd", "Zeigt das Arbeitsverzeichnis.", false, WriteWorkingDirectory),
            new("cd", "cd <Pfad>", "Wechselt das Arbeitsverzeichnis.", true, ChangeDirectory) { UsesFiles = true },
            new("ls", "ls [Pfad]", "Listet Dateien und Verzeichnisse.", true, ListEntries) { UsesFiles = true },
            new("cat", "cat <Datei>", "Liest eine Textdatei.", true, ReadText) { UsesFiles = true },
            new("mkdir", "mkdir <Pfad>", "Erstellt ein Verzeichnis.", true, CreateDirectory) { UsesFiles = true },
            new("cp", "cp [-r] <Quelle> <Ziel>", "Kopiert eine Datei, mit -r einen Ordner samt Inhalt (hoechstens 500 Eintraege); bestehende Ziele werden abgelehnt.", true, Copy) { UsesFiles = true },
            new("mv", "mv <Quelle> <Ziel>", "Verschiebt eine Datei samt Rechten; kein Ueberschreiben.", true,
                (args, _) => args.Length == 2 ? files.MoveFile(args[0], args[1]) : InvalidArguments("mv <Quelle> <Ziel>")) { UsesFiles = true },
            new("rm", "rm [-r] <Pfad>", "Loescht eine Datei, mit -r einen Ordner samt Inhalt (hoechstens 500 Eintraege, nicht atomar).", true, Remove) { UsesFiles = true },
            new("rmdir", "rmdir <Verzeichnis>", "Loescht ein leeres Verzeichnis.", true,
                (args, _) => args.Length == 1 ? files.DeleteDirectory(args[0]) : InvalidArguments("rmdir <Verzeichnis>")) { UsesFiles = true },
            new("touch", "touch <Datei>", "Erstellt eine leere Datei oder erhaelt vorhandenen Inhalt; Zeitstempel dateisystemabhaengig.", true,
                (args, _) => args.Length == 1 ? files.Touch(args[0]) : InvalidArguments("touch <Datei>")) { UsesFiles = true },
            new("find", "find [Pfad] [Teilname]", "Sucht lesbare Eintraege, maximal 1024; keine Verknuepfungen.", true, Find) { UsesFiles = true },
            new("du", "du [Pfad]", "Summiert lesbare Dateiinhalte in Bytes (maximal 1024 Eintraege).", true, DiskUsage) { UsesFiles = true },
            new("df", "df [Pfad]", "Zeigt tatsaechliche Gesamtkapazitaet und freien Platz in Bytes.", true, DiskFree) { UsesFiles = true },
            new("write", "write <Datei> <Text>", "Ersetzt den Inhalt einer Textdatei.", true, WriteText) { UsesFiles = true }
        ];
    }

    private ResultErr Copy(string[] arguments, ITextOutput output)
    {
        if (arguments.Length != 3 || arguments[0] != "-r")
            return arguments.Length == 2 && !arguments[0].StartsWith('-') ? files.CopyFile(arguments[0], arguments[1])
                : InvalidArguments("cp [-r] <Quelle> <Ziel>");
        return TreeResult(files.CopyTree(arguments[1], arguments[2]), "kopiert", output);
    }

    private ResultErr Remove(string[] arguments, ITextOutput output)
    {
        if (arguments.Length == 2 && arguments[0] == "-r") return TreeResult(files.DeleteTree(arguments[1]), "geloescht", output);
        return arguments.Length == 1 && !arguments[0].StartsWith('-') ? files.DeleteFile(arguments[0]) : InvalidArguments("rm [-r] <Pfad>");
    }

    private static ResultErr TreeResult(ResultObject<int> result, string verb, ITextOutput output)
    {
        if (!result.IsOK()) return result.Status;
        output.WriteLine(result.Value.ToString(CultureInfo.InvariantCulture) + " Eintraege " + verb + ".");
        return ResultErr.CreateSuccess();
    }

    private ResultErr WriteWorkingDirectory(string[] arguments, ITextOutput output)
    {
        output.WriteLine(files.CurrentDirectory);
        return ResultErr.CreateSuccess();
    }

    private ResultErr ChangeDirectory(string[] arguments, ITextOutput output)
    {
        if (arguments.Length != 1)
        {
            return InvalidArguments("cd <Pfad>");
        }

        // Die Navigation laeuft ueber ResolvePath, fuer den /proc, /sys und /dev fremde Mounts sind (Spec E5b/E6b §3a).
        if (files.IsVirtualPath(arguments[0]))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument,
                "cause='VirtualReadOnly' message='/proc, /sys und /dev sind nur lesbar, mit absolutem Pfad: ls /proc, cat /proc/version.'");
        return files.ChangeDirectory(arguments[0]);
    }

    private ResultErr ListEntries(string[] arguments, ITextOutput output)
    {
        if (arguments.Length > 1)
        {
            return InvalidArguments("ls [Pfad]");
        }

        string path = ".";
        if (arguments.Length == 1)
        {
            path = arguments[0];
        }

        if (files.IsVirtualPath(path))
        {
            var listed = files.ListVirtual(path);
            string normalized = VirtualTree.Normalize(path, files.CurrentDirectory);
            // Eine Datei listet sich selbst wie unter Linux; Rechte und Existenz hat ListVirtual davor geprueft.
            if (!listed.IsOK() && VirtualTree.Find(normalized) is { Kind: not VirtualKind.Directory } && listed.Status.Code == ResultCode.InvalidArgument)
            {
                output.WriteLine(normalized);
                return ResultErr.CreateSuccess();
            }
            if (!listed.IsOK()) return listed.Status;
            foreach (var entry in listed.Value!) output.WriteLine(entry.Path);
            return ResultErr.CreateSuccess();
        }

        var result = files.ListEntries(path);
        if (!result.IsOK())
        {
            return result.Status;
        }

        foreach (string entry in result.Value!)
        {
            output.WriteLine(entry);
        }

        return ResultErr.CreateSuccess();
    }

    private ResultErr ReadText(string[] arguments, ITextOutput output)
    {
        if (arguments.Length != 1)
        {
            return InvalidArguments("cat <Datei>");
        }

        var result = files.ReadTextOrVirtual(arguments[0]);
        if (!result.IsOK())
        {
            return result.Status;
        }

        // Inhalt unveraendert weiterreichen: WriteLine haengte jeder Datei in Pipe und Umleitung einen Umbruch an.
        if (output is IRawTextOutput raw) raw.WriteRaw(result.Value!); else output.WriteLine(result.Value!);
        return ResultErr.CreateSuccess();
    }

    private ResultErr CreateDirectory(string[] arguments, ITextOutput output)
    {
        if (arguments.Length != 1)
        {
            return InvalidArguments("mkdir <Pfad>");
        }

        return files.CreateDirectory(arguments[0]);
    }

    private ResultErr WriteText(string[] arguments, ITextOutput output)
    {
        if (arguments.Length < 2)
        {
            return InvalidArguments("write <Datei> <Text>");
        }

        return files.WriteText(arguments[0], string.Join(" ", arguments, 1, arguments.Length - 1));
    }

    private ResultErr Find(string[] arguments, ITextOutput output)
    {
        if (arguments.Length > 2) return InvalidArguments("find [Pfad] [Teilname]");
        var result = files.FindEntries(arguments.Length > 0 ? arguments[0] : ".", arguments.Length > 1 ? arguments[1] : "");
        if (!result.IsOK()) return result.Status;
        foreach (var entry in result.Value!) output.WriteLine(entry.Path);
        return ResultErr.CreateSuccess();
    }

    private ResultErr DiskUsage(string[] arguments, ITextOutput output)
    {
        if (arguments.Length > 1) return InvalidArguments("du [Pfad]");
        string path = arguments.Length == 1 ? arguments[0] : ".";
        var result = files.GetDirectorySize(path);
        if (!result.IsOK()) return result.Status;
        output.WriteLine(result.Value.ToString(CultureInfo.InvariantCulture) + " Bytes " + path);
        return ResultErr.CreateSuccess();
    }

    private ResultErr DiskFree(string[] arguments, ITextOutput output)
    {
        if (arguments.Length > 1) return InvalidArguments("df [Pfad]");
        var result = files.GetDiskSpace(arguments.Length == 1 ? arguments[0] : ".");
        if (!result.IsOK()) return result.Status;
        output.WriteLine("Gesamt: " + result.Value.TotalBytes.ToString(CultureInfo.InvariantCulture) + " Bytes; frei: " +
            result.Value.AvailableBytes.ToString(CultureInfo.InvariantCulture) + " Bytes");
        return ResultErr.CreateSuccess();
    }
    private static ResultErr InvalidArguments(string usage)
    {
        return ResultErr.CreateFailure(ResultCode.InvalidArgument,
            $"cause='InvalidArguments' message='Verwendung: {usage}'");
    }
}
