using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;

namespace ProjektZeh.Tests;

/// <summary>PKG-A: Auswahlregel fuer pkg install/upgrade/remove (Entwurf docs/superpowers/specs/2026-12-06-pkg-vereinheitlichen.md, Abschnitte 4, 5, 7).</summary>
[TestClass]
public sealed class PackageChoiceTests
{
    // Abschnitt 4, je Zeile der Tabelle mit und ohne LinuxRun.

    [TestMethod]
    public void InNoCatalogIsNotInCatalog()
    {
        Assert.AreEqual(PackageChoiceKind.NotInCatalog, PackageChoice.Select(inCatalog1: false, inCatalog2: false, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.NotInCatalog, PackageChoice.Select(inCatalog1: false, inCatalog2: false, nativeRunBuiltIn: false));
    }

    [TestMethod]
    public void OnlyNativeCatalogWithLinuxRunIsNative()
    {
        Assert.AreEqual(PackageChoiceKind.Native, PackageChoice.Select(inCatalog1: false, inCatalog2: true, nativeRunBuiltIn: true));
    }

    [TestMethod]
    public void OnlyNativeCatalogWithoutLinuxRunIsRejected()
    {
        // Der Katalog v2 traegt kein entry; ohne LinuxRun startet kein natives Paket (auch keine Bibliothek ist dort nutzbar).
        Assert.AreEqual(PackageChoiceKind.NativeNotRunnable, PackageChoice.Select(inCatalog1: false, inCatalog2: true, nativeRunBuiltIn: false));
    }

    [TestMethod]
    public void OnlyWasmCatalogIsWasm()
    {
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select(inCatalog1: true, inCatalog2: false, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select(inCatalog1: true, inCatalog2: false, nativeRunBuiltIn: false));
    }

    [TestMethod]
    public void BothCatalogsFollowBuild()
    {
        // Entschieden (Peter, 6. Dezember): nativ bevorzugen, wenn der Kernel LinuxRun hat, sonst Wasm.
        Assert.AreEqual(PackageChoiceKind.Native, PackageChoice.Select(inCatalog1: true, inCatalog2: true, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select(inCatalog1: true, inCatalog2: true, nativeRunBuiltIn: false));
    }

    [TestMethod]
    public void SelectReadsCatalogs()
    {
        var catalog1 = Catalog1("doom", "tetris");
        var catalog2 = Catalog2("doom", "musl");
        Assert.AreEqual(PackageChoiceKind.Native, PackageChoice.Select("doom", catalog1, catalog2, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select("doom", catalog1, catalog2, nativeRunBuiltIn: false));
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select("tetris", catalog1, catalog2, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.Native, PackageChoice.Select("musl", catalog1, catalog2, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.NativeNotRunnable, PackageChoice.Select("musl", catalog1, catalog2, nativeRunBuiltIn: false));
        Assert.AreEqual(PackageChoiceKind.NotInCatalog, PackageChoice.Select("fehlt", catalog1, catalog2, nativeRunBuiltIn: true));
    }

    [TestMethod]
    public void MissingCatalogCountsAsEmpty()
    {
        // Quelle ohne catalog2 (404) oder noch kein Katalog geladen: die id steht dort nicht.
        Assert.AreEqual(PackageChoiceKind.Wasm, PackageChoice.Select("doom", Catalog1("doom"), null, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.Native, PackageChoice.Select("doom", null, Catalog2("doom"), nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.NotInCatalog, PackageChoice.Select("doom", null, null, nativeRunBuiltIn: true));
        Assert.AreEqual(PackageChoiceKind.NotInCatalog, PackageChoice.Select(null!, Catalog1("doom"), Catalog2("doom"), nativeRunBuiltIn: true));
    }

    // Abschnitte 5 und 7: remove und upgrade <id> wirken auf den Bestand, in dem die id liegt, unabhaengig vom Kernelbau.

    [TestMethod]
    public void InstalledFormatsNameEveryStock()
    {
        Assert.AreEqual(PackageFormats.None, PackageChoice.Installed(installed1: false, installed2: false));
        Assert.AreEqual(PackageFormats.Wasm, PackageChoice.Installed(installed1: true, installed2: false));
        Assert.AreEqual(PackageFormats.Native, PackageChoice.Installed(installed1: false, installed2: true));
        Assert.AreEqual(PackageFormats.Wasm | PackageFormats.Native, PackageChoice.Installed(installed1: true, installed2: true));
    }

    private static PackageCatalog Catalog1(params string[] ids)
    {
        var text = new System.Text.StringBuilder("zehos-catalog 1\ngeneration=1\n");
        foreach (string id in ids) text.Append("package=").Append(id).Append(" 1.0.0 ").Append(new string('a', 64)).Append('\n');
        text.Append("end\n");
        var parsed = PackageCatalog.Parse(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        Assert.IsTrue(parsed.IsOK(), parsed.ToString());
        return parsed.Value!;
    }

    private static PackageCatalog2 Catalog2(params string[] ids)
    {
        var text = new System.Text.StringBuilder("zehos-catalog 2\ngeneration=1\n");
        foreach (string id in ids) text.Append("package=").Append(id).Append(" 1.0.0-r1 ").Append(new string('b', 64)).Append(" 1\n");
        text.Append("end\n");
        var parsed = PackageCatalog2.Parse(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        Assert.IsTrue(parsed.IsOK(), parsed.ToString());
        return parsed.Value!;
    }
}
