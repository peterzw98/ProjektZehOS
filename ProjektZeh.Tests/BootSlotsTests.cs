using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class BootSlotsTests
{
    private const string Valid = "zehos-slots 1\nactive=a\na=0.9.3\nb=0.9.2\ntrial=none\ntries=0\nrejected=none\nend\n";

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    [TestMethod]
    public void ParseAndFormatRoundTrip()
    {
        var parsed = BootSlots.Parse(Bytes(Valid));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.9.2", null, 0, null), parsed.Value);
        Assert.AreEqual(Valid, Encoding.ASCII.GetString(parsed.Value!.Format()));

        var trial = new BootSlots('a', "0.9.3", "0.10.0", 'b', 3, "0.9.4");
        string text = Encoding.ASCII.GetString(trial.Format());
        Assert.AreEqual("zehos-slots 1\nactive=a\na=0.9.3\nb=0.10.0\ntrial=b\ntries=3\nrejected=0.9.4\nend\n", text);
        Assert.AreEqual(trial, BootSlots.Parse(Bytes(text)).Value);

        var single = new BootSlots('a', "1.0.0", null, null, 0, null);
        Assert.AreEqual("zehos-slots 1\nactive=a\na=1.0.0\nb=empty\ntrial=none\ntries=0\nrejected=none\nend\n", Encoding.ASCII.GetString(single.Format()));
        Assert.AreEqual(single, BootSlots.Parse(single.Format()).Value);
    }

    [TestMethod]
    public void ParseAcceptsTrialAfterLastAttemptWasCharged()
    {
        const string text = "zehos-slots 1\nactive=a\na=0.9.3\nb=0.10.0\ntrial=b\ntries=0\nrejected=none\nend\n";
        var parsed = BootSlots.Parse(Bytes(text));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.10.0", 'b', 0, null), parsed.Value);
    }

    [TestMethod]
    public void HelpersNameSlotsAndPaths()
    {
        Assert.AreEqual("boot/kernel-a.elf", BootSlots.KernelPath('a'));
        Assert.AreEqual("boot/kernel-b.elf", BootSlots.KernelPath('b'));
        Assert.AreEqual('b', BootSlots.Other('a'));
        Assert.AreEqual('a', BootSlots.Other('b'));
        var slots = new BootSlots('a', "0.9.3", null, null, 0, null);
        Assert.AreEqual("0.9.3", slots.VersionOf('a'));
        Assert.IsNull(slots.VersionOf('b'));
        Assert.AreEqual(new BootSlots('a', "0.9.3", "0.9.4", null, 0, null), slots.WithVersion('b', "0.9.4"));
        Assert.AreEqual("boot/zehos-slots.txt", BootSlots.StatePath);
    }

    [TestMethod]
    public void ParseRejectsEveryDeviation()
    {
        foreach (string broken in new[]
        {
            "",
            Valid[..^1],                                             // ohne letztes Zeilenende
            Valid + "\n",                                            // Leerzeile am Ende
            Valid.Replace("zehos-slots 1", "zehos-slots 2"),
            Valid.Replace("active=a", "active=c"),
            Valid.Replace("active=a", "active=b").Replace("b=0.9.2", "b=empty"),   // aktiver Platz leer
            Valid.Replace("a=0.9.3", "a=0.9"),
            Valid.Replace("a=0.9.3", "a=01.9.3"),
            Valid.Replace("a=0.9.3", "a="),
            Valid.Replace("trial=none", "trial=c"),
            Valid.Replace("trial=none", "trial=a"),                      // Probe darf nicht zugleich Standardplatz sein
            Valid.Replace("trial=none", "trial=b").Replace("b=0.9.2", "b=empty"), // Probe auf leerem Platz
            Valid.Replace("tries=0", "tries=10"),
            Valid.Replace("tries=0", "tries=x"),
            Valid.Replace("rejected=none", "rejected=neu"),
            Valid.Replace("end\n", "ende\n"),
            Valid.Replace("a=0.9.3\nb=0.9.2", "b=0.9.2\na=0.9.3"),   // Reihenfolge
            Valid.Replace("\n", "\r\n"),
            Valid.Replace("active=a", "active=a "),
            Valid + new string('x', 600),
        })
        {
            var parsed = BootSlots.Parse(Bytes(broken));
            Assert.IsFalse(parsed.IsOK(), broken);
            StringAssert.StartsWith(parsed.Status.Message, "Zustandsdatei der Startplaetze ist ungueltig: ");
        }
        Assert.IsFalse(BootSlots.Parse([0x7a, 0xff, 0x0a]).IsOK(), "Nicht-ASCII");
    }

    [TestMethod]
    public void ConfigNamesBothSlotsAndTheDefault()
    {
        const string a =
            "timeout: 3\ndefault_entry: 1\n\n" +
            "/ZehOS (Platz A)\n    protocol: limine\n    path: boot():/boot/kernel-a.elf\n    cmdline: zehos.slot=a\n    resolution: 1920x1080x32\n\n" +
            "/ZehOS (Platz B)\n    protocol: limine\n    path: boot():/boot/kernel-b.elf\n    cmdline: zehos.slot=b\n    resolution: 1920x1080x32\n";
        Assert.AreEqual(a, Encoding.UTF8.GetString(BootSlotConfig.Text('a')));
        Assert.AreEqual(a.Replace("default_entry: 1", "default_entry: 2"), Encoding.UTF8.GetString(BootSlotConfig.Text('b')));
        Assert.AreEqual("boot/limine/limine.conf", BootSlotConfig.ConfigPath);
    }
}
