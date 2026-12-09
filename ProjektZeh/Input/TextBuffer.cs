using System;
using System.Collections.Generic;
using System.Text;

namespace ProjektZeh.Input;

/// <param name="undo">Fuehrt Rueckgaengig/Wiederholen (Bedienbarkeit F8). UiTextBox setzt es, LineEditor und Terminalsuche nicht (FE9).</param>
internal sealed class TextBuffer(int maximumLength, bool multiline = false, bool undo = false)
{
    // Rueckgaengig (F8): Jede Aenderung ist ein Ersetzen an einer Stelle (Markierung oder Zeichen weg, Neues hinein). Ein Schritt haelt
    // Stelle, entfernten und eingefuegten Text sowie Cursor und Anker davor. Die Grenzen zaehlen Schritte und Zeichen im Rueckgaengig-Stapel;
    // der aelteste Schritt faellt zuerst. Der Wiederholen-Stapel entsteht nur aus diesem und wird bei jeder neuen Aenderung geleert. Ein Schritt ist hoechstens 2 x 65.536 Zeichen gross und passt deshalb immer.
    public const int MaximumUndoSteps = 256, MaximumUndoCharacters = 262144;
    // Getippte Zeichen haengen an den letzten Schritt, damit ein Wort ein Schritt ist; ab dieser Laenge beginnt trotzdem ein neuer,
    // sonst kopierte eine gehaltene Taste den wachsenden Schritt bei jedem Zeichen (quadratisch).
    private const int MaximumTypingStep = 256;
    private sealed record Step(int Start, string Removed, string Inserted, int CursorBefore, int AnchorBefore)
    {
        public int Characters => Removed.Length + Inserted.Length;
    }
    // Erst bei der ersten Aenderung angelegt: viele Textfelder werden nie bearbeitet.
    private List<Step>? undoSteps;
    private List<Step>? redoSteps;
    private int undoCharacters;
    // Wahr direkt nach einem getippten Zeichen; jede Cursorbewegung, Markierung oder andere Aenderung beendet das Zusammenfassen.
    private bool typing;
    public bool CanUndo => undoSteps is { Count: > 0 };
    /// <summary>Schaltet den Verlauf um (Review F8, P3): Kennwortfelder fuehren keinen, damit kein frueherer Inhalt im Speicher bleibt
    /// oder per Strg+Z zurueckkommt. Ausschalten verwirft beide Stapel.</summary>
    public bool History
    {
        get => undo;
        set
        {
            undo = value;
            if (value) return;
            undoSteps?.Clear();
            redoSteps?.Clear();
            undoCharacters = 0;
            typing = false;
        }
    }
    public bool CanRedo => redoSteps is { Count: > 0 };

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
        typing = false;
    }

    public void ClearSelection()
    {
        anchor = Cursor;
        typing = false;
    }

    /// <summary>true, wenn etwas entfernt wurde.</summary>
    public bool DeleteSelection()
    {
        var (start, length) = Selection;
        if (length == 0) return false;
        Replace(start, length, "", false);
        return true;
    }

    /// <summary>Ersetzt die Markierung; kuerzt auf maximumLength; ohne Zeilenumbruch, wenn nicht mehrzeilig.
    /// Zeilenenden CR/CRLF werden zu LF, im einzeiligen Puffer wie im Terminal zu Leerzeichen (ebenso Tab);
    /// andere Steuerzeichen fallen weg, weil sie sich auch nicht tippen lassen. true, wenn sich der Inhalt geaendert hat.</summary>
    public bool Insert(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // Markierung und Einfuegen bilden einen Schritt; Platz wie bisher erst nach dem Entfernen der Markierung.
        var (start, length) = Selection;
        int available = maximumLength - text.Length + length;
        if (available <= 0 || value.Length == 0) return DeleteSelection();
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
        if (clean.Length == 0) return DeleteSelection();
        Replace(start, length, clean.ToString(), false);
        return true;
    }

    public void SetText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, maximumLength);
        text.Clear();
        text.Append(value);
        SetCursor(text.Length);
        // Neuer Inhalt (Laden, Leeren): Schritte des alten Inhalts gelten nicht mehr.
        undoSteps?.Clear();
        redoSteps?.Clear();
        undoCharacters = 0;
        Changed();
    }

    /// <summary>Nimmt den letzten Schritt zurueck und stellt Text, Cursor und Markierung davor her; false ohne Schritt.</summary>
    public bool Undo()
    {
        if (!CanUndo) return false;
        var step = undoSteps![^1];
        undoSteps.RemoveAt(undoSteps.Count - 1);
        (redoSteps ??= []).Add(step);
        undoCharacters -= step.Characters;
        text.Remove(step.Start, step.Inserted.Length);
        text.Insert(step.Start, step.Removed);
        Cursor = step.CursorBefore;
        anchor = step.AnchorBefore;
        typing = false;
        Changed();
        return true;
    }

    /// <summary>Wendet den zuletzt zurueckgenommenen Schritt erneut an; danach steht der Cursor hinter dem Eingefuegten.</summary>
    public bool Redo()
    {
        if (!CanRedo) return false;
        var step = redoSteps![^1];
        redoSteps.RemoveAt(redoSteps.Count - 1);
        undoSteps!.Add(step);
        undoCharacters += step.Characters;
        text.Remove(step.Start, step.Removed.Length);
        text.Insert(step.Start, step.Inserted);
        SetCursor(step.Start + step.Inserted.Length);
        Changed();
        return true;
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
            case PhysicalKey.Backspace when Cursor > 0: Replace(Cursor - 1, 1, "", false); return true;
            case PhysicalKey.Delete when Cursor < text.Length: Replace(Cursor, 1, "", false); return true;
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
        var (start, length) = Selection;
        if (length == 0 && text.Length == maximumLength) return false;
        Replace(start, length, value.ToString(), true);
        return true;
    }

    // Einziger Weg fuer Aenderungen durch Eingabe: ersetzt length Zeichen ab start, setzt den Cursor hinter das Eingefuegte und
    // haelt den Schritt fest. typed: ein getipptes Zeichen; ohne Markierung darf es an einen vorigen getippten Schritt anschliessen, mit
    // Markierung beginnt es einen Schritt, an den die folgenden Zeichen anschliessen (Markierung ueberschreiben ist ein Schritt).
    private void Replace(int start, int length, string value, bool typed)
    {
        if (undo) Record(start, length > 0 ? text.ToString(start, length) : "", value, typed);
        text.Remove(start, length);
        text.Insert(start, value);
        SetCursor(start + value.Length);
        typing = undo && typed;
        Changed();
    }

    private void Record(int start, string removed, string inserted, bool typed)
    {
        redoSteps?.Clear();
        undoSteps ??= [];
        // Weitertippen ohne Cursorsprung: anhaengen, solange der Schritt nicht mit Leerraum endet (das Leerzeichen gehoert noch zum Wort).
        if (typed && typing && removed.Length == 0 && undoSteps.Count > 0 && undoSteps[^1] is { } last
            && last.Start + last.Inserted.Length == start && last.Inserted.Length < MaximumTypingStep && !char.IsWhiteSpace(last.Inserted[^1]))
        {
            undoSteps[^1] = last with { Inserted = last.Inserted + inserted };
            undoCharacters += inserted.Length;
        }
        else
        {
            var step = new Step(start, removed, inserted, Cursor, anchor);
            undoSteps.Add(step);
            undoCharacters += step.Characters;
        }
        // Der neueste Schritt bleibt immer.
        while (undoSteps.Count > 1 && (undoSteps.Count > MaximumUndoSteps || undoCharacters > MaximumUndoCharacters))
        {
            undoCharacters -= undoSteps[0].Characters;
            undoSteps.RemoveAt(0);
        }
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
        typing = false;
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
