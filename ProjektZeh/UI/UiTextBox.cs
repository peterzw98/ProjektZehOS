using System;
using System.Collections.Generic;
using ProjektZeh.Apps;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

internal sealed class UiTextBox(int maximumLength, bool multiline = false, bool readOnly = false, UiPainter? painter = null) : UiControl
{
    private readonly TextBuffer buffer = new(maximumLength, multiline, undo: true);
    private readonly List<int> rows = [0];
    private int revision = -1;
    private int columns;
    private int visibleRows = 1;
    private int glyphWidth = painter?.GlyphWidth ?? 8;
    private int glyphHeight = painter?.GlyphHeight ?? 16;
    private bool followCursor = true;
    // Waagrechte Verschiebung einzeiliger Felder als Zustand: Sie rueckt nur so weit, dass der Cursor sichtbar bleibt. Frueher wurde sie bei
    // jedem Zeichnen aus dem Cursor abgeleitet; dann wanderte beim Ziehen der Text unter dem stillstehenden Zeiger weg (Review G7).
    private int firstColumn;
    // Umschalt merkt sich das Feld selbst (G7): Es bekommt KeyDown/KeyUp der Umschalttasten vom Besitzer.
    private bool leftShift;
    private bool rightShift;
    private bool dragging;
    private int clickedPosition = -1;
    private long clickedAt;
    public string Text => buffer.Text;
    public int Cursor => buffer.Cursor;
    public int FirstRow { get; private set; }
    // Zuletzt gezaehlte Cursorposition (Review F7, P3): Der Editor fragt sie bei jedem Zeichnen ab; gezaehlt wird nur neu, wenn sich Text
    // (Revision) oder Cursor geaendert haben, sonst liefe je Bild eine Schleife ueber bis zu 64k Zeichen.
    private int positionRevision = -1;
    private int positionCursor = -1;
    private (int Line, int Column) position = (1, 1);
    /// <summary>Zeile und Spalte des Cursors, beide ab 1 (F7). Gezaehlt in Textzeilen bis zum Zeilenumbruch, nicht in umbrochenen Zeilen.</summary>
    public (int Line, int Column) CursorPosition
    {
        get
        {
            int cursor = buffer.Cursor;
            if (positionRevision == buffer.Revision && positionCursor == cursor) return position;
            string text = buffer.Text;
            int line = 1, start = 0;
            for (int index = 0; index < cursor; index++)
                if (text[index] == '\n') { line++; start = index + 1; }
            position = (line, cursor - start + 1);
            positionRevision = buffer.Revision;
            positionCursor = cursor;
            return position;
        }
    }
    public int Revision => buffer.Revision;
    public Action? Submitted { get; set; }
    /// <summary>Zeigt Sternchen statt des Inhalts, etwa fuer Kennwoerter. Maskierte Felder fuehren keinen Rueckgaengig-Verlauf
    /// (Review F8, P3); das Setzen verwirft einen vorhandenen. LoginScreen setzt es bei jedem Zeichnen, daher nur bei Wechsel.</summary>
    public bool Masked
    {
        get => !buffer.History;
        set { if (value == buffer.History) buffer.History = !value; }
    }
    // Aendern nur, wenn das Feld weder schreibgeschuetzt noch gesperrt ist: UiPanel leitet Strg+Buchstabe an das Feld mit Fokus,
    // auch wenn der Besitzer es waehrend einer Arbeit sperrt (Review F8, P3: Strg+Z beim Oeffnen).
    private bool Editable => !readOnly && Enabled;

    // Markieren und Zwischenablage (Bedienbarkeit G7). Die Markierung liegt im TextBuffer (GE4); schreibgeschuetzte Felder lassen sich
    // markieren und kopieren, nur Aendern bleibt gesperrt (GE7). Maskierte Felder geben nichts an die Zwischenablage (GE5).
    /// <summary>Zeitquelle fuer den Doppelklick, wie bei UiList.</summary>
    public Func<long> GetMilliseconds { get; set; } = () => Environment.TickCount64;
    public bool HasSelection => buffer.HasSelection;
    public int SelectionStart => buffer.Selection.Start;
    public int SelectionLength => buffer.Selection.Length;
    /// <summary>Zeigt die Markierung auch ohne Fokus (Editor-Suche, F9: der Fokus bleibt in der Suchzeile).</summary>
    public bool AlwaysShowSelection { get; init; }

    /// <summary>Markiert <paramref name="length"/> Zeichen ab <paramref name="start"/> (Cursor am Ende) und bringt die Stelle ins Bild (F9).</summary>
    public void Select(int start, int length)
    {
        start = Math.Clamp(start, 0, buffer.Length);
        buffer.Select(start, Math.Clamp(start + Math.Max(0, length), start, buffer.Length));
        followCursor = true;
    }
    public string SelectedText => buffer.SelectedText;

    /// <summary>Legt die Markierung in DesktopClipboard.Text; nichts bei Masked oder ohne Markierung.</summary>
    public void Copy()
    {
        if (Masked || !buffer.HasSelection) return;
        DesktopClipboard.Text = buffer.SelectedText;
    }

    /// <summary>Copy und Entfernen der Markierung; nichts bei readOnly, gesperrt oder Masked.</summary>
    public void Cut()
    {
        if (!Editable || Masked || !buffer.HasSelection) return;
        Copy();
        buffer.DeleteSelection();
        followCursor = true;
    }

    /// <summary>Fuegt DesktopClipboard.Text am Cursor ein und ersetzt dabei die Markierung; nichts bei readOnly, gesperrt oder leerer Ablage.
    /// Einzeilige Felder bekommen Zeilenumbrueche als Leerzeichen, zu langer Text wird gekuerzt (TextBuffer.Insert).</summary>
    public void Paste()
    {
        if (!Editable) return;
        string clip = DesktopClipboard.Text;
        if (clip.Length > 0 && buffer.Insert(clip)) followCursor = true;
    }

    /// <summary>Strg+Z (F8): nimmt den letzten Schritt zurueck, auch Ausschneiden und Einfuegen; nichts bei readOnly oder gesperrt.</summary>
    public void Undo()
    {
        if (Editable && buffer.Undo()) followCursor = true;
    }

    /// <summary>Strg+Y (F8); nichts bei readOnly oder gesperrt.</summary>
    public void Redo()
    {
        if (Editable && buffer.Redo()) followCursor = true;
    }

    public void SetText(string value)
    {
        buffer.SetText(value);
        buffer.MoveTo(0);
        dragging = false;
        clickedPosition = -1;
        FirstRow = 0;
        firstColumn = 0;
        rows.Clear();
        rows.Add(0);
        revision = -1;
        followCursor = true;
    }

    /// <summary>Markiert den ganzen Inhalt, auch schreibgeschuetzt (GE7); der Cursor steht danach am Ende.</summary>
    /// <summary>Uebernimmt den Umschalt-Zustand des Besitzers beim Fokuswechsel; sonst kennt das Feld eine schon gehaltene Umschalttaste nicht.</summary>
    public void SetShift(bool left, bool right)
    {
        leftShift = left;
        rightShift = right;
    }

    public void SelectAll()
    {
        buffer.Select(0, buffer.Length);
        followCursor = true;
    }

    public override void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset)
        {
            buffer.ClearSelection();
            leftShift = rightShift = dragging = false;
            return;
        }
        if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp)
        {
            if (value.KeyCode == (byte)PhysicalKey.LeftShift) leftShift = value.Type == InputEventType.KeyDown;
            if (value.KeyCode == (byte)PhysicalKey.RightShift) rightShift = value.Type == InputEventType.KeyDown;
        }
        bool extend = leftShift || rightShift;
        PrepareRows();
        if (value.Type == InputEventType.PointerScroll)
        {
            if (multiline)
            {
                FirstRow = (int)Math.Clamp(FirstRow - (long)value.ScrollDelta * 3, 0, Math.Max(0, rows.Count - visibleRows));
                followCursor = false;
            }
            return;
        }
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
        {
            // Druecken setzt Anker und Cursor, Ziehen nur den Cursor; ein zweiter Klick auf dieselbe Stelle binnen 450 ms markiert das Wort.
            int position = PositionAt(value.X, value.Y);
            long now = GetMilliseconds();
            if (position == clickedPosition && now >= clickedAt && now - clickedAt <= 450)
            {
                SelectWord(position);
                clickedPosition = -1;
                dragging = false;
            }
            else
            {
                buffer.MoveTo(position);
                clickedPosition = position;
                clickedAt = now;
                dragging = true;
            }
            followCursor = true;
            return;
        }
        if (value.Type == InputEventType.PointerMove)
        {
            if (dragging)
            {
                buffer.Select(buffer.Anchor, PositionAt(value.X, value.Y));
                followCursor = true;
            }
            return;
        }
        if (value.Type == InputEventType.PointerUp && value.Button == PointerButtons.Left) { dragging = false; return; }
        if (value.Type == InputEventType.KeyDown && !value.IsTextKey)
        {
            if (multiline && !readOnly && value.KeyCode is (byte)PhysicalKey.Up or (byte)PhysicalKey.Down)
            {
                // Hoch/Runter folgt den sichtbaren Umbruchzeilen und laeuft deshalb nicht durch buffer.Handle.
                int row = CursorRow();
                int target = Math.Clamp(row + (value.KeyCode == (byte)PhysicalKey.Up ? -1 : 1), 0, rows.Count - 1);
                int position = Math.Min(RowEnd(target), rows[target] + buffer.Cursor - rows[row]);
                if (extend) buffer.Select(buffer.Anchor, position);
                else buffer.MoveTo(position);
                followCursor = true;
                return;
            }
            int delta = (PhysicalKey)value.KeyCode switch
            {
                PhysicalKey.PageUp => -visibleRows,
                PhysicalKey.PageDown => visibleRows,
                PhysicalKey.Up when readOnly => -1,
                PhysicalKey.Down when readOnly => 1,
                _ => 0
            };
            if (delta != 0)
            {
                FirstRow = Math.Clamp(FirstRow + delta, 0, Math.Max(0, rows.Count - visibleRows));
                followCursor = false;
                return;
            }
            if (!multiline && value.KeyCode == (byte)PhysicalKey.Enter) { if (!value.IsRepeat) Submitted?.Invoke(); return; }
        }
        if (readOnly) return;
        if (buffer.Handle(value, extend)) followCursor = true;
    }

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        UiPainter.Frame(surface, Bounds, x, y, Focused && active);
        glyphWidth = painter.GlyphWidth;
        glyphHeight = painter.GlyphHeight;
        visibleRows = Math.Max(1, (Bounds.Height - 12) / glyphHeight);
        PrepareRows();
        int cursorRow = CursorRow();
        if (followCursor && !readOnly)
            FirstRow = Math.Clamp(FirstRow, Math.Max(0, cursorRow - visibleRows + 1), cursorRow);
        FirstRow = Math.Clamp(FirstRow, 0, Math.Max(0, rows.Count - visibleRows));
        if (!multiline)
        {
            firstColumn = Math.Clamp(firstColumn, Math.Max(0, buffer.Cursor - columns + 1), buffer.Cursor);
            firstColumn = Math.Clamp(firstColumn, 0, Math.Max(0, Text.Length - columns + 1));
        }
        var (selectionStart, selectionLength) = buffer.Selection;
        bool showSelection = selectionLength > 0 && active && (Focused || AlwaysShowSelection);
        for (int row = FirstRow; row < Math.Min(rows.Count, FirstRow + visibleRows); row++)
        {
            int start = Math.Min(RowEnd(row), rows[row] + firstColumn);
            int length = Math.Min(columns, RowEnd(row) - start);
            int top = y + Bounds.Y + 6 + (row - FirstRow) * glyphHeight;
            // Markierung je Zeile hinter dem Text, Farbe wie das fruehere Alles-Markieren (GE8).
            int from = Math.Max(start, selectionStart);
            int to = Math.Min(start + length, selectionStart + selectionLength);
            if (showSelection && to > from)
                surface.FillRectangle(x + Bounds.X + 6 + (from - start) * glyphWidth, top, (to - from) * glyphWidth, glyphHeight, UiPainter.Muted);
            painter.Text(surface, Masked ? new string('*', length) : Text.AsSpan(start, length), x + Bounds.X + 6, top, Bounds.Width - 12);
        }
        if (!readOnly && Focused && active && cursorRow >= FirstRow && cursorRow < FirstRow + visibleRows)
        {
            int column = buffer.Cursor - rows[cursorRow] - firstColumn;
            if (column < columns)
                surface.FillRectangle(x + Bounds.X + 6 + column * glyphWidth,
                    y + Bounds.Y + 6 + (cursorRow - FirstRow + 1) * glyphHeight - 2, glyphWidth, 2, UiPainter.Accent);
        }
    }

    private void PrepareRows()
    {
        int newColumns = Math.Max(1, (Bounds.Width - 12) / glyphWidth);
        if (revision == buffer.Revision && columns == newColumns) return;
        columns = newColumns;
        Reflow();
        revision = buffer.Revision;
    }

    private void Reflow()
    {
        rows.Clear();
        rows.Add(0);
        if (!multiline) return;
        if (readOnly) { WrapWords(Text, columns, rows); return; }
        string text = Text;
        int column = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n') { rows.Add(index + 1); column = 0; }
            else if (++column == columns && (index + 1 == text.Length || text[index + 1] != '\n'))
            { rows.Add(index + 1); column = 0; }
        }
    }

    /// <summary>Zeilen, die ein schreibgeschuetztes Feld mit dieser Spaltenzahl braucht (Wortumbruch).</summary>
    internal static int WrappedRows(string text, int columns)
    {
        var result = new List<int> { 0 };
        WrapWords(text, Math.Max(1, columns), result);
        return result.Count;
    }

    /// <summary>Bricht an Leerzeichen um, nur ohne Leerzeichen in der Zeile mitten im Wort.</summary>
    private static void WrapWords(string text, int columns, List<int> result)
    {
        int start = 0;
        while (start < text.Length)
        {
            int newline = text.IndexOf('\n', start);
            int end = newline < 0 ? text.Length : newline;
            while (end - start > columns)
            {
                int space = text.LastIndexOf(' ', start + columns, columns + 1);
                start = space > start ? space + 1 : start + columns;
                result.Add(start);
            }
            if (newline < 0) return;
            start = newline + 1;
            result.Add(start);
        }
    }

    // Zeichenposition unter dem Zeiger. Ueber dem Feld gilt die Zeile vor der ersten sichtbaren, damit Ziehen ueber den Rand weiter markiert
    // (followCursor rollt nach); der Innenabstand oben zaehlt wie bisher zur ersten Zeile.
    // Einzeilig gilt die gezeichnete waagrechte Verschiebung; links neben dem Feld zaehlt die Spalte vor der ersten sichtbaren, rechts
    // hoechstens eine hinter der letzten, damit Ziehen ueber den Rand je Zeigerbewegung um ein Zeichen nachrollt statt zu springen.
    private int PositionAt(int pointerX, int pointerY)
    {
        int row = pointerY < Bounds.Y ? FirstRow - 1 : FirstRow + Math.Max(0, pointerY - Bounds.Y - 6) / glyphHeight;
        row = Math.Clamp(row, 0, rows.Count - 1);
        int column = Math.Max(0, pointerX - Bounds.X - 6) / glyphWidth;
        if (multiline) return Math.Min(RowEnd(row), rows[row] + column);
        column = pointerX < Bounds.X ? -1 : Math.Min(columns, column);
        return Math.Clamp(firstColumn + column, 0, RowEnd(row));
    }

    // Maskiert wird alles markiert: Wortgrenzen wuerden den Aufbau eines Kennworts verraten.
    private void SelectWord(int position)
    {
        string text = Text;
        if (Masked) { buffer.Select(0, text.Length); return; }
        int start = position, end = position;
        while (start > 0 && IsWordCharacter(text[start - 1])) start--;
        while (end < text.Length && IsWordCharacter(text[end])) end++;
        buffer.Select(start, end);
    }

    private static bool IsWordCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

    private int CursorRow()
    {
        int row = rows.BinarySearch(buffer.Cursor);
        return row >= 0 ? row : ~row - 1;
    }

    private int RowEnd(int row)
    {
        int end = row + 1 < rows.Count ? rows[row + 1] : Text.Length;
        if (end > rows[row] && Text[end - 1] == '\n') end--;
        return end;
    }
}
