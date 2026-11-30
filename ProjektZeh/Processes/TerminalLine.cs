using System;
using System.Text;

namespace ProjektZeh.Processes;

/// <summary>
/// Die angefangene Zeile eines Programms im Rohmodus (Ladybird V3 raw), wie ein VT100 sie zeigen würde. Zeileneditoren wie
/// LibLine zeichnen die Eingabezeile nach jeder Taste neu: <c>\r</c>, Text, <c>ESC [ K</c> und Cursorbewegungen. Die Fenster von
/// ZehOS haben nur fertige Zeilen und eine Eingabezeile; deshalb wird hier nur diese eine Zeile ausgewertet: Zeichen überschreiben
/// an der Cursorspalte, <c>\r</c>, Backspace, Tab, CSI <c>K J C D G H f s u</c> und <c>ESC 7</c>/<c>ESC 8</c>. Zeilenwechsel
/// (<c>A</c>, <c>B</c>, die Zeile von <c>H</c>), Farben, private Folgen (<c>ESC [ ? …</c>), Zeichensatzfolgen (<c>ESC ( B</c>) und
/// unsichtbare Formatzeichen (<see cref="Hidden"/>) fallen weg.
/// </summary>
internal static class TerminalLine
{
    /// <summary>Weiter rechts setzt keine Folge den Cursor (ein <c>ESC [ 99999 C</c> soll keine riesige Zeile auffüllen).</summary>
    public const int MaxColumn = 4096;

    /// <summary>Wertet die Zeile aus; <paramref name="cursor"/> ist die Spalte des Cursors (0 ganz links), auch hinter dem Text.</summary>
    public static string Render(string text, out int cursor)
    {
        var cells = new StringBuilder(text.Length);
        cursor = 0;
        int saved = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\x1b')
            {
                if (i + 1 >= text.Length)
                {
                    break; // angefangene Folge: kommt mit dem nächsten write
                }

                char kind = text[i + 1];
                if (kind == '[')
                {
                    int end = i + 2;
                    while (end < text.Length && text[end] >= ' ' && text[end] <= '?')
                    {
                        end++;
                    }

                    if (end >= text.Length)
                    {
                        break;
                    }

                    Csi(cells, ref cursor, ref saved, text.AsSpan(i + 2, end - i - 2), text[end]);
                    i = end;
                }
                else if (kind == ']')
                {
                    // OSC (Fenstertitel): bis BEL oder ESC \, ohne Wirkung auf die Zeile.
                    int end = i + 2;
                    while (end < text.Length && text[end] != '\a' && !(text[end] == '\x1b' && end + 1 < text.Length && text[end + 1] == '\\'))
                    {
                        end++;
                    }

                    i = end < text.Length && text[end] == '\x1b' ? end + 1 : end;
                }
                else if (IsIntermediate(kind))
                {
                    // ESC, Zwischenbytes, Endbyte (ECMA-35, etwa ESC ( B für den Zeichensatz): ohne Wirkung auf die Zeile.
                    int end = i + 2;
                    while (end < text.Length && IsIntermediate(text[end]))
                    {
                        end++;
                    }

                    if (end >= text.Length)
                    {
                        break;
                    }

                    // Nur 0x30 bis 0x7E beendet die Folge; jedes andere Zeichen bricht sie ab und wirkt normal (#735 Review P3-1).
                    i = IsFinal(text[end]) ? end : end - 1;
                }
                else
                {
                    if (kind == '7')
                    {
                        saved = cursor;
                    }
                    else if (kind == '8')
                    {
                        cursor = saved;
                    }

                    i++;
                }

                continue;
            }

            switch (c)
            {
                case '\r':
                    cursor = 0;
                    continue;
                case '\b':
                    cursor = Math.Max(0, cursor - 1);
                    continue;
                case '\t':
                    cursor = Math.Min(MaxColumn, (cursor / 8 + 1) * 8);
                    continue;
            }

            if (c < ' ' || c == '\x7f' || (c >= '\x80' && c < '\xa0'))
            {
                continue;
            }

            int hidden = Hidden(text, i);
            if (hidden > 0)
            {
                i += hidden - 1;
                continue;
            }

            Put(cells, ref cursor, c);
        }

        return cells.ToString();
    }

    /// <summary>Zwischenbyte einer ESC-Folge (0x20 bis 0x2F, ECMA-35): danach kommt noch ein Endbyte.</summary>
    internal static bool IsIntermediate(char c) => c is >= ' ' and <= '/';

    /// <summary>Endbyte einer ESC-Folge mit Zwischenbytes (0x30 bis 0x7E, ECMA-35).</summary>
    internal static bool IsFinal(char c) => c is >= '0' and <= '~';

    /// <summary>
    /// Länge eines unsichtbaren Formatzeichens bei <paramref name="at"/> (0: sichtbar oder anderes Zeichen), das das Fenster nicht zeigt
    /// (Issue #735 P3-4 und Review P3-2): Bidi-Steuerzeichen (U+061C, U+200E/F, U+202A bis U+202E, U+2066 bis U+2069), Nullbreiten und
    /// unsichtbare Operatoren (U+00AD, U+180E, U+200B bis U+200D, U+2060 bis U+2064, U+FEFF), veraltete Formatzeichen (U+206A bis U+206F),
    /// Interlinear-Anmerkungen (U+FFF9 bis U+FFFB), Zeilen-/Absatztrenner (U+2028/9) und Tag-Zeichen (U+E0000 bis U+E007F, zwei
    /// UTF-16-Einheiten). Mit ihnen kann ein Programm Text anders aussehen lassen, als er ist (umgedrehte oder versteckte Teile).
    /// U+200C/U+200D fallen mit weg; Schriften, die sie für Ligaturen oder Emoji-Folgen brauchen, hat das Fenster nicht.
    /// </summary>
    internal static int Hidden(string text, int at)
    {
        char c = text[at];
        if (c == '\u00AD' || c == '\u061C' || c == '\u180E' || c is >= '\u200B' and <= '\u200F' || c is >= '\u2028' and <= '\u202E'
            || c is >= '\u2060' and <= '\u2064' || c is >= '\u2066' and <= '\u206F' || c == '\uFEFF' || c is >= '\uFFF9' and <= '\uFFFB')
        {
            return 1;
        }

        // Tag-Zeichen U+E0000 bis U+E007F: hohes Surrogat U+DB40, tiefes U+DC00 bis U+DC7F.
        return c == '\uDB40' && at + 1 < text.Length && text[at + 1] is >= '\uDC00' and <= '\uDC7F' ? 2 : 0;
    }

    private static void Put(StringBuilder cells, ref int cursor, char c)
    {
        if (cursor >= MaxColumn)
        {
            return;
        }

        if (cursor > cells.Length)
        {
            cells.Append(' ', cursor - cells.Length);
        }

        if (cursor == cells.Length)
        {
            cells.Append(c);
        }
        else
        {
            cells[cursor] = c;
        }

        cursor++;
    }

    private static void Csi(StringBuilder cells, ref int cursor, ref int saved, ReadOnlySpan<char> parameters, char final)
    {
        if (parameters.Length > 0 && parameters[0] is '?' or '>' or '<' or '=')
        {
            return; // private Folgen (Cursor sichtbar, eingeklammertes Einfügen …)
        }

        int first = Parameter(parameters, 0, 0);
        switch (final)
        {
            case 'K':
            case 'J':
                // Nur diese Zeile: 0 bis zum Ende, 1 bis zum Cursor, 2 (und J 3) alles.
                if (first == 0)
                {
                    cells.Length = Math.Min(cells.Length, cursor);
                }
                else if (first == 1)
                {
                    for (int k = 0; k < Math.Min(cells.Length, cursor + 1); k++)
                    {
                        cells[k] = ' ';
                    }
                }
                else
                {
                    cells.Clear();
                }

                break;
            case 'C':
                cursor = Math.Min(MaxColumn, cursor + Math.Max(1, first));
                break;
            case 'D':
                cursor = Math.Max(0, cursor - Math.Max(1, first));
                break;
            case 'G':
                cursor = Math.Min(MaxColumn, Math.Max(1, first) - 1);
                break;
            case 'H':
            case 'f':
                // Zeile, Spalte: nur die Spalte zählt (es gibt nur diese eine Zeile).
                cursor = Math.Min(MaxColumn, Math.Max(1, Parameter(parameters, 1, 1)) - 1);
                break;
            case 's':
                saved = cursor;
                break;
            case 'u':
                cursor = saved;
                break;
        }
    }

    /// <summary>Der <paramref name="index"/>-te Zahlenparameter (durch <c>;</c> getrennt); leer oder fehlend: <paramref name="fallback"/>.</summary>
    private static int Parameter(ReadOnlySpan<char> parameters, int index, int fallback)
    {
        int at = 0;
        for (int n = 0; n < index; n++)
        {
            int sep = parameters.Slice(at).IndexOf(';');
            if (sep < 0)
            {
                return fallback;
            }

            at += sep + 1;
        }

        int value = 0;
        bool any = false;
        for (int k = at; k < parameters.Length && parameters[k] is >= '0' and <= '9'; k++)
        {
            value = Math.Min(MaxColumn * 10, value * 10 + (parameters[k] - '0'));
            any = true;
        }

        return any ? value : fallback;
    }
}
