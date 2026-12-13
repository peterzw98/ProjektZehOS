using System;
namespace ProjektZeh.Runtime;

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

    /// <summary>
    /// #1173: "zehos.cpu0=aus" hält CPU 0 wie seit E7-A frei von Linux-Programmen, "zehos.cpu0=programme" ist die Vorgabe; die letzte
    /// gültige Angabe gilt, ein anderer Wert ändert nichts. Gespeichert ist das Opt-out, damit <c>default(BootOptions)</c> die Vorgabe meldet.
    /// </summary>
    public bool Cpu0Reserved { get; init; }

    /// <summary>
    /// #1173: Linux-Programme rechnen zusätzlich auf CPU 0, wenn genau eine Worker-CPU bleibt und sie nicht CPU 0 ist (zwei CPUs,
    /// "zehos.cpus=2", Hyperthreading aus auf zwei Kernen). Dort teilten sich sonst Oberfläche, Browser und Decoder eine CPU, während CPU 0
    /// fast leer lief (smp2, 720p60 rund 45 gegen 60 Bilder/s). Ab zwei Worker-CPUs bleibt CPU 0 den Interrupts und Diensten (E7-A);
    /// dafür gibt es keine Messung.
    /// </summary>
    public bool ProgramsOnCpu0(int workerCount, bool workersContainCpu0) => !Cpu0Reserved && workerCount == 1 && !workersContainCpu0;

    /// <summary>
    /// #1173: CPU-Menge eines Linux-Laufs aus der geerbten Menge (Worker-CPUs). Mit zehos.linuxsmp=0 nur deren erste CPU, nie CPU 0 allein
    /// dazu: Der Scheduler hielte seine Threads sonst für Dienstthreads (<see cref="Scheduling.ClassPlacement.InitialClass"/>).
    /// </summary>
    public static LinuxRunCpus PlaceLinuxRun(int inheritedCount, bool linuxSmp, bool programsOnCpu0) =>
        !linuxSmp ? (inheritedCount > 1 ? LinuxRunCpus.FirstInherited : LinuxRunCpus.Inherited)
        : programsOnCpu0 ? LinuxRunCpus.ProgramCpus : LinuxRunCpus.Inherited;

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
        bool cpu0Reserved = false;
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
                if (string.Equals(word, Cpu0Prefix + "aus", StringComparison.Ordinal))
                    cpu0Reserved = true;
                else if (string.Equals(word, Cpu0Prefix + "programme", StringComparison.Ordinal))
                    cpu0Reserved = false;
            }
            else if (word.StartsWith(TlbTimeoutPrefix, StringComparison.Ordinal))
            {
                if (int.TryParse(word.AsSpan(TlbTimeoutPrefix.Length), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var ms))
                    tlbTimeout = ms;
            }
        }
        return new BootOptions(cpus, smtOff) { LinuxSmpOff = linuxSmpOff, TlbTimeoutMs = tlbTimeout, Cpu0Reserved = cpu0Reserved };
    }
}

/// <summary>#1173: Wahl von <see cref="BootOptions.PlaceLinuxRun"/>.</summary>
internal enum LinuxRunCpus
{
    /// <summary>Die geerbte Menge bleibt.</summary>
    Inherited,
    /// <summary>zehos.linuxsmp=0: nur die erste CPU der geerbten Menge.</summary>
    FirstInherited,
    /// <summary>Worker-CPU und CPU 0 (<see cref="BootOptions.ProgramsOnCpu0"/>).</summary>
    ProgramCpus,
}
