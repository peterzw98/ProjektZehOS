using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using ProjektZeh.Packages;
using ProjektZeh.Shared;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

/// <summary>
/// Paketindex v2 (N3-B1): Aufloesung von Dateien, Ordnern und Links, Grossschreibung (FAT), Kreis, Wurzelausbruch, Wechsel nach
/// Activate, Neubau nach Neustart und die gemeinsamen Shellbefehle <c>pkg</c> (PKG-B) gegen ein lokales Testrepo mit Testschluessel.
/// </summary>
[TestClass]
public sealed partial class PackageIndex2Tests
{
    // Nur fuer Hosttests; nie in einen Kernelbuild uebernehmen.
    private static readonly Ed25519PrivateKeyParameters TestKey = new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(), 0);
    private static readonly PackageTrust Trust = new(TestKey.GeneratePublicKey().GetEncoded());
    private static readonly UpdateVersion Kernel = new(1, 0, 0);
    private string work = "";

    [TestInitialize]
    public void Create() => work = Directory.CreateTempSubdirectory("zehos-index2-").FullName;

    [TestCleanup]
    public void Delete() => Directory.Delete(work, true);

    private string Root => Path.Combine(work, "store");
    private string Repo => Path.Combine(work, "repo");

    /// <summary>Testpaket: Dateien (Pfad, Inhalt, ausfuehrbar), Links (Pfad, Ziel), Abhaengigkeiten.</summary>
    private sealed record Pkg(string Id, string Version, (string Path, string Content, bool Exec)[] Files, (string Path, string Target)[] Links,
        string[] Depends)
    {
        public PackageVersion2 Parsed => PackageVersion2.TryParse(Version, out var value) ? value : throw new AssertFailedException(Version);
        public long Bytes => Files.Sum(file => (long)Encoding.ASCII.GetByteCount(file.Content));
    }

    private static readonly Pkg MuslR1 = new("musl", "1.2.5-r1",
        [("lib/ld-musl-x86_64.so.1", "musl r1", true)], [("usr/lib/libc.so", "../../lib/ld-musl-x86_64.so.1")], []);
    private static readonly Pkg MuslR2 = new("musl", "1.2.5-r2",
        [("lib/ld-musl-x86_64.so.1", "musl r2 neu", true)], [("usr/lib/libc.so", "../../lib/ld-musl-x86_64.so.1")], []);
    private static readonly Pkg FooR1 = new("libfoo", "1.0.0-r1",
        [("usr/lib/libfoo.so.1.0", "foo r1", false)], [("usr/lib/libfoo.so.1", "libfoo.so.1.0")], ["musl>=1.2.5-r1"]);
    // Ordnerlink: usr/lib64 zeigt auf usr/lib (Datei- und Ordnerlinks ueber Paketgrenzen).
    private static readonly Pkg AppR1 = new("app", "1.0.0-r1",
        [("usr/bin/app", "app r1", true), ("usr/share/app/readme", "lies", false)],
        [("usr/bin/app-link", "app"), ("usr/lib64", "lib")], ["libfoo>=1.0.0-r1"]);

    private static byte[] Sign(byte[] content)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, TestKey);
        signer.BlockUpdate(content, 0, content.Length);
        return signer.GenerateSignature();
    }

    private static byte[] ManifestBytes(Pkg pkg)
    {
        string[] parts = pkg.Version.Split("-r");
        var text = new StringBuilder($"zehos-package 2\nid={pkg.Id}\nversion={parts[0]}\nrelease={parts[1]}\nruntime=linux-x64-v1\nlicense=MIT\n");
        foreach (string dependency in pkg.Depends) text.Append("depends=").Append(dependency).Append('\n');
        foreach (var file in pkg.Files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            byte[] content = Encoding.ASCII.GetBytes(file.Content);
            text.Append(CultureInfo.InvariantCulture, $"{(file.Exec ? "exec" : "file")}={PackageTrust.Sha256Hex(content)} {content.Length} {file.Path}\n");
        }
        foreach (var link in pkg.Links.OrderBy(link => link.Path, StringComparer.Ordinal)) text.Append(CultureInfo.InvariantCulture, $"link={link.Path} {link.Target}\n");
        return Encoding.UTF8.GetBytes(text.Append("end\n").ToString());
    }

    private void Publish(Pkg pkg)
    {
        string directory = Path.Combine(Repo, pkg.Id, pkg.Version);
        foreach (var file in pkg.Files)
        {
            string path = Path.Combine(directory, "files", file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content, Encoding.ASCII);
        }
        byte[] manifest = ManifestBytes(pkg);
        File.WriteAllBytes(Path.Combine(directory, "manifest"), manifest);
        File.WriteAllBytes(Path.Combine(directory, "manifest.sig"), Sign(manifest));
    }

    private void PublishCatalog(long generation, params Pkg[] entries)
    {
        Directory.CreateDirectory(Repo);
        var text = new StringBuilder($"zehos-catalog 2\ngeneration={generation}\n");
        foreach (var pkg in entries.OrderBy(pkg => pkg.Id, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"package={pkg.Id} {pkg.Version} {PackageTrust.Sha256Hex(ManifestBytes(pkg))} {pkg.Bytes}\n");
            foreach (string dependency in pkg.Depends) text.Append("depends=").Append(dependency).Append('\n');
        }
        byte[] catalog = Encoding.UTF8.GetBytes(text.Append("end\n").ToString());
        File.WriteAllBytes(Path.Combine(Repo, "catalog2"), catalog);
        File.WriteAllBytes(Path.Combine(Repo, "catalog2.sig"), Sign(catalog));
    }

    private static ActivePackage2 Active(Pkg pkg, string directory = "/x")
    {
        var parsed = PackageManifest2.Parse(ManifestBytes(pkg));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        return new ActivePackage2(parsed.Value!, true, Path.Combine(directory, pkg.Id, pkg.Version));
    }

    private static PackageIndex2 Index(params Pkg[] set)
    {
        var built = PackageIndex2.Build([.. set.Select(pkg => Active(pkg))], 1);
        Assert.IsTrue(built.IsOK(), built.Status.Message);
        return built.Value!;
    }

    private (PackageStore2 Store, PackageService2 Service) Installed(Action<string>? step = null)
    {
        foreach (var pkg in new[] { MuslR1, FooR1, AppR1 }) Publish(pkg);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel);
        var service = new PackageService2(Root, store, Trust) { ServiceStep = step };
        Assert.IsTrue(service.Update(new DirectoryPackageSource(Repo), CancellationToken.None).IsOK());
        var installed = service.Install(new DirectoryPackageSource(Repo), ["app"], CancellationToken.None);
        Assert.IsTrue(installed.IsOK(), installed.Status.Message);
        return (store, service);
    }

    private static string Describe(ResultObject<PackageIndexEntry> entry) => !entry.IsOK() ? entry.Status.Code + ": " + entry.Status.Message
        : entry.Value!.Kind == PackageIndexKind.Directory ? "dir " + entry.Value.Path
        : $"{entry.Value.PackageId} {entry.Value.Version} {entry.Value.Path}{(entry.Value.Executable ? " exec" : "")}";

    [TestMethod]
    public void ResolvesFilesLinksAndDirectoryLinksAcrossPackages()
    {
        var index = Index(MuslR1, FooR1, AppR1);
        Assert.AreEqual("app 1.0.0-r1 usr/bin/app exec", Describe(index.Resolve("/usr/bin/app")));
        Assert.AreEqual("app 1.0.0-r1 usr/bin/app exec", Describe(index.Resolve("usr/bin/app-link")));
        Assert.AreEqual("musl 1.2.5-r1 lib/ld-musl-x86_64.so.1 exec", Describe(index.Resolve("/usr/lib/libc.so")));
        Assert.AreEqual("libfoo 1.0.0-r1 usr/lib/libfoo.so.1.0", Describe(index.Resolve("/usr/lib/libfoo.so.1")));
        // Ordnerlink des einen Pakets, Datei- und Dateilink eines anderen dahinter.
        Assert.AreEqual("musl 1.2.5-r1 lib/ld-musl-x86_64.so.1 exec", Describe(index.Resolve("/usr/lib64/libc.so")));
        Assert.AreEqual("dir usr/lib", Describe(index.Resolve("/usr/lib64")));
        Assert.AreEqual("dir usr", Describe(index.Resolve("/usr")));
        var entry = index.Resolve("/usr/lib/libfoo.so.1").Value!;
        Assert.AreEqual(Path.Combine("/x", "libfoo", "1.0.0-r1", "files", "usr", "lib", "libfoo.so.1.0"), entry.Location);
    }

    [TestMethod]
    public void LookupIgnoresAsciiCaseLikeFatAndKeepsManifestSpelling()
    {
        var index = Index(MuslR1, FooR1, AppR1);
        Assert.AreEqual("app 1.0.0-r1 usr/bin/app exec", Describe(index.Resolve("/USR/Bin/APP")));
        Assert.AreEqual("musl 1.2.5-r1 lib/ld-musl-x86_64.so.1 exec", Describe(index.Resolve("/Usr/LIB64/LIBC.SO")));
    }

    [TestMethod]
    public void MissingNonCanonicalAndFileAsDirectoryAreDistinctErrors()
    {
        var index = Index(MuslR1, FooR1, AppR1);
        Assert.AreEqual(ResultCode.NotFound, index.Resolve("/usr/bin/fehlt").Status.Code);
        Assert.AreEqual(ResultCode.NotFound, index.Resolve("/data/geheim").Status.Code);
        // Wurzelausbruch und nicht kanonische Formen werden abgewiesen, nicht textuell gekuerzt.
        foreach (string path in new[] { "", "/", "../etc/passwd", "/usr/lib64/../../data/x", "/usr/./bin/app", "usr//bin/app", "/usr/bin/app/",
                     "usr\\bin\\app", "usr/bin/app\0", "/" + new string('a', 201) })
            Assert.AreEqual(ResultCode.InvalidArgument, index.Resolve(path).Status.Code, path);
        var file = index.Resolve("/usr/bin/app/mehr");
        Assert.AreEqual(ResultCode.Failure, file.Status.Code);
        StringAssert.Contains(file.Status.Message, "kein Ordner");
    }

    [TestMethod]
    public void BuildRejectsDuplicateCaseAndPathBelowFile()
    {
        var upper = new Pkg("zwei", "1.0.0-r1", [("usr/BIN/App", "x", true)], [], []);
        var built = PackageIndex2.Build([Active(AppR1), Active(upper)], 1);
        Assert.IsFalse(built.IsOK());
        StringAssert.Contains(built.Status.Message, "doppelt");
        var below = new Pkg("drei", "1.0.0-r1", [("usr/bin/app/x", "x", false)], [], []);
        built = PackageIndex2.Build([Active(AppR1), Active(below)], 1);
        Assert.IsFalse(built.IsOK());
        StringAssert.Contains(built.Status.Message, "Ordner");
    }

    [TestMethod]
    public void LinkLoopEndsWithErrorInsteadOfHanging()
    {
        // Die Mengenpruefung von PackageStore2 verhindert Kreise; der Index bricht trotzdem nach 40 Schritten ab.
        // Der Parser lehnt einen Kreis in einem Paket ab, deshalb zwei Pakete mit je einem Link.
        var first = new Pkg("kreis-a", "1.0.0-r1", [("usr/share/kreis-a/x", "x", false)], [("usr/bin/a", "b")], []);
        var second = new Pkg("kreis-b", "1.0.0-r1", [("usr/share/kreis-b/x", "x", false)], [("usr/bin/b", "a")], []);
        var built = PackageIndex2.Build([Active(first), Active(second)], 1);
        Assert.IsTrue(built.IsOK(), built.Status.Message);
        var result = built.Value!.Resolve("/usr/bin/a");
        Assert.AreEqual(ResultCode.Failure, result.Status.Code);
        StringAssert.Contains(result.Status.Message, "40 Links");
        Assert.AreEqual(ResultCode.NotFound, Index(MuslR1).Resolve("/usr/lib64/libc.so").Status.Code, "Ohne app gibt es den Ordnerlink nicht.");
    }

    [TestMethod]
    public void FortyLinksInARowResolveAndFortyOneFail()
    {
        // Ein Link je Paket: Der Parser begrenzt Ketten nur innerhalb eines Manifests, ueber Paketgrenzen zaehlt der Index.
        // Dateilinks usr/bin/l0 -> l1 -> ... -> l40 -> ziel: ab l1 sind es 40 Links, ab l0 41.
        var set = new List<ActivePackage2> { Active(new Pkg("ziel", "1.0.0-r1", [("usr/bin/ziel", "z", true)], [], [])) };
        for (int link = 0; link <= 40; link++)
            set.Add(Active(new Pkg($"kette{link}", "1.0.0-r1", [($"usr/share/kette{link}/x", "x", false)],
                [($"usr/bin/l{link}", link == 40 ? "ziel" : $"l{link + 1}")], [])));
        // Ordnerlinks mitten im Pfad: usr/d0 -> d1 -> ... -> d40 -> ../lib/ziel, das letzte mit "../".
        set.Add(Active(new Pkg("zielordner", "1.0.0-r1", [("lib/ziel/datei", "d", false)], [], [])));
        for (int link = 0; link <= 40; link++)
            set.Add(Active(new Pkg($"ordner{link}", "1.0.0-r1", [($"usr/share/ordner{link}/x", "x", false)],
                [($"usr/d{link}", link == 40 ? "../lib/ziel" : $"d{link + 1}")], [])));
        var built = PackageIndex2.Build([.. set], 1);
        Assert.IsTrue(built.IsOK(), built.Status.Message);
        var index = built.Value!;

        Assert.AreEqual("ziel 1.0.0-r1 usr/bin/ziel exec", Describe(index.Resolve("/usr/bin/l1")));
        var tooMany = index.Resolve("/usr/bin/l0");
        Assert.AreEqual(ResultCode.Failure, tooMany.Status.Code);
        StringAssert.Contains(tooMany.Status.Message, "40 Links");

        Assert.AreEqual("zielordner 1.0.0-r1 lib/ziel/datei", Describe(index.Resolve("/usr/d40/datei")));
        Assert.AreEqual("zielordner 1.0.0-r1 lib/ziel/datei", Describe(index.Resolve("/usr/d1/datei")));
        Assert.AreEqual("dir lib/ziel", Describe(index.Resolve("/usr/d1")));
        tooMany = index.Resolve("/usr/d0/datei");
        Assert.AreEqual(ResultCode.Failure, tooMany.Status.Code);
        StringAssert.Contains(tooMany.Status.Message, "40 Links");
        // "../" des Ordnerlinks fuehrt aus usr/ heraus, aber nur bis zur Paketwurzel; dahinter gibt es nur Paketpfade.
        Assert.AreEqual(ResultCode.NotFound, index.Resolve("/usr/d40/fehlt").Status.Code);
    }

    [TestMethod]
    public void LinkAboveRootFailsBuildInsteadOfThrowing()
    {
        // Der Parser liesse diesen Link nie durch; der Index verlaesst sich nicht darauf (zweites "../" ohne Elternordner).
        foreach (string target in new[] { "../../../lib/x", "../../../../x" })
        {
            var package = Active(MuslR1);
            package.Manifest.Links[0] = new PackageLink("usr/lib/libc.so", target);
            var built = PackageIndex2.Build([package], 1);
            Assert.IsFalse(built.IsOK(), target);
            StringAssert.Contains(built.Status.Message, "Paketwurzel");
        }
        var root = Active(MuslR1);
        root.Manifest.Links[0] = new PackageLink("wurzel", "../x");
        Assert.IsFalse(PackageIndex2.Build([root], 1).IsOK());
    }

    [TestMethod]
    public void FailedIndexAfterActivateIsReportedAsFailure()
    {
        var (store, _) = Installed();
        // Zwischen Activate und Neubau wird ein verbleibendes Manifest beschaedigt: active2 ist neu, ein Index entsteht nicht.
        var service = new PackageService2(Root, store, Trust)
        {
            ServiceStep = step =>
            {
                if (step == "index") File.AppendAllText(Path.Combine(Root, "v2", "libfoo", "1.0.0-r1", "manifest"), "x");
            },
        };
        var removed = service.Remove("app", CancellationToken.None);
        Assert.IsFalse(removed.IsOK());
        StringAssert.Contains(removed.Status.Message, "Bestand gewechselt, aber kein Index");
        Assert.IsFalse(service.CurrentIndex().IsOK());
    }

    [TestMethod]
    public void ServiceSwitchesIndexOnlyAfterSuccessfulActivateAndOldStandStaysUsable()
    {
        var (store, service) = Installed();
        var first = service.CurrentIndex();
        Assert.IsTrue(first.IsOK(), first.Status.Message);
        var old = first.Value!;
        // N3-B3: Dateien eines Stands haelt nur eine Bindung, nicht schon der geholte Verweis.
        using var hold = service.Bind().Value!;
        Assert.AreSame(old, hold.Index);
        Assert.AreEqual("musl 1.2.5-r1 lib/ld-musl-x86_64.so.1 exec", Describe(old.Resolve("/usr/lib/libc.so")));
        Assert.IsTrue(PackageIndex2.Verify(old.Resolve("/usr/lib/libc.so").Value!, CancellationToken.None).IsOK());

        // Gescheitertes Upgrade (Version fehlt in der Quelle): Index bleibt derselbe Stand.
        PublishCatalog(2, MuslR2, FooR1, AppR1);
        var source = new DirectoryPackageSource(Repo);
        Assert.IsTrue(service.Update(source, CancellationToken.None).IsOK());
        Assert.IsFalse(service.Upgrade(source, CancellationToken.None).IsOK());
        Assert.AreSame(old, service.CurrentIndex().Value);

        Publish(MuslR2);
        var upgraded = service.Upgrade(source, CancellationToken.None);
        Assert.IsTrue(upgraded.IsOK(), upgraded.Status.Message);
        var current = service.CurrentIndex().Value!;
        Assert.IsTrue(current.Generation > old.Generation);
        Assert.AreEqual("musl 1.2.5-r2 lib/ld-musl-x86_64.so.1 exec", Describe(current.Resolve("/usr/lib64/libc.so")));
        // Wer den alten Stand gebunden hat, sieht ihn weiter; seine Dateien liegen bis nach der letzten Freigabe (N3-B3).
        Assert.AreEqual("musl 1.2.5-r1 lib/ld-musl-x86_64.so.1 exec", Describe(old.Resolve("/usr/lib/libc.so")));
        Assert.IsTrue(PackageIndex2.Verify(old.Resolve("/usr/lib/libc.so").Value!, CancellationToken.None).IsOK());

        // Entfernen wechselt ebenfalls: app weg, Ordnerlink weg.
        Assert.IsTrue(service.Remove("app", CancellationToken.None).IsOK());
        Assert.AreEqual(ResultCode.NotFound, service.CurrentIndex().Value!.Resolve("/usr/bin/app").Status.Code);
        Assert.IsTrue(service.RemoveUnused(CancellationToken.None).IsOK());
        Assert.AreEqual(0, service.CurrentIndex().Value!.Packages.Length);
        Assert.IsTrue(store.Reconcile().IsOK());
    }

    [TestMethod]
    public void RestartRebuildsIndexFromActive2AndDamageGivesNoIndex()
    {
        Installed();
        // Neustart: neue Instanzen ohne Gedaechtnis lesen active2.
        var service = new PackageService2(Root, new PackageStore2(Root, Trust, Kernel), Trust);
        Assert.AreEqual("app 1.0.0-r1 usr/bin/app exec", Describe(service.CurrentIndex().Value!.Resolve("/usr/bin/app-link")));
        // Veraenderte Paketdatei: Aufloesung geht (Manifest gilt), die Pruefung vor dem Start nicht.
        string location = service.CurrentIndex().Value!.Resolve("/usr/bin/app").Value!.Location!;
        File.WriteAllText(location, "app r1", Encoding.ASCII);
        Assert.IsTrue(PackageIndex2.Verify(service.CurrentIndex().Value!.Resolve("/usr/bin/app").Value!, CancellationToken.None).IsOK());
        File.WriteAllText(location, "app r9", Encoding.ASCII);
        StringAssert.Contains(PackageIndex2.Verify(service.CurrentIndex().Value!.Resolve("/usr/bin/app").Value!, CancellationToken.None).Message, "veraendert");
        // Beschaedigtes Manifest: kein Index statt eines leeren Bestands.
        File.AppendAllText(Path.Combine(Root, "v2", "app", "1.0.0-r1", "manifest"), "x");
        Assert.IsFalse(service.RefreshIndex().IsOK());
        var none = service.CurrentIndex();
        Assert.IsFalse(none.IsOK());
        StringAssert.Contains(none.Status.Message, "Kein Paketindex v2");
    }

    [TestMethod]
    public void IndexWithoutTrustIsRefused()
    {
        var service = new PackageService2(Root, new PackageStore2(Root, null, Kernel), null);
        StringAssert.Contains(service.CurrentIndex().Status.Message, "Paketschluessel");
    }

    private sealed class Output : Shell.ITextOutput
    {
        public readonly List<string> Lines = [];
        public void Write(string text) => Lines.Add(text);
        public void WriteLine(string text = "") => Lines.Add(text);
        public void Clear() { }
    }

    private static string Result(Shell.PackageShellCommands pkg)
    {
        string? result = null;
        Assert.IsTrue(SpinWait.SpinUntil(() => (result = pkg.TakeResult()) != null, 10000));
        return result!;
    }

    // Shell gegen das lokale Testrepo (PKG-B, seit N5-K Stufe 2 nur nativ); nativeRun waehlt die Kernelvariante (mit oder ohne LinuxRun).
    private static Shell.PackageShellCommands Session(PackageStore v1, PackageService2 service, Scheduling.BackgroundTaskService tasks, List<string>? logged,
        bool nativeRun, bool administrator = true) =>
        new(v1, service, _ => throw new InvalidOperationException("keine HTTPS-Quelle im Test"), path => ResultObjectFactory.CreateSuccess(path), tasks,
            () => administrator, logged == null ? null : logged.Add, null, nativeRun);

    [TestMethod]
    public void RescueCommandsAllowOnlyListRollbackAndCancel()
    {
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        var tasks = new Scheduling.BackgroundTaskService();
        var logged = new List<string>();
        // Installieren geht nur in einem Kernel mit Linux-Lauf; die Rettungstabelle laeuft danach wie im Recovery-Bau ohne ihn.
        var setup = Session(v1, service, tasks, null, nativeRun: true);
        var normal = setup.Commands.Single();
        var session = Session(v1, service, tasks, logged, nativeRun: false);
        var rescue = session.RescueCommands.Single();
        var output = new Output();
        try
        {
            Assert.AreEqual("pkg", rescue.Name);
            Assert.AreEqual("pkg list|rollback|cancel", rescue.Usage);
            // Ausgangslage ueber die normale Tabelle: installieren, dann musl aktualisieren.
            Assert.IsTrue(normal.Execute(["update", "--from", Repo], output).IsOK());
            Result(setup);
            Assert.IsTrue(normal.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(setup));
            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            Assert.IsTrue(normal.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(setup));

            foreach (string[] refused in new[] { new[] { "install", "app" }, new[] { "upgrade" }, new[] { "remove", "app" }, new[] { "update" },
                new[] { "source" }, new[] { "resolve", "/usr/bin/app" }, new[] { "rollback", "x" }, Array.Empty<string>() })
            {
                var result = rescue.Execute(refused, output);
                Assert.AreEqual(ResultCode.InvalidArgument, result.Code, string.Join(" ", refused));
                Assert.AreEqual("Verwendung: pkg list|rollback|cancel", result.Message);
            }

            logged.Clear();
            Assert.IsTrue(rescue.Execute(["list"], output).IsOK());
            CollectionAssert.Contains(logged, "musl 1.2.5-r2 installiert (nativ, automatisch, startet in diesem Kernel nicht)");
            Assert.IsTrue(rescue.Execute(["rollback"], output).IsOK());
            // Recovery kennt kein pkg upgrade; die Meldung verweist deshalb auf das normale System (Review-P3 zu #1186).
            Assert.AreEqual("Paketstand zurueckgesetzt (nativ): app 1.0.0-r1, libfoo 1.0.0-r1, musl 1.2.5-r1. Im normalen System wuerde "
                + "pkg upgrade die zurueckgenommenen Versionen erneut installieren.", Result(session));
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

    [TestMethod]
    public void ShellRollbackRestoresPreviousSetForAdministratorsOnly()
    {
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel, null, keepPrevious: true);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        var tasks = new Scheduling.BackgroundTaskService();
        var logged = new List<string>();
        var session = Session(v1, service, tasks, logged, nativeRun: true);
        var pkg = session.Commands.Single();
        var output = new Output();
        try
        {
            Assert.IsTrue(pkg.Execute(["update", "--from", Repo], output).IsOK());
            Assert.AreEqual("Katalog geladen (Generation 1, 3 Pakete).", Result(session));
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(session));
            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(session));

            Assert.AreEqual(ResultCode.InvalidArgument, pkg.Execute(["rollback", "musl"], output).Code);
            var guest = Session(v1, service, tasks, null, nativeRun: true, administrator: false).Commands.Single();
            var denied = guest.Execute(["rollback"], output);
            Assert.IsFalse(denied.IsOK());
            Assert.AreEqual("pkg rollback erfordert Administratorrechte.", denied.Message);

            Assert.IsTrue(pkg.Execute(["rollback"], output).IsOK());
            Assert.AreEqual("Paketstand zurueckgesetzt (nativ): app 1.0.0-r1, libfoo 1.0.0-r1, musl 1.2.5-r1. pkg upgrade wuerde die zurueckgenommenen Versionen erneut installieren.",
                Result(session));
            logged.Clear();
            Assert.IsTrue(pkg.Execute(["list"], output).IsOK());
            CollectionAssert.AreEqual(new[] { "app 1.0.0-r1 installiert (nativ, angefordert)", "libfoo 1.0.0-r1 installiert (nativ, automatisch)",
                "musl 1.2.5-r1 installiert (nativ, automatisch, Update 1.2.5-r2)" }, logged);

            Assert.IsTrue(pkg.Execute(["rollback"], output).IsOK());
            Assert.AreEqual("Kein frueherer Paketstand vorhanden.", Result(session));
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

    [TestMethod]
    public void ShellCommandsUpdateInstallResolveUpgradeAndRemoveNative()
    {
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var store = new PackageStore2(Root, Trust, Kernel);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        var tasks = new Scheduling.BackgroundTaskService();
        var logged = new List<string>();
        var session = Session(v1, service, tasks, logged, nativeRun: true);
        var pkg = session.Commands.Single();
        var output = new Output();
        try
        {
            Assert.IsTrue(pkg.Execute(["list"], output).IsOK());
            CollectionAssert.AreEqual(new[] { "Noch kein Katalog geladen; pkg update laedt ihn (pkg install und pkg upgrade auch)." }, logged);
            Assert.IsTrue(pkg.Execute(["update", "--from", Repo], output).IsOK());
            Assert.AreEqual("Katalog geladen (Generation 1, 3 Pakete).", Result(session));
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(session));
            Assert.IsTrue(pkg.Execute(["resolve", "/usr/lib64/libc.so"], output).IsOK());
            StringAssert.StartsWith(logged[^1], "resolve lib/ld-musl-x86_64.so.1: musl 1.2.5-r1, 7 B, ausfuehrbar, Index ");
            Assert.AreEqual(ResultCode.NotFound, pkg.Execute(["resolve", "/usr/bin/fehlt"], output).Code);
            Assert.AreEqual(ResultCode.InvalidArgument, pkg.Execute(["resolve", "/usr/../data"], output).Code);

            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            Assert.IsTrue(pkg.Execute(["update", "--from", Repo], output).IsOK());
            Assert.AreEqual("Katalog geladen (Generation 2, 3 Pakete).", Result(session));
            logged.Clear();
            Assert.IsTrue(pkg.Execute(["list"], output).IsOK());
            CollectionAssert.AreEqual(new[] { "app 1.0.0-r1 installiert (nativ, angefordert)", "libfoo 1.0.0-r1 installiert (nativ, automatisch)",
                "musl 1.2.5-r1 installiert (nativ, automatisch, Update 1.2.5-r2)" }, logged);
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(session));
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo], output).IsOK());
            Assert.AreEqual("Alle Pakete sind aktuell.", Result(session));
            Assert.IsTrue(pkg.Execute(["resolve", "/usr/lib/libc.so"], output).IsOK());
            StringAssert.Contains(logged[^1], "musl 1.2.5-r2, 11 B");

            Assert.IsTrue(pkg.Execute(["remove", "musl"], output).IsOK());
            StringAssert.Contains(Result(session), "libfoo");
            Assert.IsTrue(pkg.Execute(["remove", "app"], output).IsOK());
            Assert.AreEqual("app entfernt (nativ).", Result(session));
            Assert.IsTrue(pkg.Execute(["remove", "--unused"], output).IsOK());
            Assert.AreEqual("libfoo, musl entfernt (nativ).", Result(session));
            Assert.IsTrue(pkg.Execute(["remove", "--unused"], output).IsOK());
            Assert.AreEqual("Nichts zu tun (nativ).", Result(session));
            // v1 bleibt unberuehrt.
            Assert.AreEqual(0, v1.ReadInstalled().Value!.Length);
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

    // Wasm-Paket (Format 1) im selben Repo: Layout <id>/<version>/ wie package.py; liefert den Manifesthash fuer den Katalog.
    private (string Id, string Version, string Hash) PublishWasm(string id, string version)
    {
        string directory = Path.Combine(Repo, id, version);
        byte[] wasm = Encoding.ASCII.GetBytes(id + " wasm " + version);
        Directory.CreateDirectory(Path.Combine(directory, "files"));
        File.WriteAllBytes(Path.Combine(directory, "files", "app.wasm"), wasm);
        byte[] manifest = Encoding.UTF8.GetBytes($"zehos-package 1\nid={id}\nversion={version}\nruntime=zehos-wasm32-v1\nname=Test {id}\nentry=app.wasm\n" +
            $"file={PackageTrust.Sha256Hex(wasm)} {wasm.Length} app.wasm\nend\n");
        File.WriteAllBytes(Path.Combine(directory, "manifest"), manifest);
        File.WriteAllBytes(Path.Combine(directory, "manifest.sig"), Sign(manifest));
        return (id, version, PackageTrust.Sha256Hex(manifest));
    }

    private void PublishCatalog1(long generation, params (string Id, string Version, string Hash)[] entries)
    {
        var text = new StringBuilder($"zehos-catalog 1\ngeneration={generation}\n");
        foreach (var entry in entries.OrderBy(entry => entry.Id, StringComparer.Ordinal)) text.Append(CultureInfo.InvariantCulture, $"package={entry.Id} {entry.Version} {entry.Hash}\n");
        byte[] catalog = Encoding.UTF8.GetBytes(text.Append("end\n").ToString());
        File.WriteAllBytes(Path.Combine(Repo, "catalog"), catalog);
        File.WriteAllBytes(Path.Combine(Repo, "catalog.sig"), Sign(catalog));
    }

    // Altes Wasm-Paket (Format 1), wie es vor N5-K Stufe 2 installiert wurde; pkg selbst installiert keine mehr.
    private void InstallWasmDirectly(PackageStore v1, (string Id, string Version, string Hash) package)
    {
        var installed = v1.Install(new DirectoryPackageSource(Path.Combine(Repo, package.Id, package.Version)), "", package.Hash, CancellationToken.None);
        Assert.IsTrue(installed.IsOK(), installed.Status.Message);
    }

    [TestMethod]
    public void ShellIsNativeOnlyAndKeepsOldWasmPackagesListedAndRemovable()
    {
        // N5-K Stufe 2: gleiche id "app" in beiden Katalogen, "tetris" nur Wasm. Der Katalog v1 der Quelle wird nicht mehr gelesen; alte
        // v1-Installationen bleiben, bis pkg remove sie entfernt.
        foreach (var package in new[] { MuslR1, FooR1, AppR1 }) Publish(package);
        PublishCatalog(1, MuslR1, FooR1, AppR1);
        var tetris = PublishWasm("tetris", "0.4.0");
        var wasmApp = PublishWasm("app", "0.9.0");
        PublishCatalog1(1, wasmApp, tetris);
        var store = new PackageStore2(Root, Trust, Kernel);
        var service = new PackageService2(Root, store, Trust);
        var v1 = new PackageStore(Root, Trust, Kernel);
        InstallWasmDirectly(v1, wasmApp);
        InstallWasmDirectly(v1, tetris);
        var tasks = new Scheduling.BackgroundTaskService();
        var output = new Output();
        try
        {
            // Bau ohne LinuxRun (-p:ZehOSLinuxRun=false; seit #932 nicht mehr Standard): keine Installation, nur Wasm-ids gibt es nicht mehr.
            var logged = new List<string>();
            var standard = Session(v1, service, tasks, logged, nativeRun: false);
            var pkg = standard.Commands.Single();
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "tetris"], output).IsOK());
            Assert.AreEqual("Paket tetris ist nicht im Katalog.", Result(standard));
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("Dieser Kernel startet keine nativen Pakete (Bau ohne LinuxRun); nichts installiert.", Result(standard));
            Assert.AreEqual(0, store.ReadActive().Value!.Length);
            logged.Clear();
            Assert.IsTrue(pkg.Execute(["list"], output).IsOK());
            CollectionAssert.AreEqual(new[] { "app 0.9.0 installiert (Wasm, startet nicht mehr; pkg remove app)",
                "app 1.0.0-r1 verfuegbar (nativ, startet in diesem Kernel nicht)", "libfoo 1.0.0-r1 verfuegbar (nativ, startet in diesem Kernel nicht)",
                "musl 1.2.5-r1 verfuegbar (nativ, startet in diesem Kernel nicht)", "tetris 0.4.0 installiert (Wasm, startet nicht mehr; pkg remove tetris)" }, logged);

            // Kernel mit LinuxRun: install nativ, die Wasm-Version bleibt liegen.
            var linux = Session(v1, service, tasks, logged, nativeRun: true);
            pkg = linux.Commands.Single();
            Assert.IsTrue(pkg.Execute(["install", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("app 1.0.0-r1 installiert (nativ, mit musl 1.2.5-r1, libfoo 1.0.0-r1).", Result(linux));
            Assert.IsNotNull(v1.ReadActive("app").Value, "Die Wasm-Version bleibt liegen, bis pkg remove sie entfernt.");

            // upgrade <id>: nur der native Bestand; eine automatische Bibliothek bleibt automatisch, v1 wird nie erneuert.
            Publish(MuslR2);
            PublishCatalog(2, MuslR2, FooR1, AppR1);
            PublishCatalog1(2, PublishWasm("app", "0.9.1"), tetris);
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo, "app"], output).IsOK());
            Assert.AreEqual("Alle Pakete sind aktuell.", Result(linux));
            Assert.AreEqual("0.9.0", v1.ReadActive("app").Value!.Manifest.Version.ToString());
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo, "musl"], output).IsOK());
            Assert.AreEqual("musl 1.2.5-r2 aktualisiert (nativ).", Result(linux));
            Assert.IsFalse(store.ReadActive().Value!.Single(package => package.Manifest.Id == "musl").Requested);
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo, "tetris"], output).IsOK());
            Assert.AreEqual("Paket tetris ist nur als Wasm-Paket installiert; Wasm-Pakete starten nicht mehr, pkg remove tetris entfernt es.", Result(linux));
            Assert.IsTrue(pkg.Execute(["upgrade", "--from", Repo, "fehlt"], output).IsOK());
            Assert.AreEqual("Paket fehlt ist nicht installiert.", Result(linux));

            // remove: aus beiden Bestaenden; ein altes Wasm-Paket allein synchron.
            Assert.IsTrue(pkg.Execute(["remove", "app"], output).IsOK());
            Assert.AreEqual("app entfernt (nativ).\nPaket app entfernt (Wasm).", Result(linux));
            Assert.IsNull(v1.ReadActive("app").Value);
            Assert.IsTrue(pkg.Execute(["remove", "tetris"], output).IsOK());
            CollectionAssert.Contains(output.Lines, "Paket tetris entfernt.");
            Assert.AreEqual(0, v1.ReadInstalled().Value!.Length);
        }
        finally { Assert.IsTrue(tasks.StopAll(2000)); }
    }

    [TestMethod]
    public void ShellChecksArgumentsAndAdministratorAndHasNoNativeSubcommand()
    {
        var tasks = new Scheduling.BackgroundTaskService();
        var service = new PackageService2(Root, new PackageStore2(Root, Trust, Kernel), Trust);
        var user = Session(new PackageStore(Root, Trust, Kernel), service, tasks, null, nativeRun: true, administrator: false).Commands.Single();
        var output = new Output();
        foreach (string[] arguments in new[] { new[] { "update" }, ["update", "--from", "x"], ["install", "app"], ["install", "--from", "x", "a", "b"],
                     ["upgrade"], ["upgrade", "app"], ["remove", "app"], ["remove", "--unused"] })
            StringAssert.Contains(user.Execute(arguments, output).Message, "Administrator", string.Join(' ', arguments));
        Assert.IsTrue(user.Execute(["list"], output).IsOK());
        Assert.AreEqual(ResultCode.NotFound, user.Execute(["resolve", "/usr/bin/app"], output).Code);
        // Ohne Paketschluessel im Bau sind aendernde Befehle aus (aus PackageTests uebernommen, dort lief es ueber v1).
        var keyless = Session(new PackageStore(Path.Combine(Root, "ohne-schluessel"), null, Kernel), service, tasks, null, nativeRun: true).Commands.Single();
        StringAssert.Contains(keyless.Execute(["install", "app"], output).Message, "Paketschluessel");
        // pkg native gibt es nicht mehr (kein Alias, Entwurf Abschnitt 6).
        foreach (string[] arguments in new[] { new[] { "native" }, ["native", "list"], ["native", "install", "app"], ["bogus"], ["install"], ["remove"],
                     ["remove", "--from", "x", "app"], ["update", "--from"], ["upgrade", "a", "b"], ["resolve"], ["install-local", "x"] })
            Assert.AreEqual(ResultCode.InvalidArgument, user.Execute(arguments, output).Code, string.Join(' ', arguments));
        var admin = Session(new PackageStore(Root, Trust, Kernel), service, tasks, null, nativeRun: true).Commands.Single();
        Assert.AreEqual(ResultCode.InvalidArgument, admin.Execute(["install", "app", "Ungueltig!"], output).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, admin.Execute(["upgrade", "Ungueltig!"], output).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, admin.Execute(["remove", "Ungueltig!"], output).Code);
        StringAssert.DoesNotMatch(admin.Usage, new System.Text.RegularExpressions.Regex("native"));
        Assert.IsTrue(tasks.StopAll(2000));
    }
}
