using System;
using System.Collections.Generic;

namespace ProjektZeh.Input;

internal sealed class LineEditor
{
    public const int MaximumLength = 66560;
    public const int HistoryCapacity = 32;
    private readonly TextBuffer text = new(MaximumLength);
    private readonly List<string> history = [];
    private int historyIndex;
    private string draft = "";
    private int draftCursor;

    public string Text => text.Text;
    /// <summary>Verdeckte Eingabe. Faellt die Verdeckung weg, ohne dass die Zeile abgeschickt wurde, verfaellt der angefangene Text: Er kann ein Kennwort sein.</summary>
    public bool IsSecret
    {
        get;
        set
        {
            if (field && !value) SetText("");
            field = value;
        }
    }
    /// <summary>Blendet wie fish den juengsten passenden Verlaufseintrag ein; Pfeil rechts am Zeilenende uebernimmt ihn.</summary>
    public bool Suggest { get; set; }
    public string? Suggestion
    {
        get
        {
            if (!Suggest || IsSecret || text.Length == 0) return null;
            for (int index = history.Count - 1; index >= 0; index--)
                if (history[index].Length > text.Length && history[index].StartsWith(Text, StringComparison.Ordinal)) return history[index];
            return null;
        }
    }
    public Func<string, bool>? HistoryFilter { get; set; }
    public string DisplayText => IsSecret ? new string('*', text.Length) : Text;
    public int Cursor => text.Cursor;

    public bool Handle(InputEvent value, out string? command)
    {
        command = null;
        if (value.Type == InputEventType.Reset) { control = false; return false; }
        if (value.KeyCode == (byte)PhysicalKey.Control)
        {
            if (value.Type == InputEventType.KeyDown) control = true;
            if (value.Type == InputEventType.KeyUp) control = false;
            return false;
        }
        if (control && value.Type == InputEventType.KeyDown && value.KeyCode == 19) return SearchHistory();
        if (control && value.Type == InputEventType.Text) return false;
        if (value.Type is InputEventType.Text or InputEventType.KeyDown) searchQuery = null;
        if (value.Type == InputEventType.Text && IsSecret && text.Length >= 128) return false;
        if (value.Type != InputEventType.KeyDown || value.IsTextKey) return text.Handle(value);

        switch ((PhysicalKey)value.KeyCode)
        {
            case PhysicalKey.Enter:
                command = Text;
                if (!IsSecret && !string.IsNullOrWhiteSpace(command) && CanRemember(command) &&
                    (history.Count == 0 || history[^1] != command))
                {
                    if (history.Count == HistoryCapacity) history.RemoveAt(0);
                    history.Add(command);
                }
                text.SetText("");
                historyIndex = history.Count;
                draft = "";
                return true;
            case PhysicalKey.Up when !IsSecret && historyIndex > 0:
                if (historyIndex == history.Count)
                {
                    draft = Text;
                    draftCursor = Cursor;
                }
                Replace(history[--historyIndex]);
                return true;
            case PhysicalKey.Right when Cursor == text.Length && Suggestion is { } suggestion:
                Replace(suggestion);
                return true;
            case PhysicalKey.Down when !IsSecret && historyIndex < history.Count:
                historyIndex++;
                Replace(historyIndex == history.Count ? draft : history[historyIndex]);
                if (historyIndex == history.Count) text.MoveTo(draftCursor);
                return true;
            default:
                return text.Handle(value);
        }
    }

    public void SetText(string value) { text.SetText(value); searchQuery = null; }
    private string? searchQuery;
    private int searchIndex = -1;
    private bool control;

    public void ResetHistory()
    {
        history.Clear(); historyIndex = 0; draft = ""; searchQuery = null; searchIndex = -1; text.SetText(""); control = false;
    }

    public bool SearchHistory()
    {
        if (IsSecret) return false;
        if (searchQuery == null) { searchQuery = Text; searchIndex = history.Count; }
        for (int i = searchIndex - 1; i >= 0; i--)
            if (history[i].Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
            {
                text.SetText(history[i]); searchIndex = i; return true;
            }
        return false;
    }
    /// <summary>
    /// Vervollstaendigt am Cursor und gibt mehrere Treffer an <paramref name="showAlternatives"/>. Pfade kommen spaeter (#926); das
    /// Ergebnis gilt nur, wenn Text und Cursor bis dahin gleich geblieben sind.
    /// </summary>
    public void Complete(ProjektZeh.Shell.ShellService shell, Action<List<string>> showAlternatives)
    {
        if (IsSecret) return;
        string previous = Text;
        int previousCursor = Cursor;
        shell.Complete(previous, previousCursor, (completed, alternatives) =>
        {
            if (IsSecret || Text != previous || Cursor != previousCursor) return;
            if (alternatives.Count > 0) { showAlternatives(alternatives); return; }
            SetText(completed);
            text.MoveTo(previousCursor + completed.Length - previous.Length);
        });
    }

    /// <summary>Strg+C: Mit dem Vorauspuffer kann die Verdeckung enden; ein halbes Kennwort verfaellt sofort, nicht erst in der naechsten Schleifenrunde.</summary>
    public bool TryInterrupt(ProjektZeh.Shell.ShellService shell, ProjektZeh.Shell.ITextOutput output)
    {
        if (!shell.TryInterrupt(output)) return false;
        IsSecret = shell.MasksInput;
        return true;
    }

    private bool CanRemember(string command)
    {
        if (HistoryFilter != null) return HistoryFilter(command);
        var parsed = ProjektZeh.Shell.CommandLineParser.Parse(command);
        if (!parsed.IsOK()) return false;
        foreach (string token in parsed.Value!)
            if (ProjektZeh.Shell.ShellService.IsSensitiveCommand(token) || token.Equals("alias", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private void Replace(string value)
    {
        text.SetText(value);
    }
}
