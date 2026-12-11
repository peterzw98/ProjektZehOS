using System;
namespace ProjektZeh.Runtime;

/// <summary>Versuch #1173: wer bei genau zwei CPUs zusätzlich auf CPU 0 rechnen darf ("zehos.cpu0=").</summary>
internal enum Cpu0Use
{
    /// <summary>Stand E7-A: CPU 0 gehört den Interrupts und den Cosmos-Dienstthreads.</summary>
    Reserved = 0,
    /// <summary>"programme": Threads der Linux-Programme dürfen auf CPU 0, die Dienstthreads dort haben Vorrang (Klasse Interaktiv).</summary>
    Programs,
    /// <summary>"programme-roh": wie Programs, Dienstthreads bleiben in Klasse Normal (Gegenprobe für den Vorrang).</summary>
    ProgramsPlain,
    /// <summary>"alles": auch Hauptschleife und Worker dürfen auf CPU 0 (hebt E7-A auf; nur Vergleichswert).</summary>
    Everything,
}

/// <summary>Schalter der Kernel-Kommandozeile (Limine <c>cmdline:</c>), ohne Cosmos-Typen.</summary>
internal readonly record struct BootOptions(int? Cpus, bool SmtOff)
{
    private const string CpusPrefix = "zehos.cpus=";
    private const string SmtOffWord = "zehos.smt=off";
    private const string LinuxSmpPrefix = "zehos.linuxsmp=";
    private const string Cpu0Prefix = "zehos.cpu0=";
    private const string TlbTimeoutPrefix = "zehos.tlbtimeout=";

    /// <summary>
    /// N4-S2/N4-Z: Die Threads eines Linux-Laufs laufen auf allen CPUs seiner Menge (Vorgabe seit Tor N4-Z). "zehos.linuxsmp=0" bindet
    /// sie wie vor N4 an eine CPU (Opt-out), "zehos.linuxsmp=1" schaltet wieder ein; ein ungueltiger Wert aendert nichts.
    /// </summary>
    public bool LinuxSmp => !LinuxSmpOff;

    /// <summary>
    /// Gespeichert ist das Opt-out, damit auch <c>default(BootOptions)</c> (vor <see cref="Parse"/>) die Vorgabe "an" meldet.
    /// </summary>
    public bool LinuxSmpOff { get; init; }

    /// <summary>Versuch #1173, siehe <see cref="Cpu0Use"/>; ein unbekannter Wert ändert nichts.</summary>
    public Cpu0Use Cpu0 { get; init; }

    /// <summary>N4-S1: "zehos.tlbtimeout=&lt;ms&gt;" (0 = nie) fuer die Panikgrenze des TLB-Abschusses; null laesst die Cosmos-Vorgabe (5000 ms).</summary>
    public int? TlbTimeoutMs { get; init; }

    /// <summary>
    /// Liest "zehos.cpus=&lt;n&gt;" (n &gt;= 1) und "zehos.smt=off" aus der Kernel-Kommandozeile. Unbekanntes wird ignoriert,
    /// ein ungültiger Wert gilt als nicht angegeben. Es zählen nur ganze, durch Leerzeichen getrennte Wörter.
    /// </summary>
    public static BootOptions Parse(string? commandLine)
    {
        int? cpus = null;
        bool smtOff = false;
        bool linuxSmpOff = false;
        int? tlbTimeout = null;
        var cpu0 = Cpu0Use.Reserved;
        if (string.IsNullOrWhiteSpace(commandLine))
            return new BootOptions(null, false);

        foreach (var word in commandLine.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.StartsWith(CpusPrefix, StringComparison.Ordinal))
            {
                // Bei mehrfacher Angabe gilt die letzte gültige.
                if (int.TryParse(word.AsSpan(CpusPrefix.Length), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1)
                    cpus = n;
            }
            else if (string.Equals(word, SmtOffWord, StringComparison.Ordinal))
            {
                smtOff = true;
            }
            else if (word.StartsWith(LinuxSmpPrefix, StringComparison.Ordinal))
            {
                // Nur "0" und "1" zaehlen; die letzte gueltige Angabe gilt, damit ein angehaengtes "=0" eine Vorgabe des Bootmenues aufhebt.
                if (string.Equals(word, LinuxSmpPrefix + "0", StringComparison.Ordinal))
                    linuxSmpOff = true;
                else if (string.Equals(word, LinuxSmpPrefix + "1", StringComparison.Ordinal))
                    linuxSmpOff = false;
            }
            else if (word.StartsWith(Cpu0Prefix, StringComparison.Ordinal))
            {
                cpu0 = word[Cpu0Prefix.Length..] switch
                {
                    "aus" => Cpu0Use.Reserved,
                    "programme" => Cpu0Use.Programs,
                    "programme-roh" => Cpu0Use.ProgramsPlain,
                    "alles" => Cpu0Use.Everything,
                    _ => cpu0,
                };
            }
            else if (word.StartsWith(TlbTimeoutPrefix, StringComparison.Ordinal))
            {
                if (int.TryParse(word.AsSpan(TlbTimeoutPrefix.Length), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var ms))
                    tlbTimeout = ms;
            }
        }
        return new BootOptions(cpus, smtOff) { LinuxSmpOff = linuxSmpOff, TlbTimeoutMs = tlbTimeout, Cpu0 = cpu0 };
    }
}
