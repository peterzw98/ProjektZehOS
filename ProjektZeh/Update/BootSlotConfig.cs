using System.Text;

namespace ProjektZeh.Update;

/// <summary>K1: Text der limine.conf fuer zwei gleichwertige Startplaetze; der aktive Platz ist der Standardeintrag.</summary>
internal static class BootSlotConfig
{
    internal const string ConfigPath = "boot/limine/limine.conf";

    // Die Auswahlpause bleibt, damit sich der andere Platz von Hand waehlen laesst. Jeder Eintrag nennt dem Kernel seinen Platz.
    public static byte[] Text(char active) => Encoding.UTF8.GetBytes(
        "timeout: 3\n" +
        "default_entry: " + (active == 'a' ? "1" : "2") + "\n\n" +
        Entry('a', "A") + "\n" + Entry('b', "B"));

    private static string Entry(char slot, string label) =>
        "/ZehOS (Platz " + label + ")\n" +
        "    protocol: limine\n" +
        "    path: boot():/" + BootSlots.KernelPath(slot) + "\n" +
        "    cmdline: zehos.slot=" + slot + "\n" +
        "    resolution: 1920x1080x32\n";
}
