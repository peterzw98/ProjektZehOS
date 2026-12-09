using System;
using System.Globalization;
using System.Text;
using ProjektZeh.Shared;

namespace ProjektZeh.Update;

/// <summary>
/// K1: Zustand der zwei Kernel-Startplaetze (boot/zehos-slots.txt auf der Bootpartition). Reine Daten und strenges Lesen;
/// wer wann schreibt, regeln Update (K1b) und Installer (K1c).
/// </summary>
/// <param name="Active">Platz, den der Bootloader ohne Eingriff startet ('a' oder 'b').</param>
/// <param name="VersionA">ZehOS-Version in Platz A; null, wenn dort kein Kernel liegt.</param>
/// <param name="VersionB">ZehOS-Version in Platz B; null, wenn dort kein Kernel liegt.</param>
/// <param name="Trial">Platz, der nach einem Update zur Probe startet; null ohne Probe.</param>
/// <param name="Tries">Verbleibende Startversuche fuer <paramref name="Trial"/>; 0 ohne Probe oder nach dem letzten Abzug.</param>
/// <param name="Rejected">Zuletzt verworfene Version; null, wenn keine.</param>
internal sealed record BootSlots(char Active, string? VersionA, string? VersionB, char? Trial, int Tries, string? Rejected)
{
    internal const string StatePath = "boot/zehos-slots.txt";
    internal const int MaximumBytes = 512;
    internal const int MaximumTries = 9;
    private const string Header = "zehos-slots 1";

    public static string KernelPath(char slot) => slot == 'a' ? "boot/kernel-a.elf" : "boot/kernel-b.elf";

    public static char Other(char slot) => slot == 'a' ? 'b' : 'a';

    public string? VersionOf(char slot) => slot == 'a' ? VersionA : VersionB;

    public BootSlots WithVersion(char slot, string? version) => slot == 'a' ? this with { VersionA = version } : this with { VersionB = version };

    public byte[] Format() => Encoding.ASCII.GetBytes(
        Header + "\n" +
        "active=" + Active + "\n" +
        "a=" + (VersionA ?? "empty") + "\n" +
        "b=" + (VersionB ?? "empty") + "\n" +
        "trial=" + (Trial is { } trial ? trial.ToString() : "none") + "\n" +
        "tries=" + Tries.ToString(CultureInfo.InvariantCulture) + "\n" +
        "rejected=" + (Rejected ?? "none") + "\n" +
        "end\n");

    /// <summary>Liest die Datei streng: jede Abweichung vom Format oder von den Regeln ist ein Fehler, nie ein Standardwert.</summary>
    public static ResultObject<BootSlots> Parse(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaximumBytes) return Invalid("Groesse");
        foreach (byte value in bytes)
            if (value != '\n' && value is < 0x20 or > 0x7e) return Invalid("Zeichen");
        string[] lines = Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines.Length != 9 || lines[8].Length != 0 || lines[0] != Header || lines[7] != "end") return Invalid("Aufbau");
        if (!Field(lines[1], "active=", out string active) || !Field(lines[2], "a=", out string a) || !Field(lines[3], "b=", out string b) ||
            !Field(lines[4], "trial=", out string trial) || !Field(lines[5], "tries=", out string tries) ||
            !Field(lines[6], "rejected=", out string rejected)) return Invalid("Felder");
        if (active is not ("a" or "b")) return Invalid("active");
        if (!Version(a, "empty", out string? versionA) || !Version(b, "empty", out string? versionB)) return Invalid("Version");
        if (!Version(rejected, "none", out string? versionRejected)) return Invalid("rejected");
        if (trial is not ("a" or "b" or "none")) return Invalid("trial");
        if (tries.Length != 1 || tries[0] < '0' || tries[0] > '9') return Invalid("tries");
        int left = tries[0] - '0';
        char? trialSlot = trial == "none" ? null : trial[0];
        var slots = new BootSlots(active[0], versionA, versionB, trialSlot, left, versionRejected);
        if (slots.VersionOf(slots.Active) == null) return Invalid("aktiver Platz ist leer");
        if (trialSlot == slots.Active) return Invalid("trial darf nicht active sein");
        if (trialSlot is { } probe ? slots.VersionOf(probe) == null : left != 0) return Invalid("trial und tries passen nicht");
        return ResultObjectFactory.CreateSuccess(slots);
    }

    private static bool Field(string line, string prefix, out string value)
    {
        value = line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : "";
        return value.Length != 0;
    }

    private static bool Version(string text, string none, out string? version)
    {
        version = text == none ? null : text;
        return version == null || UpdateVersion.TryParse(text, out _);
    }

    private static ResultObject<BootSlots> Invalid(string detail) =>
        ResultObjectFactory.CreateFailure<BootSlots>(ResultCode.Failure, "Zustandsdatei der Startplaetze ist ungueltig: " + detail + ".");
}
