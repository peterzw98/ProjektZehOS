using System;
using System.Collections.Generic;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Shell;

/// <summary>Dateibefehle als Auftrag neben der Ereignisschleife (#926) und die Zeilen, die waehrenddessen vorausgetippt werden.</summary>
internal sealed partial class ShellService
{
    internal const int MaximumQueuedLines = 16;
    private const string QueuedPrompt = "zehos> ";
    private readonly Queue<(string Text, bool Echo)> queuedLines = new();
    // Nach der letzten gemerkten Zeile kann eine Kennwortabfrage oder ein Programm kommen, das selbst danach fragt: Was folgt, darf nicht
    // im Klartext warten.
    private bool queueClosed;
    // Die letzte gemerkte Zeile endet mit less: Was folgt, gehoert dem Pager.
    private bool queueOpensPager;
    // Der laufende Auftrag gehoert noch zur vorigen Anmeldung; bis zu seinem Ende rechnet der Dateidienst mit deren Konto.
    private bool staleFileWork;
    private readonly InputEventQueue pagerKeys = new(InputService.QueueCapacity);
    // Letzte Tab-Anfrage und ihr Start, falls sie eine noch laufende Suche ueberholt hat.
    private (string Line, int Cursor) completionRequest;
    private Action? nextCompletion;

    /// <summary>true, solange die Eingabe verdeckt gehoert: bei einer Kennwortabfrage und wenn eine vorgemerkte Zeile dazu fuehren kann.</summary>
    public bool MasksInput => IsSecretInput || queueClosed;

    /// <summary>Anzeige des laufenden Dateiauftrags an Stelle des Prompts oder null.</summary>
    public string? FileWorkPrompt => (foreground as ShellFileForeground)?.Prompt;

    /// <summary>
    /// true, wenn <see cref="ExecuteLine"/> die Zeile nur vormerkt. Die Shell gibt sie dann bei der Ausfuehrung aus, damit Befehle und
    /// Ausgaben in derselben Reihenfolge stehen wie ohne Vorauspuffer; der Aufrufer gibt sie nicht aus.
    /// </summary>
    public bool WillQueue(string line)
    {
        SyncIdentity();
        if (IsSecretInput) return false;
        if (queuedLines.Count > 0) return true;
        if (fileJob is not { IsBusy: true }) return false;
        // Ohne Vordergrund laeuft nur eine Vervollstaendigung oder ein verfallener Auftrag. Eine neue Anmeldung wartet darauf nicht.
        return foreground != null || !ClosesQueue(line, programs: false);
    }

    // Ein schon offener Pager bekommt seine Tasten, auch wenn dahinter noch ein less wartet.
    private bool AwaitsPager => (queueOpensPager && PagerText == null) || foreground is ShellFileForeground { OpensPager: true, IsInterrupted: false };

    /// <summary>
    /// Haelt Tasten zurueck, solange less noch wartet oder laedt; true, wenn das Ereignis verbraucht ist. Der Aufrufer fragt nicht bei gedrueckter
    /// Strg-Taste und spielt die Tasten nach <see cref="Poll"/> mit <see cref="TakePagerKey"/> ab: an den Pager oder, wenn less scheiterte,
    /// an die Eingabezeile.
    /// </summary>
    public bool HoldPagerKey(InputEvent value)
    {
        if (!AwaitsPager || value.Type is not (InputEventType.KeyDown or InputEventType.Text)) return false;
        // Ohne das zugehoerige Loslassen bliebe die Umschalttaste nach dem Abspielen gedrueckt.
        if (value.KeyCode is (byte)PhysicalKey.LeftShift or (byte)PhysicalKey.RightShift) return false;
        // Zeichentasten wirken ueber ihr Textereignis. Ist der Puffer voll, verfallen weitere Tasten.
        if (!value.IsTextKey) pagerKeys.TryEnqueue(value);
        return true;
    }

    public bool TakePagerKey(out InputEvent value)
    {
        value = default;
        return !AwaitsPager && pagerKeys.TryDequeue(out value);
    }

    private ResultErr QueueLine(string line, bool echo = true)
    {
        if (queueClosed) return Invalid("Eingabe verworfen: erst warten, bis das Programm laeuft oder das Kennwort gefragt wird.");
        if (queuedLines.Count == MaximumQueuedLines) return Invalid("Eingabepuffer voll.");
        if (foreground == null) fileJob?.Cancel();
        queuedLines.Enqueue((line, echo));
        // Tab kann schon einen Dateiauftrag gestartet haben, bevor die erste Befehlszeile die Aliase laedt.
        var state = aliasState;
        queueClosed = (!state.Loaded && AliasPath(state) != null) || ClosesQueue(line, programs: true);
        queueOpensPager = EndsWithPager(line);
        return ResultErr.CreateSuccess();
    }

    private void ClearQueue()
    {
        queuedLines.Clear();
        queueClosed = queueOpensPager = false;
        pagerKeys.Clear();
        nextCompletion = null;
    }

    private bool EndsWithPager(string line)
    {
        int start = 0;
        bool quoted = false;
        for (int index = 0; index < line.Length; index++)
        {
            if (line[index] == '"') quoted = !quoted;
            else if (!quoted && line[index] == '|') start = index + 1;
        }
        var parsed = CommandLineParser.Parse(line[start..]);
        if (!parsed.IsOK() || parsed.Value!.Length == 0) return false;
        var expanded = ExpandAliases(parsed.Value);
        return expanded.IsOK() && expanded.Value![0].Equals("less", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Kann die Zeile eine Kennwortabfrage oder Abmeldung ausloesen, auch ueber einen Alias, den erst sie selbst anlegt? Mit
    /// <paramref name="programs"/> zaehlt auch run: Ob das Programm ein Kennwort liest, weiss die Shell nicht.
    /// </summary>
    private bool ClosesQueue(string line, bool programs)
    {
        var parsed = CommandLineParser.Parse(line);
        if (!parsed.IsOK() || parsed.Value!.Length == 0) return false;
        var expanded = ExpandAliases(parsed.Value);
        if (!expanded.IsOK()) return false;
        string[] tokens = expanded.Value!;
        string second = tokens.Length > 1 ? tokens[1] : "";
        // Entfernen kann einen bisher verdeckten Befehl freilegen, bevor die naechste vorgemerkte Zeile ausgefuehrt wird.
        if (tokens[0].Equals("unalias", StringComparison.OrdinalIgnoreCase)) return programs && tokens.Length == 2;
        if (!IsAlias(tokens[0]))
            return Asks(tokens[0]) &&
                !(tokens[0].Equals("user", StringComparison.OrdinalIgnoreCase) && second != "add") &&
                !(tokens[0].Equals("security", StringComparison.OrdinalIgnoreCase) && second is not ("setup" or "recover"));
        var replacement = CommandLineParser.Parse(second[(second.IndexOf('=') + 1)..]);
        if (!replacement.IsOK() || replacement.Value!.Length == 0) return false;
        var target = ExpandAliases(replacement.Value);
        return target.IsOK() && (IsAlias(target.Value![0]) || Asks(target.Value[0]));

        bool Asks(string name) => IsSensitiveCommand(name) || (programs && name.Equals("run", StringComparison.OrdinalIgnoreCase));
        static bool IsAlias(string name) => name.Equals("alias", StringComparison.OrdinalIgnoreCase);
    }

    private ResultErr StartFileWork(List<(ShellCommand Command, string[] Arguments)> stages, string? target, bool append, ITextOutput output)
    {
        string name = stages[0].Command.Name;
        // Der Worker schreibt nur hierhin; ins Terminal kommt alles aus Poll auf der Ereignisschleife.
        var display = new BoundedOutput();
        var program = new ShellFileForeground(files!, fileJob!, name, () => queuedLines.Count) { OpensPager = stages[^1].Command.Name == "less" };
        var started = fileJob!.Start(name, () => RunStages(stages, target, append, display),
            result =>
            {
                Show();
                if (!result.IsOK()) output.WriteLine(result.Message);
                else if (display.Pager != null && !program.IsInterrupted) PagerText = display.Pager;
            },
            error =>
            {
                Show();
                bool cancelled = ReferenceEquals(error, FileJob.Cancelled);
                // Abbruch von aussen (Energieaktion): Folgezeilen bauen auf dem Befehl auf, etwa cp und danach rm der Quelle.
                // Nach Strg+C ist der Puffer schon leer; was seitdem getippt wurde, gilt.
                if (cancelled && !program.IsInterrupted) ClearQueue();
                output.WriteLine(cancelled ? "Abgebrochen." : error.Message);
            });
        if (started.IsOK()) foreground = program;
        return started;

        void Show()
        {
            if (display.Cleared) output.Clear();
            foreach (string line in display.Lines) output.WriteLine(line);
        }
    }

    /// <summary>Holt den fertigen Auftrag ab und fuehrt danach die vorausgetippten Zeilen der Reihe nach aus.</summary>
    private bool PollFiles(ITextOutput output)
    {
        if (closed) return false;
        bool ended = false;
        if (fileJob is { IsBusy: true })
        {
            fileJob.Poll();
            if (fileJob.IsBusy) return false;
            if (foreground is ShellFileForeground) foreground = null;
            // Ein cd der vorigen Anmeldung kann das Verzeichnis noch nach der neuen Anmeldung gesetzt haben.
            if (staleFileWork && files!.Session?.HomeDirectory is { } home) files.ResetDirectory(home);
            ended = !staleFileWork;
            staleFileWork = false;
            var next = nextCompletion;
            nextCompletion = null;
            if (queuedLines.Count == 0) next?.Invoke();
        }
        // Unter dem Pager warten die Zeilen, bis er geschlossen ist; nach exit schliesst das Fenster.
        while (queuedLines.Count > 0 && fileJob is not { IsBusy: true } && PagerText == null && !ExitRequested && TryLoadAliases(queuedLines.Peek().Text, output, queued: true))
        {
            var (line, echo) = queuedLines.Dequeue();
            if (queuedLines.Count == 0) queueClosed = queueOpensPager = false;
            // Eine erst beim Laden verschobene Zeile hat ihr Aufrufer bereits behandelt.
            if (echo) output.WriteLine(QueuedPrompt + line);
            var result = ExecuteFeatures(line, output);
            if (!result.IsOK()) output.WriteLine(result.Message);
            ended = true;
            SyncIdentity();
        }
        return ended;
    }

    /// <summary>Anmeldung gewechselt: Auftrag abbrechen, Ergebnis und vorausgetippte Zeilen verfallen.</summary>
    private void DropFileWork()
    {
        ClearQueue();
        if (foreground is ShellFileForeground) foreground = null;
        if (fileJob is not { IsBusy: true }) return;
        fileJob.Cancel();
        staleFileWork = true;
    }
}
