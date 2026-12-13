using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Crypto.Digests;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Migration;
using ProjektZeh.Update;

namespace ProjektZeh.Packages;

/// <summary>Aktive Version eines Pakets im Bestand v2; Requested unterscheidet angeforderte von automatisch installierten Paketen.</summary>
internal sealed record ActivePackage2(PackageManifest2 Manifest, bool Requested, string Directory)
{
    public string FilesDirectory => Path.Combine(Directory, "files");
}

/// <summary>P0c-B: aktives Paket, dessen Manifest ein neueres Format hat (Signatur und Hash stimmen); es bleibt unveraendert im Bestand.</summary>
internal sealed record UnreadablePackage2(string Id, PackageVersion2 Version);

/// <summary>Was der signierte Katalog v2 ueber eine Version zusagt; das gestufte Manifest muss genau diesen Hash haben.</summary>
internal readonly record struct CatalogEntry2Key(string Id, PackageVersion2 Version, string ManifestSha256);

/// <summary>
/// Paketbestand des Formats 2 (Plan P3, noch nicht angeschlossen). Ablage unter <c>&lt;root&gt;/v2/</c>:
/// <c>&lt;id&gt;/&lt;version&gt;-r&lt;release&gt;/{manifest,manifest.sig,files/...}</c> und genau eine Datei <c>active2</c> mit der
/// aktiven Menge. Nur <c>active2</c> veroeffentlicht Versionen; sie wechselt in einem Schritt ueber die Sicherungslogik von
/// <see cref="PackageStore.ReplaceFileStorageLocked"/>, damit nach einem Abbruch die alte oder die neue Menge gilt, nie eine
/// Mischung. Der Bestand v1 (<c>apps/</c>, Katalog, Quelle) liegt daneben und wird nie angefasst.
/// </summary>
/// <remarks>
/// Jede Signatur wird vor <see cref="PackageManifest2.Parse"/> geprueft: Der Parser bekommt nur Text des Herausgebers zu sehen
/// (Review von #668: die Pfadmenge im Parser hasht ohne Salt). Schreibende Operationen schliessen sich innerhalb einer Instanz
/// aus; nicht aktive Versionen entfernt nur <see cref="Reconcile"/>. Es laesst Versionen mit Nutzern (<see cref="Acquire"/>, N3-B3)
/// liegen, darf also auch laufen, waehrend Paketprogramme Dateien eines aelteren Stands lesen.
/// </remarks>
internal sealed class PackageStore2(string root, PackageTrust? trust, UpdateVersion kernel, Func<IDisposable?>? tryBeginWrite = null,
    bool keepPrevious = false, bool resumeDownloads = false, Func<UpdateVersion?>? oldestBootableKernel = null)
{
    /// <summary>Hoechstens so viele Pakete in der aktiven Menge (wie im Katalog v2).</summary>
    internal const int MaximumPackages = 4096;
    /// <summary>Groesse von active2: 4096 Zeilen zu hoechstens etwa 160 Zeichen passen mit Abstand.</summary>
    internal const int MaximumActiveBytes = 1024 * 1024;
    /// <summary>Alle Manifeste einer Menge liegen zugleich im Speicher; Grenze nach L1-C pruefen.</summary>
    internal const long MaximumManifestBytes = 16L * 1024 * 1024;
    /// <summary>Dateien und Links aller Pakete einer Menge zusammen; begrenzt den Speicher der Konfliktpruefung (die Zeit begrenzt SetTable.MaximumProbes).</summary>
    internal const int MaximumPaths = 131072;
    private const string Header = "zehos-active 2";
    private const string LinePrefix = "package=";
    private const int BufferBytes = 64 * 1024;
    private readonly object gate = new();
    private bool busy;
    // In dieser Instanz vollstaendig gestufte Versionen ("id/version-rN") mit dem Hash ihres Manifests. Die Dateien wurden beim
    // Schreiben gehasht; im laufenden Kernel aendert nur dieser Bestand sie. Nach einem Neustart entfernt Reconcile die Stufen.
    private readonly Dictionary<string, string> staged = new(StringComparer.Ordinal);
    // Unter gate (N3-B3): Nutzer je Paketversion ("id/version-rN"). Ein Nutzer ist ein lebender Indexstand des Paketdienstes
    // (veroeffentlicht oder von laufenden Prozessen gebunden). Reconcile entfernt nur Versionen ohne Eintrag. gate ist ein Blatt:
    // Der Dienst ruft Acquire/Release unter seiner eigenen Sperre (Reihenfolge Dienst-gate vor Store-gate), hier darin nichts weiter.
    private readonly Dictionary<string, int> users = new(StringComparer.Ordinal);

    /// <summary>Testnaht: wird vor jedem veraendernden Dateischritt aufgerufen (Abbruch- und Schreibfehlertests).</summary>
    internal Action<string>? FileStep { get; init; }

    private string Packages => Path.Combine(root, "v2");
    private string ActivePath => Path.Combine(Packages, "active2");
    private string PreviousPath => Path.Combine(Packages, "previous2");
    private string InitializedPath => Path.Combine(Packages, "initialized2");
    private const string InitializedText = "zehos-initialized 2\n";
    /// <summary>Meldung von <see cref="Rollback"/>, wenn es keinen frueheren Stand gibt (auch: previous2 gleicht active2).</summary>
    internal const string NoPreviousMessage = "Kein frueherer Paketstand vorhanden.";

    private sealed record ActiveLine(string Id, PackageVersion2 Version, bool Requested, string Sha256);

    /// <summary>
    /// Liest und prueft die aktive Menge: Signatur vor dem Parsen, Manifesthash gegen active2, Abhaengigkeiten und Konflikte.
    /// Fehlt active2, ist der Bestand leer; jede Beschaedigung ist ein Fehler, nie ein leerer Bestand. Schreibt nichts: Ein
    /// halb ersetztes active2 wird so gelesen, wie <see cref="PackageStore.RestorePendingStorageLocked"/> es abschliessen wuerde.
    /// Lesen nimmt keine Schreibsperre (Begin): Laeuft gleichzeitig Reconcile oder Activate derselben Instanz, kann es einen gerade
    /// entfernten Ordner sehen und faelschlich "beschaedigt" melden; zerstoert wird dabei nichts.
    /// </summary>
    public ResultObject<ActivePackage2[]> ReadActive()
    {
        var all = ReadActiveAll();
        return all.IsOK() ? ResultObjectFactory.CreateSuccess(all.Value!.Readable) : ResultObjectFactory.CreateFailure<ActivePackage2[]>(all.Status);
    }

    /// <summary>
    /// P0c-B (Regel 4): wie <see cref="ReadActive"/>, nennt aber Pakete mit neuerem Manifestformat (Signatur und Hash stimmen, Kopfzeile
    /// <c>zehos-package 4</c> oder hoeher) gesondert, statt den Bestand zu sperren. Konflikt- und Abhaengigkeitspruefung sehen nur die
    /// lesbaren Pakete. Signatur- oder Hashfehler bleiben <c>Damaged</c>.
    /// </summary>
    public ResultObject<(ActivePackage2[] Readable, UnreadablePackage2[] Unreadable)> ReadActiveAll()
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<(ActivePackage2[], UnreadablePackage2[])>(NoTrust());
        try
        {
            var lines = ReadLines();
            if (!lines.IsOK()) return ResultObjectFactory.CreateFailure<(ActivePackage2[], UnreadablePackage2[])>(lines.Status);
            var packages = new List<ActivePackage2>(lines.Value!.Length);
            var unreadable = new List<UnreadablePackage2>();
            var manifests = new List<PackageManifest2>(lines.Value.Length);
            long total = 0;
            foreach (var line in lines.Value)
            {
                string directory = VersionDirectory(line.Id, line.Version);
                var loaded = Load(directory, line.Id, line.Version, line.Sha256, ref total);
                if (!loaded.IsOK())
                {
                    if (IsNewerFormatFailure(loaded.Status)) unreadable.Add(new UnreadablePackage2(line.Id, line.Version));
                    else return ResultObjectFactory.CreateFailure<(ActivePackage2[], UnreadablePackage2[])>(Damaged(loaded.Status.Message));
                    continue;
                }
                manifests.Add(loaded.Value!);
                packages.Add(new ActivePackage2(loaded.Value!, line.Requested, directory));
            }
            string? conflict = CheckSet([.. manifests], unreadable);
            return conflict != null ? ResultObjectFactory.CreateFailure<(ActivePackage2[], UnreadablePackage2[])>(Damaged(conflict))
                : ResultObjectFactory.CreateSuccess<(ActivePackage2[], UnreadablePackage2[])>(([.. packages], [.. unreadable]));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<(ActivePackage2[], UnreadablePackage2[])>(Damaged(exception.Message));
        }
    }

    // Load meldet "neueres Format" als InvalidArgument; alle anderen Fehler von Load sind Failure.
    private static bool IsNewerFormatFailure(ResultErr status) => status.Code == ResultCode.InvalidArgument;

    /// <summary>
    /// Laedt eine Version aus <paramref name="source"/> (<c>&lt;id&gt;/&lt;version&gt;-r&lt;release&gt;/</c>) in ihren Ordner, ohne
    /// sie zu aktivieren. Reihenfolge: Katalog-Hash, Signatur, erst dann Parsen, Mindest-Kernel, Dateien (beim Schreiben gehasht),
    /// zuletzt Manifest und Signatur. Bei Fehler oder Abbruch bleibt kein Ordner liegen; die aktive Menge bleibt unberuehrt.
    /// Eine bereits aktive oder von einem laufenden Prozess gebundene Version wird nicht ueberschrieben, sondern nur geprueft.
    /// </summary>
    public ResultObject<PackageManifest2> Stage(IPackageSource source, CatalogEntry2Key expected, CancellationToken cancellation, Action<PackageProgress>? progress = null)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<PackageManifest2>(NoTrust());
        if (expected.Id == null || !PackageManifest.IsValidId(expected.Id) || !IsSha256(expected.ManifestSha256))
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Ungueltiger Katalogeintrag.");
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<PackageManifest2>(begun);
        try { return StageBegun(source, expected, progress, cancellation); }
        catch (OperationCanceledException) { return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure, "Stufen abgebrochen."); }
        // Wie PackageStore.Install: Quellen lesen auch aus dem Netz; jeder Fehler wird zum Ergebnis, die Stufe ist dann entfernt.
        catch (Exception exception) { return ResultObjectFactory.CreateFromException<PackageManifest2>(exception); }
        finally { End(); }
    }

    private ResultObject<PackageManifest2> StageBegun(IPackageSource source, CatalogEntry2Key expected, Action<PackageProgress>? progress, CancellationToken cancellation)
    {
        string prefix = expected.Id + "/" + expected.Version + "/";
        var manifestBytes = source.Read(prefix + "manifest", PackageManifest2.MaximumBytes, cancellation);
        if (!manifestBytes.IsOK()) return ResultObjectFactory.CreateFailure<PackageManifest2>(manifestBytes.Status);
        var signature = source.Read(prefix + "manifest.sig", PackageTrust.SignatureBytes, cancellation);
        if (!signature.IsOK()) return ResultObjectFactory.CreateFailure<PackageManifest2>(signature.Status);
        if (!string.Equals(PackageTrust.Sha256Hex(manifestBytes.Value!), expected.ManifestSha256, StringComparison.Ordinal))
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Manifest passt nicht zum signierten Katalog.");
        if (!trust!.Verify(manifestBytes.Value!, signature.Value!))
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Paketsignatur ungueltig.");
        var parsed = PackageManifest2.Parse(manifestBytes.Value!);
        if (!parsed.IsOK()) return parsed;
        var manifest = parsed.Value!;
        if (manifest.Id != expected.Id || manifest.Version != expected.Version)
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Manifest nennt eine andere Kennung oder Version als der Katalog.");
        if (manifest.IsKernel)
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, "Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.");
        if (manifest.Packed.Length > 0)
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure, "Komprimierte Pakete kann dieser Kernel noch nicht laden.");
        // Vor jedem Dateizugriff: Eine Version, die dieser Kernel nicht aktivieren wuerde, laedt nichts.
        var supported = RequireKernel(manifest);
        if (!supported.IsOK()) return ResultObjectFactory.CreateFailure<PackageManifest2>(supported);

        using var writer = BeginWrite();
        string key = Key(manifest.Id, manifest.Version);
        string target = VersionDirectory(manifest.Id, manifest.Version);
        // Nach einem Doppelfehler liegt active2 nur als .old vor; erst abschliessen, dann entscheiden, ob die Version aktiv ist.
        Step("active2 abschliessen");
        StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(ActivePath, true));
        var lines = ReadLines();
        var active = lines.IsOK() ? Array.Find(lines.Value!, line => line.Id == manifest.Id && line.Version == manifest.Version) : null;
        // Ist active2 gerade nicht lesbar, kann ein vorhandener Ordner aktiv sein: dann wie eine aktive Version behandeln, nie
        // loeschen (wie Reconcile). Eine wirklich zerstoerte active2 laesst sich so weiter reparieren, solange der Ordner intakt ist
        // oder fehlt.
        // #862 Befund 5: Eine Version, die ein laufender Prozess noch ueber seinen Indexstand gebunden hat, ist fuer ihn so aktiv
        // wie eine Zeile in active2, auch wenn sie inzwischen entfernt wurde. Ihr Ordner wird nie geloescht oder neu geschrieben:
        // Gleiches Manifest und intakte Dateien werden unveraendert wiederverwendet, sonst wird die Neuinstallation abgelehnt.
        // Einen neuen Nutzer bekommt eine Version nur aus einem active2-Stand; ausserhalb von active2 kann der Eintrag also
        // nach dieser Pruefung nur verschwinden, nicht entstehen (siehe Reconcile).
        bool bound;
        lock (gate) bound = users.ContainsKey(key);
        if (active == null && bound)
        {
            var held = Load(target, manifest.Id, manifest.Version, expected.ManifestSha256);
            if (!held.IsOK() || !VerifyFiles(new ActivePackage2(held.Value!, false, target), cancellation).IsOK())
                return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure,
                    $"{manifest.Id} {manifest.Version} wird noch von einem laufenden Programm benutzt und weicht vom Katalog ab oder ist veraendert; "
                    + "nichts geloescht. Nach dem Ende des Programms erneut installieren.");
            lock (gate) staged[key] = expected.ManifestSha256;
            return parsed;
        }
        if (active != null || (!lines.IsOK() && StorageLock.Run(() => Directory.Exists(target))))
        {
            // Die aktive Version darf nicht geloescht und neu geschrieben werden: Ein Abbruch liesse sonst einen aktiven, halben
            // Ordner zurueck. Ist sie intakt, gilt sie als gestuft; eine Reparatur an Ort und Stelle gehoert nicht zu P3.
            if (active != null && !string.Equals(active.Sha256, expected.ManifestSha256, StringComparison.Ordinal))
                return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure,
                    $"Katalog nennt fuer das aktive {manifest.Id} {manifest.Version} ein anderes Manifest; die Version muss neu herausgegeben werden.");
            var stored = Load(target, manifest.Id, manifest.Version, expected.ManifestSha256);
            if (!stored.IsOK() || !VerifyFiles(new ActivePackage2(stored.Value!, false, target), cancellation).IsOK())
                return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.Failure, active != null
                    ? $"{manifest.Id} {manifest.Version} ist aktiv, aber beschaedigt; zuerst eine andere Version aktivieren."
                    : $"active2 ist nicht lesbar und {manifest.Id} {manifest.Version} liegt schon vor, aber nicht intakt; nichts geloescht. " + lines.Status.Message);
            lock (gate) staged[key] = expected.ManifestSha256;
            return parsed;
        }
        lock (gate) staged.Remove(key);
        bool resume = resumeDownloads && TakePartial(manifest, expected.ManifestSha256, target);
        ResultErr written;
        try { written = WriteVersion(source, prefix, manifest, signature.Value!, target, progress, cancellation, resume); }
        catch (Exception)
        {
            // Auch bei Abbruch oder Dateifehler keine halbe Stufe im Versionsordner liegen lassen (parken oder loeschen); scheitert das, entfernt Reconcile sie.
            if (!Park(manifest, expected.ManifestSha256, target)) TryDeleteTree(target);
            throw;
        }
        if (!written.IsOK())
        {
            // Falsche Pruefsumme (InvalidArgument) wird nie geparkt: Der Inhalt der Quelle ist nicht vertrauenswuerdig.
            if (written.Code == ResultCode.InvalidArgument || !Park(manifest, expected.ManifestSha256, target)) TryDeleteTree(target);
            return ResultObjectFactory.CreateFailure<PackageManifest2>(written);
        }
        lock (gate) staged[key] = expected.ManifestSha256;
        return parsed;
    }

    private string PartialDirectory => Path.Combine(Packages, ".partial");

    private static string PartialName(PackageManifest2 manifest) => manifest.Id + "_" + manifest.Version;

    // P2b: Verschiebt den angefangenen Versionsordner in den Parkordner (hoechstens ein Eintrag). Liefert false, wenn nichts
    // geparkt wurde; der Aufrufer loescht dann wie bisher.
    private bool Park(PackageManifest2 manifest, string manifestSha, string target)
    {
        if (!resumeDownloads) return false;
        try
        {
            if (!StorageLock.Run(() => Directory.Exists(Path.Combine(target, "files")))) return false;
            TryDeleteTree(PartialDirectory);
            if (StorageLock.Run(() => Directory.Exists(PartialDirectory))) return false;
            Step("parken " + manifest.Id);
            StorageLock.Run(() => FileService.WriteAllBytesCompleteStorageLocked(Path.Combine(target, "resume"), Encoding.ASCII.GetBytes(manifestSha + "\n")));
            StorageLock.Run(() =>
            {
                Directory.CreateDirectory(PartialDirectory);
                Directory.Move(target, Path.Combine(PartialDirectory, PartialName(manifest)));
            });
            return true;
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { return false; }
    }

    // P2b: Holt einen passenden Parkordner an den Platz des Versionsordners zurueck (true = fortsetzen). Passt er nicht, wird er geloescht.
    private bool TakePartial(PackageManifest2 manifest, string manifestSha, string target)
    {
        string partial = PartialDirectory, dir = Path.Combine(partial, PartialName(manifest));
        if (!StorageLock.Run(() => Directory.Exists(partial))) return false;
        string resumeFile = Path.Combine(dir, "resume");
        bool match;
        try
        {
            match = StorageLock.Run(() => Directory.Exists(dir) && File.Exists(resumeFile))
                && Encoding.ASCII.GetString(ReadSmall(resumeFile, 128)) == manifestSha + "\n";
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { match = false; }
        if (!match)
        {
            TryDeleteTree(partial);
            return false;
        }
        try
        {
            if (StorageLock.Run(() => Directory.Exists(target))) DeleteTree(target);
            Step("fortsetzen " + manifest.Id);
            StorageLock.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(dir, target);
                File.Delete(Path.Combine(target, "resume"));
                Directory.Delete(partial);
            });
            return true;
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            TryDeleteTree(partial);
            TryDeleteTree(target);
            return false;
        }
    }

    private ResultErr WriteVersion(IPackageSource source, string prefix, PackageManifest2 manifest, byte[] signature, string target, Action<PackageProgress>? progress, CancellationToken cancellation, bool resume = false)
    {
        // Reste eines abgebrochenen Versuchs derselben Version: nur erreichbar, wenn active2 lesbar ist, sie nicht nennt und kein
        // laufender Prozess sie gebunden hat (oben geprueft); sie waren also nie aktiv oder werden nicht mehr benutzt und werden verworfen.
        if (!resume && StorageLock.Run(() => Directory.Exists(target))) DeleteTree(target);
        string files = Path.Combine(target, "files");
        Step("Ordner anlegen");
        StorageLock.Run(() => Directory.CreateDirectory(files));
        long total = 0, completed = 0;
        foreach (var file in manifest.Files) total += file.Size;
        string label = $"{manifest.Id} {manifest.Version}";
        int number = 0;
        foreach (var file in manifest.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            number++;
            string where = $"{label} ({number}/{manifest.Files.Length} Dateien)";
            progress?.Invoke(new(resume ? "Fortsetzen" : "Lade", where, completed, total));
            string path = Path.Combine(files, file.Path.Replace('/', Path.DirectorySeparatorChar));
            long offset = resume ? PrepareResume(path, file, cancellation) : 0;
            if (resume && offset == file.Size)
            {
                completed += file.Size; // schon geladen und geprueft
                continue;
            }
            long before = completed;
            completed += offset;
            var copied = CopyFile(source, prefix, path, file, offset, ref completed, where, total, progress, cancellation, out string hash);
            if (!copied.IsOK() && offset > 0 && copied.Message.Contains("keine Teilabrufe", StringComparison.Ordinal))
            {
                // Server ohne Teilabrufe: Datei einmal von vorn laden.
                completed = before;
                Step("loeschen " + path);
                StorageLock.Run(() => File.Delete(path));
                copied = CopyFile(source, prefix, path, file, 0, ref completed, where, total, progress, cancellation, out hash);
            }
            if (!copied.IsOK()) return copied;
            if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal))
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Pruefsumme falsch: " + file.Path);
        }
        // Manifest und Signatur zuletzt: Fehlt eines oder ist es gekuerzt, scheitert jede spaetere Pruefung dieser Stufe.
        Step("Manifest schreiben");
        StorageLock.Run(() => FileService.WriteAllBytesCompleteStorageLocked(Path.Combine(target, "manifest"), manifest.Bytes));
        Step("Signatur schreiben");
        StorageLock.Run(() => FileService.WriteAllBytesCompleteStorageLocked(Path.Combine(target, "manifest.sig"), signature));
        return ResultErr.CreateSuccess();
    }

    private ResultErr CopyFile(IPackageSource source, string prefix, string path, PackageFile2 file, long offset, ref long completed, string where, long total,
        Action<PackageProgress>? progress, CancellationToken cancellation, out string hash)
    {
        string phase = offset > 0 ? "Fortsetzen" : "Lade";
        long done = completed;
        var digest = new Sha256Digest();
        ResultErr copied;
        long stored = -1;
        Step((offset > 0 ? "Datei fortsetzen " : "Datei anlegen ") + file.Path);
        // Die Quelle kann aus dem Netz lesen: nur Oeffnen, jeder Schreibblock und Schliessen sperren (wie PackageStore).
        // Angefangene Datei: vorhandene Bytes in den Hash einlesen, dann ans Ende setzen (FileMode.Append ist im Kernel nicht belegt).
        if (offset > 0) HashExisting(path, offset, digest);
        var stream = StorageLock.Run(() =>
        {
            if (offset == 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            }
            var open = new FileStream(path, FileMode.Open, FileAccess.Write);
            open.Seek(offset, SeekOrigin.Begin);
            return open;
        });
        var hashing = new HashingStream(stream, digest, count =>
        {
            Step("Datei schreiben " + file.Path);
            done += count;
            progress?.Invoke(new(phase, where, done, total));
        });
        try
        {
            // Vor dem ersten (womoeglich haengenden) Netzlesen: sonst zeigt der Schritt noch "Datei anlegen".
            // Im try: wirft der Schritt (Absturz im Test), muss die Datei trotzdem geschlossen werden (Windows: gesperrt).
            Step("Datei laden " + file.Path);
            copied = source.Copy(prefix + "files/" + file.Path, file.Size, hashing, cancellation, offset);
        }
        finally
        {
            // Cosmos kuerzt bei vollem Datentraeger still: die gespeicherte Laenge lesen. Ein Fehler hier darf den Fehler aus
            // Copy nicht verdecken; stored bleibt dann -1.
            StorageLock.Run(() =>
            {
                try { stream.Flush(true); stored = stream.Length; }
                catch (Exception exception) when (FileErrors.IsFileError(exception)) { }
                finally { stream.Dispose(); }
            });
            completed = done;
        }
        hash = copied.IsOK() ? Finish(digest) : "";
        if (copied.IsOK() && stored != file.Size)
            copied = ResultErr.CreateFailure(ResultCode.Failure, $"{file.Path} ist unvollstaendig gespeichert ({stored} von {file.Size} Bytes); Datentraeger voll?");
        if (copied.IsOK() && hashing.Written != file.Size - offset) copied = ResultErr.CreateFailure(ResultCode.Failure, file.Path + " ist unvollstaendig.");
        return copied;
    }

    // Wiederaufnahme: liefert die Laenge, ab der geladen wird (0 = ganz laden), oder file.Size, wenn die Datei fertig und geprueft ist.
    private long PrepareResume(string path, PackageFile2 file, CancellationToken cancellation)
    {
        long have = StorageLock.Run(() => File.Exists(path) ? new FileInfo(path).Length : -1);
        if (have < 0) return 0;
        if (have == file.Size)
        {
            Step("Datei pruefen " + file.Path);
            if (VerifyFile(path, file, cancellation).IsOK()) return have;
        }
        if (have > 0 && have < file.Size) return have;
        Step("loeschen " + path);
        StorageLock.Run(() => File.Delete(path));
        return 0;
    }

    // Wie Intact: Oeffnen, jeder Leseblock und Schliessen sperren einzeln.
    private static void HashExisting(string path, long length, Sha256Digest digest)
    {
        var stream = StorageLock.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read));
        try
        {
            byte[] buffer = new byte[BufferBytes];
            for (long left = length; left > 0;)
            {
                int count = (int)Math.Min(buffer.Length, left);
                int read = StorageLock.Run(() => stream.Read(buffer, 0, count));
                if (read <= 0) throw new IOException("Angefangene Datei kuerzer als gemeldet.");
                digest.BlockUpdate(buffer, 0, read);
                left -= read;
            }
        }
        finally { StorageLock.Run(() => stream.Dispose()); }
    }

    /// <summary>
    /// Macht <paramref name="set"/> zur aktiven Menge. Vor dem Wechsel: jede Version in dieser Instanz gestuft oder schon aktiv,
    /// Signatur (vor dem Parsen) und Manifesthash unveraendert, keine Rueckstufung, <c>min-kernel</c>, alle <c>depends</c> in der
    /// Menge erfuellt, kein Pfad in zwei Paketen, kein <c>provides</c> doppelt, Linkketten ueber Paketgrenzen begrenzt. Danach
    /// wechselt genau eine Datei (active2). Alte Versionen bleiben bis zum naechsten <see cref="Reconcile"/> liegen.
    /// </summary>
    public ResultErr Activate(IReadOnlyList<(string Id, PackageVersion2 Version, bool Requested)> set, CancellationToken cancellation,
        IReadOnlySet<string>? dropUnreadable = null)
    {
        if (trust == null) return NoTrust();
        if (set == null) return ResultErr.CreateFailure(ResultCode.MissingArgument, "Keine Paketmenge.");
        if (set.Count > MaximumPackages) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Mehr als 4096 Pakete.");
        var sorted = new List<(string Id, PackageVersion2 Version, bool Requested)>(set);
        foreach (var entry in sorted)
            if (entry.Id == null || !PackageManifest.IsValidId(entry.Id)) return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Ungueltige Paketkennung.");
        sorted.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
        for (int index = 1; index < sorted.Count; index++)
            if (sorted[index - 1].Id == sorted[index].Id)
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, $"Paket {sorted[index].Id} steht doppelt in der Menge.");
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try { return ActivateBegun(sorted, dropUnreadable, cancellation); }
        catch (OperationCanceledException) { return ResultErr.CreateFailure(ResultCode.Failure, "Aktivieren abgebrochen; der bisherige Bestand gilt."); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Aktivieren gescheitert; der bisherige Bestand gilt: " + exception.Message);
        }
        finally { End(); }
    }

    private ResultErr ActivateBegun(List<(string Id, PackageVersion2 Version, bool Requested)> set, IReadOnlySet<string>? dropUnreadable,
        CancellationToken cancellation)
    {
        using var writer = BeginWrite();
        Step("active2 abschliessen");
        StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(ActivePath, true));
        // Ein unlesbares active2 verhindert keine Reparatur durch eine vollstaendig gestufte Menge; es liefert dann nur weder
        // wiederverwendbare Versionen noch eine Rueckstufungsgrenze.
        var current = ReadLines();
        ActiveLine[] active = current.IsOK() ? current.Value! : [];
        var manifests = new PackageManifest2[set.Count];
        var lines = new ActiveLine[set.Count];
        long total = 0;
        for (int index = 0; index < set.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var (id, version, requested) = set[index];
            var previous = Array.Find(active, line => line.Id == id);
            if (previous != null && previous.Version.CompareTo(version) > 0)
                return ResultErr.CreateFailure(ResultCode.Failure, $"Rueckstufung abgelehnt: aktiv ist {id} {previous.Version}.");
            string? sha;
            lock (gate) staged.TryGetValue(Key(id, version), out sha);
            if (sha == null && previous != null && previous.Version == version) sha = previous.Sha256;
            if (sha == null) return ResultErr.CreateFailure(ResultCode.Failure, $"{id} {version} ist nicht gestuft.");
            var loaded = Load(VersionDirectory(id, version), id, version, sha, ref total);
            if (!loaded.IsOK()) return loaded.Status;
            if (loaded.Value!.IsKernel)
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.");
            var supported = RequireKernel(loaded.Value!);
            if (!supported.IsOK()) return supported;
            manifests[index] = loaded.Value!;
            lines[index] = new ActiveLine(id, version, requested, sha);
        }
        string? conflict = CheckSet(manifests);
        if (conflict != null) return ResultErr.CreateFailure(ResultCode.Failure, conflict);
        var unreadable = RequireReadableByOtherSlot(manifests);
        if (unreadable != null) return unreadable;
        // P0c-B: Nicht lesbare aktive Pakete (neueres Format) bleiben unveraendert, ausser pkg remove nennt sie ausdruecklich.
        byte[] text = Format(WithUnreadable(lines, active, dropUnreadable));
        // P4a: Den bisherigen Stand merken, bevor er ersetzt wird; nur wenn er lesbar war, als Datei vorlag und sich aendert.
        if (keepPrevious && current.IsOK() && StorageLock.Run(() => File.Exists(ActivePath)))
        {
            byte[] before = Format(active);
            if (!before.AsSpan().SequenceEqual(text))
            {
                Step("previous2 ersetzen");
                StorageLock.Run(() => PackageStore.ReplaceFileStorageLocked(PreviousPath, before, MoveStorageLocked, textLine: true));
            }
        }
        Step("active2 ersetzen");
        StorageLock.Run(() =>
        {
            Directory.CreateDirectory(Packages);
            PackageStore.ReplaceFileStorageLocked(ActivePath, text, MoveStorageLocked, textLine: true);
        });
        lock (gate) foreach (var line in lines) staged.Remove(Key(line.Id, line.Version));
        EnsureInitialized();
        return ResultErr.CreateSuccess();
    }

    /// <summary>
    /// P2d: Verwirft den frueheren Stand (previous2 samt Zwischenfassungen), damit <see cref="Reconcile"/> dessen Versionen entfernen
    /// kann. Liefert true, wenn etwas geloescht wurde. Der aktive Stand bleibt unberuehrt.
    /// </summary>
    public ResultObject<bool> DropPrevious()
    {
        if (!keepPrevious && !resumeDownloads) return ResultObjectFactory.CreateSuccess(false);
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<bool>(begun);
        try
        {
            using var writer = BeginWrite();
            bool dropped = false;
            if (resumeDownloads && StorageLock.Run(() => Directory.Exists(PartialDirectory)))
            {
                DeleteTree(PartialDirectory); // P2b: angefangener Download gibt Platz frei
                dropped = true;
            }
            foreach (string suffix in keepPrevious ? new[] { "", ".wip", ".new", ".old" } : [])
            {
                string path = PreviousPath + suffix;
                if (!StorageLock.Run(() => File.Exists(path))) continue;
                Step("previous2 entfernen" + suffix);
                StorageLock.Run(() => File.Delete(path));
                dropped = true;
            }
            return ResultObjectFactory.CreateSuccess(dropped);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<bool>(ResultCode.Failure, "Frueherer Paketstand nicht verworfen: " + exception.Message);
        }
        finally { End(); }
    }

    /// <summary>
    /// P4a: Macht den Stand aus previous2 wieder aktiv (genau ein frueherer Stand). Geprueft wird wie beim Aktivieren (Signatur,
    /// Manifesthash, min-kernel, Regeln ueber Paketgrenzen), aber ohne Rueckstufungsverbot: previous2 schreibt nur
    /// <see cref="Activate"/>, es nennt also nur Staende, die hier schon aktiv waren. Funktioniert auch, wenn active2 fehlt.
    /// </summary>
    public ResultErr Rollback(CancellationToken cancellation)
    {
        if (trust == null) return NoTrust();
        if (!keepPrevious) return ResultErr.CreateFailure(ResultCode.Failure, "Rollback ist in diesem Bestand nicht eingeschaltet.");
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try { return RollbackBegun(cancellation); }
        catch (OperationCanceledException) { return ResultErr.CreateFailure(ResultCode.Failure, "Rollback abgebrochen; der bisherige Bestand gilt."); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Rollback gescheitert; der bisherige Bestand gilt: " + exception.Message);
        }
        finally { End(); }
    }

    /// <summary>P0c-B: haengt aus <paramref name="active"/> die nicht lesbaren Pakete (neueres Format) an, die <paramref name="lines"/> nicht ersetzt und die nicht entfernt werden.</summary>
    private ActiveLine[] WithUnreadable(ActiveLine[] lines, ActiveLine[] active, IReadOnlySet<string>? drop)
    {
        var written = new List<ActiveLine>(lines);
        foreach (var line in active)
        {
            if (Array.Exists(lines, kept => kept.Id == line.Id) || drop?.Contains(line.Id) == true) continue;
            long ignored = 0;
            var probe = Load(VersionDirectory(line.Id, line.Version), line.Id, line.Version, line.Sha256, ref ignored);
            if (!probe.IsOK() && IsNewerFormatFailure(probe.Status)) written.Add(line);
        }
        written.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
        return [.. written];
    }

    private ResultErr RollbackBegun(CancellationToken cancellation)
    {
        using var writer = BeginWrite();
        Step("active2 abschliessen");
        StorageLock.Run(() =>
        {
            PackageStore.RestorePendingStorageLocked(ActivePath, true);
            PackageStore.RestorePendingStorageLocked(PreviousPath, true);
        });
        var target = ReadPreviousLines();
        if (!target.IsOK()) return target.Status;
        var current = ReadLines();
        // P0c-B: ein nicht lesbares aktives Paket entfernt nur pkg remove, auch der Rueckfall laesst es stehen.
        byte[] text = Format(WithUnreadable(target.Value!, current.IsOK() ? current.Value! : [], null));
        if (current.IsOK() && Format(current.Value!).AsSpan().SequenceEqual(text))
            return ResultErr.CreateFailure(ResultCode.Failure, NoPreviousMessage);
        var manifests = new PackageManifest2[target.Value!.Length];
        long total = 0;
        for (int index = 0; index < manifests.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = target.Value[index];
            var loaded = Load(VersionDirectory(line.Id, line.Version), line.Id, line.Version, line.Sha256, ref total);
            if (!loaded.IsOK())
                return ResultErr.CreateFailure(ResultCode.Failure, "Frueherer Paketstand ist nicht mehr vollstaendig: " + loaded.Status.Message);
            if (loaded.Value!.IsKernel)
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Kernelpakete installiert nur das Kernelupdate (update), nicht pkg.");
            var supported = RequireKernel(loaded.Value!);
            if (!supported.IsOK()) return supported;
            manifests[index] = loaded.Value!;
        }
        string? conflict = CheckSet(manifests);
        if (conflict != null) return ResultErr.CreateFailure(ResultCode.Failure, conflict);
        var unreadable = RequireReadableByOtherSlot(manifests);
        if (unreadable != null) return unreadable;
        Step("active2 ersetzen");
        StorageLock.Run(() => PackageStore.ReplaceFileStorageLocked(ActivePath, text, MoveStorageLocked, textLine: true));
        // Ab hier gilt der fruehere Stand. Bleibt previous2 liegen, gleicht es active2 und zaehlt als "kein frueherer Stand".
        try
        {
            Step("previous2 entfernen");
            StorageLock.Run(() => File.Delete(PreviousPath));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { /* siehe Kommentar darueber */ }
        return ResultErr.CreateSuccess();
    }

    /// <summary>
    /// Beim Einbinden und nach dem Wechsel oder der letzten Freigabe (N3-B3): halb ersetztes active2 abschliessen, dann
    /// unvollstaendige Stufen und nicht aktive Versionen ohne Nutzer entfernen. Ist active2 unlesbar, wird nichts geloescht; der
    /// Bestand bleibt gesperrt statt Daten zu verlieren. Ordner, die keine gueltige Kennung oder Version tragen, bleiben unberuehrt.
    /// </summary>
    /// <remarks>
    /// Die Nutzer werden nach dem Lesen von active2 einmal festgehalten. Sicher ist das, weil eine Version ohne Nutzer und ausserhalb
    /// von active2 keinen neuen Nutzer mehr bekommt: Der Dienst zaehlt nur Indexstaende, die er aus einem active2 gebaut hat, und
    /// ruft Reconcile nur unter seinem Auftragsausschluss, nachdem er den Stand nach dem letzten Activate veroeffentlicht hat
    /// (<see cref="PackageService2.Reconcile"/>). Wer die Methode direkt ruft (Tests), muss das selbst sicherstellen.
    /// </remarks>
    public ResultErr Reconcile()
    {
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try
        {
            using var writer = BeginWrite();
            Step("active2 abschliessen");
            StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(ActivePath, true));
            if (keepPrevious) StorageLock.Run(() => PackageStore.RestorePendingStorageLocked(PreviousPath, true));
            string[]? directories = StorageLock.Run(() => Directory.Exists(Packages) ? Directory.GetDirectories(Packages) : null);
            if (directories == null) return ResultErr.CreateSuccess();
            var lines = ReadLines();
            if (!lines.IsOK()) return ResultErr.CreateFailure(ResultCode.Failure, lines.Status.Message + " Nichts aufgeraeumt.");
            if (StorageLock.Run(() => File.Exists(ActivePath))) EnsureInitialized();
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in lines.Value!) keep.Add(Key(line.Id, line.Version));
            if (keepPrevious)
            {
                var kept = ReadPreviousLines();
                // Lesefehler (IO) ist kein Beweis, dass previous2 wertlos ist: nichts loeschen. Nur Parse-Schaden oder Fehlen wird ignoriert.
                if (!kept.IsOK() && kept.Status.Message.StartsWith("previous2 nicht lesbar", StringComparison.Ordinal))
                    return ResultErr.CreateFailure(ResultCode.Failure, kept.Status.Message + " Nichts aufgeraeumt.");
                if (kept.IsOK()) foreach (var line in kept.Value!) keep.Add(Key(line.Id, line.Version));
            }
            lock (gate)
            {
                foreach (string key in staged.Keys) keep.Add(key);
                foreach (string key in users.Keys) keep.Add(key);
            }
            foreach (string directory in directories)
            {
                string id = Path.GetFileName(directory);
                if (!PackageManifest.IsValidId(id)) continue;
                foreach (string version in StorageLock.Run(() => Directory.GetDirectories(directory)))
                {
                    string name = Path.GetFileName(version);
                    if (!PackageVersion2.TryParse(name, out var parsed) || parsed.ToString() != name) continue;
                    if (!keep.Contains(Key(id, parsed))) DeleteTree(version);
                }
                if (StorageLock.Run(() => Directory.GetFileSystemEntries(directory).Length == 0))
                {
                    Step("Ordner entfernen " + id);
                    StorageLock.Run(() => Directory.Delete(directory));
                }
            }
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Paketbestand v2 nicht aufgeraeumt: " + exception.Message);
        }
        finally { End(); }
    }

    /// <summary>Schluessel der Nutzungszaehlung fuer die Versionen einer Menge; ausserhalb jeder Sperre bilden (allokiert).</summary>
    internal static string[] UsageKeys(ActivePackage2[] packages)
    {
        var keys = new string[packages.Length];
        for (int i = 0; i < packages.Length; i++) keys[i] = Key(packages[i].Manifest.Id, packages[i].Manifest.Version);
        return keys;
    }

    /// <summary>Zaehlt je Version einen Nutzer mehr (N3-B3); solange er lebt, entfernt <see cref="Reconcile"/> die Version nicht.</summary>
    internal void Acquire(string[] keys)
    {
        lock (gate) foreach (string key in keys) users[key] = users.GetValueOrDefault(key) + 1;
    }

    /// <summary>
    /// Gibt je Version einen Nutzer frei. Liefert true, wenn dabei eine Version ihren letzten Nutzer verlor: Dann kann ein
    /// <see cref="Reconcile"/> wieder etwas entfernen. Ohne Allokation; unbekannte Schluessel (doppelte Freigabe) zaehlen nicht.
    /// </summary>
    internal bool Release(string[] keys)
    {
        bool freed = false;
        lock (gate)
            foreach (string key in keys)
            {
                if (!users.TryGetValue(key, out int count)) continue;
                if (count > 1) users[key] = count - 1;
                else
                {
                    users.Remove(key);
                    freed = true;
                }
            }
        return freed;
    }

    /// <summary>Anzahl lebender Nutzer einer Version (Tests und Diagnose).</summary>
    public int Users(string id, PackageVersion2 version)
    {
        lock (gate) return users.GetValueOrDefault(Key(id, version));
    }

    /// <summary>Prueft alle gespeicherten Dateien gegen das signierte Manifest; eine spaetere Veraenderung sperrt den Start.</summary>
    public static ResultErr VerifyFiles(ActivePackage2 package, CancellationToken cancellation)
    {
        try
        {
            byte[] buffer = new byte[BufferBytes];
            foreach (var file in package.Manifest.Files)
            {
                string path = Path.Combine(package.FilesDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!Intact(path, file, buffer, cancellation))
                    return ResultErr.CreateFailure(ResultCode.Failure, $"Paketdatei {file.Path} wurde veraendert; Start gesperrt.");
            }
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Paketdateien nicht lesbar: " + exception.Message);
        }
    }

    /// <summary>Prueft eine einzelne Paketdatei an <paramref name="path"/> gegen ihre Manifestzeile (Paketindex, N3-B).</summary>
    internal static ResultErr VerifyFile(string path, PackageFile2 file, CancellationToken cancellation)
    {
        try
        {
            return Intact(path, file, new byte[BufferBytes], cancellation) ? ResultErr.CreateSuccess()
                : ResultErr.CreateFailure(ResultCode.Failure, $"Paketdatei {file.Path} wurde veraendert; Start gesperrt.");
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, $"Paketdatei {file.Path} nicht lesbar: " + exception.Message);
        }
    }

    // Grosse Dateien nicht unter einer einzigen Sperre hashen: Oeffnen, jeder Leseblock und Schliessen sperren einzeln.
    private static bool Intact(string path, PackageFile2 file, byte[] buffer, CancellationToken cancellation)
    {
        var stream = StorageLock.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read));
        try { return Matches(stream, file, buffer, cancellation); }
        finally { StorageLock.Run(() => stream.Dispose()); }
    }

    internal static bool Matches(FileStream stream, PackageFile2 file, byte[] buffer, CancellationToken cancellation)
    {
        if (StorageLock.Run(() => stream.Length) != file.Size) return false;
        var digest = new Sha256Digest();
        for (long left = file.Size; left > 0;)
        {
            cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, left);
            int read = StorageLock.Run(() => stream.Read(buffer, 0, count));
            if (read <= 0) return false;
            digest.BlockUpdate(buffer, 0, read);
            left -= read;
        }
        return string.Equals(Finish(digest), file.Sha256, StringComparison.Ordinal);
    }

    private ResultObject<PackageManifest2> Load(string directory, string id, PackageVersion2 version, string sha256)
    {
        long total = 0;
        return Load(directory, id, version, sha256, ref total);
    }

    /// <summary>
    /// Liest Manifest und Signatur einer Version und prueft in dieser Reihenfolge: Gesamtgroesse der Menge, Signatur, Hash,
    /// erst dann Parsen, Kennung und Version. Dateifehler werfen (Aufrufer melden sie).
    /// </summary>
    private ResultObject<PackageManifest2> Load(string directory, string id, PackageVersion2 version, string sha256, ref long total)
    {
        string name = id + " " + version;
        byte[] bytes = ReadSmall(Path.Combine(directory, "manifest"), PackageManifest2.MaximumBytes);
        byte[] signature = ReadSmall(Path.Combine(directory, "manifest.sig"), PackageTrust.SignatureBytes);
        total += bytes.Length;
        if (total > MaximumManifestBytes) return Failure<PackageManifest2>("Manifeste der Menge zusammen groesser als 16 MiB.");
        if (!trust!.Verify(bytes, signature)) return Failure<PackageManifest2>($"{name}: Paketsignatur ungueltig.");
        if (!string.Equals(PackageTrust.Sha256Hex(bytes), sha256, StringComparison.Ordinal))
            return Failure<PackageManifest2>($"{name}: Manifest wurde seit dem Stufen oder Aktivieren veraendert.");
        // P0c-B: Signatur und Hash stimmen, nur die Kopfzeile ist neuer als dieser Kernel kennt (InvalidArgument, siehe IsNewerFormatFailure).
        if (PackageManifest2.IsNewerFormat(bytes))
            return ResultObjectFactory.CreateFailure<PackageManifest2>(ResultCode.InvalidArgument, $"{name}: nicht lesbar, neueres Paketformat.");
        var parsed = PackageManifest2.Parse(bytes);
        if (!parsed.IsOK()) return Failure<PackageManifest2>($"{name}: " + parsed.Status.Message);
        if (parsed.Value!.Id != id || parsed.Value.Version != version) return Failure<PackageManifest2>($"{name}: Manifest gehoert zu einer anderen Version.");
        return parsed;
    }

    // P0c-A, Regel 1 der Festlegung (Abschnitt 8): Format 3 nur, wenn kein Startplatz einen Kernel vor P0b traegt. Die Menge ist
    // nach Kennung sortiert (Activate sortiert; Rollback liest previous2 in Kennungsreihenfolge). null = unbekannt = erfuellt (Regel 2).
    private ResultErr? RequireReadableByOtherSlot(PackageManifest2[] set)
    {
        var oldest = oldestBootableKernel?.Invoke();
        if (oldest == null || oldest.Value.CompareTo(PackageManifest2.FirstFormat3Kernel) >= 0) return null;
        foreach (var manifest in set)
            if (manifest.Format >= 3)
                return ResultErr.CreateFailure(ResultCode.Failure,
                    $"{manifest.Id} {manifest.Version} braucht Paketformat 3; im anderen Startplatz liegt noch ZehOS {oldest}, das dieses Format nicht lesen kann. Nach dem naechsten Kernelupdate erneut versuchen.");
        return null;
    }

    /// <summary>
    /// Regeln ueber Paketgrenzen: Abhaengigkeiten in der Menge erfuellt, provides eindeutig, kein Pfad doppelt (ohne
    /// Gross-/Kleinschreibung, FAT32), kein Pfad Ordner eines Pfads eines anderen Pakets, Linkketten ueber Paketgrenzen hoechstens
    /// 40 Links und 200 Zeichen ohne Kreis. Innerhalb eines Pakets hat <see cref="PackageManifest2.Parse"/> dasselbe geprueft.
    /// Liefert null oder die Fehlermeldung. <paramref name="unreadable"/>: Kennungen nicht lesbarer Pakete (Format 4+); Abhaengigkeiten
    /// darauf gelten als erfuellt (Regel 4).
    /// </summary>
    private static string? CheckSet(PackageManifest2[] set, List<UnreadablePackage2>? unreadable = null)
    {
        var versions = new Dictionary<string, PackageVersion2>(StringComparer.Ordinal);
        foreach (var manifest in set) versions[manifest.Id] = manifest.Version;
        var provided = new Dictionary<string, string>(StringComparer.Ordinal);
        int count = 0;
        foreach (var manifest in set)
        {
            foreach (var dependency in manifest.Dependencies)
            {
                if (!versions.TryGetValue(dependency.Id, out var present))
                {
                    if (unreadable?.Exists(other => other.Id == dependency.Id) == true) continue;
                    return $"{manifest.Id} braucht {dependency.Id}, das nicht in der Menge ist.";
                }
                if (present.CompareTo(dependency.Minimum) < 0)
                    return $"{manifest.Id} braucht {dependency}, in der Menge ist {dependency.Id} {present}.";
            }
            foreach (string name in manifest.Provides)
                if (!provided.TryAdd(name, manifest.Id)) return $"{name} wird von {provided[name]} und {manifest.Id} bereitgestellt.";
            count += manifest.Files.Length + manifest.Links.Length;
            if (count > MaximumPaths) return "Mehr als 131072 Dateien und Links in der Menge.";
        }
        // Eigentuemer je Pfad; FAT32 unterscheidet keine Gross-/Kleinschreibung, also auch hier nicht.
        var table = new SetTable(count);
        foreach (var manifest in set)
        {
            foreach (var file in manifest.Files)
                if (table.Add(file.Path, manifest.Id, null) is int existing and >= 0) return Conflict(file.Path, table.Owner(existing), manifest.Id);
            foreach (var link in manifest.Links)
                if (table.Add(link.Path, manifest.Id, Resolve(link)) is int existing and >= 0) return Conflict(link.Path, table.Owner(existing), manifest.Id);
        }
        for (int entry = 0; entry < table.Count; entry++)
        {
            int parent = table.FindParent(table.Path(entry));
            if (table.Exhausted) return Exhausted();
            // Innerhalb eines Pakets hat der Parser das ausgeschlossen; ein Treffer gehoert also zu einem anderen Paket.
            if (parent >= 0) return $"Pfad {table.Path(parent)} von {table.Owner(parent)} ist Ordner von {table.Path(entry)} aus {table.Owner(entry)}.";
        }
        return CheckLinkChains(table);
    }

    private static string Conflict(string path, string first, string second) =>
        $"Pfad {path} liegt in {first} und {second}.";

    private static string Exhausted() =>
        "Pfade und Linkketten der Menge zu aufwendig zu pruefen (mehr als " + SetTable.MaximumProbes / (1024 * 1024) + " Mio. Tabellenzugriffe).";

    /// <summary>
    /// Folgt jedem Linkziel durch alle Links der Menge (wie CheckLinkChains im Parser, aber paketuebergreifend), in zwei festen
    /// Puffern ohne Zeichenkette je Schritt. Jeder Link darf bis zu 40 Schritte gehen; damit eine gueltige, aber feindlich gebaute
    /// Menge (viele Links auf den Anfang einer langen Kette in tiefen Ordnern) nicht Minuten braucht, begrenzt das Budget von
    /// <see cref="SetTable"/> alle Tabellenzugriffe zusammen: Fehler statt Haenger.
    /// </summary>
    private static string? CheckLinkChains(SetTable table)
    {
        var current = new char[PackageManifest2.MaximumPathLength];
        var next = new char[PackageManifest2.MaximumPathLength];
        for (int entry = 0; entry < table.Count; entry++)
        {
            string? start = table.Target(entry);
            if (start == null) continue;
            string path = table.Path(entry);
            start.CopyTo(current);
            int length = start.Length;
            for (int hops = 0; ; hops++)
            {
                if (IsSameOrNested(current.AsSpan(0, length), path)) return $"Link {path} zeigt ueber Paketgrenzen auf sich selbst oder darunter.";
                int prefix = table.FindLinkPrefix(current.AsSpan(0, length), out int via);
                if (table.Exhausted) return Exhausted();
                if (prefix < 0) break;
                if (hops == PackageManifest2.MaximumLinkHops) return $"Mehr als 40 Links in Folge ab {path}.";
                string through = table.Target(via)!;
                int total = through.Length + length - prefix;
                if (total > PackageManifest2.MaximumPathLength) return $"Linkkette ab {path} ergibt einen Pfad ueber 200 Zeichen.";
                current.AsSpan(prefix, length - prefix).CopyTo(next.AsSpan(through.Length));
                through.CopyTo(next);
                (current, next) = (next, current);
                length = total;
            }
        }
        return null;
    }

    private static bool IsSameOrNested(ReadOnlySpan<char> path, ReadOnlySpan<char> link)
    {
        int shorter = Math.Min(path.Length, link.Length);
        if (!path[..shorter].Equals(link[..shorter], StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Length == link.Length) return true;
        return path.Length < link.Length ? link[shorter] == '/' : path[shorter] == '/';
    }

    /// <summary>
    /// Pfade aller Pakete einer Menge ohne Gross-/Kleinschreibung (ASCII, wie die Paketpfade), mit Suche ueber Ausschnitte und
    /// einem Hash, der Zeichen fuer Zeichen mitlaeuft (wie PathTable im Parser): keine Zeichenkette je Ordnerebene. Jeder besuchte
    /// Tabellenplatz zaehlt gegen <see cref="MaximumProbes"/>; auch gezielte Hashkollisionen (der Hash hat kein Salt, erreichbar
    /// nur mit signierten Manifesten) koennen die Pruefung damit nicht beliebig verlangsamen.
    /// </summary>
    private sealed class SetTable
    {
        /// <summary>
        /// 131072 Pfade in sechs Ordnerebenen mit je zwei Linkschritten brauchen etwa 2,4 Mio. Zugriffe; das Budget laesst das
        /// Sechsfache zu. Der Gegenfall aus dem Review von #688 bricht damit auf dem Host nach unter einer Sekunde ab.
        /// </summary>
        internal const long MaximumProbes = 16L * 1024 * 1024;
        private const ulong Offset = 14695981039346656037, Prime = 1099511628211;
        private readonly string[] paths;
        private readonly string[] owners;
        private readonly string?[] targets;
        private readonly ulong[] hashes;
        private readonly int[] buckets;
        private long probes;

        public SetTable(int capacity)
        {
            paths = new string[capacity];
            owners = new string[capacity];
            targets = new string?[capacity];
            hashes = new ulong[capacity];
            int size = 16;
            while (size < capacity * 2) size *= 2;
            buckets = new int[size];
        }

        public int Count { get; private set; }
        public bool Exhausted => probes > MaximumProbes;
        public string Path(int entry) => paths[entry];
        public string Owner(int entry) => owners[entry];
        /// <summary>Aufgeloestes Linkziel relativ zur Wurzel; null bei Dateien.</summary>
        public string? Target(int entry) => targets[entry];

        /// <summary>Traegt den Pfad ein und liefert -1, oder den vorhandenen Eintrag gleichen Namens (ohne Gross-/Kleinschreibung).</summary>
        public int Add(string path, string owner, string? target)
        {
            ulong hash = Offset;
            foreach (char c in path) hash = Step(hash, c);
            int existing = Find(path, hash);
            if (existing >= 0) return existing;
            paths[Count] = path;
            owners[Count] = owner;
            targets[Count] = target;
            hashes[Count] = hash;
            int bucket = (int)(hash & (ulong)(buckets.Length - 1));
            while (buckets[bucket] != 0) bucket = (bucket + 1) & (buckets.Length - 1);
            buckets[bucket] = ++Count;
            return -1;
        }

        /// <summary>Ein eingetragener Pfad, der Ordner des gegebenen ist (Praefix vor einem '/'), sonst -1.</summary>
        public int FindParent(string path)
        {
            ulong hash = Offset;
            for (int index = 0; index < path.Length; index++)
            {
                if (path[index] == '/')
                {
                    int entry = Find(path.AsSpan(0, index), hash);
                    if (entry >= 0 || Exhausted) return entry;
                }
                hash = Step(hash, path[index]);
            }
            return -1;
        }

        /// <summary>Laenge des kuerzesten Praefixes (an '/' oder ganz), der ein Link ist, sonst -1; via ist dessen Eintrag.</summary>
        public int FindLinkPrefix(ReadOnlySpan<char> path, out int via)
        {
            ulong hash = Offset;
            for (int index = 0; index <= path.Length; index++)
            {
                if (index == path.Length || path[index] == '/')
                {
                    int entry = Find(path[..index], hash);
                    if (entry >= 0 && targets[entry] != null)
                    {
                        via = entry;
                        return index;
                    }
                    if (Exhausted) break;
                }
                if (index < path.Length) hash = Step(hash, path[index]);
            }
            via = -1;
            return -1;
        }

        private int Find(ReadOnlySpan<char> path, ulong hash)
        {
            int mask = buckets.Length - 1;
            for (int bucket = (int)(hash & (ulong)mask); buckets[bucket] != 0; bucket = (bucket + 1) & mask)
            {
                if (++probes > MaximumProbes) return -1;
                int entry = buckets[bucket] - 1;
                if (hashes[entry] == hash && path.Equals(paths[entry], StringComparison.OrdinalIgnoreCase)) return entry;
            }
            probes++;
            return -1;
        }

        private static ulong Step(ulong hash, char c) => unchecked((hash ^ (c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c)) * Prime);
    }

    // Ziel relativ zur Wurzel; der Parser hat Form und Ergebnis schon geprueft (fuehrende "../", danach normale Komponenten).
    private static string Resolve(PackageLink link)
    {
        string target = link.Target;
        int keep = link.Path.LastIndexOf('/');
        while (target.StartsWith("../", StringComparison.Ordinal))
        {
            target = target[3..];
            keep = link.Path.LastIndexOf('/', keep - 1);
        }
        return link.Path[..(keep + 1)] + target;
    }

    // Liest die Zeilen von active2 ohne Signaturpruefung, aber streng; fehlt die Datei (auch als Ersatzfassung), ist die Menge leer.
    // Ein zu grosses oder unlesbares active2 ist ein Fehlerergebnis, keine Ausnahme: Stufen und Aktivieren reparieren es dann.
    private ResultObject<ActiveLine[]> ReadLines()
    {
        byte[]? bytes;
        try
        {
            bytes = StorageLock.Run(() =>
            {
                string? path = EffectivePathStorageLocked(ActivePath);
                return path == null ? null : ReadSmallStorageLocked(path, MaximumActiveBytes);
            });
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return Failure<ActiveLine[]>("active2 nicht lesbar: " + exception.Message);
        }
        // P4a: Ohne Marker war der Bestand nie aktiv und ist leer. Mit Marker ist ein fehlendes active2 ein Schaden.
        if (bytes == null)
            return StorageLock.Run(() => File.Exists(InitializedPath))
                ? Failure<ActiveLine[]>("active2 fehlt, obwohl der Bestand eingerichtet ist.")
                : ResultObjectFactory.CreateSuccess<ActiveLine[]>([]);
        return Parse(bytes);
    }

    // P4a: Zeilen von previous2 (gleiches Format wie active2). Fehlt die Datei, ist das NoPreviousMessage.
    private ResultObject<ActiveLine[]> ReadPreviousLines()
    {
        byte[]? bytes;
        try
        {
            bytes = StorageLock.Run(() =>
            {
                string? path = EffectivePathStorageLocked(PreviousPath);
                return path == null ? null : ReadSmallStorageLocked(path, MaximumActiveBytes);
            });
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return Failure<ActiveLine[]>("previous2 nicht lesbar: " + exception.Message);
        }
        if (bytes == null) return Failure<ActiveLine[]>(NoPreviousMessage);
        var parsed = Parse(bytes);
        return parsed.IsOK() ? parsed : Failure<ActiveLine[]>("previous2 ist beschaedigt: " + parsed.Status.Message);
    }

    // P4a: Marker "Bestand war schon einmal aktiv". Ein Fehler hier aendert kein Ergebnis; Reconcile schreibt ihn nach.
    private void EnsureInitialized()
    {
        try
        {
            if (StorageLock.Run(() => File.Exists(InitializedPath))) return;
            Step("initialized2 schreiben");
            StorageLock.Run(() => FileService.WriteAllBytesCompleteStorageLocked(InitializedPath, Encoding.ASCII.GetBytes(InitializedText)));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { /* Reconcile schreibt den Marker beim naechsten Einbinden. */ }
    }

    // Welche Fassung RestorePendingStorageLocked(textLine: true) uebernehmen wuerde, ohne etwas zu veraendern.
    private static string? EffectivePathStorageLocked(string path)
    {
        string old = path + ".old", temporary = path + ".new";
        if (File.Exists(path)) return path;
        if (File.Exists(old)) return old;
        if (!File.Exists(temporary)) return null;
        using var stream = new FileStream(temporary, FileMode.Open, FileAccess.Read);
        if (stream.Length == 0) return null;
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() == '\n' ? temporary : null;
    }

    private static ResultObject<ActiveLine[]> Parse(byte[] bytes)
    {
        foreach (byte value in bytes)
            if (value != '\n' && value is < 0x20 or > 0x7e) return Failure<ActiveLine[]>("active2 enthaelt ungueltige Zeichen.");
        string text = Encoding.ASCII.GetString(bytes);
        if (!text.EndsWith("\nend\n", StringComparison.Ordinal)) return Failure<ActiveLine[]>("active2 ist unvollstaendig.");
        string[] rows = text[..^5].Split('\n');
        if (rows[0] != Header) return Failure<ActiveLine[]>("active2 hat ein unbekanntes Format.");
        if (rows.Length - 1 > MaximumPackages) return Failure<ActiveLine[]>("active2 nennt mehr als 4096 Pakete.");
        var lines = new ActiveLine[rows.Length - 1];
        for (int index = 1; index < rows.Length; index++)
        {
            string[] parts = rows[index].StartsWith(LinePrefix, StringComparison.Ordinal) ? rows[index][LinePrefix.Length..].Split(' ') : [];
            if (parts.Length != 4 || !PackageManifest.IsValidId(parts[0]) || !PackageVersion2.TryParse(parts[1], out var version) ||
                version.ToString() != parts[1] || parts[2] is not ("requested" or "auto") || !IsSha256(parts[3]))
                return Failure<ActiveLine[]>($"active2: Zeile {index + 1} ist ungueltig.");
            if (index > 1 && string.CompareOrdinal(lines[index - 2].Id, parts[0]) >= 0)
                return Failure<ActiveLine[]>("active2 ist nicht nach Kennung sortiert oder nennt ein Paket doppelt.");
            lines[index - 1] = new ActiveLine(parts[0], version, parts[2] == "requested", parts[3]);
        }
        return ResultObjectFactory.CreateSuccess(lines);
    }

    private static byte[] Format(ActiveLine[] lines)
    {
        var text = new StringBuilder(Header).Append('\n');
        foreach (var line in lines)
            text.Append(LinePrefix).Append(line.Id).Append(' ').Append(line.Version.ToString()).Append(' ')
                .Append(line.Requested ? "requested" : "auto").Append(' ').Append(line.Sha256).Append('\n');
        return Encoding.ASCII.GetBytes(text.Append("end\n").ToString());
    }

    private ResultErr RequireKernel(PackageManifest2 manifest) =>
        manifest.MinimumKernel is { } required && required.CompareTo(kernel) > 0
            ? ResultErr.CreateFailure(ResultCode.Failure,
                $"{manifest.Id} {manifest.Version} braucht ZehOS {required} oder neuer; laufender Kernel ist {kernel}. Zuerst ZehOS aktualisieren.")
            : ResultErr.CreateSuccess();

    private ResultErr Begin()
    {
        lock (gate)
        {
            if (busy) return ResultErr.CreateFailure(ResultCode.Failure, "Paketbestand v2 wird gerade geaendert.");
            busy = true;
            return ResultErr.CreateSuccess();
        }
    }

    private void End()
    {
        lock (gate) busy = false;
    }

    private IDisposable? BeginWrite() => tryBeginWrite == null ? null :
        tryBeginWrite() ?? throw new IOException(MigrationWriteGate.BusyMessage);

    private void Step(string what) => FileStep?.Invoke(what);

    // Umbenennen fuer ReplaceFileStorageLocked, damit Abbruchtests jeden Zwischenstand von active2 erreichen.
    private void MoveStorageLocked(string from, string to)
    {
        Step("verschieben " + Path.GetFileName(from) + " -> " + Path.GetFileName(to));
        File.Move(from, to);
    }

    // Cosmos-FAT bietet kein geprueftes rekursives Directory.Delete; Dateien und Ordner einzeln, jeder Schritt einzeln gesperrt.
    // FAT32 kennt keine symbolischen Links. Auf einem Host folgt diese Schleife einem Ordner-Link und loescht dessen Inhalt; ein
    // Hostwerkzeug, das diesen Code auf fremde Baeume anwendet, muss das selbst ausschliessen.
    private void DeleteTree(string directory)
    {
        foreach (string file in StorageLock.Run(() => Directory.GetFiles(directory)))
        {
            Step("loeschen " + file);
            StorageLock.Run(() => File.Delete(file));
        }
        foreach (string child in StorageLock.Run(() => Directory.GetDirectories(directory))) DeleteTree(child);
        Step("Ordner entfernen " + directory);
        StorageLock.Run(() => Directory.Delete(directory));
    }

    private void TryDeleteTree(string directory)
    {
        try { if (StorageLock.Run(() => Directory.Exists(directory))) DeleteTree(directory); }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { /* Reconcile entfernt den Rest beim naechsten Einbinden. */ }
    }

    private string VersionDirectory(string id, PackageVersion2 version) => Path.Combine(Packages, id, version.ToString());

    private static string Key(string id, PackageVersion2 version) => id + "/" + version;

    private static bool IsSha256(string? text)
    {
        if (text == null || text.Length != 64) return false;
        foreach (char c in text) if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    private static byte[] ReadSmall(string path, int maximumBytes) => StorageLock.Run(() => ReadSmallStorageLocked(path, maximumBytes));

    private static byte[] ReadSmallStorageLocked(string path, int maximumBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        if (stream.Length > maximumBytes) throw new IOException(Path.GetFileName(path) + " ist zu gross.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static string Finish(Sha256Digest digest)
    {
        byte[] hash = new byte[digest.GetDigestSize()];
        digest.DoFinal(hash, 0);
        return Convert.ToHexStringLower(hash);
    }

    private static ResultErr NoTrust() => ResultErr.CreateFailure(ResultCode.Failure, "Dieser Build enthaelt keinen Paketschluessel; Pakete sind deaktiviert.");
    private static ResultErr Damaged(string detail) => ResultErr.CreateFailure(ResultCode.Failure, "Paketbestand v2 ist beschaedigt und gesperrt: " + detail);
    private static ResultObject<T> Failure<T>(string message) => ResultObjectFactory.CreateFailure<T>(ResultCode.Failure, message);

    private sealed class HashingStream(Stream target, Sha256Digest digest, Action<int> beforeWrite) : Stream
    {
        public long Written { get; private set; }
        // Das Ziel ist eine Paketdatei; jeder Block wird einzeln gesperrt, die Quelle liest ungesperrt (auch aus dem Netz).
        public override void Write(byte[] buffer, int offset, int count)
        {
            digest.BlockUpdate(buffer, offset, count);
            StorageLock.Run(() => target.Write(buffer, offset, count));
            Written += count;
            beforeWrite(count);
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => StorageLock.Run(() => target.Flush());
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
