using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Shell;

namespace ProjektZeh.Processes;

/// <summary>Empfänger roher Ausgabebytes (etwa ein Spiegel ins serielle Protokoll).</summary>
internal delegate void ByteSink(ReadOnlySpan<byte> data);

/// <summary>
/// Deskriptor 0 bis 2 eines Linux-Prozesses (V3): Bytes gehen zeilenweise an das Terminal. <see cref="ITextOutput"/> kennt nur
/// ganze Zeilen; eine Zeile ohne Zeilenende bleibt deshalb bis zum nächsten <c>\n</c>, bis <see cref="MaxLine"/> Bytes oder bis
/// <see cref="Flush"/> (Prozessende) stehen. Bytes werden erst beim Ausgeben als UTF-8 gelesen, damit ein Zeichen, das über zwei
/// <c>write</c>-Aufrufe verteilt ist, ganz bleibt.
/// Mit einer <see cref="LinuxTerminalSession"/> liest fd 0 die Enter-Zeilen des Fensters (V3 stdin); ohne sie ist die Eingabe
/// leer wie <c>/dev/null</c> (Prüfläufe über die serielle Schnittstelle).
/// Nur mit Sitzung ist der Deskriptor ein Terminal (<see cref="ILinuxTerminal"/>, V3 termios): Prüfläufe ohne Fenster behalten
/// voll gepuffertes stdout wie bei einer Umleitung in eine Datei, damit ihre erwarteten Ausgaben gleich bleiben.
/// </summary>
internal sealed class TerminalDescriptor : ILinuxAbortableInput, ILinuxTerminal
{
    /// <summary>Höchstens so viele Bytes ohne Zeilenende werden gesammelt, dann als Zeile ausgegeben.</summary>
    public const int MaxLine = 4096;

    private readonly ITextOutput _output;
    private readonly byte[] _line = new byte[MaxLine];
    private int _length;

    // Schützt _line und _length (Lars-Review #862 P5): fd 1 und 2 aller Threads und Kinder eines Laufs sind dieses eine Objekt, und
    // Systemaufrufe laufen auf mehreren CPUs. Sperrreihenfolge: _gate vor der Sperre der LinuxTerminalSession (SetPrompt, TakePrompt,
    // Respond); die Sitzung ruft nie zurück. WriteLine läuft nie unter _gate (Deliver), weil es bei voller Warteschlange wartet. Lesen (ReadInput, WaitInput) läuft außerhalb, damit ein wartendes read keine
    // Ausgabe anderer Threads aufhält.
    private readonly object _gate = new();
    private volatile bool _closed;

    // Fertige Zeilen, die noch an _output gehen (Nachtrag P3 aus Review P5-P9): Die Sitzung wartet in WriteLine, solange ihre
    // Warteschlange voll ist. Unter _gate gewartet, hingen alle anderen Writer, PublishPrompt und Flush ohne Abbruchprüfung an der
    // Sperre. Deshalb werden Zeilen unter _gate nur gesammelt und von Deliver außerhalb ausgegeben. _pending, _queued, _delivered und
    // _delivering nur unter _gate.
    private readonly Queue<string> _pending = new();
    private long _queued;
    private long _delivered;
    private bool _delivering;

    // Writer, der gerade stückweise schreibt (Review p3-gate P3 b): Solange er nicht alle Bytes in Zeilen zerlegt hat, setzt kein
    // anderer Writer Bytes in _line, damit ein write atomar bleibt wie vorher unter _gate. 0 = keiner. Nur unter _gate.
    private long _owner;
    private long _tickets;

    // Ein read/poll wartet auf Eingabe, konnte die angefangene Zeile aber noch nicht als Aufforderung zeigen, weil frühere Zeilen
    // noch ausgegeben wurden oder ein Writer sie noch füllt (Review p3-gate P3 a). Wer danach die letzte Zeile übergibt oder sein
    // write beendet, zeigt sie (TryPublishPrompt). Nur unter _gate.
    private bool _promptWanted;

    /// <summary>Höchstens so viele gesammelte Zeilen; dann gibt der Writer erst aus, bevor er weiter zerlegt (Grenze für den Kernelheap).</summary>
    public const int MaxPending = 64;

    public TerminalDescriptor(ITextOutput output)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _session = output as LinuxTerminalSession;
    }

    private readonly LinuxTerminalSession? _session;

    // termios und Vordergrundgruppe liest und setzt nur der Programmthread (ioctl); fd 0 bis 2 sind dieses eine Objekt.
    private byte[] _termios = LinuxSyscalls.DefaultTermios();

    public bool IsTerminal => _session != null;

    // Kanonisch (ICANON): Zeilen sind Ausgaben eines Zeilenterminals; sonst (Rohmodus) zeichnet ein Zeileneditor die Zeile neu.
    private bool _canonical = true;

    public byte[] Termios
    {
        get => _termios;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            // ioctl liest immer TermiosSize Byte; ein kürzeres Feld (andere Aufrufer, Tests) wäre ein Programmfehler, nicht ein halber Zustand.
            if (value.Length < LinuxSyscalls.TermiosSize)
            {
                throw new ArgumentException($"termios braucht {LinuxSyscalls.TermiosSize} Byte, nicht {value.Length}", nameof(value));
            }

            _termios = value;
            uint iflag = BitConverter.ToUInt32(value, 0);
            uint lflag = BitConverter.ToUInt32(value, 12);
            _canonical = (lflag & LinuxSyscalls.ICANON) != 0;
            _session?.SetMode(_canonical, (lflag & LinuxSyscalls.ISIG) != 0, (iflag & LinuxSyscalls.ICRNL) != 0);
        }
    }

    public (ushort Rows, ushort Columns) WindowSize => _session?.WindowSize ?? ((ushort)24, (ushort)80);

    public int ForegroundGroup { get; set; }

    /// <summary>Bekommt jeden Schreibaufruf unverändert, bevor er in Zeilen zerlegt wird (Prüfskripte vergleichen Bytes).</summary>
    public ByteSink? Mirror { get; set; }

    public long Write(ReadOnlySpan<byte> data)
    {
        if (_closed)
        {
            // Die Shell ist schon weiter (Programm nach dem Zeitlimit nicht beendet): Ausgaben verwerfen, wie ein geschlossenes Terminal.
            return data.Length;
        }

        int done = 0;
        long ticket = 0;
        try
        {
            do
            {
                long upTo;
                lock (_gate)
                {
                    if (_owner != 0 && _owner != ticket)
                    {
                        // Ein anderes write ist noch nicht ganz zerlegt: warten, ohne Sperre (wie auf eine volle Pipe).
                        upTo = -1;
                    }
                    else
                    {
                        upTo = Take(data, ref done, ref ticket);
                    }
                }

                if (upTo < 0)
                {
                    if (_closed)
                    {
                        return data.Length;
                    }

                    Thread.Sleep(1);
                    continue;
                }

                // Erst zurück, wenn die eigenen Zeilen übergeben sind (wie vorher: write wartet bei voller Warteschlange der Sitzung).
                Deliver(upTo);
            }
            while (done < data.Length);
        }
        finally
        {
            if (ticket != 0)
            {
                lock (_gate)
                {
                    if (_owner == ticket)
                    {
                        _owner = 0;
                    }

                    TryPublishPrompt();
                }
            }
        }

        return data.Length;
    }

    /// <summary>
    /// Zerlegt die nächsten Bytes von <paramref name="data"/> in Zeilen und gibt zurück, bis zu welcher Zeile der Writer warten muss
    /// (0 = keine). Bleiben Bytes übrig, gehört die Zeile weiter diesem Writer (<see cref="_owner"/>). Nur unter <see cref="_gate"/>.
    /// </summary>
    private long Take(ReadOnlySpan<byte> data, ref int done, ref long ticket)
    {
        // Stückweise, bis MaxPending Zeilen gesammelt sind: Ein write mit vielen Zeilenenden füllt sonst unter der Sperre
        // beliebig viel Speicher. Jedes Byte erzeugt höchstens eine Zeile.
        int start = done;
        long before = _queued;
        Reclaim();
        while (done < data.Length && _pending.Count < MaxPending)
        {
            Put(data[done++]);
        }

        // Unter der Sperre: Der Spiegel sieht die Bytes in derselben Reihenfolge wie die Zeilen.
        // Bei vollem _pending ging kein Byte: dann keinen leeren Ausschnitt melden (Review p3-gate P3 c).
        if (done > start)
        {
            Mirror?.Invoke(data.Slice(start, done - start));
        }

        if (done < data.Length && ticket == 0)
        {
            ticket = ++_tickets;
            _owner = ticket;
        }

        // Ohne eigene Zeile (etwa "> " vor einem read) nicht auf Zeilen anderer warten; die Warteschlange hält die Reihenfolge.
        // Ist _pending schon von anderen voll, ging kein Byte: dann auf (oder mit) die nächste Zeile warten, sonst liefe die Schleife leer.
        return _queued > before ? _queued : done == start && done < data.Length ? _delivered + 1 : 0;
    }

    /// <summary>Ein Byte in die Zeile. Nur unter <see cref="_gate"/>.</summary>
    private void Put(byte b)
    {
        if (b == (byte)'\n')
        {
            Emit();
            return;
        }

        if (_length == MaxLine && (_canonical || !Compact()))
        {
            EmitFull();
        }

        _line[_length++] = b;
        if (b == (byte)'n' && IsStatusRequest())
        {
            AnswerStatusRequest();
        }
    }

    /// <summary>
    /// Gibt gesammelte Zeilen außerhalb von <see cref="_gate"/> aus, bis die ersten <paramref name="upTo"/> übergeben sind. Immer nur
    /// ein Thread gibt eine Zeile aus (<see cref="_delivering"/>), deshalb bleibt die Reihenfolge; wer seine Zeilen bei einem anderen
    /// sieht, wartet ohne Sperre. Ein Thread nimmt dabei auch Zeilen anderer mit, aber nie mehr als bis zu seiner eigenen letzten.
    /// </summary>
    private void Deliver(long upTo)
    {
        while (true)
        {
            string? line = null;
            lock (_gate)
            {
                if (_delivered >= upTo)
                {
                    return;
                }

                if (!_delivering)
                {
                    // _delivered < upTo <= _queued und niemand gibt aus: Die nächste Zeile steht in _pending.
                    _delivering = true;
                    line = _pending.Dequeue();
                }
            }

            if (line == null)
            {
                // Ein anderer Thread gibt gerade aus (wartet vielleicht in der vollen Sitzung); das ist die Wartezeit einer vollen Pipe.
                Thread.Sleep(1);
                continue;
            }

            try
            {
                _output.WriteLine(line);
            }
            finally
            {
                lock (_gate)
                {
                    _delivered++;
                    _delivering = false;
                    TryPublishPrompt();
                }
            }
        }
    }

    /// <summary>
    /// Danach nimmt der Deskriptor nichts mehr an (Schreiben meldet Erfolg und verwirft). Darf von einem anderen Thread als dem
    /// schreibenden kommen; eine Zeile, die gerade ausgegeben wird, erscheint noch.
    /// </summary>
    public void Close() => _closed = true;

    /// <summary>Gibt eine angefangene Zeile aus (Prozessende).</summary>
    public void Flush()
    {
        while (true)
        {
            long upTo;
            lock (_gate)
            {
                // Ein write, das noch zerlegt wird, nicht mitten in seiner Zeile teilen (Review p3-gate P3 b).
                if (_owner == 0 || _closed)
                {
                    Reclaim();
                    if (_length > 0)
                    {
                        Emit();
                    }

                    upTo = _queued;
                }
                else
                {
                    upTo = -1;
                }
            }

            if (upTo >= 0)
            {
                Deliver(upTo);
                return;
            }

            Thread.Sleep(1);
        }
    }

    public long ReadInput(Span<byte> dst) => ReadInputAs(dst, null);

    public long ReadInputAs(Span<byte> dst, ILinuxAbort? abort)
    {
        if (_session == null)
        {
            return 0;
        }

        PublishPrompt();
        return _session.ReadInput(dst, abort);
    }

    /// <summary>ioctl FIONREAD (V33): Bytes im Eingabepuffer, die ein read sofort liefert (fertige Zeilen, im Rohmodus alle Zeichen).</summary>
    public long InputBytes => _session?.InputBytes ?? 0;

    public bool InputReady => _session?.InputReady ?? true;

    public bool WaitInput(long timeoutMs) => WaitInputAs(timeoutMs, null);

    public bool WaitInputAs(long timeoutMs, ILinuxAbort? abort)
    {
        if (_session == null)
        {
            return true;
        }

        // poll wartet wie read auf eine Zeile (etwa REPLs, die erst pollen): die Aufforderung muss schon dabei sichtbar sein.
        PublishPrompt();
        return _session.WaitInput(timeoutMs, abort);
    }

    /// <summary>
    /// Wie an einem Terminal steht eine angefangene Zeile ("> ") schon da, wenn das Programm auf Eingabe wartet: Die Shell zeigt
    /// sie als Eingabeaufforderung und gibt sie mit der Enter-Zeile aus.
    /// </summary>
    private void PublishPrompt()
    {
        lock (_gate)
        {
            _promptWanted = true;
            TryPublishPrompt();
        }
    }

    /// <summary>
    /// Zeigt die angefangene Zeile als Aufforderung, wenn ein read/poll sie will. Nur, wenn alle früheren Zeilen übergeben sind und
    /// kein write sie noch füllt: Sonst stünde die Aufforderung vor Zeilen, die ein anderer Thread noch ausgibt. Dann zeigt sie, wer
    /// die letzte Zeile übergibt oder sein write beendet; gewartet wird hier nicht (poll/read anderer Threads hängen sonst an einer
    /// vollen Sitzung). Nur unter <see cref="_gate"/>.
    /// </summary>
    private void TryPublishPrompt()
    {
        if (!_promptWanted || _session == null || _owner != 0 || _delivered != _queued)
        {
            return;
        }

        _promptWanted = false;
        if (_length > 0 && !_session.InputReady)
        {
            _session.SetPrompt(_line.AsSpan(0, _length).ToArray());
            _length = 0;
        }
    }

    /// <summary>Holt eine nicht beantwortete Eingabeaufforderung zurück in die Zeile: Weitere Ausgaben setzen sie fort. Nur unter <see cref="_gate"/>.</summary>
    private void Reclaim()
    {
        byte[]? prompt = _session?.TakePrompt();
        if (prompt == null)
        {
            return;
        }

        // Die Aufforderung war vor dem Lesen die ganze angefangene Zeile; was danach kam, hängt dahinter.
        int keep = Math.Min(_length, MaxLine - prompt.Length);
        Array.Copy(_line, 0, _line, prompt.Length, Math.Max(0, keep));
        prompt.CopyTo(_line, 0);
        _length = prompt.Length + Math.Max(0, keep);
    }

    /// <summary>true, wenn die Zeile gerade mit <c>ESC [ 6 n</c> endet (DSR, Frage nach der Cursorposition).</summary>
    private bool IsStatusRequest() =>
        _session != null && _length >= 4 && _line[_length - 4] == 0x1b && _line[_length - 3] == (byte)'[' && _line[_length - 2] == (byte)'6';

    /// <summary>
    /// Antwortet wie ein VT100 mit <c>ESC [ Zeile ; Spalte R</c> in die Eingabe (V3 raw): LibLine fragt so vor jeder Eingabezeile
    /// und liest, bis die Antwort kommt. Die angefangene Zeile steht im Fenster ganz unten, die Zeile ist deshalb die letzte; die
    /// Spalte ergibt sich aus dem, was das Programm bisher gezeichnet hat. Die Frage selbst wird nicht angezeigt.
    /// </summary>
    private void AnswerStatusRequest()
    {
        _length -= 4;
        TerminalLine.Render(Encoding.UTF8.GetString(_line, 0, _length), out int cursor);
        string answer = "\x1b[" + WindowSize.Rows + ";" + (cursor + 1) + "R";
        _session!.Respond(Encoding.ASCII.GetBytes(answer));
    }

    /// <summary>
    /// Rohmodus: Ein Zeileneditor zeichnet die Zeile bei jeder Taste neu und schreibt dabei lange kein Zeilenende. Statt die
    /// Neuzeichnungen als Zeile auszugeben, wird die volle Zeile durch ihren Stand ersetzt (Text, dann Cursor mit <c>ESC [ n G</c>).
    /// Eine angefangene Folge am Ende bleibt dahinter. false, wenn auch der Stand die Zeile füllt.
    /// </summary>
    private bool Compact()
    {
        int cut = IncompleteTail(_line, _length);
        int keep = cut < 0 ? _length : cut;
        string text = TerminalLine.Render(Encoding.UTF8.GetString(_line, 0, keep), out int cursor);
        byte[] state = Encoding.UTF8.GetBytes(text + "\x1b[" + (cursor + 1) + "G");
        int tail = _length - keep;
        if (state.Length + tail > MaxLine / 2)
        {
            return false;
        }

        Array.Copy(_line, keep, _line, state.Length, tail);
        state.CopyTo(_line, 0);
        _length = state.Length + tail;
        return true;
    }

    /// <summary>
    /// Gibt eine volle Zeile aus (V3-Review P3 b): Eine angefangene ESC-Folge oder ein angefangenes UTF-8-Zeichen am Ende wandert
    /// in die nächste Zeile, sonst bliebe vom Rest der Folge etwa "[31m" sichtbar. Ist die ganze Zeile eine einzige Folge, geht sie so.
    /// </summary>
    private void EmitFull()
    {
        int cut = IncompleteTail(_line, _length);
        if (cut <= 0)
        {
            Emit();
            return;
        }

        int rest = _length - cut;
        byte[] tail = new byte[rest];
        Array.Copy(_line, cut, tail, 0, rest);
        _length = cut;
        Emit();
        tail.CopyTo(_line, 0);
        _length = rest;
    }

    /// <summary>Anfang einer am Ende abgeschnittenen ESC-Folge oder UTF-8-Folge, sonst -1.</summary>
    internal static int IncompleteTail(byte[] line, int length)
    {
        // UTF-8: höchstens drei Folgebytes zurück bis zum Startbyte; reicht die Länge nicht, ist das Zeichen angefangen.
        for (int i = length - 1; i >= 0 && i >= length - 4; i--)
        {
            byte b = line[i];
            if ((b & 0xc0) == 0x80)
            {
                continue;
            }

            int need = b >= 0xf0 ? 4 : b >= 0xe0 ? 3 : b >= 0xc0 ? 2 : 1;
            if (length - i < need)
            {
                return i;
            }

            break;
        }

        // Letztes ESC suchen; ist seine Folge bis zum Ende nicht abgeschlossen, beginnt dort der Rest.
        int esc = Array.LastIndexOf(line, (byte)0x1b, length - 1, length);
        if (esc < 0)
        {
            return -1;
        }

        if (esc == length - 1)
        {
            return esc;
        }

        byte kind = line[esc + 1];
        if (kind == (byte)'[')
        {
            for (int i = esc + 2; i < length; i++)
            {
                if (line[i] < 0x20 || line[i] > 0x3f)
                {
                    return -1; // Endbyte (oder ein Zeichen, das die Folge abbricht) ist da.
                }
            }

            return esc;
        }

        if (TerminalLine.IsIntermediate((char)kind))
        {
            // ESC ( B und ähnliche: fertig erst mit dem Byte nach den Zwischenbytes.
            for (int i = esc + 2; i < length; i++)
            {
                if (!TerminalLine.IsIntermediate((char)line[i]))
                {
                    return -1;
                }
            }

            return esc;
        }

        if (kind == (byte)']')
        {
            for (int i = esc + 2; i < length; i++)
            {
                if (line[i] == 0x07)
                {
                    return -1;
                }
            }

            return esc;
        }

        return -1;
    }

    /// <summary>Stellt die Zeile zur Ausgabe ein (<see cref="Deliver"/> schreibt sie). Nur unter <see cref="_gate"/> (auch über Write, Flush, EmitFull).</summary>
    private void Emit()
    {
        string text = Encoding.UTF8.GetString(_line, 0, _length);
        // Im Rohmodus ist die Zeile das, was der Zeileneditor zuletzt gezeichnet hat (V3 raw), nicht die Folge seiner Neuzeichnungen.
        _pending.Enqueue(_canonical ? Printable(text) : TerminalLine.Render(text, out _).TrimEnd(' '));
        _queued++;
        _length = 0;
    }

    /// <summary>
    /// Was ein Zeilenterminal von einer Zeile zeigen kann (V3-Review P3 c): Die Terminals von ZehOS kennen keine Steuerfolgen und
    /// zeigten ESC und andere Steuerzeichen als Zeichen. ANSI-Folgen (CSI <c>ESC [ … Endbyte</c>, OSC <c>ESC ] … BEL|ST</c>, ESC mit
    /// Zwischenbytes und Endbyte wie <c>ESC ( B</c>, sonst ESC und ein Zeichen) und unsichtbare Formatzeichen
    /// (<see cref="TerminalLine.Hidden"/>) fallen weg, Backspace löscht das Zeichen davor, ein <c>\r</c> mitten in der Zeile
    /// beginnt sie neu (Fortschrittsanzeigen), eines am Ende gehört zum Zeilenende. Tab bleibt, die übrigen Steuerzeichen fallen weg.
    /// Das Neubeginnen geschieht erst beim nächsten sichtbaren Zeichen (V3-Review P3 a): Nach "ab\r" nur noch Steuerfolgen
    /// (etwa "\x1b[0m") ist das <c>\r</c> noch Zeilenende, die Zeile bleibt "ab".
    /// </summary>
    internal static string Printable(string text)
    {
        var result = new StringBuilder(text.Length);
        bool restart = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\x1b')
            {
                i = SkipEscape(text, i);
                continue;
            }

            if (c == '\r')
            {
                restart = true;
                continue;
            }

            if (c == '\b')
            {
                if (!restart && result.Length > 0)
                {
                    result.Length--;
                }

                continue;
            }

            if ((c < ' ' && c != '\t') || c == '\x7f' || (c >= '\x80' && c < '\xa0'))
            {
                continue;
            }

            int hidden = TerminalLine.Hidden(text, i);
            if (hidden > 0)
            {
                i += hidden - 1;
                continue;
            }

            if (restart)
            {
                result.Clear();
                restart = false;
            }

            result.Append(c);
        }

        return result.ToString();
    }

    /// <summary>Index des letzten Zeichens der Steuerfolge ab dem ESC bei <paramref name="at"/>; eine abgeschnittene Folge reicht bis zum Ende.</summary>
    private static int SkipEscape(string text, int at)
    {
        if (at + 1 >= text.Length)
        {
            return at;
        }

        char kind = text[at + 1];
        if (kind == '[')
        {
            // CSI: Parameter und Zwischenbytes (0x20 bis 0x3F), dann ein Endbyte 0x40 bis 0x7E.
            int i = at + 2;
            while (i < text.Length && text[i] >= ' ' && text[i] <= '?')
            {
                i++;
            }

            return Math.Min(i, text.Length - 1);
        }

        if (kind == ']')
        {
            // OSC (etwa Fenstertitel): bis BEL oder ESC \.
            for (int i = at + 2; i < text.Length; i++)
            {
                if (text[i] == '\a')
                {
                    return i;
                }

                if (text[i] == '\x1b' && i + 1 < text.Length && text[i + 1] == '\\')
                {
                    return i + 1;
                }
            }

            return text.Length - 1;
        }

        if (TerminalLine.IsIntermediate(kind))
        {
            // ESC, Zwischenbytes, Endbyte (ECMA-35, etwa ESC ( B aus tput sgr0): sonst bliebe das Endbyte sichtbar (Issue #735 P3-4).
            int i = at + 2;
            while (i < text.Length && TerminalLine.IsIntermediate(text[i]))
            {
                i++;
            }

            // Nur 0x30 bis 0x7E beendet die Folge; jedes andere Zeichen (ESC, CR, BS, ab 0x80) bricht sie ab und wird normal
            // verarbeitet (#735 Review P3-1), sonst würde eine folgende CSI sichtbar oder ein Surrogatpaar halbiert.
            if (i >= text.Length)
            {
                return text.Length - 1;
            }

            return TerminalLine.IsFinal(text[i]) ? i : i - 1;
        }

        return at + 1;
    }
}
