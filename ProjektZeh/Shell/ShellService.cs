using System;
using ProjektZeh.Storage;
using ProjektZeh.Security;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.SystemServices;
using ProjektZeh.Graphics;

namespace ProjektZeh.Shell;

/// <summary>
/// Wertet Shellbefehle unabhaengig von der Benutzeroberflaeche aus.
/// </summary>
internal sealed partial class ShellService
{
    public string CurrentDirectory => files?.CurrentDirectory ?? "";
    /// <summary>Setzt das Arbeitsverzeichnis (nach Anmeldung auf das Home, wie der login-Befehl).</summary>
    public void ResetDirectory(string directory) => files?.ResetDirectory(directory);
    public bool ExitRequested { get; private set; }
    public string? PagerText { get; private set; }
    public void DismissPager() => PagerText = null;
    public void ResetExitRequest() => ExitRequested = false;
    private readonly ShellCommand[] commands;
    private readonly FileJob? fileJob;
    private readonly bool runsFilesInBackground;
    private readonly SystemLog? systemLog;
    private readonly Func<long?>? getUptimeMilliseconds;
    private readonly string? version;
    private readonly Func<string, ResultErr>? authorize;
    private Func<string, Func<Func<ResultErr>>>? secretInput;
    /// <summary>Kennwortbaustein mit Worker und Grenze, den alle Shells, die Anmeldung und die Einstellungsseiten teilen (SK).</summary>
    internal PasswordJobs Passwords { get; set; } = PasswordJobs.Shared;
    private PasswordJob? passwordJob;
    private bool closed;
    internal Action? OnClose { get; set; }
    internal Func<string?>? TakeJobResult { get; set; }
    internal Func<string?>? TakeJobProgress { get; set; }
    internal Func<ITextOutput, bool>? InterruptJob { get; set; }
    public bool IsSecretInput => secretInput != null;
    public bool IsBusy => passwordJob != null;

    public bool TryInterrupt(ITextOutput output)
    {
        if (!closed && foreground != null)
        {
            InterruptForeground(output);
            return true;
        }
        // Zeilen warten auch ohne Vordergrund: unter dem Pager, auf eine Tab-Suche oder einen Auftrag der vorigen Anmeldung.
        if (!closed && queuedLines.Count > 0)
        {
            ClearQueue();
            output.WriteLine("^C");
            return true;
        }
        return !closed && !IsSecretInput && InterruptJob?.Invoke(output) == true;
    }

    public void BeginSecretInput(Func<string, Func<Func<ResultErr>>> prepare) => secretInput = prepare;

    /// <summary>Verwirft eine noch nicht beantwortete Kennwortabfrage, etwa bei Abmeldung oder neuer Anmeldung.</summary>
    public void CancelSecretInput() => secretInput = null;

    public bool Poll(ITextOutput output)
    {
        SyncIdentity();
        bool written = PollFiles(output);
        written |= PollForeground(output);
        if (!closed && TakeJobProgress?.Invoke() is string progress)
        {
            if (output is IProgressOutput live) live.WriteProgress(progress);
            else output.WriteLine(progress);
            written = true;
        }
        while (!closed && TakeJobResult?.Invoke() is string text)
        {
            output.WriteLine(text);
            written = true;
        }
        if (passwordJob is not { IsComplete: true } job) return written;
        passwordJob = null;
        // Eine geschlossene Sitzung uebernimmt nichts mehr; die Berechnung zaehlte trotzdem bis zum Ende gegen die Grenze.
        if (closed) job.Discard();
        else if (job.Poll(out var result)) output.WriteLine(result.IsOK() ? "Vorgang abgeschlossen." : result.Message);
        return true;
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        CloseForeground();
        ClearQueue();
        fileJob?.Close();
        history = []; aliases.Clear(); DismissPager();
        secretInput = null;
        OnClose?.Invoke();
    }

    public ShellService(SystemLog? systemLog = null, Func<long?>? getUptimeMilliseconds = null, string? version = null, FileService? files = null, Func<string>? getDate = null, Func<string>? getMemory = null, Func<int>? getSessionGeneration = null)
        : this(Array.Empty<ShellCommand>(), systemLog, getUptimeMilliseconds, version, null, files, getDate, getMemory, getSessionGeneration)
    {
    }

    public ShellService(ShellCommand[] additionalCommands, SystemLog? systemLog = null,
        Func<long?>? getUptimeMilliseconds = null, string? version = null, Func<string, ResultErr>? authorize = null, FileService? files = null, Func<string>? getDate = null, Func<string>? getMemory = null, Func<int>? getSessionGeneration = null,
        BackgroundTaskService? fileTasks = null)
    {
        this.getSessionGeneration = getSessionGeneration ?? (files?.Session is { } identity ? () => identity.Generation : null);
        sessionGeneration = this.getSessionGeneration?.Invoke() ?? 0;
        this.files = files;
        if (files != null) fileJob = new(files, fileTasks, this.getSessionGeneration);
        runsFilesInBackground = files != null && fileTasks != null;
        this.getDate = getDate;
        this.getMemory = getMemory;
        this.authorize = authorize;
        this.systemLog = systemLog;
        this.getUptimeMilliseconds = getUptimeMilliseconds;
        this.version = version;
        commands =
        [
            new ShellCommand("help", HelpUsage, "Zeigt die verfuegbaren Befehle oder die Hilfe zu einem Befehl.", true, WriteHelp),
            new ShellCommand("echo", "echo [Text ...]", "Gibt die Argumente als Text aus.", true, WriteEcho),
            new ShellCommand("clear", "clear", "Leert die Konsole.", false, ClearOutput),
            new ShellCommand("about", "about", "Zeigt Informationen ueber ZehOS.", false, WriteAbout),
            new ShellCommand("version", "version", "Zeigt die geladenen Kernelversionen.", false, WriteVersion),
            new ShellCommand("uptime", "uptime", "Zeigt die Laufzeit seit ZehOS-Start.", false, WriteUptime),
            new ShellCommand("log", "log", "Zeigt die gepufferten Systemdiagnosen.", false, WriteLog),
            new ShellCommand("frametimes", "frametimes [on|off]", "Zerlegt die Bildzeit von Paket-Apps in Anteile (Bericht je 60 s im Protokoll).", true, ExecuteFrametimes),
            .. CreateFeatureCommands(),
            .. additionalCommands
        ];
    }

    /// <summary>
    /// Fuehrt eine Befehlszeile aus und gibt Eingabefehler an den Aufrufer zurueck.
    /// </summary>
    /// <param name="line"></param>
    /// <param name="output"></param>
    /// <returns></returns>
    public ResultErr ExecuteLine(string? line, ITextOutput? output)
    {
        SyncIdentity();
        if (closed || IsBusy) return ResultErr.CreateFailure(ResultCode.Failure, "Kennwortoperation laeuft oder Sitzung geschlossen.");
        if (WillQueue(line ?? "")) return QueueLine(line ?? "");
        // Laeuft ein Programm im Vordergrund (run), ist die Zeile seine Eingabe, kein Befehl.
        if (foreground != null) { foreground.Submit(line ?? ""); return ResultErr.CreateSuccess(); }
        if (secretInput != null)
        {
            var prepare = secretInput;
            string text = line ?? "";
            // Grenze, Vorbereitung und Fehlerabbildung liegen im Kennwortbaustein. Wie bisher bleibt die Abfrage bei voller Grenze
            // oder gescheiterter Vorbereitung offen; konnte der Worker nicht starten, ist sie beendet.
            var posted = Passwords.PostPrepared(() => prepare(text));
            if (!posted.IsOK())
            {
                if (posted.Status.Message is not (PasswordJobs.BusyMessage or PasswordJobs.PrepareFailedMessage)) secretInput = null;
                return posted.Status;
            }
            secretInput = null;
            passwordJob = posted.Value;
            return ResultErr.CreateSuccess();
        }
        if (output != null && !string.IsNullOrWhiteSpace(line) && !TryLoadAliases(line, output)) return QueueLine(line, echo: false);
        return ExecuteFeatures(line, output);
    }

    // Fest vorgegebene Desktopaktionen gehen direkt an den autorisierten Shellbefehl.
    internal ResultErr ExecuteLiteralCommand(string name, ITextOutput output)
    {
        if (closed) return ResultErr.CreateFailure(ResultCode.Failure, "Sitzung geschlossen.");
        if (FindCommand(name) is not { } command)
            return ResultErr.CreateFailure(ResultCode.NotFound, "Unbekannter Befehl: " + name);
        var allowed = authorize?.Invoke(command.Name) ?? ResultErr.CreateSuccess();
        return allowed.IsOK() ? command.Execute([], output) : allowed;
    }

    private const string HelpUsage = "help [Befehl]";

    public bool HasCommand(string name) => FindCommand(name) != null;

    private ShellCommand? FindCommand(string name)
    {
        foreach (ShellCommand command in commands)
            if (string.Equals(command.Name, name, StringComparison.OrdinalIgnoreCase)) return command;
        return null;
    }

    private ResultErr WriteHelp(string[] arguments, ITextOutput output)
    {
        if (arguments.Length > 1) return Invalid("Verwendung: " + HelpUsage);
        if (arguments.Length == 1)
        {
            if (FindCommand(arguments[0]) is not { } command)
                return ResultErr.CreateFailure(ResultCode.NotFound, "Unbekannter Befehl: " + arguments[0]);
            output.WriteLine($"{command.Usage} - {command.Description}");
            return ResultErr.CreateSuccess();
        }

        foreach (ShellCommand command in commands)
            output.WriteLine($"{command.Usage} - {command.Description}");
        return ResultErr.CreateSuccess();
    }

    private static void WriteEcho(string[] arguments, ITextOutput output)
    {
        output.WriteLine(string.Join(" ", arguments));
    }

    private static void ClearOutput(string[] arguments, ITextOutput output)
    {
        output.Clear();
    }

    private static void WriteAbout(string[] arguments, ITextOutput output)
    {
        output.WriteLine("ZehOS - ein Betriebssystemprojekt in C# mit Cosmos Gen3.");
    }

    private void WriteVersion(string[] arguments, ITextOutput output)
    {
        output.WriteLine(version ?? "Versionsinformationen sind nicht verfuegbar.");
    }

    private void WriteUptime(string[] arguments, ITextOutput output)
    {
        long? milliseconds = getUptimeMilliseconds?.Invoke();
        output.WriteLine(milliseconds.HasValue
            ? $"Laufzeit seit ZehOS-Start: {milliseconds.Value} ms"
            : "Laufzeit ist nicht verfuegbar: keine initialisierte monotone Uhr.");
    }

    private static ResultErr ExecuteFrametimes(string[] arguments, ITextOutput output)
    {
        var profile = FrameProfile.Shared;
        bool on = arguments.Length == 1 && string.Equals(arguments[0], "on", StringComparison.OrdinalIgnoreCase);
        if (on || arguments.Length == 1 && string.Equals(arguments[0], "off", StringComparison.OrdinalIgnoreCase)) profile.SetEnabled(on);
        else if (arguments.Length != 0) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: frametimes [on|off]");
        output.WriteLine((profile.Enabled ? "Bildzeitmessung an. " : "Bildzeitmessung aus. ") + profile.Peek());
        return ResultErr.CreateSuccess();
    }

    private void WriteLog(string[] arguments, ITextOutput output)
    {
        if (systemLog is null)
        {
            output.WriteLine("Systemprotokoll ist nicht verfuegbar.");
            return;
        }

        SystemLogEntry[] entries = systemLog.GetEntries();
        output.WriteLine($"Systemprotokoll: {entries.Length}/{systemLog.Capacity} Eintraege (aelteste zuerst).");
        foreach (SystemLogEntry entry in entries)
        {
            output.WriteLine(entry.ToString());
        }
    }
}
