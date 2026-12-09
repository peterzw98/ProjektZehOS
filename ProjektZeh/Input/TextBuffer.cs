using System;
using System.Text;

namespace ProjektZeh.Input;

internal sealed class TextBuffer(int maximumLength, bool multiline = false)
{
    private readonly StringBuilder text = new();
    private string? cached;
    public string Text => cached ??= text.ToString();
    public int Cursor { get; private set; }
    public int Length => text.Length;
    public int Revision { get; private set; }

    // Markierung (Bedienbarkeit G7, GE4): ein Anker neben dem Cursor. Ohne Markierung steht der Anker auf dem Cursor; jede Bewegung
    // ohne extend zieht ihn mit. So verhalten sich LineEditor und Terminalsuche, die nie markieren, wie vor G7.
    private int anchor;
    /// <summary>Gleich Cursor, wenn nichts markiert ist.</summary>
    public int Anchor => anchor;
    public bool HasSelection => anchor != Cursor;
    public (int Start, int Length) Selection => (Math.Min(anchor, Cursor), Math.Abs(anchor - Cursor));
    public string SelectedText
    {
        get
        {
            var (start, length) = Selection;
            return length == 0 ? "" : text.ToString(start, length);
        }
    }

    /// <summary>Markiert von anchor bis cursor, beide auf den Inhalt geklemmt.</summary>
    public void Select(int anchor, int cursor)
    {
        this.anchor = Math.Clamp(anchor, 0, text.Length);
        Cursor = Math.Clamp(cursor, 0, text.Length);
    }

    public void ClearSelection() => anchor = Cursor;

    /// <summary>true, wenn etwas entfernt wurde.</summary>
    public bool DeleteSelection()
    {
        var (start, length) = Selection;
        if (length == 0) return false;
        text.Remove(start, length);
        SetCursor(start);
        Changed();
        return true;
    }

    /// <summary>Ersetzt die Markierung; kuerzt auf maximumLength; ohne Zeilenumbruch, wenn nicht mehrzeilig.
    /// Zeilenenden CR/CRLF werden zu LF, im einzeiligen Puffer wie im Terminal zu Leerzeichen (ebenso Tab);
    /// andere Steuerzeichen fallen weg, weil sie sich auch nicht tippen lassen. true, wenn sich der Inhalt geaendert hat.</summary>
    public bool Insert(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        bool removed = DeleteSelection();
        int available = maximumLength - text.Length;
        if (available <= 0 || value.Length == 0) return removed;
        var clean = new StringBuilder(Math.Min(value.Length, available));
        for (int index = 0; index < value.Length && clean.Length < available; index++)
        {
            char character = value[index];
            if (character == '\r')
            {
                if (index + 1 < value.Length && value[index + 1] == '\n') index++;
                character = '\n';
            }
            if (!multiline && character is '\n' or '\t') character = ' ';
            else if (char.IsControl(character) && character is not ('\n' or '\t')) continue;
            clean.Append(character);
        }
        // Ein am Rand halbiertes Ersatzpaar faellt ganz weg, sonst stuende ein einzelnes Surrogat im Text.
        if (clean.Length > 0 && char.IsHighSurrogate(clean[^1]) && clean.Length == available) clean.Length--;
        if (clean.Length == 0) return removed;
        text.Insert(Cursor, clean.ToString());
        SetCursor(Cursor + clean.Length);
        Changed();
        return true;
    }

    public void SetText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, maximumLength);
        text.Clear();
        text.Append(value);
        SetCursor(text.Length);
        Changed();
    }

    /// <summary>Setzt den Cursor und hebt die Markierung auf.</summary>
    public void MoveTo(int position) => SetCursor(Math.Clamp(position, 0, text.Length));

    /// <summary>Mit extend bleibt Anchor stehen und der Cursor wandert (Umschalt+Pfeil/Pos1/Ende). Ohne extend und mit Markierung
    /// springt Links an ihren Anfang, Rechts an ihr Ende, die anderen Tasten bewegen wie bisher; danach ist nichts markiert.
    /// Text, Backspace, Entf und Enter ersetzen bzw. loeschen die Markierung, unabhaengig von extend (Umschalt+Buchstabe tippt gross).
    /// Ohne Markierung und ohne extend verhaelt sich Handle wie vor G7 (LineEditor, Terminalsuche).</summary>
    public bool Handle(InputEvent value, bool extend = false)
    {
        if (value.Type == InputEventType.Text && !char.IsControl(value.Character)) return Insert(value.Character);
        if (value.Type != InputEventType.KeyDown || value.IsTextKey) return false;
        var key = (PhysicalKey)value.KeyCode;
        if (HasSelection)
        {
            switch (key)
            {
                case PhysicalKey.Enter when multiline: return Insert('\n');
                case PhysicalKey.Backspace or PhysicalKey.Delete: return DeleteSelection();
                case PhysicalKey.Left when !extend: MoveTo(Selection.Start); return true;
                case PhysicalKey.Right when !extend: MoveTo(Selection.Start + Selection.Length); return true;
            }
        }
        bool hadSelection = HasSelection;
        switch (key)
        {
            case PhysicalKey.Enter when multiline: return Insert('\n');
            case PhysicalKey.Backspace when Cursor > 0:
                text.Remove(Cursor - 1, 1); SetCursor(Cursor - 1); Changed(); return true;
            case PhysicalKey.Delete when Cursor < text.Length:
                text.Remove(Cursor, 1); Changed(); return true;
            case PhysicalKey.Left when Cursor > 0: SetCursor(Cursor - 1, extend); return true;
            case PhysicalKey.Right when Cursor < text.Length: SetCursor(Cursor + 1, extend); return true;
            case PhysicalKey.Home: SetCursor(LineStart(Cursor), extend); return true;
            case PhysicalKey.End: SetCursor(LineEnd(Cursor), extend); return true;
            case PhysicalKey.Up when multiline:
                int start = LineStart(Cursor);
                if (start == 0) return Unselect(hadSelection, extend);
                int previous = LineStart(start - 1);
                SetCursor(Math.Min(start - 1, previous + Cursor - start), extend);
                return true;
            case PhysicalKey.Down when multiline:
                int end = LineEnd(Cursor);
                if (end == text.Length) return Unselect(hadSelection, extend);
                SetCursor(Math.Min(LineEnd(end + 1), end + 1 + Cursor - LineStart(Cursor)), extend);
                return true;
            default: return false;
        }
    }

    private bool Insert(char value)
    {
        if (HasSelection) DeleteSelection();
        if (text.Length == maximumLength) return false;
        text.Insert(Cursor, value);
        SetCursor(Cursor + 1);
        Changed();
        return true;
    }

    // Pfeil ohne Bewegung am Rand: Eine Markierung faellt ohne extend trotzdem weg (der Benutzer hat sie verlassen).
    private bool Unselect(bool hadSelection, bool extend)
    {
        if (!hadSelection || extend) return false;
        ClearSelection();
        return true;
    }

    private void SetCursor(int position, bool extend = false)
    {
        Cursor = position;
        if (!extend) anchor = position;
    }

    private int LineStart(int position)
    {
        if (!multiline) return 0;
        while (position > 0 && text[position - 1] != '\n') position--;
        return position;
    }

    private int LineEnd(int position)
    {
        if (!multiline) return text.Length;
        while (position < text.Length && text[position] != '\n') position++;
        return position;
    }

    private void Changed() { cached = null; Revision++; }
}
