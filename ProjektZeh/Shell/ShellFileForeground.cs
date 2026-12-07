using System;
using System.Diagnostics;
using ProjektZeh.Storage;

namespace ProjektZeh.Shell;

/// <summary>
/// Laufender Dateiauftrag der Shell als Vordergrund (#926): Strg+C, Esc und Fenster schliessen wirken wie bei einem Programm. Ergebnis
/// und vorausgetippte Zeilen verwaltet die <see cref="ShellService"/>, deshalb bleiben Eingabe und <see cref="Drain"/> hier ohne Wirkung.
/// </summary>
internal sealed class ShellFileForeground(FileService files, FileJob job, string command, Func<int> queuedLines) : IShellForeground
{
    private const int QuietMilliseconds = 200;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();

    /// <summary>Kurze Befehle sollen die Eingabezeile nicht flackern lassen; erst danach steht dort der laufende Befehl.</summary>
    public string Prompt => elapsed.ElapsedMilliseconds < QuietMilliseconds ? "" : Describe();

    internal string Describe()
    {
        var (copied, total) = files.CopyProgress;
        string text = total > 0 ? $"{command} {copied >> 20}/{total >> 20} MiB" : command;
        text += IsInterrupted ? ", wird beendet" : ", Strg+C bricht ab";
        int waiting = queuedLines();
        return text + (waiting > 0 ? $" ({waiting} wartend) " : " ");
    }

    /// <summary>Der Auftrag endet mit less: Was jetzt getippt wird, gehoert dem Pager.</summary>
    public bool OpensPager { get; init; }

    public bool IsInterrupted { get; private set; }
    public bool CanDetach => false;
    public bool RawInput => false;
    public int PromptCursor => -1;
    public bool SignalKeys => true;
    public bool IsDone => !job.IsBusy;

    public void Interrupt()
    {
        IsInterrupted = true;
        job.Cancel();
    }

    public void Submit(string line) { }
    public void SubmitRaw(byte[] bytes) { }
    public void EndInput() { }
    public void Detach() { }
    public bool Drain(ITextOutput output) => false;
}
