using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Migration;

namespace ProjektZeh.Packages;

/// <summary>Ergebnis eines Paketauftrags v2: neu gestufte und aktivierte Versionen sowie entfernte Pakete, je ordinal oder in Planreihenfolge.</summary>
internal sealed record PackageChange2(CatalogEntry2[] Staged, string[] Removed, bool Changed);

/// <summary>
/// Paketdienst des Formats 2 (Plan N3-A): verbindet den signierten <c>catalog2</c> ueber <see cref="IPackageSource"/> und
/// <see cref="PackageTrust"/> mit <see cref="PackageResolver"/> und <see cref="PackageStore2"/>. Jeder aendernde Auftrag berechnet
/// zuerst die vollstaendige Zielmenge, prueft den Platz, stuft alle neuen Versionen und wechselt dann genau einmal mit
/// <see cref="PackageStore2.Activate"/>. Scheitert oder endet ein Auftrag vorher, gilt der bisherige Bestand unveraendert; gestufte
/// Reste entfernt <see cref="Reconcile"/> beim naechsten Einbinden. Die Shell erreicht den Dienst ueber die gemeinsamen
/// <c>pkg</c>-Befehle (PKG-B, seit N5-K Stufe 2 nur noch dieses Format); der Bestand v1 bleibt davon unberuehrt.
/// </summary>
/// <remarks>
/// Nutzungszaehlung (N3-B3): Jeder lebende Indexstand (der veroeffentlichte und jeder noch von Prozessen gebundene) haelt in
/// <see cref="PackageStore2"/> einen Nutzer je enthaltener Paketversion. Nach jedem Wechsel raeumt der Auftrag Versionen ohne Nutzer
/// sofort ab; was ein laufendes Programm noch braucht, bleibt bis zur Freigabe seines Stands liegen und faellt beim naechsten
/// <see cref="CollectUnused"/> (naechster Paketstart, naechster Wechsel oder Einbinden) weg. Die Platzpruefung ist eine Vorabschaetzung (Inhalt plus
/// Verwaltungsaufschlag je Paket); den tatsaechlich vollen Datentraeger erkennt <see cref="PackageStore2.Stage"/> an der
/// gespeicherten Laenge.
/// <para>Paketindex (N3-B1): Nach jedem erfolgreichen <see cref="PackageStore2.Activate"/> und nach <see cref="RefreshIndex"/>
/// (Einbinden, Neustart) gilt ein neuer, unveraenderlicher <see cref="PackageIndex2"/> aus dem dann gueltigen active2. Wer
/// <see cref="CurrentIndex"/> einmal geholt hat, behaelt diesen Verweis; dessen Dateien haelt aber nur <see cref="Bind"/> bis zur
/// Freigabe (N3-B2/B3), ein blosser Verweis kann nach dem naechsten Wechsel auf entfernte Dateien zeigen. Der Wechsel ist ein einzelner Verweis unter <c>gate</c>, ohne Plattenzugriff in der Sperre.</para>
/// </remarks>
internal sealed class PackageService2(string root, PackageStore2 store, PackageTrust? trust, Func<ResultObject<long>>? freeBytes = null,
    Func<IDisposable?>? tryBeginWrite = null)
{
    /// <summary>Aufschlag je gestufter Version fuer Manifest, Signatur und Verzeichniseintraege (FAT-Cluster), grob und grosszuegig.</summary>
    internal const long OverheadBytesPerPackage = 256 * 1024;
    private const string CatalogName = "catalog2";
    private readonly object gate = new();
    private bool busy;
    // Unter gate: aktueller Index oder der Grund, warum keiner gilt. indexGeneration zaehlt jeden Bauversuch (Interlocked).
    private PackageIndex2? index;
    private string? indexError;
    private bool indexBuilt;
    private long indexGeneration;
    private long publishedGeneration;
    // Unter gate (N3-B2): gebundene Nutzer je Indexstand. Ein Eintrag verschwindet mit seinem letzten Nutzer; B3 leitet daraus ab,
    // welche Paketversionen noch gebraucht werden.
    private readonly Dictionary<long, int> boundUsers = [];
    // Unter gate (N3-B3): Nutzungsschluessel je lebendem Indexstand, wie in store gezaehlt. Ein Stand lebt, solange er
    // veroeffentlicht ist oder boundUsers ihn fuehrt. collectPending: eine Version hat ihren letzten Nutzer verloren.
    private readonly Dictionary<long, string[]> liveKeys = [];
    private bool collectPending;

    private const int FloorMaximumBytes = 512;

    private string CatalogPath => Path.Combine(root, "v2", "catalog2.signed");

    /// <summary>Generationsboden: hoechste je angenommene Katalog-Generation, getrennt vom Katalog abgelegt (Rueckstufungsschutz).</summary>
    private string FloorPath => Path.Combine(root, "v2", "catalog2.floor");

    /// <summary>Testnaht: wird vor jedem Paketschritt aufgerufen (Abbruch zwischen Stufen und vor Activate).</summary>
    internal Action<string>? ServiceStep { get; init; }

    /// <summary>
    /// Index der aktiven Menge fuer neue Starts. Wurde noch keiner gebaut, entsteht er jetzt aus active2. Ist active2 beschaedigt,
    /// gilt kein Index (Fehler statt eines leeren Bestands), bis ein erfolgreicher Wechsel oder <see cref="RefreshIndex"/> folgt.
    /// </summary>
    public ResultObject<PackageIndex2> CurrentIndex()
    {
        lock (gate)
        {
            if (indexBuilt)
                return index != null ? ResultObjectFactory.CreateSuccess(index) : ResultObjectFactory.CreateFailure<PackageIndex2>(ResultCode.Failure, indexError!);
        }
        var refreshed = RefreshIndex();
        if (!refreshed.IsOK()) return ResultObjectFactory.CreateFailure<PackageIndex2>(refreshed);
        lock (gate) return index != null ? ResultObjectFactory.CreateSuccess(index) : ResultObjectFactory.CreateFailure<PackageIndex2>(ResultCode.Failure, indexError!);
    }

    /// <summary>
    /// Bindet den aktuellen Index an einen Prozessstart (N3-B2). Der Lauf behaelt diesen Stand samt Kindprozessen, bis er die
    /// Bindung freigibt, auch wenn ein spaeteres Activate neue Starts auf einen neuen Stand schaltet.
    /// </summary>
    /// <remarks>
    /// Sperre fuer Start und Aktivierung ist <c>gate</c>: Holen des Verweises und Zaehlen liegen im selben Abschnitt wie der Wechsel
    /// in <see cref="Publish"/>, ein Start sieht also genau einen ganzen Stand. <c>gate</c> ist ein Blatt: darin keine Plattenzugriffe
    /// und kein <c>StorageLock</c> (Reihenfolge <c>StorageLock</c> vor <c>gate</c> vor der Zaehlsperre von <see cref="PackageStore2"/>).
    /// Ein Start zwischen Activate und Neubau bindet noch den alten Stand; der veroeffentlichte Stand haelt seine Versionen, deren
    /// Dateien bleiben also liegen, bis auch dieser Lauf freigibt.
    /// </remarks>
    public ResultObject<PackageIndexLease> Bind()
    {
        var current = CurrentIndex();
        if (!current.IsOK()) return ResultObjectFactory.CreateFailure<PackageIndexLease>(current.Status);
        lock (gate)
        {
            // Hat ein Wechsel inzwischen einen neueren Stand veroeffentlicht, bekommt der Start diesen (oder seinen Fehler).
            if (index == null) return ResultObjectFactory.CreateFailure<PackageIndexLease>(ResultCode.Failure, indexError ?? "Kein Paketindex v2.");
            boundUsers[index.Generation] = boundUsers.GetValueOrDefault(index.Generation) + 1;
            return ResultObjectFactory.CreateSuccess(new PackageIndexLease(this, index));
        }
    }

    /// <summary>Gebundene Nutzer je Indexstand (Generation, Anzahl), aufsteigend nach Generation; leer ohne laufende Paketprozesse.</summary>
    public (long Generation, int Users)[] BoundUsers()
    {
        lock (gate)
        {
            var result = new (long, int)[boundUsers.Count];
            int at = 0;
            foreach (var (generation, users) in boundUsers) result[at++] = (generation, users);
            Array.Sort(result, (a, b) => a.Item1.CompareTo(b.Item1));
            return result;
        }
    }

    // Aus dem Ende eines Laufs (Programmthread oder Shell), auch auf Fehlerwegen: keine Plattenzugriffe, keine Allokation. Das
    // Entfernen freigewordener Versionen folgt bei CollectUnused.
    internal void Unbind(PackageIndex2 bound)
    {
        lock (gate)
        {
            if (!boundUsers.TryGetValue(bound.Generation, out int users)) return;
            if (users > 1)
            {
                boundUsers[bound.Generation] = users - 1;
                return;
            }
            boundUsers.Remove(bound.Generation);
            if (index?.Generation != bound.Generation) ReleaseGenerationLocked(bound.Generation);
        }
    }

    // Unter gate: Ein Stand lebt nicht mehr; seine Versionen verlieren je einen Nutzer.
    private void ReleaseGenerationLocked(long generation)
    {
        if (liveKeys.Remove(generation, out string[]? keys) && store.Release(keys)) collectPending = true;
    }

    /// <summary>Ob eine Freigabe Versionen ohne Nutzer hinterlassen hat, die <see cref="CollectUnused"/> entfernen wuerde.</summary>
    public bool CollectPending
    {
        get { lock (gate) return collectPending; }
    }

    /// <summary>
    /// Laufzeitbereinigung (N3-B3): Hat seit der letzten Bereinigung eine Version ihren letzten Nutzer verloren, entfernt das volle
    /// <see cref="PackageStore2.Reconcile"/> alle nicht aktiven Versionen ohne Nutzer. Laeuft gerade ein Auftrag, bleibt die
    /// Bereinigung vorgemerkt (der Auftrag raeumt nach seinem Wechsel selbst auf). Aus dem Thread des Laufs oder der Shell (bei <c>run --pkg</c> ohne Shell) rufen, nie aus dem Ende eines
    /// Programmthreads: Reconcile greift auf die Platte zu.
    /// </summary>
    public ResultErr CollectUnused()
    {
        lock (gate) if (!collectPending) return ResultErr.CreateSuccess();
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try { return CollectBegun(); }
        finally { End(); }
    }

    /// <summary>
    /// Beim Einbinden (Boot, disk mount): halbe Wechsel abschliessen, Reste und nicht aktive Versionen ohne Nutzer entfernen, dann
    /// den Index aus dem gueltigen active2 neu bilden. Unter dem Auftragsausschluss, damit kein Reconcile zwischen einem Activate
    /// und der Veroeffentlichung des neuen Stands laeuft (Bedingung in <see cref="PackageStore2.Reconcile"/>).
    /// </summary>
    public ResultErr Reconcile()
    {
        var begun = Begin();
        if (!begun.IsOK()) return begun;
        try
        {
            lock (gate) collectPending = false;
            var reconciled = store.Reconcile();
            if (!reconciled.IsOK()) lock (gate) collectPending = true;
            var indexed = RefreshIndex();
            return !reconciled.IsOK() ? reconciled : indexed;
        }
        finally { End(); }
    }

    // Unter busy. Vormerkung vor dem Lesen loeschen: Eine Freigabe waehrend Reconcile merkt erneut vor, statt verloren zu gehen.
    private ResultErr CollectBegun()
    {
        Step("aufraeumen");
        lock (gate) collectPending = false;
        var reconciled = store.Reconcile();
        if (!reconciled.IsOK()) lock (gate) collectPending = true;
        return reconciled;
    }

    /// <summary>
    /// Baut den Index aus dem gueltigen active2 neu (Einbinden, Neustart, nach Reconcile). Liest die Manifeste ausserhalb von
    /// <c>gate</c>; nur der Wechsel des Verweises liegt darin. Laufen zwei Aufrufe gleichzeitig, gewinnt der spaeter gebaute Stand.
    /// </summary>
    public ResultErr RefreshIndex()
    {
        // Nummer vor dem Lesen: Ein Aufruf, der spaeter begann, hat den neueren Plattenstand gesehen.
        long generation = Interlocked.Increment(ref indexGeneration);
        if (trust == null) return Publish(generation, null, NoTrust().Message);
        var active = store.ReadActive();
        if (!active.IsOK()) return Publish(generation, null, "Kein Paketindex v2: " + active.Status.Message);
        var built = PackageIndex2.Build(active.Value!, generation);
        return built.IsOK() ? Publish(generation, built.Value, null) : Publish(generation, null, "Kein Paketindex v2: " + built.Status.Message);
    }

    private ResultErr Publish(long generation, PackageIndex2? value, string? error)
    {
        string[]? keys = value == null ? null : PackageStore2.UsageKeys(value.Packages);
        lock (gate)
        {
            // Ein frueher begonnener Bau ueberschreibt keinen spaeteren (zwei RefreshIndex gleichzeitig, etwa Einbinden und Auftragsende).
            if (generation > publishedGeneration)
            {
                // Erst den neuen Stand zaehlen, dann den alten freigeben: Eine Version beider Staende faellt nie kurz auf null.
                if (value != null)
                {
                    store.Acquire(keys!);
                    liveKeys[value.Generation] = keys!;
                }
                var old = index;
                publishedGeneration = generation;
                index = value;
                indexError = error;
                indexBuilt = true;
                if (old != null && !boundUsers.ContainsKey(old.Generation)) ReleaseGenerationLocked(old.Generation);
            }
        }
        return error == null ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.Failure, error);
    }

    /// <summary>
    /// Liest den gespeicherten catalog2; Signatur vor dem Parsen. Kein Katalog ist Erfolg mit null; ein beschaedigter ist ein Fehler.
    /// </summary>
    public ResultObject<PackageCatalog2?> ReadCatalog()
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<PackageCatalog2?>(NoTrust());
        try
        {
            var stored = ReadStored();
            if (stored == null) return ResultObjectFactory.CreateSuccess<PackageCatalog2?>(null);
            var parsed = PackageCatalog2.Parse(stored.Value.Catalog);
            if (!parsed.IsOK()) return DamagedCatalog();
            // Liegt der Katalog unter dem Boden (Abbruch zwischen Boden und Katalog, alte Fassung zurueckgelegt), gilt er nicht.
            long floor = HighestValidFloor();
            if (parsed.Value!.Generation < floor)
                return ResultObjectFactory.CreateFailure<PackageCatalog2?>(ResultCode.Failure,
                    $"Gespeicherter Katalog v2 ist aelter als der Generationsboden ({parsed.Value.Generation} < {floor}); pkg update ausfuehren.");
            return ResultObjectFactory.CreateSuccess<PackageCatalog2?>(parsed.Value);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<PackageCatalog2?>(ResultCode.Failure, "Gespeicherter Katalog v2 nicht lesbar: " + exception.Message);
        }
        catch (InvalidDataException) { return DamagedCatalog(); }
    }

    /// <summary>
    /// <c>pkg update</c>: laedt <c>catalog2</c> und <c>catalog2.sig</c>, prueft die Signatur vor dem Parsen und nimmt den Katalog nur an,
    /// wenn seine Generation groesser als die gespeicherte ist. Dieselbe Generation gilt nur mit denselben Bytes (dann nichts zu tun):
    /// Ein Herausgeber berichtigt einen Stand mit hoeherer Generation (Plan N3-G), zwei verschiedene Kataloge einer Generation sind
    /// ein Fehler. Der Bestand aendert sich dabei nicht.
    /// </summary>
    public ResultObject<PackageCatalog2> Update(IPackageSource source, CancellationToken cancellation)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<PackageCatalog2>(NoTrust());
        if (source == null) return ResultObjectFactory.CreateFailure<PackageCatalog2>(ResultCode.MissingArgument, "Keine Paketquelle.");
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<PackageCatalog2>(begun);
        try
        {
            var catalog = source.Read(CatalogName, PackageCatalog2.MaximumBytes, cancellation);
            if (!catalog.IsOK()) return ResultObjectFactory.CreateFailure<PackageCatalog2>(catalog.Status);
            var signature = source.Read(CatalogName + ".sig", PackageTrust.SignatureBytes, cancellation);
            // NotFound heisst fuer pkg update "keine nativen Pakete auf der Quelle"; das gilt nur fuer den Katalog selbst.
            if (!signature.IsOK())
                return ResultObjectFactory.CreateFailure<PackageCatalog2>(signature.Status.Code == ResultCode.NotFound ? ResultCode.Failure : signature.Status.Code,
                    signature.Status.Message);
            // Bricht der Server zwischen den beiden Abrufen um, passt das Paar nicht: abweisen, ein neuer Abruf laedt beide neu.
            if (!trust.Verify(catalog.Value!, signature.Value!))
                return ResultObjectFactory.CreateFailure<PackageCatalog2>(ResultCode.InvalidArgument, "Katalogsignatur v2 ungueltig; pkg update wiederholen.");
            var parsed = PackageCatalog2.Parse(catalog.Value!);
            if (!parsed.IsOK()) return parsed;
            cancellation.ThrowIfCancellationRequested();
            var accepted = Accept(parsed.Value!, catalog.Value!, signature.Value!);
            return accepted.IsOK() ? parsed : ResultObjectFactory.CreateFailure<PackageCatalog2>(accepted);
        }
        catch (OperationCanceledException) { return ResultObjectFactory.CreateFailure<PackageCatalog2>(ResultCode.Failure, "Katalog laden abgebrochen."); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<PackageCatalog2>(ResultCode.Failure, "Katalog v2 nicht gespeichert: " + exception.Message);
        }
        finally { End(); }
    }

    // Rueckstufungsschutz: Der hoechste angenommene Stand steht zusaetzlich als Generationsboden in einer eigenen Datei. Ist der
    // gespeicherte Katalog beschaedigt, gilt der Boden weiter; nur wenn keine der beiden Angaben lesbar ist, obwohl eine vorliegt,
    // wird abgelehnt (fail closed): Sonst nimmt ein beschaedigter Katalog jede aeltere, gueltig signierte Fassung an, und
    // Neuinstallationen fielen auf alte Versionen zurueck. Reihenfolge beim Schreiben: erst der Boden, dann der Katalog.
    private ResultErr Accept(PackageCatalog2 parsed, byte[] catalog, byte[] signature)
    {
        string hash = PackageTrust.Sha256Hex(catalog);
        var floor = KnownGeneration(out byte[]? storedCatalog);
        // Die Meldung nennt die Dateien: Ohne Boden und Katalog kann nur der Mensch entscheiden, den Schutz zurueckzusetzen.
        if (floor.Damaged && floor.Hashes.Count == 0)
            return ResultErr.CreateFailure(ResultCode.Failure,
                "Katalog v2 und Generationsboden sind beschaedigt; Rueckstufungsschutz unbekannt, pkg update abgelehnt. Zum Zuruecksetzen "
                + "v2/catalog2.signed und v2/catalog2.floor samt .old, .new und .wip im Paketordner loeschen, dann pkg update.");
        if (floor.Hashes.Count > 0)
        {
            if (parsed.Generation < floor.Generation)
                return ResultErr.CreateFailure(ResultCode.Failure, $"Katalog v2 ist aelter als der bekannte Stand (Generation {parsed.Generation} < {floor.Generation}).");
            if (parsed.Generation == floor.Generation)
            {
                if (!floor.Hashes.Contains(hash))
                    return ResultErr.CreateFailure(ResultCode.Failure, $"Katalog v2 nennt die bekannte Generation {floor.Generation} mit anderem Inhalt; abgelehnt.");
                // Derselbe Stand: nichts zu tun, wenn Katalog und Boden schon vorliegen; sonst beide wiederherstellen.
                if (storedCatalog != null && storedCatalog.AsSpan().SequenceEqual(catalog) && floor.FloorValid) return ResultErr.CreateSuccess();
            }
        }
        byte[] combined = new byte[signature.Length + catalog.Length];
        signature.CopyTo(combined, 0);
        catalog.CopyTo(combined, signature.Length);
        byte[] floorBytes = FloorBytes(parsed.Generation, hash);
        using var writer = BeginWrite();
        Step("Boden speichern");
        StorageLock.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
            PackageStore.ReplaceFileStorageLocked(FloorPath, floorBytes, textLine: true);
        });
        Step("Katalog speichern");
        StorageLock.Run(() => PackageStore.ReplaceFileStorageLocked(CatalogPath, combined));
        return ResultErr.CreateSuccess();
    }

    /// <summary>Bekannter Stand: hoechste Generation aus Boden und gespeichertem Katalog, die dort angenommenen Inhalte (SHA-256) und ob etwas Vorhandenes unlesbar war.</summary>
    private readonly record struct Floor(long Generation, HashSet<string> Hashes, bool Damaged, bool FloorValid);

    private Floor KnownGeneration(out byte[]? storedCatalog)
    {
        storedCatalog = null;
        long generation = 0;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        bool damaged = false;
        void Offer(long candidate, string hash)
        {
            if (candidate > generation || hashes.Count == 0) { generation = candidate; hashes.Clear(); }
            if (candidate == generation) hashes.Add(hash);
        }
        var floors = StorageLock.Run(() => ReadFloorsStorageLocked());
        bool floorValid = false;
        // Beschaedigt zaehlt nur die Fassung, die RestorePendingStorageLocked behielte; ein unlesbarer Rest daneben (etwa eine
        // Altlast-.new ohne Zeilenende) wird beim naechsten Ersetzen verworfen und darf pkg update nicht dauerhaft sperren.
        foreach (var (bytes, effective) in floors)
            if (TryParseFloor(bytes, out long value, out string hash)) { Offer(value, hash); floorValid = true; }
            else if (effective) damaged = true;
        try
        {
            var stored = ReadStored();
            if (stored != null)
            {
                var old = PackageCatalog2.Parse(stored.Value.Catalog);
                if (old.IsOK())
                {
                    storedCatalog = stored.Value.Catalog;
                    Offer(old.Value!.Generation, PackageTrust.Sha256Hex(storedCatalog));
                }
                else damaged = true;
            }
        }
        catch (InvalidDataException) { damaged = true; }
        return new Floor(generation, hashes, damaged, floorValid);
    }

    private long HighestValidFloor()
    {
        long highest = 0;
        foreach (var (bytes, _) in StorageLock.Run(() => ReadFloorsStorageLocked()))
            if (TryParseFloor(bytes, out long value, out _) && value > highest) highest = value;
        return highest;
    }

    // Boden: Textdatei mit Generation, SHA-256 des Katalogs und einer Pruefsumme ueber beide Zeilen (erkennt gekuerzte oder
    // verfaelschte Bytes; gegen gezieltes Faelschen mit Plattenzugriff schuetzt sie nicht, das kann ohne Schluessel nichts).
    private static byte[] FloorBytes(long generation, string hash)
    {
        string body = $"zehos-catalog-floor 1\ngeneration={generation.ToString(System.Globalization.CultureInfo.InvariantCulture)}\nsha256={hash}\n";
        return System.Text.Encoding.ASCII.GetBytes(body + "check=" + PackageTrust.Sha256Hex(System.Text.Encoding.ASCII.GetBytes(body)) + "\n");
    }

    internal static bool TryParseFloor(byte[] bytes, out long generation, out string hash)
    {
        generation = 0;
        hash = "";
        if (bytes.Length > FloorMaximumBytes) return false;
        // Nicht-ASCII wird hier zu '?', der Vergleich mit der neu erzeugten Fassung am Ende weist das ab.
        string[] lines = System.Text.Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines.Length != 5 || lines[0] != "zehos-catalog-floor 1" || lines[4] != "") return false;
        if (!lines[1].StartsWith("generation=", StringComparison.Ordinal) || !lines[2].StartsWith("sha256=", StringComparison.Ordinal)
            || !lines[3].StartsWith("check=", StringComparison.Ordinal)) return false;
        if (!long.TryParse(lines[1].AsSpan("generation=".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out generation)) return false;
        hash = lines[2]["sha256=".Length..];
        if (hash.Length != 64) return false;
        var expected = FloorBytes(generation, hash);
        return expected.AsSpan().SequenceEqual(bytes);
    }

    // Alle vorhandenen Fassungen (Ziel, .old, .new) werden gelesen, ohne zu schreiben; die hoechste gueltige gilt. Eine .new ist
    // vollstaendig geschrieben (erst nach .wip umbenannt), kann also hoechstens einen spaeter nicht gespeicherten Katalog nennen:
    // Dann geht nur genau dieser Katalog wieder durch, das ist sicher.
    // Effective markiert die Fassung, die RestorePendingStorageLocked (textLine) behielte: das Ziel, sonst .old, sonst eine .new
    // mit Zeilenende. Alle anderen sind Reste, die das naechste Ersetzen verwirft.
    private List<(byte[] Bytes, bool Effective)> ReadFloorsStorageLocked()
    {
        var found = new List<(byte[] Bytes, bool Effective)>(3);
        bool kept = false;
        foreach (string path in new[] { FloorPath, FloorPath + ".old", FloorPath + ".new" })
        {
            if (!File.Exists(path)) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
            byte[] bytes = new byte[Math.Min(stream.Length, FloorMaximumBytes + 1)];
            stream.ReadExactly(bytes);
            // Ohne Zeilenende verwirft Restore eine .new; sie ist dann nie die behaltene Fassung.
            bool effective = !kept && (path != FloorPath + ".new" || (bytes.Length > 0 && bytes[^1] == (byte)'\n'));
            kept |= effective;
            found.Add((bytes, effective));
        }
        return found;
    }

    /// <summary>
    /// <c>pkg install</c>: stuft die angeforderten Pakete samt fehlender oder zu alter Abhaengigkeiten aus dem gespeicherten Katalog
    /// und aktiviert die ganze Zielmenge auf einmal. Schon vorhandene, nur automatisch installierte Pakete werden zu angeforderten.
    /// </summary>
    public ResultObject<PackageChange2> Install(IPackageSource source, IReadOnlyList<string> ids, CancellationToken cancellation,
        Action<PackageProgress>? progress = null)
    {
        if (ids == null || ids.Count == 0) return Fail(ResultCode.MissingArgument, "Kein Paket angegeben.");
        return Run(source, progress, (catalog, installed) => PackageResolver.Install(catalog, installed, ids), ids, cancellation);
    }

    /// <summary><c>pkg upgrade</c>: erneuert alle Pakete mit neuerer Katalogversion samt Abhaengigkeiten in einem Wechsel; nie auf kleinere Versionen.</summary>
    public ResultObject<PackageChange2> Upgrade(IPackageSource source, CancellationToken cancellation, Action<PackageProgress>? progress = null) =>
        Run(source, progress, PackageResolver.Upgrade, [], cancellation);

    /// <summary>
    /// <c>pkg upgrade &lt;id&gt;</c> (PKG-B): erneuert genau dieses Paket samt noetiger Abhaengigkeiten in einem Wechsel, wenn der Katalog
    /// eine neuere Version hat; nie auf kleinere Versionen. Anders als <see cref="Install"/> stuft es die id nicht zu angefordert hoch
    /// (eine automatische Bibliothek bliebe sonst bei <c>remove --unused</c> liegen), und eine nicht installierte id ist ein Fehler. Ob sie
    /// installiert ist, entscheidet der Bestand im Plan-Zeitpunkt unter dem Auftragsausschluss.
    /// </summary>
    public ResultObject<PackageChange2> UpgradeOne(IPackageSource source, string id, CancellationToken cancellation, Action<PackageProgress>? progress = null)
    {
        if (id == null) return Fail(ResultCode.MissingArgument, "Kein Paket angegeben.");
        return Run(source, progress, (catalog, installed) =>
        {
            bool present = false;
            foreach (var package in installed) present |= package.Id == id;
            if (!present) return ResultObjectFactory.CreateFailure<CatalogEntry2[]>(ResultCode.NotFound, $"Paket {id} ist nicht installiert.");
            // Ohne Katalogeintrag oder ohne neuere Version: nichts zu tun (Install wuerde die fehlende id als Fehler melden).
            var entry = catalog.Find(id);
            return entry == null ? ResultObjectFactory.CreateSuccess(Array.Empty<CatalogEntry2>()) : PackageResolver.Install(catalog, installed, [id]);
        }, [], cancellation);
    }

    /// <summary>Ob die id in der aktiven Menge v2 liegt (Lesen ohne Auftragsausschluss; fuer die Auswahl in der Shell).</summary>
    public ResultObject<bool> IsInstalled(string id)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<bool>(NoTrust());
        var active = store.ReadActiveAll();
        if (!active.IsOK()) return ResultObjectFactory.CreateFailure<bool>(active.Status);
        return ResultObjectFactory.CreateSuccess(Array.FindIndex(active.Value!.Readable, package => package.Manifest.Id == id) >= 0
            || Array.FindIndex(active.Value.Unreadable, package => package.Id == id) >= 0);
    }

    /// <summary>P0c-B: aktive Pakete mit neuerem Manifestformat (nicht lesbar, bleiben unveraendert im Bestand); fuer <c>pkg list</c>.</summary>
    public ResultObject<UnreadablePackage2[]> ReadUnreadable()
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<UnreadablePackage2[]>(NoTrust());
        var all = store.ReadActiveAll();
        return all.IsOK() ? ResultObjectFactory.CreateSuccess(all.Value!.Unreadable) : ResultObjectFactory.CreateFailure<UnreadablePackage2[]>(all.Status);
    }

    /// <summary>
    /// <c>pkg remove</c>: entfernt ein Paket aus der aktiven Menge, wenn kein anderes aktives Paket davon abhaengt. Ein nicht lesbares
    /// Paket (neueres Format) entfernt nur dieser Befehl (P0c-B).
    /// </summary>
    public ResultObject<PackageChange2> Remove(string id, CancellationToken cancellation) =>
        Shrink((installed, unreadable) =>
        {
            if (unreadable.Contains(id)) return ResultObjectFactory.CreateSuccess(new[] { id });
            var allowed = PackageResolver.CheckRemove(installed, id);
            return allowed.IsOK() ? ResultObjectFactory.CreateSuccess(new[] { id }) : ResultObjectFactory.CreateFailure<string[]>(allowed);
        }, cancellation);

    /// <summary><c>pkg remove --unused</c>: entfernt alle automatisch installierten Pakete, die kein angefordertes Paket mehr braucht, in einem Wechsel.</summary>
    public ResultObject<PackageChange2> RemoveUnused(CancellationToken cancellation) =>
        Shrink((installed, _) => ResultObjectFactory.CreateSuccess(PackageResolver.Unused(installed)), cancellation);

    private ResultObject<PackageChange2> Run(IPackageSource source, Action<PackageProgress>? progress,
        Func<PackageCatalog2, IReadOnlyList<InstalledPackage2>, ResultObject<CatalogEntry2[]>> plan, IReadOnlyList<string> requested, CancellationToken cancellation)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<PackageChange2>(NoTrust());
        if (source == null) return Fail(ResultCode.MissingArgument, "Keine Paketquelle.");
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(begun);
        try { return RunBegun(source, progress, plan, requested, cancellation); }
        catch (OperationCanceledException) { return Fail(ResultCode.Failure, "Paketauftrag abgebrochen; der bisherige Bestand gilt."); }
        finally { End(); }
    }

    private ResultObject<PackageChange2> RunBegun(IPackageSource source, Action<PackageProgress>? progress,
        Func<PackageCatalog2, IReadOnlyList<InstalledPackage2>, ResultObject<CatalogEntry2[]>> plan, IReadOnlyList<string> requested, CancellationToken cancellation)
    {
        var catalog = ReadCatalog();
        if (!catalog.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(catalog.Status);
        if (catalog.Value == null) return Fail(ResultCode.Failure, "Noch kein Katalog v2 geladen; zuerst pkg update.");
        var active = store.ReadActive();
        if (!active.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(active.Status);
        var installed = Installed(active.Value!);
        var planned = plan(catalog.Value, installed);
        if (!planned.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(planned.Status);
        var entries = planned.Value!;

        // Zielmenge: bisherige Menge, ersetzt oder ergaenzt um den Plan. Angefordert bleibt, was es war; dazu die genannten Kennungen.
        var target = new Dictionary<string, (PackageVersion2 Version, bool Requested)>(StringComparer.Ordinal);
        foreach (var package in installed) target[package.Id] = (package.Version, package.Requested);
        foreach (var entry in entries)
            target[entry.Id] = (entry.Version, target.TryGetValue(entry.Id, out var old) && old.Requested);
        bool flagged = false;
        foreach (string id in requested)
            if (target.TryGetValue(id, out var value) && !value.Requested)
            {
                target[id] = (value.Version, true);
                flagged = true;
            }
        if (entries.Length == 0 && !flagged) return ResultObjectFactory.CreateSuccess(new PackageChange2([], [], false));

        var space = CheckSpace(entries);
        if (!space.IsOK())
        {
            // P2d: Der fruehere Stand (pkg rollback) belegt Platz. Reicht es sonst nicht, wird er verworfen und neu gerechnet.
            var dropped = store.DropPrevious();
            if (!dropped.IsOK() || !dropped.Value) return ResultObjectFactory.CreateFailure<PackageChange2>(space);
            Step("frueheren Stand verwerfen"); // erst jetzt: ohne früheren Stand läuft der Schritt nicht (Tabelle oben)
            progress?.Invoke(new PackageProgress("Platz schaffen", "frueherer Paketstand verworfen", 0, 0));
            CollectBegun();
            space = CheckSpace(entries);
            if (!space.IsOK())
                return Fail(space.Code, space.Message + " Der fruehere Paketstand wurde dafuer schon verworfen.");
        }
        foreach (var entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            Step("stufen " + entry.Id);
            progress?.Invoke(new PackageProgress("Lade", entry.Id + " " + entry.Version, 0, 0));
            var staged = store.Stage(source, new CatalogEntry2Key(entry.Id, entry.Version, entry.ManifestSha256), cancellation, progress);
            if (!staged.IsOK())
                return Fail(staged.Status.Code, $"{entry.Id} {entry.Version}: {staged.Status.Message} Der bisherige Bestand gilt.");
        }
        cancellation.ThrowIfCancellationRequested();
        Step("aktivieren");
        progress?.Invoke(new PackageProgress("Bestand wechseln", "active2", 0, 0));
        var activated = store.Activate(ToSet(target), cancellation);
        if (!activated.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(activated);
        return Switched(new PackageChange2(entries, [], true));
    }

    /// <summary>
    /// <c>pkg rollback</c> (P4b): macht den Stand vor dem letzten Wechsel wieder aktiv (<see cref="PackageStore2.Rollback"/>), baut
    /// den Index neu und raeumt auf. Liefert die jetzt aktiven Pakete als "id version", nach id sortiert. Der Katalog bleibt, wie er
    /// ist: Ein spaeteres pkg upgrade bietet die zurueckgenommenen Versionen wieder an.
    /// </summary>
    public ResultObject<string[]> Rollback(CancellationToken cancellation)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<string[]>(NoTrust());
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(begun);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            Step("zuruecksetzen");
            var rolled = store.Rollback(cancellation);
            if (!rolled.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(rolled);
            var switched = Switched(new PackageChange2([], [], true));
            if (!switched.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(switched.Status);
            var active = store.ReadActive();
            if (!active.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(active.Status);
            var names = new string[active.Value!.Length];
            for (int index = 0; index < names.Length; index++)
                names[index] = active.Value[index].Manifest.Id + " " + active.Value[index].Manifest.Version;
            return ResultObjectFactory.CreateSuccess(names);
        }
        catch (OperationCanceledException)
        {
            return ResultObjectFactory.CreateFailure<string[]>(ResultCode.Failure, "Paketauftrag abgebrochen; der bisherige Bestand gilt.");
        }
        finally { End(); }
    }

    private ResultObject<PackageChange2> Shrink(Func<IReadOnlyList<InstalledPackage2>, HashSet<string>, ResultObject<string[]>> select, CancellationToken cancellation)
    {
        if (trust == null) return ResultObjectFactory.CreateFailure<PackageChange2>(NoTrust());
        var begun = Begin();
        if (!begun.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(begun);
        try
        {
            var all = store.ReadActiveAll();
            if (!all.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(all.Status);
            var installed = Installed(all.Value!.Readable);
            var unreadable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var package in all.Value.Unreadable) unreadable.Add(package.Id);
            var selected = select(installed, unreadable);
            if (!selected.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(selected.Status);
            var removed = new HashSet<string>(selected.Value!, StringComparer.Ordinal);
            if (removed.Count == 0) return ResultObjectFactory.CreateSuccess(new PackageChange2([], [], false));
            var target = new Dictionary<string, (PackageVersion2 Version, bool Requested)>(StringComparer.Ordinal);
            foreach (var package in installed)
                if (!removed.Contains(package.Id)) target[package.Id] = (package.Version, package.Requested);
            cancellation.ThrowIfCancellationRequested();
            Step("aktivieren");
            // Ein einziger Wechsel entfernt die ganze Auswahl; Activate prueft die Abhaengigkeiten der Restmenge noch einmal.
            var activated = store.Activate(ToSet(target), cancellation, removed);
            if (!activated.IsOK()) return ResultObjectFactory.CreateFailure<PackageChange2>(activated);
            string[] names = [.. removed];
            Array.Sort(names, StringComparer.Ordinal);
            return Switched(new PackageChange2([], names, true));
        }
        catch (OperationCanceledException) { return Fail(ResultCode.Failure, "Paketauftrag abgebrochen; der bisherige Bestand gilt."); }
        finally { End(); }
    }

    // Vorab: Ein Auftrag, der sicher nicht passt, laedt nichts. Ohne Angabe (Host, unbekanntes Dateisystem) entscheidet erst Stage.
    private ResultErr CheckSpace(CatalogEntry2[] entries)
    {
        if (freeBytes == null || entries.Length == 0) return ResultErr.CreateSuccess();
        long required = 0;
        foreach (var entry in entries) required += entry.ContentBytes + OverheadBytesPerPackage;
        var free = freeBytes();
        if (!free.IsOK()) return ResultErr.CreateFailure(ResultCode.Failure, "Freier Platz nicht ermittelbar; nichts geladen: " + free.Status.Message);
        return free.Value >= required ? ResultErr.CreateSuccess()
            : ResultErr.CreateFailure(ResultCode.Failure, $"Zu wenig Platz: gebraucht etwa {required} Bytes, frei {free.Value}. Nichts geladen.");
    }

    private static List<InstalledPackage2> Installed(ActivePackage2[] active)
    {
        var installed = new List<InstalledPackage2>(active.Length);
        foreach (var package in active)
            installed.Add(new InstalledPackage2(package.Manifest.Id, package.Manifest.Version, package.Requested, package.Manifest.Dependencies));
        return installed;
    }

    private static List<(string Id, PackageVersion2 Version, bool Requested)> ToSet(Dictionary<string, (PackageVersion2 Version, bool Requested)> target)
    {
        var set = new List<(string Id, PackageVersion2 Version, bool Requested)>(target.Count);
        foreach (var pair in target) set.Add((pair.Key, pair.Value.Version, pair.Value.Requested));
        return set;
    }

    private readonly record struct StoredCatalog(byte[] Catalog);

    // Datei: 64 Bytes Signatur, dann der Katalog (wie v1); Signaturfehler ist InvalidDataException. Liest ohne zu schreiben die
    // Fassung, die RestorePendingStorageLocked uebernehmen wuerde: Laege nach einem Abbruch nur .old vor, gaelte sonst kein
    // Katalog, und ein aelterer wuerde wieder angenommen (Generationsrueckschritt).
    // Die Signatur (bis 4 MiB) wird ausserhalb der Speicher-Sperre geprueft, damit andere Plattenzugriffe nicht so lange warten.
    private StoredCatalog? ReadStored()
    {
        byte[]? bytes = StorageLock.Run(() => ReadStoredStorageLocked());
        if (bytes == null) return null;
        byte[] signature = bytes[..PackageTrust.SignatureBytes], catalog = bytes[PackageTrust.SignatureBytes..];
        if (!trust!.Verify(catalog, signature)) throw new InvalidDataException("Signatur");
        return new StoredCatalog(catalog);
    }

    private byte[]? ReadStoredStorageLocked()
    {
        string? path = File.Exists(CatalogPath) ? CatalogPath : File.Exists(CatalogPath + ".old") ? CatalogPath + ".old"
            : File.Exists(CatalogPath + ".new") ? CatalogPath + ".new" : null;
        if (path == null) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        if (stream.Length < PackageTrust.SignatureBytes || stream.Length > PackageTrust.SignatureBytes + PackageCatalog2.MaximumBytes)
            throw new InvalidDataException("Groesse");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private ResultErr Begin()
    {
        lock (gate)
        {
            if (busy) return ResultErr.CreateFailure(ResultCode.Failure, "Paketdienst v2 bearbeitet gerade einen Auftrag.");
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

    private void Step(string what) => ServiceStep?.Invoke(what);

    /// <summary>
    /// Nach erfolgreichem Activate: Neue Starts sehen ab hier den neuen Stand. Scheitert der Neubau, gilt kein Index statt des alten
    /// (active2 ist schon neu); das meldet der Auftrag als Fehler, denn ein Erfolg verspraeche startbare Pakete.
    /// </summary>
    private ResultObject<PackageChange2> Switched(PackageChange2 change)
    {
        Step("index");
        var refreshed = RefreshIndex();
        // Ein Fehler hier aendert den Auftrag nicht: Die Bereinigung bleibt vorgemerkt und laeuft beim naechsten Anlass erneut.
        CollectBegun();
        return refreshed.IsOK() ? ResultObjectFactory.CreateSuccess(change)
            : Fail(ResultCode.Failure, "Bestand gewechselt, aber kein Index: " + refreshed.Message
                + " Neue Starts scheitern bis zum naechsten erfolgreichen Neubau (Einbinden oder pkg-Auftrag).");
    }

    private static ResultObject<PackageChange2> Fail(ResultCode code, string message) => ResultObjectFactory.CreateFailure<PackageChange2>(code, message);

    private static ResultErr NoTrust() => ResultErr.CreateFailure(ResultCode.Failure, "Dieser Build enthaelt keinen Paketschluessel; Pakete sind deaktiviert.");

    private static ResultObject<PackageCatalog2?> DamagedCatalog() =>
        ResultObjectFactory.CreateFailure<PackageCatalog2?>(ResultCode.Failure, "Gespeicherter Katalog v2 beschaedigt; pkg update ausfuehren.");
}

/// <summary>
/// Bindung eines Laufs an einen Indexstand (N3-B2). Freigabe genau einmal, auch bei doppeltem <see cref="Dispose"/> aus Fehlerwegen.
/// </summary>
internal sealed class PackageIndexLease : IDisposable
{
    private PackageService2? owner;

    internal PackageIndexLease(PackageService2 owner, PackageIndex2 index)
    {
        this.owner = owner;
        Index = index;
    }

    public PackageIndex2 Index { get; }

    public bool Released => Volatile.Read(ref owner) == null;

    public void Dispose() => Interlocked.Exchange(ref owner, null)?.Unbind(Index);
}
