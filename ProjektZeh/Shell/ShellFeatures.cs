using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;

namespace ProjektZeh.Shell;

internal sealed partial class ShellService
{
    internal const int MaximumOutputLength = FileService.MaximumTextLength;
    private readonly FileService? files;
    private readonly Func<string>? getDate;
    private readonly Func<string>? getMemory;
    private const int MaximumAliases = 32;
    private sealed class AliasState
    {
        public Dictionary<string, string[]> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Loaded { get; set; }
    }
    private volatile AliasState aliasState = new();
    private Dictionary<string, string[]> aliases => aliasState.Items;
    // Wird beim Kontowechsel ersetzt statt geleert: history | grep liest auf dem Worker eine feste Liste.
    private List<string> history = [];
    private readonly Func<int>? getSessionGeneration;
    private int sessionGeneration;
    public int SessionGeneration { get { SyncIdentity(); return sessionGeneration; } }
    private void SyncIdentity()
    {
        int current = getSessionGeneration?.Invoke() ?? sessionGeneration;
        if (current == sessionGeneration) return;
        sessionGeneration = current; history = []; aliasState = new(); DismissPager(); CancelSecretInput(); DropFileWork();
    }
    public IReadOnlyList<string> History { get { SyncIdentity(); return history.AsReadOnly(); } }

    private ShellCommand[] CreateFeatureCommands() =>
    [
        new("head", "head [-n Anzahl] [Datei]", "Zeigt die ersten Zeilen (Standard: 10).", true, (a,o) => Filter("head",a,o)) { UsesFiles = true },
        new("tail", "tail [-n Anzahl] [Datei]", "Zeigt die letzten Zeilen (Standard: 10).", true, (a,o) => Filter("tail",a,o)) { UsesFiles = true },
        new("grep", "grep [-i] <Text> [Datei]", "Sucht Zeilen mit einem festen Teiltext.", true, (a,o) => Filter("grep",a,o)) { UsesFiles = true },
        new("wc", "wc [-l|-w|-c] [Datei]", "Zaehlt Zeilen, Woerter und Zeichen (keine Bytes).", true, (a,o) => Filter("wc",a,o)) { UsesFiles = true },
        new("sort", "sort [Datei]", "Sortiert Zeilen ordinal.", true, (a,o) => Filter("sort",a,o)) { UsesFiles = true },
        new("uniq", "uniq [Datei]", "Entfernt benachbarte gleiche Zeilen.", true, (a,o) => Filter("uniq",a,o)) { UsesFiles = true },
        new("less", "less [Datei]", "Pager: Pfeile/Bildtasten, Leertaste, q zum Schliessen.", true, (a,o) => Filter("less",a,o)) { UsesFiles = true },
        new("history", "history", "Zeigt den sitzungslokalen Verlauf (32 Befehle).", false, WriteHistory),
        new("alias", "alias [Name=Befehl ...]", "Listet oder definiert Argumentaliase (bis zu 32).", true, SetAlias),
        new("unalias", "unalias <Name>", "Entfernt einen Alias.", true, Unalias),
        new("date", "date", "Zeigt die Ortszeit (MEZ/MESZ) aus der UTC-Hardwareuhr.", false, (_,o) => o.WriteLine(getDate?.Invoke() ?? FormatLocalNow())),
        new("uname", "uname", "Zeigt Kernel und Architektur.", false, (_,o) => o.WriteLine("ZehOS x64 Cosmos Gen3")),
        new("free", "free", "Zeigt die verfuegbaren Speicherangaben.", false, (_,o) => o.WriteLine(getMemory?.Invoke() ?? "Speicherangaben sind nicht verfuegbar.")),
        new("exit", "exit", "Schliesst diese Terminalsitzung; Textshell bleibt bedienbar.", false, (_,_) => ExitRequested = true)
    ];

    private ResultErr ExecuteFeatures(string? line, ITextOutput? output)
    {
        if (output == null) return ResultErr.CreateFailure(ResultCode.MissingArgument, "Das Ausgabeziel fehlt.");
        if (string.IsNullOrWhiteSpace(line)) return ResultErr.CreateSuccess();
        if (line.Length > 66560) return Invalid("Befehlszeile ist zu lang.");
        var stages = new List<string>();
        int start = 0; bool quoted = false; string? target = null; bool append = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') { quoted = !quoted; continue; }
            if (quoted || c is not ('|' or '>')) continue;
            stages.Add(line[start..i]);
            if (c == '|') { start = i + 1; continue; }
            append = i + 1 < line.Length && line[i + 1] == '>';
            var parsedTarget = CommandLineParser.Parse(line[(i + (append ? 2 : 1))..]);
            if (!parsedTarget.IsOK()) return parsedTarget.Status;
            if (parsedTarget.Value!.Length != 1) return Invalid("Umleitung braucht genau einen Dateipfad.");
            target = parsedTarget.Value[0];
            // Operatoren im Ziel muessen zitiert sein; weitere Umleitungen sind nicht unterstuetzt.
            bool targetQuoted = false;
            foreach (char tc in line[(i + (append ? 2 : 1))..])
            {
                if (tc == '"') targetQuoted = !targetQuoted;
                else if (!targetQuoted && tc is '|' or '>') return Invalid("Nur eine abschliessende Umleitung ist erlaubt.");
            }
            start = line.Length;
            break;
        }
        if (target == null) stages.Add(line[start..]);
        if (stages.Count > 16) return Invalid("Eine Pipeline darf hoechstens 16 Stufen enthalten.");
        var expanded = new List<string[]>(); bool sensitive = false;
        foreach (string stage in stages)
        {
            var parsed = CommandLineParser.Parse(stage);
            if (!parsed.IsOK()) return parsed.Status;
            if (parsed.Value!.Length == 0) return Invalid("Leere Pipelinestufe.");
            var resolved = ExpandAliases(parsed.Value);
            if (!resolved.IsOK()) return resolved.Status;
            var tokens = resolved.Value!;
            sensitive |= IsSensitiveCommand(tokens[0]);
            expanded.Add(tokens);
        }
        if (sensitive && (expanded.Count != 1 || target != null)) return Invalid("Kontobefehle sind nur ohne Pipe oder Umleitung erlaubt.");
        for (int i = 0; i < expanded.Count; i++)
            if (expanded[i][0].Equals("less", StringComparison.OrdinalIgnoreCase) && (i != expanded.Count - 1 || target != null))
                return Invalid("less muss die letzte Stufe ohne Umleitung sein.");
        if (expanded.Count > 1 || target != null)
            foreach (var tokens in expanded)
                if (!IsPipelineCommand(tokens[0])) return Invalid("Dieser Befehl kann nicht in einer Pipeline ausgefuehrt werden: " + tokens[0]);
        if (target != null && files == null) return Invalid("Dateidienst ist nicht verfuegbar.");
        if (!sensitive && !string.Equals(expanded[0][0], "alias", StringComparison.OrdinalIgnoreCase))
        {
            if (history.Count == 0 || history[^1] != line)
            {
                if (history.Count == 32) history.RemoveAt(0);
                history.Add(line);
            }
        }
        // Alle Stufen vor der ersten Ausfuehrung suchen und freigeben: danach laeuft die Kette eventuell neben der Ereignisschleife.
        var commandStages = new List<(ShellCommand Command, string[] Arguments)>();
        bool usesFiles = target != null;
        foreach (var tokens in expanded)
        {
            ShellCommand? found = FindCommand(tokens[0]);
            if (found == null) return ResultErr.CreateFailure(ResultCode.NotFound,
                $"cause='UnknownCommand' message='Unbekannter Befehl: {tokens[0]}. Hilfe: help.'");
            var allowed = authorize?.Invoke(found.Name) ?? ResultErr.CreateSuccess();
            if (!allowed.IsOK()) return allowed;
            usesFiles |= found.UsesFiles;
            commandStages.Add((found, tokens[1..]));
        }
        // Kennwortdialoge muessen ihr urspruengliches Ausgabeziel behalten.
        if (sensitive) return commandStages[0].Command.Execute(commandStages[0].Arguments, output);
        if (usesFiles && runsFilesInBackground) return StartFileWork(commandStages, target, append, output);
        var display = new BoundedOutput(output);
        var result = RunStages(commandStages, target, append, display);
        if (result.IsOK() && display.Pager != null) PagerText = display.Pager;
        return result;
    }

    /// <summary>Fuehrt die Stufen aus; laeuft auch auf dem Datei-Worker und beruehrt deshalb weder Terminal noch Pager der Shell.</summary>
    private ResultErr RunStages(List<(ShellCommand Command, string[] Arguments)> stages, string? target, bool append, BoundedOutput display)
    {
        string? input = null;
        for (int index = 0; index < stages.Count; index++)
        {
            var captured = new BoundedOutput(stages.Count == 1 && target == null ? display : null, input);
            var result = stages[index].Command.Execute(stages[index].Arguments, captured);
            if (!result.IsOK()) return result;
            if (captured.Overflow) return Invalid("Ausgabe ist auf 65536 Zeichen begrenzt.");
            input = captured.Text;
            if (index != stages.Count - 1) continue;
            if (target != null) return Redirect(target, append, input);
            display.Pager = captured.Pager;
            if (stages.Count == 1) return result;
            if (captured.Cleared) display.Clear();
            foreach (string item in captured.Lines) display.WriteLine(item);
        }
        return ResultErr.CreateSuccess();
    }

    private ResultErr Redirect(string target, bool append, string input)
    {
        // Nur /dev/null nimmt Umleitungen an (verworfen); /proc und /sys lehnt WriteNull als nur lesbar ab.
        if (files!.IsVirtualPath(target)) return files.WriteNull(target);
        if (!append) return files.WriteText(target, input);
        // Lesen und Schreiben am Stueck: Ein zweites Terminal, das an dieselbe Datei anhaengt, verloere sonst seine Zeile.
        return StorageLock.Run(() =>
        {
            var existing = files.ReadText(target, true);
            if (!existing.IsOK()) return existing.Status;
            if ((existing.Value?.Length ?? 0) + input.Length > MaximumOutputLength) return Invalid("Datei ist zu gross.");
            return files.WriteText(target, existing.Value + input);
        });
    }

    private ResultObject<string[]> ExpandAliases(string[] tokens)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Systembefehle sind nie ersetzbar (und laden vorher keine Aliasdatei, siehe IsSystemLine).
        while (!IsSystemCommand(tokens[0]) && aliases.TryGetValue(tokens[0], out var replacement))
        {
            if (!visited.Add(tokens[0]) || visited.Count > 16)
                return ResultObjectFactory.CreateFailure<string[]>(Invalid("Aliaszyklus oder zu tiefe Verschachtelung."));
            tokens = [.. replacement, .. tokens[1..]];
        }
        return ResultObjectFactory.CreateSuccess(tokens);
    }

    public bool CanRemember(string line)
    {
        SyncIdentity();
        // Eingaben an ein laufendes Programm gehoeren nicht in den Shellverlauf.
        if (MasksInput || IsBusy || foreground is { CanDetach: true }) return false;
        var remembered = new StringBuilder(line.Length);
        bool quoted = false;
        foreach (char character in line)
        {
            if (character == '"') quoted = !quoted;
            remembered.Append(!quoted && character is '|' or '>' ? ' ' : character);
        }
        var parsed = CommandLineParser.Parse(remembered.ToString());
        if (!parsed.IsOK()) return false;
        foreach (string token in parsed.Value!)
        {
            if (IsSensitiveCommand(token) || token.Equals("alias", StringComparison.OrdinalIgnoreCase)) return false;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string name = token;
            while (aliases.TryGetValue(name, out var replacement))
            {
                if (!visited.Add(name)) return false;
                name = replacement[0];
                if (IsSensitiveCommand(name)) return false;
            }
        }
        return true;
    }

    internal static bool IsSystemCommand(string name) =>
        name.Equals("shutdown", StringComparison.OrdinalIgnoreCase) || name.Equals("reboot", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("logout", StringComparison.OrdinalIgnoreCase) || name.Equals("exit", StringComparison.OrdinalIgnoreCase);

    // Erstes Wort der Zeile ist ein Systembefehl: Aliasdatei nicht laden, sonst wartet er auf den StorageLock einer laufenden Dateiarbeit.
    private static bool IsSystemLine(string line) =>
        CommandLineParser.Parse(line) is { } p && p.IsOK() && p.Value!.Length > 0 && IsSystemCommand(p.Value[0]);

    internal static bool IsSensitiveCommand(string name) =>
        name.Equals("login", StringComparison.OrdinalIgnoreCase) || name.Equals("logout", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("passwd", StringComparison.OrdinalIgnoreCase) || name.Equals("user", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("security", StringComparison.OrdinalIgnoreCase);

    private static bool IsPipelineCommand(string name)
    {
        foreach (string supported in new[] { "echo", "cat", "pwd", "ls", "dir", "head", "tail", "grep", "wc", "sort", "uniq", "less", "history", "date", "uname", "free", "help", "about", "version", "uptime", "log", "find", "df", "du", "whoami" })
            if (name.Equals(supported, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private sealed class BoundedOutput(ITextOutput? forward = null, string? input = null) : IRawTextOutput
    {
        /// <summary>Ausgabe der vorigen Pipelinestufe; null ohne Pipe.</summary>
        public string? Input { get; } = input;
        /// <summary>Text fuer den Pager (less); die Ereignisschleife zeigt ihn erst nach Erfolg.</summary>
        public string? Pager { get; set; }
        public List<string> Lines { get; } = [];
        public bool Overflow { get; private set; }
        public bool Cleared { get; private set; }
        private int length;
        private bool unterminated;
        public string Text => Lines.Count == 0 ? "" : string.Join("\n", Lines) + (unterminated ? "" : "\n");
        // Roher Inhalt: ein vorhandener Schlussumbruch bleibt erhalten, ein fehlender wird nicht ergaenzt.
        public void WriteRaw(string text)
        {
            // Direkte Anzeige bleibt zeilenweise: der Terminal-Prompt steht danach auf einer eigenen Zeile.
            if (forward != null) { WriteLine(text); return; }
            if (text.Length == 0) return;
            bool terminated = text.EndsWith('\n');
            WriteLine(terminated ? text[..^1] : text);
            unterminated = !terminated && !Overflow;
        }
        public void WriteLine(string text)
        {
            unterminated = false;
            if (Overflow) return;
            if (text.Length + 1 > MaximumOutputLength - length) { Overflow = true; return; }
            length += text.Length + 1;
            if (forward != null) forward.WriteLine(text); else Lines.Add(text);
        }
        public void Clear() { Cleared = true; Lines.Clear(); length = 0; forward?.Clear(); }
    }

    private ResultErr SetAlias(string[] arguments, ITextOutput output)
    {
        if (AliasesPending()) return AliasesPendingError();
        if (arguments.Length == 0)
        {
            foreach (var alias in aliases) output.WriteLine(alias.Key + "=" + string.Join(" ", alias.Value));
            return ResultErr.CreateSuccess();
        }
        var parsed = ParseAlias(arguments[0]);
        if (!parsed.IsOK()) return parsed.Status;
        var (name, tokens) = parsed.Value;
        var state = aliasState;
        if (state.Items.Count == MaximumAliases && !state.Items.ContainsKey(name)) return Invalid("Hoechstens 32 Aliase pro Sitzung.");
        string[] replacement = [.. tokens, .. arguments[1..]];
        state.Items[name] = replacement;
        PersistAlias(state, name, replacement, output);
        return ResultErr.CreateSuccess();
    }

    // Ungeladene Aliase (Sperre war belegt): Liste/Aenderung waere unvollstaendig.
    private bool AliasesPending() => !aliasState.Loaded && AliasPath(aliasState) != null;
    private static ResultErr AliasesPendingError() => ResultErr.CreateFailure(ResultCode.Failure, "Aliase werden geladen, bitte wiederholen.");

    private ResultErr Unalias(string[] arguments, ITextOutput output)
    {
        if (arguments.Length != 1) return Invalid("Verwendung: unalias <Name>");
        if (AliasesPending()) return AliasesPendingError();
        string name = arguments[0];
        var state = aliasState;
        if (!state.Items.Remove(name)) return ResultErr.CreateFailure(ResultCode.NotFound, "Unbekannter Alias: " + name);
        PersistAlias(state, name, null, output);
        return ResultErr.CreateSuccess();
    }

    private static ResultObject<(string Name, string[] Tokens)> ParseAlias(string assignment)
    {
        int equals = assignment.IndexOf('=');
        if (equals < 1) return ResultObjectFactory.CreateFailure<(string, string[])>(Invalid("Verwendung: alias Name=Befehl [Argumente ...]"));
        string name = assignment[..equals];
        if (string.Equals(name, "unalias", StringComparison.OrdinalIgnoreCase))
            return ResultObjectFactory.CreateFailure<(string, string[])>(Invalid("Der Befehl unalias kann nicht als Aliasname verwendet werden."));
        if (IsSystemCommand(name))
            return ResultObjectFactory.CreateFailure<(string, string[])>(Invalid("Systembefehle (shutdown, reboot, logout, exit) koennen nicht als Aliasname verwendet werden."));
        foreach (char character in name)
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
                return ResultObjectFactory.CreateFailure<(string, string[])>(Invalid("Ungueltiger Aliasname."));
        var parsed = CommandLineParser.Parse(assignment[(equals + 1)..]);
        if (!parsed.IsOK()) return ResultObjectFactory.CreateFailure<(string, string[])>(parsed.Status);
        if (parsed.Value!.Length == 0 || parsed.Value[0].Length == 0)
            return ResultObjectFactory.CreateFailure<(string, string[])>(Invalid("Aliasbefehl fehlt."));
        return ResultObjectFactory.CreateSuccess((name, parsed.Value));
    }

    private string? AliasPath(AliasState state) =>
        ReferenceEquals(state, aliasState) && (getSessionGeneration?.Invoke() ?? sessionGeneration) == sessionGeneration &&
        files?.Session?.HomeDirectory is { Length: > 0 } home ? Path.Combine(home, ".aliases") : null;

    private bool TryLoadAliases(string line, ITextOutput? output = null, bool queued = false)
    {
        if (IsSystemLine(line)) return true;
        // Erst beim Ausfuehren einer Zeile laden. SyncIdentity darf auch auf einem Worker laufen.
        var state = aliasState;
        if (state.Loaded) return true;
        if (AliasPath(state) is not string path) return true;
        // Nie auf den StorageLock warten: ohne Sperre laeuft die Zeile unaliased, Loaded bleibt false, das Laden folgt bei der naechsten Zeile.
        // Queue-Zeile (Poll): nicht unaliased ausfuehren, sie bleibt vorne und wird spaeter erneut versucht.
        if (!StorageLock.TryEnter(out var scope)) return !queued;
        using (scope)
        {
            if (AliasPath(state) != path) return false;
            var read = ReadAliasFile(path, null, out bool overflow);
            state.Loaded = true;
            if (!read.IsOK() && read.Status.Code != ResultCode.NotFound) output?.WriteLine("Warnung: ~/.aliases konnte nicht gelesen werden, Aliase fehlen. " + read.Status.Message);
            else if (read.IsOK())
            {
                if (overflow) output?.WriteLine("Warnung: ~/.aliases enthaelt mehr als 32 Aliase, die uebrigen werden nicht geladen.");
                foreach (var (name, tokens) in read.Value!)
                    if (!TargetsSensitive(read.Value!, tokens[0])) state.Items.TryAdd(name, tokens);
            }
        }
        return true;
    }

    private ResultObject<Dictionary<string, string[]>> ReadAliasFile(string path, List<string>? others, out bool overflow)
    {
        overflow = false;
        var read = files!.ReadText(path, allowMissing: true, allowMissingDirectory: true);
        if (!read.IsOK()) return ResultObjectFactory.CreateFailure<Dictionary<string, string[]>>(read.Status);
        var saved = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        int valid = 0;
        foreach (string line in read.Value?.Split('\n') ?? [])
        {
            string text = line.TrimEnd('\r');
            var parsed = ParseAlias(text);
            // Kommentare und ungueltige Zeilen bleiben beim Zurueckschreiben erhalten.
            if (!parsed.IsOK() || valid == MaximumAliases)
            {
                if (parsed.IsOK()) overflow = true;
                if (text.Length > 0) others?.Add(text);
                continue;
            }
            var (name, tokens) = parsed.Value;
            saved[name] = tokens;
            valid++;
        }
        return ResultObjectFactory.CreateSuccess(saved);
    }

    private void PersistAlias(AliasState state, string name, string[]? replacement, ITextOutput output)
    {
        if (AliasPath(state) is not string path) return;
        if (fileJob is { IsBusy: true })
        {
            output.WriteLine("Warnung: Aliase konnten nicht gespeichert werden. Dateiauftrag laeuft.");
            return;
        }
        var result = StorageLock.Run(WriteUpdate);
        if (!result.IsOK()) output.WriteLine("Warnung: Aliase konnten nicht gespeichert werden. " + result.Message);

        // Zwei Terminals desselben Kontos duerfen einander keine zwischenzeitlich gespeicherten Aliase ueberschreiben.
        ResultErr WriteUpdate()
        {
            if (AliasPath(state) != path) return Invalid("Anmeldung hat sich geaendert.");
            var others = new List<string>();
            var read = ReadAliasFile(path, others, out _);
            if (!read.IsOK()) return read.Status;
            var saved = read.Value!;
            if (replacement is null || TargetsSensitive(state.Items, replacement[0])) saved.Remove(name);
            else saved[name] = replacement;
            var content = new StringBuilder();
            foreach (string other in others) content.Append(other).Append('\n');
            int count = 0;
            foreach (var (key, tokens) in saved)
            {
                // Handgeschriebene Zeilen auf sensible Befehle bleiben erhalten (werden beim Laden ohnehin ignoriert).
                if (++count > MaximumAliases) return Invalid("Hoechstens 32 gespeicherte Aliase.");
                content.Append(key).Append('=');
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (i > 0) content.Append(' ');
                    if (!AppendAliasToken(content, tokens[i])) return Invalid("Aliasargument ist nicht speicherbar.");
                }
                content.Append('\n');
            }
            return files!.WriteText(path, content.ToString());
        }
    }

    private static bool AppendAliasToken(StringBuilder content, string token)
    {
        bool quoted = token.Length == 0;
        foreach (char character in token)
        {
            if (character is '"' or '\r' or '\n') return false;
            quoted |= char.IsWhiteSpace(character);
        }
        if (quoted) content.Append('"');
        content.Append(token);
        if (quoted) content.Append('"');
        return true;
    }

    private static bool TargetsSensitive(Dictionary<string, string[]> items, string command)
    {
        // Ein Pfad durch die Tabelle ist nach ihrer Groesse entweder beendet oder zyklisch.
        for (int depth = 0; depth <= items.Count; depth++)
        {
            if (IsSensitiveCommand(command)) return true;
            if (!items.TryGetValue(command, out var replacement)) return false;
            command = replacement[0];
        }
        return false;
    }

    private void WriteHistory(string[] arguments, ITextOutput output)
    {
        var lines = history;
        for (int i = 0; i < lines.Count; i++) output.WriteLine($"{i + 1}  {lines[i]}");
    }

    private ResultErr Filter(string command, string[] arguments, ITextOutput output)
    {
        // Filter laufen nur als Stufe von RunStages.
        var stage = (BoundedOutput)output;
        int count = 10, position = 0; bool ignoreCase = false; string mode = ""; string pattern = "";
        if (command is "head" or "tail" && arguments.Length > 0 && arguments[0] == "-n")
        {
            if (arguments.Length < 2 || !int.TryParse(arguments[1], out count) || count < 0 || count > MaximumOutputLength) return Invalid("Verwendung: " + command + " [-n 0..65536] [Datei]");
            position = 2;
        }
        if (command == "grep")
        {
            if (arguments.Length > 0 && arguments[0] == "-i") { ignoreCase = true; position++; }
            if (position >= arguments.Length) return Invalid("grep braucht einen Suchtext.");
            pattern = arguments[position++];
        }
        if (command == "wc" && arguments.Length > 0 && arguments[0].StartsWith('-'))
        {
            mode = arguments[position++];
            if (mode is not ("-l" or "-w" or "-c")) return Invalid("wc kennt nur -l, -w und -c.");
        }
        if (arguments.Length - position > 1) return Invalid("Genau eine Datei oder Pipe als Eingabe verwenden.");
        string text;
        if (position < arguments.Length)
        {
            if (stage.Input != null) return Invalid("Datei und Pipe nicht gleichzeitig verwenden.");
            if (files == null) return Invalid("Dateidienst ist nicht verfuegbar.");
            var read = files.ReadTextOrVirtual(arguments[position]);
            if (!read.IsOK()) return read.Status;
            text = read.Value!;
        }
        else if (stage.Input != null) text = stage.Input;
        else return Invalid("Eine Datei oder Pipeline als Eingabe fehlt.");
        if (text.Length > MaximumOutputLength) return Invalid("Eingabe ist zu gross.");
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        // Nur den letzten Zeilentrenner entfernen: weitere leere Zeilen sind Nutzdaten.
        string[] lines = normalized.Length == 0 ? [] : (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');
        if (command == "less") { stage.Pager = normalized; return ResultErr.CreateSuccess(); }
        if (command == "wc")
        {
            int words = 0; bool inWord = false;
            int lineCount = 0;
            foreach (char c in normalized) if (c == '\n') lineCount++;
            foreach (char c in text) { if (char.IsWhiteSpace(c)) inWord = false; else if (!inWord) { words++; inWord = true; } }
            output.WriteLine(mode switch { "-l" => lineCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "-w" => words.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c" => text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => $"{lineCount} {words} {text.Length}" });
            return ResultErr.CreateSuccess();
        }
        if (command == "sort") Array.Sort(lines, StringComparer.Ordinal);
        int begin = command == "tail" ? Math.Max(0, lines.Length - count) : 0;
        int end = command == "head" ? Math.Min(count, lines.Length) : lines.Length;
        for (int i = begin; i < end; i++)
        {
            if (command == "grep" && !lines[i].Contains(pattern, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
            if (command == "uniq" && i > 0 && lines[i] == lines[i - 1]) continue;
            output.WriteLine(lines[i]);
        }
        return ResultErr.CreateSuccess();
    }

    /// <summary>
    /// Ergaenzt das Wort am Cursor. <paramref name="apply"/> bekommt die ergaenzte Zeile und bei mehrdeutigem Rest alle Treffer; fuer
    /// Pfade kommt der Aufruf erst aus <see cref="Poll"/> (#926), bis dahin kann der Benutzer weitergetippt haben. Ohne Treffer kein Aufruf.
    /// </summary>
    public void Complete(string line, int cursor, Action<string, List<string>> apply)
    {
        SyncIdentity();
        if (MasksInput || IsBusy || cursor < 0 || cursor > line.Length || line.Length > 66560) return;
        if (fileJob is { IsBusy: true })
        {
            // Dieselbe Anfrage (Tab gehalten) laesst die Suche laufen, eine neue loest sie ab.
            if (foreground != null || staleFileWork || queuedLines.Count > 0 || completionRequest == (line, cursor)) return;
            completionRequest = (line, cursor);
            nextCompletion = () => Complete(line, cursor, apply);
            fileJob.Cancel();
            return;
        }
        string prefix = line[..cursor];
        var parsed = CommandLineParser.Parse(prefix);
        // Unvollstaendige Quotes werden nur fuer die Vervollstaendigung geschlossen.
        bool insideQuote = false;
        foreach (char c in prefix) if (c == '"') insideQuote = !insideQuote;
        if (insideQuote) parsed = CommandLineParser.Parse(prefix + '"');
        if (!parsed.IsOK()) return;
        if (parsed.Value!.Length > 0)
        {
            string name = parsed.Value[0];
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (aliases.TryGetValue(name, out var replacement))
            {
                if (!visited.Add(name)) return;
                name = replacement[0];
            }
            if (IsSensitiveCommand(name)) return;
        }
        int start = 0; bool tokenQuote = false;
        for (int i = 0; i < cursor; i++)
        {
            if (line[i] == '"') tokenQuote = !tokenQuote;
            else if (!tokenQuote && (char.IsWhiteSpace(line[i]) || line[i] is '|' or '>')) start = i + 1;
        }
        bool quoted = start < cursor && line[start] == '"';
        if (quoted) start++;
        string fragment = line[start..cursor];
        bool hadClosingQuote = quoted && !insideQuote && fragment.EndsWith('"');
        if (hadClosingQuote) fragment = fragment[..^1];
        var candidates = new List<string>();
        bool commandPosition = start == 0 || (quoted && start == 1) || prefix[..Math.Max(0, start - (quoted ? 1 : 0))].TrimEnd().EndsWith('|');
        if (commandPosition)
        {
            foreach (var command in commands)
                if (command.Name.StartsWith(fragment, StringComparison.OrdinalIgnoreCase) &&
                    (authorize?.Invoke(command.Name).IsOK() ?? true)) candidates.Add(command.Name);
            foreach (string alias in aliases.Keys)
                if (alias.StartsWith(fragment, StringComparison.OrdinalIgnoreCase)) candidates.Add(alias);
            Finish();
        }
        else if (fileJob != null)
        {
            int slash = Math.Max(fragment.LastIndexOf('/'), fragment.LastIndexOf('\\'));
            string directory = slash >= 0 ? fragment[..(slash + 1)] : "";
            string name = fragment[(slash + 1)..];
            completionRequest = (line, cursor);
            // Scheitert Start oder die Suche, bleibt die Zeile wie bei fehlenden Treffern unveraendert.
            _ = fileJob.Start("Vervollstaendigung", () => files!.CompleteNames(directory.Length == 0 ? "." : directory, name),
                found =>
                {
                    if (!found.IsOK()) return;
                    foreach (var entry in found.Value!)
                        candidates.Add(directory + Path.GetFileName(entry.Path.TrimEnd('/', '\\')) + (entry.IsDirectory ? "/" : ""));
                    Finish();
                }, _ => { });
        }

        void Finish()
        {
            if (candidates.Count == 0) return;
            string common = candidates[0];
            foreach (string candidate in candidates)
            {
                int length = 0;
                while (length < common.Length && length < candidate.Length && char.ToUpperInvariant(common[length]) == char.ToUpperInvariant(candidate[length])) length++;
                common = common[..length];
            }
            if (common.Length <= fragment.Length)
            {
                if (candidates.Count == 1) return;
                candidates.Sort(StringComparer.OrdinalIgnoreCase);
                apply(line, candidates);
                return;
            }
            if (!quoted && common.Contains(' ')) common = '"' + common + '"';
            if (hadClosingQuote || (quoted && insideQuote && candidates.Count == 1 && !common.EndsWith('/') &&
                (cursor == line.Length || line[cursor] != '"'))) common += '"';
            string completed = line[..start] + common + line[cursor..];
            if (completed.Length <= 66560) apply(completed, []);
        }
    }

    /// <summary>Ordnet Treffer spaltenweise wie bash/zsh an; sehr lange Listen werden gekuerzt.</summary>
    internal static List<string> FormatAlternatives(List<string> names, int columns)
    {
        const int Limit = 96;
        var lines = new List<string>();
        int width = 1;
        foreach (string name in names) width = Math.Max(width, Math.Min(name.Length, columns) + 2);
        int perLine = Math.Max(1, columns / width);
        var line = new System.Text.StringBuilder();
        for (int index = 0; index < Math.Min(Limit, names.Count); index++)
        {
            line.Append(names[index].PadRight(width));
            if ((index + 1) % perLine != 0) continue;
            lines.Add(line.ToString().TrimEnd());
            line.Clear();
        }
        if (line.Length > 0) lines.Add(line.ToString().TrimEnd());
        if (names.Count > Limit) lines.Add($"... und {names.Count - Limit} weitere");
        return lines;
    }

    private static string FormatLocalNow()
    {
        var (time, zone) = LocalTime.FromUtc(ProjektZeh.SystemServices.SystemClock.UtcNow);
        return time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " " + zone;
    }

    private static ResultErr Invalid(string message) => ResultErr.CreateFailure(ResultCode.InvalidArgument, message);
}
