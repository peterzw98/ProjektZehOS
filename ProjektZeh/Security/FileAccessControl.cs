using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Migration;

namespace ProjektZeh.Security;

internal sealed class FileAccessControl
{
    private const string Header = "ZEHOS-SECURITY-1";
    // Nur unter StorageLock lesen und aendern (#926): Dateiauftraege laufen neben der Hauptschleife. Keine eigene Sperre, weil Persist auf
    // die Platte schreibt und die Reihenfolge der beiden Sperren sich sonst umkehrte.
    private readonly Dictionary<string, FilePermissions> entries;
    // Etappe 3: Vergleich je Verwaltungswurzel (ext2 Ordinal, FAT OrdinalIgnoreCase) fuer jede Schluessel- und Praefixpruefung.
    private readonly StringComparison comparison;
    public string RootDirectory { get; }
    internal StringComparison Comparison => comparison;
    /// <summary>Prueft Symlinks und Mountgrenzen (Pfad, creating) vor jeder Rechteentscheidung; null nur ohne Dateisystem (Hosttests).</summary>
    internal Func<string, bool, ResultErr>? PathGuard { get; }
    internal Func<IDisposable?>? TryBeginWrite { get; }
    public bool IsReady { get; private set; }
    /// <summary>
    /// Speichert Konten und Rechte. Ein Fehler, dessen Meldung mit <see cref="FullMessage"/> oder <see cref="UnsavedMessage"/> beginnt, sagt
    /// zu, dass die Datei unveraendert ist (dann nimmt der Aufrufer nur seine Aenderung zurueck); jeder andere Fehler sperrt.
    /// </summary>
    internal Func<ResultErr>? Persist { get; set; }

    /// <summary>
    /// Gibt es das Konto der Sitzung noch, mit denselben Administratorrechten? Ein Dateiauftrag (#926) arbeitet mit einer Momentaufnahme,
    /// die ein Loeschen des Kontos nicht abmeldet; sein neuer Eintrag mit der alten Kennung machte die Kontendatei unladbar. Laeuft unter
    /// StorageLock; null nur ohne Kontenverwaltung (Hosttests).
    /// </summary>
    internal Func<UserSession, bool>? IsCurrentAccount { get; set; }

    /// <summary>Ist der Pfad das Home des Kontos mit dieser Kennung? Null nur ohne Kontenverwaltung (Hosttests).</summary>
    internal Func<string, string, bool>? IsAccountHome { get; set; }

    /// <summary>
    /// Freie Zeichen in der Datei, die Konten und Rechte speichert; <c>FileService.CopyTree</c> prüft damit vorab, ob jeder kopierte
    /// Eintrag noch eine Zeile bekommt. Läuft unter StorageLock; null nur ohne Kontenverwaltung (Hosttests), dann entfällt die Prüfung.
    /// </summary>
    internal Func<int>? FreeCharacters { get; set; }

    /// <summary>Ist der Pfad das Benutzerverzeichnis seines eingetragenen Eigentümers? Nur unter StorageLock.</summary>
    internal bool IsHome(string path) => entries.TryGetValue(path, out var rights) && IsAccountHome?.Invoke(path, rights.OwnerId) == true;

    /// <summary>
    /// Speichern fuer <see cref="RegisterAdopted"/>: wie <see cref="Persist"/>, sperrt aber auch bei einem Schreibfehler nicht
    /// (Review #862, Befund 21). Ohne eigenen Weg gilt <see cref="Persist"/>.
    /// </summary>
    internal Func<ResultErr>? PersistAdopted { get; set; }

    /// <summary>FAT-Verhalten wie bisher: OrdinalIgnoreCase, ohne Pfadwaechter.</summary>
    public FileAccessControl(string rootDirectory) : this(rootDirectory, StringComparison.OrdinalIgnoreCase) { }

    /// <summary>
    /// Vergleich je Verwaltungswurzel: Ordinal auf ext2, OrdinalIgnoreCase auf FAT. Gilt fuer Eintraege, Restore, Contains,
    /// Verschieben und jede Praefix- und Elternpruefung. <paramref name="pathGuard"/> prueft vor jeder Entscheidung Symlinks
    /// und Mountgrenzen; seine Ablehnung oder Ausnahme sperrt, auch fuer Administratoren.
    /// </summary>
    public FileAccessControl(string rootDirectory, StringComparison comparison, Func<string, bool, ResultErr>? pathGuard = null,
        Func<IDisposable?>? tryBeginWrite = null)
    {
        // TrimEndingDirectorySeparator laesst die Wurzel ("/", "C:\") mit ihrem Trenner stehen.
        RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        this.comparison = comparison;
        entries = new(StringComparer.FromComparison(comparison));
        CopyTargets = new(StringComparer.FromComparison(comparison));
        PathGuard = pathGuard;
        TryBeginWrite = tryBeginWrite;
    }

    /// <summary>Wendet den Waechter an; eine Ausnahme gilt als Ablehnung.</summary>
    internal ResultErr Guard(string path, bool creating) => RunGuard(PathGuard, path, creating);

    /// <summary>Gemeinsamer Aufruf fuer Rechtepruefung und Metadatenzugriff: ohne Waechter erlaubt, Ausnahme = Ablehnung.</summary>
    internal static ResultErr RunGuard(Func<string, bool, ResultErr>? guard, string path, bool creating)
    {
        if (guard == null) return ResultErr.CreateSuccess();
        try
        {
            return guard(path, creating);
        }
        catch (Exception exception)
        {
            return ResultErr.CreateFailure(ResultCode.Failure, $"cause='PathGuardFailed' message='Pfadpruefung fehlgeschlagen: {exception.GetType().Name}'");
        }
    }
    internal void Initialize() { entries.Clear(); IsReady = true; }
    internal void Lock() { IsReady = false; entries.Clear(); unsaved = false; }

    public ResultErr Check(UserSession session, string path, FilePermission permission, bool creating = false)
    {
        using var writer = (permission & FilePermission.Write) != 0 ? TryBeginWrite?.Invoke() : null;
        // Gesperrte Quelle (Migration, Aushaengen) ist kein Rechteproblem; die Meldung nennt StorageBusy (Review peter-review P3-b).
        if ((permission & FilePermission.Write) != 0 && TryBeginWrite != null && writer == null)
            return ResultErr.CreateFailure(ResultCode.Failure, MigrationWriteGate.BusyMessage);
        if (!IsReady || session.UserId == null || !IsManagedPath(path)) return Denied();
        if (IsCurrentAccount?.Invoke(session) == false) return Denied();
        if (!Guard(path, creating).IsOK()) return Denied();
        if (entries.TryGetValue(path, out var rights))
        {
            if (!session.IsAdministrator && !Passes(rights, session.UserId, path, permission) && !(creating && IsOrphan(path))) return Denied();
        }
        else if (!creating) return Denied();
        string? parent = Path.GetDirectoryName(path);
        while (parent != null && !string.Equals(path, RootDirectory, comparison))
        {
            FilePermission parentPermission = creating ? FilePermission.Write : FilePermission.Read;
            if (!entries.TryGetValue(parent, out var parentRights) ||
                (!session.IsAdministrator && !Passes(parentRights, session.UserId, parent, parentPermission))) return Denied();
            creating = false;
            if (string.Equals(parent, RootDirectory, comparison)) break;
            parent = Path.GetDirectoryName(parent);
        }
        return ResultErr.CreateSuccess();
    }

    // Unter einer offenen Rücknahme (siehe Revoke) gehört der Eintrag zum alten Inhalt des Namens: Freigaben und "*" zählen nicht, und
    // auch sein Eigentümer nur, wenn ihm der Ordner gehört, in dem das Programm schreibt. Ein fremder Eigentümereintrag (Start durch
    // einen Administrator) gäbe sonst dem früheren Eigentümer den Ersatz frei, bis die Verarbeitung den Eintrag entfernt.
    private bool Passes(FilePermissions rights, string userId, string path, FilePermission permission) =>
        IsRevocationPending(path, out string? root)
            ? rights.OwnerId == userId && entries.TryGetValue(root!, out var rootRights) && rootRights.OwnerId == userId
            : rights.Allows(userId, permission) || rights.Allows("*", permission);

    public bool IsManagedPath(string path)
    {
        if (string.Equals(path, RootDirectory, comparison)) return true;
        // Fuer die Wurzel "/" ist das Praefix "/" selbst, nicht "//".
        string prefix = Path.EndsInDirectorySeparator(RootDirectory) ? RootDirectory : RootDirectory + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, comparison)) return false;
        string relative = path[prefix.Length..];
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        if (IsSystemDataPath(parts)) return false;
        foreach (string part in parts)
            if (!PathComponent.IsValid(part)) return false;
        return true;
    }

    /// <summary>
    /// Etappe 4.2: Systemdaten des Root-Profils (/etc/zehos, /var/lib/zehos) sind fuer den Dateidienst immer gesperrt, auch fuer
    /// Administratoren; nur die zustaendigen Dienste schreiben dort ueber eigene Dateidienste mit Pfadwaechter. Gilt nur, wenn die
    /// Verwaltungswurzel das Dateisystem selbst ist; unter /data (Legacy) bleibt jeder Pfad wie bisher verwaltbar.
    /// </summary>
    private bool IsSystemDataPath(string[] parts) =>
        string.Equals(RootDirectory, Path.GetPathRoot(RootDirectory), comparison) &&
        ((parts.Length >= 2 && string.Equals(parts[0], "etc", comparison) && string.Equals(parts[1], "zehos", comparison)) ||
         (parts.Length >= 3 && string.Equals(parts[0], "var", comparison) && string.Equals(parts[1], "lib", comparison) && string.Equals(parts[2], "zehos", comparison)));

    /// <returns>Der ersetzte (verwaiste) Eintrag fuer <see cref="Unassign"/>, sonst null.</returns>
    internal FilePermissions? Assign(string path, string ownerId)
    {
        if (!IsReady || !IsManagedPath(path) || string.IsNullOrEmpty(ownerId)) throw new ArgumentException("Ungueltige Rechtezuordnung.");
        entries.TryGetValue(path, out var replaced);
        entries[path] = new FilePermissions(ownerId);
        return replaced;
    }

    internal FilePermission Grant(string path, string userId, FilePermission permission) => entries[path].Grant(userId, permission);
    /// <summary>Nimmt <see cref="Assign"/> fuer einen neuen Pfad zurueck, ohne zu speichern.</summary>
    internal void Unassign(string path, FilePermissions? replaced = null)
    {
        if (replaced == null) entries.Remove(path);
        else entries[path] = replaced;
    }
    internal bool IsOwner(string path, string userId) => entries.TryGetValue(path, out var rights) && rights.OwnerId == userId;
    internal bool Contains(string path) => entries.ContainsKey(path);

    /// <summary>Wie <see cref="Contains"/>, aber ohne verwaiste Eintraege: fuer alle Wege, die ein fehlendes Ziel anlegen.</summary>
    internal bool IsTaken(string path) => entries.ContainsKey(path) && !IsOrphan(path);

    /// <summary>Ziele laufender Kopien: Ihr Eintrag steht schon, die Datei entsteht erst am Ende. Nur unter StorageLock.</summary>
    internal HashSet<string> CopyTargets { get; }

    // Ein Eintrag ohne Datei bleibt nach rm, mv oder einem gescheiterten cp auf der Platte, wenn bis zum Stromausfall kein Speichern mehr
    // gelang (#926). Beim Anlegen zaehlt er nicht, und der neue Eintrag ersetzt ihn samt Freigaben. Wurzel und home legt das System an;
    // ihre Freigabe fuer alle muss bleiben. Nur ein sicher fehlender Pfad ist verwaist: File.Exists meldete auch bei Lesefehlern false.
    private bool IsOrphan(string path)
    {
        if (!entries.ContainsKey(path) || CopyTargets.Contains(path) || string.Equals(path, RootDirectory, comparison) ||
            string.Equals(path, Path.Combine(RootDirectory, "home"), comparison)) return false;
        try
        {
            _ = StorageLock.Run(() => File.GetAttributes(path));
            return false;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception exception) when (FileErrors.IsFileError(exception)) { return false; }
    }

    /// <summary>
    /// Gibt Eintraege eines geloeschten Kontos an den neuen Eigentuemer und entfernt seine Freigaben. Die Ruecknahme (nach gescheitertem
    /// Speichern) setzt die ersetzten Eintraege wieder ein.
    /// </summary>
    internal Action RemoveUser(string userId, string newOwnerId)
    {
        var replaced = new List<(string Path, FilePermissions Rights)>();
        foreach (string path in new List<string>(entries.Keys))
        {
            // Ersetzen statt aendern, damit die Ruecknahme den alten Eintrag unveraendert hat.
            var rights = entries[path];
            string owner = rights.OwnerId == userId ? newOwnerId : rights.OwnerId;
            if (owner == rights.OwnerId && !rights.Grants.Any(grant => grant.Key == userId)) continue;
            var replacement = new FilePermissions(owner);
            foreach (var grant in rights.Grants)
                if (grant.Key != userId && grant.Key != owner) replacement.Grant(grant.Key, grant.Value);
            entries[path] = replacement;
            replaced.Add((path, rights));
        }
        return () => { foreach (var (path, rights) in replaced) entries[path] = rights; };
    }

    /// <summary>
    /// #1032, Umbenennen eines Kontos: schluesselt den Eintrag von <paramref name="folder"/> und alle darunter auf <paramref name="target"/>
    /// um (Eigentuemer und Freigaben bleiben, sie haengen an Kennungen, nicht an Namen). Eintraege auf oder unter dem Ziel koennen nur
    /// verwaist sein, weil der Aufrufer vorher prueft, dass das Ziel fehlt; sie werden ersetzt. Speichert nicht. Die Ruecknahme stellt
    /// beide Mengen wieder her.
    /// </summary>
    internal Action MoveTree(string folder, string target)
    {
        var displaced = new List<(string Path, FilePermissions Rights)>();
        var moved = new List<(string Path, FilePermissions Rights)>();
        foreach (string path in new List<string>(entries.Keys))
            if (IsOrIsBelow(path, target)) { displaced.Add((path, entries[path])); entries.Remove(path); }
        foreach (string path in new List<string>(entries.Keys))
            if (IsOrIsBelow(path, folder)) { moved.Add((path, entries[path])); entries.Remove(path); }
        foreach (var (path, rights) in moved) entries[target + path[folder.Length..]] = rights;
        return () =>
        {
            foreach (var (path, _) in moved) entries.Remove(target + path[folder.Length..]);
            foreach (var (path, rights) in moved) entries[path] = rights;
            foreach (var (path, rights) in displaced) entries[path] = rights;
        };
    }

    /// <summary>Gibt es Kopien, deren Ziel auf oder unter <paramref name="folder"/> liegt? Nur unter StorageLock.</summary>
    internal bool CopiesInto(string folder)
    {
        foreach (string path in CopyTargets)
            if (IsOrIsBelow(path, folder)) return true;
        return false;
    }

    private bool IsOrIsBelow(string path, string folder) =>
        string.Equals(path, folder, comparison) || path.StartsWith(folder + Path.DirectorySeparatorChar, comparison);

    internal bool ValidateUsers(HashSet<string> ids)
    {
        foreach (var entry in entries.Values)
        {
            if (!ids.Contains(entry.OwnerId)) return false;
            foreach (var grant in entry.Grants)
                if (grant.Key != "*" && !ids.Contains(grant.Key)) return false;
        }
        return true;
    }

    internal ResultErr RegisterCreated(UserSession session, string path)
    {
        if (IsTaken(path)) return ResultErr.CreateSuccess();
        // Ein verlorenes Home legt ein Administrator neu an; es gehoert weiter seinem Konto.
        bool home = entries.TryGetValue(path, out var previous) && IsAccountHome?.Invoke(path, previous.OwnerId) == true;
        var orphan = Assign(path, home ? previous!.OwnerId : session.UserId!);
        var result = Persist?.Invoke() ?? Denied();
        if (FileIsUnchanged(result)) Unassign(path, orphan);
        else if (!result.IsOK()) Lock();
        return result;
    }

    /// <summary>
    /// Review #862, Befund 21: ordnet vorhandene Eintraege ohne Zuordnung <paramref name="ownerId"/> zu und speichert einmal (ein Lauf
    /// hinterlaesst bis zu <c>FileService.MaximumProcessRootEntries</c> davon; je Eintrag zu speichern stuende die Hauptschleife).
    /// Liefert die Zahl der neuen Zuordnungen. Scheitert das Speichern, gleich aus welchem Grund, werden die neuen Zuordnungen
    /// zurückgenommen: Der Stand im Speicher ist dann wieder der zuletzt gespeicherte. Anders als <see cref="RegisterCreated"/> sperrt
    /// das nicht. Auslöser ist hier ein Programm, kein Benutzer; es könnte sonst mit einer vollen Platte die Rechteverwaltung aller
    /// Konten bis zum Neustart sperren.
    /// </summary>
    internal ResultObject<int> RegisterAdopted(string ownerId, IReadOnlyList<string> paths)
    {
        var added = new List<string>();
        foreach (string path in paths)
        {
            if (Contains(path)) continue;
            Assign(path, ownerId);
            added.Add(path);
        }

        if (added.Count == 0) return ResultObjectFactory.CreateSuccess(0);
        var result = (PersistAdopted ?? Persist)?.Invoke() ?? Denied();
        if (result.IsOK()) return ResultObjectFactory.CreateSuccess(added.Count);
        foreach (string path in added) entries.Remove(path);
        return ResultObjectFactory.CreateFailure<int>(result.Code, result.Message);
    }

    // Review #862, Befund 6 (Nachreview): Rücknahmen für Namen, die ein Programm unter einem Ordner (Wurzel) ohne Rechtefrage angelegt,
    // entfernt oder umbenannt hat. Eine eigene Menge mit eigener Sperre, unabhängig von entries: Programmthreads tragen ein (Revoke,
    // unter StorageLock im selben Abschnitt wie die Plattenoperation, also bevor ein Leser den Ersatz sehen kann), die Hauptschleife
    // verarbeitet (ProcessPendingRevocations). Die Menge überlebt Lock, Initialize und Restore: Ein neu geladener, älterer Stand mit den
    // alten Freigaben öffnet sie nicht wieder. shutdown, reboot und disk unmount speichern sie vorher und brechen ab, solange das
    // nicht gelingt (SavePendingRevocations); verloren geht sie nur bei Reset, Stromausfall oder Panik vor dem nächsten erfolgreichen
    // Speichern (bei gesunder Platte etwa eine Sekunde, der Kernel verarbeitet gedrosselt). Die Menge ist nicht an ein Laufwerk
    // gebunden: Wird bei gesperrter Verwaltung ein anderes Datenlaufwerk eingehängt, trifft sie dort gleichnamige Pfade.
    internal const int MaximumPendingPathsPerRoot = 4096;
    private readonly object pendingGate = new();
    private readonly Dictionary<string, PendingRoot> pending = new();
    private long pendingStamp;
    private int pendingRoots; // lockfreier Schnellweg für Check und die Hauptschleife
    // Strengerer Stand im Speicher, dessen Speichern scheiterte (Ruecknahme, rm, mv, gescheitertes cp); Energieaktion und Aushaengen holen
    // es nach. Lock verwirft den Stand und damit auch das Kennzeichen.
    private volatile bool unsaved;

    /// <summary>Die Kontendatei enthaelt jetzt den Stand im Speicher.</summary>
    internal void MarkSaved() => unsaved = false;

    private sealed class PendingRoot(IEqualityComparer<string> comparer)
    {
        public readonly Dictionary<string, long> Paths = new(comparer);
        public long AllStamp; // != 0: alles unterhalb der Wurzel (Menge übergelaufen)
    }

    internal bool HasPendingRevocations => Volatile.Read(ref pendingRoots) > 0;

    /// <summary>
    /// Merkt <paramref name="path"/> (absolut, unter <paramref name="root"/>) zur Rücknahme vor: Bis zur Verarbeitung gilt für Nicht-Administratoren
    /// auf dem Pfad und darunter nur der Eigentümer des jeweiligen Eintrags. Von jedem Thread aufrufbar, berührt nur diese Menge. Je Wurzel
    /// begrenzt; darüber hinaus gilt die ganze Wurzel (alles darunter) als vorgemerkt, statt zu wachsen.
    /// </summary>
    internal void Revoke(string root, string path)
    {
        // Dieselbe Form wie die Schlüssel der Einträge (FileService.ResolvePath bildet sie mit GetFullPath): Ein doppelter Trenner oder
        // "." im gemeldeten Pfad träfe sonst keinen Eintrag, und die Rücknahme bliebe still wirkungslos.
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        path = Path.GetFullPath(path);
        lock (pendingGate)
        {
            if (!pending.TryGetValue(root, out var entry)) pending[root] = entry = new PendingRoot(StringComparer.FromComparison(comparison));
            long stamp = ++pendingStamp;
            if (entry.AllStamp != 0) entry.AllStamp = stamp;
            else if (!entry.Paths.ContainsKey(path) && entry.Paths.Count >= MaximumPendingPathsPerRoot) { entry.AllStamp = stamp; entry.Paths.Clear(); }
            else entry.Paths[path] = stamp;
            Volatile.Write(ref pendingRoots, pending.Count);
        }
    }

    private bool IsRevocationPending(string path, out string? pendingRoot)
    {
        pendingRoot = null;
        if (!HasPendingRevocations) return false;
        lock (pendingGate)
        {
            foreach (var (root, entry) in pending)
            {
                string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
                if (!path.StartsWith(prefix, comparison)) continue;
                pendingRoot = root;
                if (entry.AllStamp != 0) return true;
                for (string? current = path; current != null && !string.Equals(current, root, comparison); current = Path.GetDirectoryName(current))
                    if (entry.Paths.ContainsKey(current)) return true;
            }
        }
        pendingRoot = null;
        return false;
    }

    /// <summary>
    /// Vor dem Aushängen und vor einer Energieaktion: verarbeitet und speichert offene Rücknahmen sofort, ebenso nach rm, mv oder
    /// gescheitertem cp noch nicht gespeicherte Einträge (#926). Die Menge lebt nur im Speicher;
    /// ein Neustart mit ungesicherter Menge lüde die alte Freigabe für den neuen Inhalt. <paramref name="required"/> (Energieaktion):
    /// Lässt sich gerade nicht speichern, weil das Laufwerk fehlt oder die Verwaltung gesperrt ist, ist das ein Fehler. Ohne
    /// <paramref name="required"/> (Aushängen) darf es dann weitergehen: Die Menge bleibt im Speicher, und ein gesperrter Stand lässt sich
    /// nur über Aus- und Einhängen neu laden. Ein gescheitertes Speichern ist immer ein Fehler.
    /// </summary>
    internal ResultErr SavePendingRevocations(bool dataMounted, bool required)
    {
        if (!HasPendingRevocations && !unsaved) return ResultErr.CreateSuccess();
        string what = HasPendingRevocations ? "Zurueckgenommene Freigaben in Downloads" : "Rechte geloeschter oder umbenannter Dateien";
        if (!IsReady || !dataMounted)
            return !required ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.Failure,
                $"cause='RevocationsUnsaved' message='{what} sind noch nicht gespeichert; Datenlaufwerk einhaengen, anmelden und erneut versuchen.'");
        var saved = ProcessPendingRevocations(out _);
        return saved.IsOK() ? saved : ResultErr.CreateFailure(ResultCode.Failure,
            $"{what} liessen sich nicht speichern; Platz auf dem Datenlaufwerk schaffen oder eine laufende Migration abwarten und erneut versuchen. Ursache: {SplitCause(saved.Message).Text}");
    }

    /// <summary>
    /// Energieaktion (Review #862, Nachreview a7f0cffdc, Befund 2): wie <see cref="SavePendingRevocations"/> mit <c>required</c>, aber mit
    /// ausdrücklichem Ausweg. Ohne <paramref name="force"/> scheitert es wie bisher, die Meldung nennt zusätzlich <c>--force</c>. Mit
    /// <paramref name="force"/> gilt ein Fehler als überwunden; <paramref name="lost"/> nennt dann die Ursache (die Vormerkung geht beim
    /// Ausschalten verloren, die alte Freigabe gilt nach dem Neustart). Ohne Vormerkung ist <paramref name="lost"/> immer <c>null</c>.
    /// </summary>
    internal ResultErr SavePendingRevocationsForPower(bool dataMounted, bool force, out string? lost)
    {
        lost = null;
        var saved = SavePendingRevocations(dataMounted, required: true);
        if (saved.IsOK()) return saved;
        var (cause, text) = SplitCause(saved.Message);
        if (force) { lost = text; return ResultErr.CreateSuccess(); }
        // Der Hinweis gehoert in die Anfuehrung von message='…', sonst haengt er hinter dem schliessenden Hochkomma (Review 6e, P3).
        text += " Notfalls mit --force fortfahren: die Vormerkung geht dann verloren, und die alte Freigabe gilt nach dem Neustart.";
        return ResultErr.CreateFailure(saved.Code, cause == null ? text : $"cause='{cause}' message='{text}'");
    }

    /// <summary>
    /// Zerlegt eine Meldung der Form <c>cause='X' message='Text'</c> in Ursache und Text; jede andere Meldung bleibt ganz der Text
    /// (Ursache <c>null</c>). Für Sätze an den Benutzer, die keine Hülle tragen sollen.
    /// </summary>
    internal static (string? Cause, string Text) SplitCause(string message)
    {
        const string CauseStart = "cause='", MessageStart = "' message='";
        if (!message.StartsWith(CauseStart, StringComparison.Ordinal) || !message.EndsWith('\'')) return (null, message);
        int at = message.IndexOf(MessageStart, CauseStart.Length, StringComparison.Ordinal);
        if (at < 0 || at + MessageStart.Length > message.Length - 1) return (null, message);
        return (message[CauseStart.Length..at], message[(at + MessageStart.Length)..^1]);
    }

    /// <summary>
    /// Verarbeitet die vorgemerkten Rücknahmen, aufzurufen von der Hauptschleife unabhängig von jeder Sitzung (eine Rücknahme durch den
    /// Kernel, keine Handlung eines Benutzers). Unter <c>StorageLock</c> und dem Schreibrecht auf /data: Jeder Eintrag auf oder unter
    /// einem vorgemerkten Pfad entfällt, wenn sein Pfad nicht mehr existiert oder er einem anderen Konto als dem Eigentümer der Wurzel
    /// gehört (die spätere Zuordnung gibt ihn dem Ordnerbesitzer); sonst ersetzt ihn ein Eintrag nur für den Eigentümer. Gespeichert wird
    /// einmal. Nur nach erfolgreichem Speichern (oder ohne Änderung) fallen die verarbeiteten Pfade aus der Menge. Scheitert das
    /// Speichern, bleibt der strengere Stand im Speicher, die Pfade bleiben vorgemerkt (und damit gesperrt), und der Aufrufer versucht es
    /// später wieder; ein Zurückrollen öffnete die alte Freigabe wieder. Ohne bereite Verwaltung geschieht nichts.
    /// </summary>
    internal ResultErr ProcessPendingRevocations(out int changed)
    {
        int count = 0;
        var result = StorageLock.Run(() =>
        {
            if (!HasPendingRevocations && !unsaved) return ResultErr.CreateSuccess();
            if (!IsReady) return Denied();
            using var writer = TryBeginWrite?.Invoke();
            if (TryBeginWrite != null && writer == null) return ResultErr.CreateFailure(ResultCode.Failure, MigrationWriteGate.BusyMessage);
            List<(string Root, long AllStamp, KeyValuePair<string, long>[] Paths)> snapshot = new();
            lock (pendingGate)
                foreach (var (root, entry) in pending) snapshot.Add((root, entry.AllStamp, [.. entry.Paths]));

            foreach (var (root, allStamp, paths) in snapshot)
            {
                var names = new HashSet<string>(StringComparer.FromComparison(comparison));
                foreach (var path in paths) names.Add(path.Key);
                string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
                string? rootOwner = entries.TryGetValue(root, out var rootRights) ? rootRights.OwnerId : null;
                foreach (string path in new List<string>(entries.Keys))
                {
                    if (!path.StartsWith(prefix, comparison) || !(allStamp != 0 || IsOrIsBelowAny(path, root, names))) continue;
                    var rights = entries[path];
                    if (!File.Exists(path) && !Directory.Exists(path) || rootOwner == null || rights.OwnerId != rootOwner) entries.Remove(path);
                    else if (rights.Grants.Any()) entries[path] = new FilePermissions(rootOwner);
                    else continue;
                    count++;
                }
            }

            if (count > 0 || unsaved)
            {
                var saved = (PersistAdopted ?? Persist)?.Invoke() ?? Denied();
                if (!saved.IsOK()) { unsaved = IsReady; return saved; }
                unsaved = false;
            }

            lock (pendingGate)
            {
                foreach (var (root, allStamp, paths) in snapshot)
                {
                    if (!pending.TryGetValue(root, out var entry)) continue;
                    if (allStamp != 0) { if (entry.AllStamp == allStamp) pending.Remove(root); continue; }
                    if (entry.AllStamp != 0) continue; // seit dem Abzug übergelaufen: bleibt vorgemerkt
                    foreach (var path in paths)
                        if (entry.Paths.TryGetValue(path.Key, out long stamp) && stamp == path.Value) entry.Paths.Remove(path.Key);
                    if (entry.Paths.Count == 0) pending.Remove(root);
                }
                Volatile.Write(ref pendingRoots, pending.Count);
            }
            return ResultErr.CreateSuccess();
        });
        changed = count;
        return result;
    }

    private bool IsOrIsBelowAny(string path, string folder, HashSet<string> names)
    {
        for (string? current = path; current != null && !string.Equals(current, folder, comparison); current = Path.GetDirectoryName(current))
            if (names.Contains(current)) return true;
        return false;
    }

    // Nimmt einen Eintrag zurueck, dessen Datei nie entstanden ist. Scheitert das Speichern (ein zweites cp belegt den letzten Platz), sperrt
    // das nicht: Auf der Platte bleibt bis zum naechsten Speichern (unsaved) nur ein Eintrag ohne Datei, der Stand im Speicher ist strenger.
    internal void ForgetCreated(string path)
    {
        if (entries.Remove(path) && (PersistAdopted ?? Persist)?.Invoke().IsOK() != true) unsaved = IsReady;
    }

    // Zielrechte vor der Umbenennung speichern: Nach einem Abbruch bleibt die Datei geschuetzt.
    internal ResultErr PrepareMove(string source, string target)
    {
        if (!IsReady || !entries.TryGetValue(source, out var rights) || !IsManagedPath(target) || IsTaken(target)) return Denied();
        // Sind die Freigaben der Quelle schon zurückgenommen, aber noch nicht verarbeitet, wandern sie nicht an den neuen Namen mit
        // (dort wäre nichts vorgemerkt, und die alte Freigabe gälte wieder).
        entries.TryGetValue(target, out var orphan);
        entries[target] = IsRevocationPending(source, out _) ? new FilePermissions(rights.OwnerId) : rights;
        var result = Persist?.Invoke() ?? Denied();
        if (FileIsUnchanged(result)) Unassign(target, orphan);
        else if (!result.IsOK()) Lock();
        return result;
    }

    // Datei geloescht oder umbenannt: Der Eintrag bleibt auch dann weg, wenn nur der Platz zum Speichern fehlte, sonst sperrte rm auf einer
    // vollen Platte alle Konten. Wie bei ForgetCreated steht er bis zum naechsten Speichern noch auf der Platte; der Speicher ist strenger.
    internal ResultErr RemoveEntry(string path)
    {
        if (!IsReady) return Denied();
        entries.Remove(path);
        var result = Persist?.Invoke() ?? Denied();
        if (FileIsUnchanged(result)) { unsaved = true; return ResultErr.CreateSuccess(); }
        if (!result.IsOK()) Lock();
        return result;
    }

    // Volle Rechtedatei und voller Datentraeger sind erwartete Grenzfaelle, kein Schaden: nur die neue Aenderung wird verworfen, die
    // gespeicherte Fassung ist nachweislich unveraendert (AccountService.Save) und das System bleibt bedienbar.
    internal const string FullMessage = "Rechtedatenbank voll; Aenderung verworfen.";
    internal const string UnsavedMessage = "Datentraeger voll oder nicht beschreibbar; Aenderung verworfen.";
    internal static bool FileIsUnchanged(ResultErr result) => !result.IsOK() &&
        (result.Message.StartsWith(FullMessage, StringComparison.Ordinal) || result.Message.StartsWith(UnsavedMessage, StringComparison.Ordinal));

    public string Serialize()
    {
        var text = new StringBuilder(Header + "\n");
        foreach (var entry in entries)
        {
            text.Append("P|").Append(Encode(entry.Key)).Append('|').Append(entry.Value.OwnerId).Append('\n');
            foreach (var grant in entry.Value.Grants)
                text.Append("G|").Append(Encode(entry.Key)).Append('|').Append(grant.Key).Append('|').Append((int)grant.Value).Append('\n');
        }
        return text.ToString();
    }

    public ResultErr Restore(string text)
    {
        Lock();
        try
        {
            string[] lines = text.Split('\n');
            if (lines.Length < 2 || lines[0] != Header) return Denied();
            foreach (string line in lines.AsSpan(1))
            {
                if (line.Length == 0) continue;
                string[] parts = line.Split('|');
                if (parts.Length < 3) throw new FormatException();
                string path = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                if (!IsManagedPath(path) || !string.Equals(Path.GetFullPath(path), path, comparison) || string.IsNullOrEmpty(parts[2])) throw new FormatException();
                if (parts[0] == "P" && parts.Length == 3) entries.Add(path, new FilePermissions(parts[2]));
                else if (parts[0] == "G" && parts.Length == 4 && int.TryParse(parts[3], out int value) && value is >= 1 and <= 3)
                    entries[path].Grant(parts[2], (FilePermission)value);
                else throw new FormatException();
            }
            IsReady = entries.ContainsKey(RootDirectory);
            return IsReady ? ResultErr.CreateSuccess() : Denied();
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or KeyNotFoundException)
        {
            Lock();
            return ResultErr.CreateFailure(ResultCode.Failure, "Konten-/Rechtemetadaten beschaedigt; Zugriff gesperrt.");
        }
    }

    internal static ResultErr Denied() => ResultErr.CreateFailure(ResultCode.Failure, "Zugriff verweigert. Anmeldung und gueltige Dateirechte erforderlich.");
    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
