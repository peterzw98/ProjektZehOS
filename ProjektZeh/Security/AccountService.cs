using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Migration;

namespace ProjektZeh.Security;

internal sealed class AccountService
{
    private sealed record Account(string Id, string Name, bool Administrator, string PasswordHash);
    internal const string Header = "ZEHOS-ACCOUNTS-1\n";
    internal const string Separator = "#ACL\n";
    internal const string UnknownAccountHash =
        "pbkdf2-sha256$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    internal const string CommandsFile = ".zehos-commands.db";
    private const string CommandsHeader = "ZEHOS-COMMANDS-1\n";
    // Ein Rechteeintrag je Datei (rund 90 Zeichen): die allgemeine 64-KiB-Textgrenze sperrte das System nach wenigen
    // hundert Dateien. 1 Mi Zeichen reichen je nach Pfadlaenge fuer einige tausend bis rund 10000 Eintraege.
    private const int MaximumMetadataLength = 1024 * 1024;
    private static readonly string[] AdministrativeCommands = ["user", "security", "disk", "update", "chperm", "reboot", "shutdown"];
    private static readonly string[] UnrestrictableCommands = ["login", "logout", "chperm"];
    // Aendern und Speichern nur unter StorageLock (#926). Ein Dateiauftrag ausserhalb der Hauptschleife aendert beide nur ueber Lock
    // (gescheitertes Speichern); Lock ersetzt sie deshalb, statt sie zu leeren, und die Hauptschleife liest ohne Sperre.
    private Dictionary<string, bool> administratorCommands = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Account> accounts = new(StringComparer.OrdinalIgnoreCase);
    // Eigene innerste Sperre (lock (sessions)): Ein neues Terminal soll nicht auf die Platte warten.
    private readonly List<UserSession> sessions = [];
    private readonly FileService metadata;
    /// <summary>Eigener Dateidienst fuer die Vormerkung beim Umbenennen, damit Fehler beim Ersetzen der Kontendatei sie nicht treffen.</summary>
    private readonly FileService renameMarker;
    /// <summary>
    /// Dateidienst des Sicherheitsverzeichnisses ohne Rechtepruefung: fuer Tests (Review #862, Befund 4) und fuer Systemdateien
    /// neben der Kontendatei, etwa .zehos-login.conf der Anmeldeeinstellungen.
    /// </summary>
    internal FileService MetadataFiles => metadata;
    // Zuletzt geladener oder gespeicherter Inhalt beider Dateien (null: fehlt); Vergleich nach einem gescheiterten Speichern (WriteFailed).
    private string? storedAccounts;
    private string? storedCommands;
    private readonly PasswordHasher hasher;
    private readonly Func<IDisposable?>? tryBeginWrite;
    public FileAccessControl Access { get; }
    public bool IsReady => Access.IsReady && accounts.Count != 0;
    /// <summary>Nur eine tatsaechlich fehlende Kontodatei erlaubt die Ersteinrichtung im normalen Build.</summary>
    public bool NeedsSetup { get; private set; }

    /// <summary>
    /// Gesetzt, wenn die Auswahl der Datenplatte fehlgeschlagen oder mehrdeutig ist: dann gilt auch eine fehlende Kontodatei
    /// nicht als Ersteinrichtung, damit ein falsch gewaehltes oder leeres Laufwerk kein Konto erhaelt.
    /// </summary>
    public string? SetupBlockedReason { get; set; }

    /// <summary>
    /// Sperre bei Rootfehlern (Spec 7a, Abschnitt 5): wird bei jedem Laden und direkt vor jeder Mutation durch Ersteinrichtung
    /// oder Recovery neu ausgewertet. Anders als SetupBlockedReason setzt ein Laufwerkswechsel sie nicht zurueck; nur bei der
    /// Konstruktion setzbar.
    /// </summary>
    public Func<string?>? MutationBlockedReason { get; init; }

    /// <summary>Wirft die Pruefung, wird gesperrt (fail-closed); nur der Typname geht in die Meldung.</summary>
    private string? MutationBlocked()
    {
        try
        {
            return MutationBlockedReason?.Invoke();
        }
        catch (Exception exception)
        {
            return $"cause='IdentityCheckFailed' message='Identitaetspruefung fehlgeschlagen: {exception.GetType().Name}. Keine Ersteinrichtung.'";
        }
    }

    /// <summary>Dateiname der Konten- und Rechtedatei auf der Datenplatte.</summary>
    public const string MetadataFile = ".zehos-security.db";
    private readonly string securityDirectory;

    /// <summary>Liefert, ob /data eingebunden ist. Sicherer Standard: nicht eingebunden; Kernel und Tests setzen es ausdruecklich.</summary>
    public Func<bool> IsDataMounted { get; set; } = () => false;

    /// <summary>
    /// Die Ersteinrichtung wird nur beim Boot angeboten: Standard geschlossen, nur der Boot-Load oeffnet das Fenster
    /// (der Kernel schliesst es danach wieder), so auch im Installer-Build.
    /// </summary>
    public bool SetupWindowOpen { get; set; }

    /// <summary>
    /// Nach jedem erfolgreichen Speichern der Kontendatei (Etappe 4.3: Root-Marker fresh wird danach auf ready gesetzt).
    /// Fehler des Rueckrufs aendern das Speicherergebnis nicht; der Rueckruf meldet sie selbst. Er laeuft unter StorageLock, auch auf dem
    /// Thread eines Dateiauftrags, und darf dort auf keinen anderen Thread warten.
    /// </summary>
    public Action? Saved { get; set; }

    /// <summary>
    /// Ersteinrichtung nur beim Boot, nur mit eingebundenem /data und nur ohne vorhandene Kontendatei. Eine fehlende Datei auf
    /// einer waehrend der Sitzung gewechselten oder gar nicht eingebundenen Platte ergibt Sperre statt Einrichtung.
    /// </summary>
    public static bool MaySetUp(bool mounted, bool atBoot, bool hasAccountsFile) => mounted && atBoot && !hasAccountsFile;
    public IReadOnlyDictionary<string, bool> AdministratorCommands => administratorCommands;

    public AccountService(string root, PasswordHasher hasher)
        : this(root, hasher, StringComparison.OrdinalIgnoreCase, null)
    {
    }

    /// <summary>Etappe 3: Vergleich und Pfadwaechter der Verwaltungswurzel gelten auch fuer die Kontendatei selbst.</summary>
    /// <param name="securityDirectory">
    /// Ort der Konten-, Rechte- und Recovery-Dateien (Etappe 4.3: /etc/zehos im Root-Profil); ohne Angabe die Verwaltungswurzel
    /// wie im Legacy-Profil (/data).
    /// </param>
    public AccountService(string root, PasswordHasher hasher, StringComparison comparison, Func<string, bool, ResultErr>? pathGuard,
        Func<string, int?>? directoryEntryLimit = null, string? securityDirectory = null, Func<IDisposable?>? tryBeginWrite = null)
    {
        this.tryBeginWrite = tryBeginWrite;
        Access = new FileAccessControl(root, comparison, pathGuard, tryBeginWrite) { IsCurrentAccount = IsCurrentAccount, IsAccountHome = IsAccountHome };
        this.securityDirectory = securityDirectory ?? Access.RootDirectory;
        metadata = new FileService(this.securityDirectory, pathGuard: pathGuard, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
        renameMarker = new FileService(this.securityDirectory, pathGuard: pathGuard, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
        this.hasher = hasher;
        Access.Persist = () => Save();
        // Review #862, Befund 21: Die Zuordnung nach einem Programmlauf loest ein Programm aus, kein Benutzer. Auch ein Schreibfehler
        // (volle Platte) sperrt dabei nicht; FileAccessControl nimmt die neuen Eintraege zurueck (siehe Save).
        Access.PersistAdopted = () => Save(lockOnWriteFailure: false);
        Access.FreeCharacters = () => StorageLock.Run(() => MaximumMetadataLength - ComposeMetadata().Length);
        HomeFiles = home => new FileService(home, pathGuard: pathGuard, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
    }

    public UserSession CreateSession()
    {
        var session = new UserSession();
        lock (sessions) sessions.Add(session);
        return session;
    }

    public void ReleaseSession(UserSession session) { lock (sessions) { session.Logout(); sessions.Remove(session); } }

    public ResultErr Load() => StorageLock.Run(() =>
    {
        // Vorher und nachher: LoadCore ruft Lock() und kann den Einbindezustand (IsDataMounted) zwischendurch aendern.
        lockedReason = null;
        var result = LoadCore();
        lockedReason = null;
        return result;
    });

    private ResultErr LoadCore()
    {
        Lock();
        NeedsSetup = false;
        RenameNotice = null;
        var read = metadata.ReadText(MetadataFile, allowMissing: true, MaximumMetadataLength);
        if (!read.IsOK()) return read.Status;
        if (read.Value == null)
        {
            bool mounted = IsDataMounted();
            string? blocked = SetupBlockedReason ?? MutationBlocked();
            if (blocked != null || !MaySetUp(mounted, SetupWindowOpen, hasAccountsFile: false))
                return ResultErr.CreateFailure(ResultCode.Failure, "Ersteinrichtung gesperrt: " + (blocked ??
                    (!mounted ? "/data ist nicht eingebunden." : "Sie wird nur beim Boot angeboten.")));
        }
        if (read.Value == null)
        {
            NeedsSetup = true;
            return ResultErr.CreateFailure(ResultCode.NotFound, "Noch keine Konten vorhanden. Administrator bei der Anmeldung anlegen.");
        }
        var commands = metadata.ReadText(CommandsFile, allowMissing: true);
        if (!commands.IsOK()) return commands.Status;
        try
        {
            string text = read.Value!;
            int split = text.IndexOf(Separator, StringComparison.Ordinal);
            if (!text.StartsWith(Header, StringComparison.Ordinal) || split < Header.Length) throw new FormatException();
            foreach (string line in text[Header.Length..split].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split('|');
                if (parts.Length != 4 || !Guid.TryParseExact(parts[0], "N", out _) || !ValidName(parts[1]) ||
                    parts[2] is not ("admin" or "user") || !PasswordHasher.IsValid(parts[3]) || accounts.Count >= 32) throw new FormatException();
                foreach (var existing in accounts.Values)
                    if (existing.Id == parts[0]) throw new FormatException();
                accounts.Add(parts[1], new Account(parts[0], parts[1], parts[2] == "admin", parts[3]));
            }
            bool administrator = false;
            foreach (var account in accounts.Values) administrator |= account.Administrator;
            if (!administrator || !Access.Restore(text[(split + Separator.Length)..]).IsOK()) throw new FormatException();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var account in accounts.Values) ids.Add(account.Id);
            if (!Access.ValidateUsers(ids)) throw new FormatException();
            if (commands.Value != null) RestoreCommands(commands.Value);
            storedAccounts = text;
            storedCommands = commands.Value;
            ReconcileRename();
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            Lock();
            return ResultErr.CreateFailure(ResultCode.Failure, "Konten/Rechte fehlen oder sind beschaedigt. Zugriff gesperrt; explizite Recovery erforderlich.");
        }
    }

    /// <summary>Ersteinrichtung wie die Recovery, aber nur solange keine Kontodatei existiert.</summary>
    public Func<Func<ResultErr>> SetupWork(UserSession actor, string name, string password)
    {
        if (!NeedsSetup) return () => FileAccessControl.Denied;
        var work = RecoveryWork(actor, name, password);
        return () =>
        {
            var apply = work();
            return () => StorageLock.Run(() => NeedsSetup ? apply() : FileAccessControl.Denied());
        };
    }

    /// <summary>Eigene Kennwoerter darf jeder angemeldete Benutzer aendern, fremde nur ein Administrator.</summary>
    public Func<Func<ResultErr>> PasswordWork(UserSession actor, string name, string password)
    {
        if (!IsReady || actor.UserId == null || !accounts.TryGetValue(name, out var account) ||
            (account.Id != actor.UserId && !IsAdmin(actor))) return () => FileAccessControl.Denied;
        return () =>
        {
            string encoded = hasher.Hash(password);
            return () => StorageLock.Run(() =>
            {
                if (!IsReady || !accounts.TryGetValue(name, out var current) || !ReferenceEquals(current, account) ||
                    actor.UserId == null || (account.Id != actor.UserId && !IsAdmin(actor))) return FileAccessControl.Denied();
                using var writer = tryBeginWrite?.Invoke();
                if (tryBeginWrite != null && writer == null) return WriteBlocked();
                accounts[name] = account with { PasswordHash = encoded };
                return SaveOrUndo(() => accounts[name] = account);
            });
        };
    }

    /// <summary>Name des angemeldeten Kontos fuer die Seite „Konto“ (#1032); null ohne Anmeldung oder ohne geladene Konten.</summary>
    /// <remarks>Liest wie <see cref="LoginNames"/> ohne Sperre; Lock ersetzt das Woerterbuch nur.</remarks>
    public string? OwnName(UserSession actor) => Own(actor)?.Name;

    /// <summary>Benutzerverzeichnis des angemeldeten Kontos (#1032); null ohne Anmeldung oder ohne geladene Konten.</summary>
    public string? OwnHome(UserSession actor) => Own(actor) is { } account ? Home(account.Name) : null;

    /// <summary>Gesetzt (Kernel): Grund, aus dem ein Umbenennen gerade nicht geht (laufendes Programm, Dateiauftrag), sonst null.</summary>
    /// <remarks>
    /// Wird auf der Hauptschleife vor StorageLock gerufen, wo auch Programme und Dateiauftraege starten; zwischen Pruefung und Umzug
    /// startet deshalb keiner. Ein laufendes Programm haelt Pfade im alten Verzeichnis offen (eingehaengtes ~/Downloads); nach dem Umzug
    /// legte es unter dem alten Namen neue Ordner an. Eine Ausnahme sperrt (fail-closed).
    /// </remarks>
    public Func<string?>? RenameBlockedReason { get; set; }

    /// <summary>Verschiebt ein Verzeichnis; fuer Tests ersetzbar (Fehler beim Umzug und beim Zurueckholen nachstellen).</summary>
    internal Action<string, string> MoveDirectory { get; set; } = (from, to) => StorageLock.Run(() => Directory.Move(from, to));

    /// <summary>Dateidienst ohne Rechtepruefung fuer Einstellungsdateien im Benutzerverzeichnis; fuer Tests ersetzbar.</summary>
    internal Func<string, FileService> HomeFiles { get; set; }

    private Account? Own(UserSession actor)
    {
        if (!IsReady || actor.UserId is not { } id) return null;
        foreach (var account in accounts.Values)
            if (account.Id == id) return account;
        return null;
    }

    /// <summary>
    /// Eigenes Kennwort aendern (#1032): prueft das alte Kennwort im Hintergrund wie <see cref="LoginWork"/> und rechnet den neuen Hash;
    /// die Uebernahme laeuft unter StorageLock wie bei <see cref="PasswordWork"/>.
    /// </summary>
    public Func<Func<ResultErr>> ChangeOwnPasswordWork(UserSession actor, string oldPassword, string newPassword)
    {
        if (Own(actor) is not { } account) return () => FileAccessControl.Denied;
        int generation = actor.Generation;
        return () =>
        {
            if (!PasswordHasher.Verify(oldPassword, account.PasswordHash)) return WrongPassword;
            string encoded;
            try { encoded = hasher.Hash(newPassword); }
            catch (ArgumentException exception)
            {
                string message = exception.Message;
                return () => ResultErr.CreateFailure(ResultCode.InvalidArgument, message);
            }
            return () => StorageLock.Run(() =>
            {
                if (!StillSame(actor, account, generation)) return FileAccessControl.Denied();
                using var writer = tryBeginWrite?.Invoke();
                if (tryBeginWrite != null && writer == null) return WriteBlocked();
                accounts[account.Name] = account with { PasswordHash = encoded };
                return SaveOrUndo(() => accounts[account.Name] = account);
            });
        };
    }

    /// <summary>
    /// Eigenes Konto umbenennen (#1032): Kennwort pruefen im Hintergrund, Umzug des Benutzerverzeichnisses, der Rechte und der Einstellungen
    /// unter StorageLock. Jeder gescheiterte Schritt stellt den alten Stand her; nach Erfolg sind alle Sitzungen des Kontos abgemeldet.
    /// </summary>
    /// <remarks>
    /// Der letzte Schritt (Rueckgabe des zweiten Delegaten) gehoert auf die Hauptschleife (<see cref="RenameBlockedReason"/>). Reihenfolge:
    /// (1) Hintergrundbild in zehos-desktop.conf auf den neuen Pfad, (2) Verzeichnis umbenennen (nie Kopieren und Loeschen), (3) Konto und
    /// Rechte im Speicher umstellen und die Kontendatei speichern. Erst (3) macht den Umzug gueltig; scheitert ein Schritt, werden die
    /// vorigen rueckwaerts zurueckgenommen. Andere Daten tragen den Namen nicht: Rechte, App-Speicher (/save) und Freigaben haengen an der
    /// Kennung, die bleibt.
    /// </remarks>
    public Func<Func<ResultErr>> RenameSelfWork(UserSession actor, string newName, string password)
    {
        if (Own(actor) is not { } account) return () => FileAccessControl.Denied;
        if (CheckNewName(account, newName) is { } rejected) return () => () => rejected;
        int generation = actor.Generation;
        return () =>
        {
            if (!PasswordHasher.Verify(password, account.PasswordHash)) return WrongPassword;
            return () =>
            {
                string? busy;
                try { busy = RenameBlockedReason?.Invoke(); }
                catch (Exception exception) { busy = "Pruefung laufender Programme fehlgeschlagen: " + exception.GetType().Name; }
                if (busy != null) return ResultErr.CreateFailure(ResultCode.Failure, "Umbenennen gerade nicht moeglich: " + busy);
                return StorageLock.Run(() => RenameLocked(actor, account, newName, generation));
            };
        };
    }

    private const string SettingsFile = ProjektZeh.Graphics.DesktopPreferences.FileName;

    private ResultErr RenameLocked(UserSession actor, Account account, string newName, int generation)
    {
        if (!StillSame(actor, account, generation)) return FileAccessControl.Denied();
        if (CheckNewName(account, newName) is { } rejected) return rejected;
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        string oldHome = Home(account.Name), newHome = Home(newName);
        // Offene Ruecknahmen und laufende Kopien tragen Pfade im alten Verzeichnis, die beim Umschluesseln verloren gingen.
        if (Access.HasPendingRevocations || Access.CopiesInto(oldHome))
            return ResultErr.CreateFailure(ResultCode.Failure, "Umbenennen gerade nicht moeglich: Dateivorgaenge sind noch offen. Spaeter erneut versuchen.");

        // Topologie wie bei der Anlage: home und beide Verzeichnisse nur echte Verzeichnisse oder fehlend, nichts ueber Links oder Mounts.
        var homes = DirectoryOrMissing(Path.Combine(Access.RootDirectory, "home"));
        if (!homes.IsOK()) return homes.Status;
        var source = DirectoryOrMissing(oldHome);
        if (!source.IsOK()) return source.Status;
        var target = DirectoryOrMissing(newHome);
        if (!target.IsOK() || target.Value || Access.IsTaken(newHome))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, $"cause='TargetExists' message='Es gibt schon einen Eintrag {newHome}; nichts geaendert.'");
        bool moveHome = source.Value;
        // Review #1032 P2 (b): Ein Mount auf oder unter dem alten Verzeichnis (z. B. ein eingehaengter Ordner) haengt am alten Pfad;
        // nach dem Umbenennen zeigte er ins Leere oder legte den alten Pfad neu an. Der Pfadwaechter prueft nur home und die beiden
        // Verzeichnisse selbst, nicht was darunter eingehaengt ist.
        if (moveHome && (MountBelow?.Invoke(oldHome) ?? MountBelow?.Invoke(newHome)) is { } mount)
            return ResultErr.CreateFailure(ResultCode.Failure, $"Umbenennen gerade nicht moeglich: {mount} ist eingehaengt; nichts geaendert.");

        // Review #1032 P2 (a): Vormerkung vor dem ersten Schreiben im Verzeichnis. Faellt der Strom zwischen Schritt 1 und dem
        // Speichern in Schritt 3 aus, gleicht Load mit ihr ab (ReconcileRename). Ohne Verzeichnis gibt es nichts abzugleichen:
        // Schritt 3 allein ersetzt die Kontendatei als Ganzes.
        if (moveHome)
        {
            var marked = renameMarker.WriteText(RenameMarkerFile, RenameMarkerHeader + account.Id + "|" + account.Name + "|" + newName + "\n");
            if (!marked.IsOK())
            {
                DropRenameMarker();
                return marked;
            }
        }

        // Schritt 1: Hintergrundbild. Die Datei liegt im alten Verzeichnis und zieht in Schritt 2 mit.
        string? settingsBefore = null;
        FileService? settings = null;
        if (moveHome)
        {
            settings = HomeFiles(oldHome);
            var read = settings.ReadText(SettingsFile, allowMissing: true);
            if (!read.IsOK()) return Unmarked(read.Status);
            if (read.Value != null)
            {
                var rebased = ProjektZeh.Graphics.DesktopSettings.RebaseImage(read.Value, oldHome, newHome, Access.Comparison);
                if (!rebased.IsOK()) return Unmarked(rebased.Status);
                if (rebased.Value != null)
                {
                    var written = settings.WriteText(SettingsFile, rebased.Value, FileService.MaximumTextLength, out ReplaceState state);
                    if (!written.IsOK() && state != ReplaceState.Committed)
                    {
                        if (state != ReplaceState.Unchanged) RestoreSettings(settings, read.Value);
                        return Unmarked(written);
                    }
                    settingsBefore = read.Value;
                }
            }
        }

        // Schritt 2: Verzeichnis umbenennen.
        if (moveHome)
        {
            try { MoveDirectory(oldHome, newHome); }
            catch (Exception exception) when (FileErrors.IsFileError(exception))
            {
                string undone = settingsBefore == null ? "" : RestoreSettings(settings!, settingsBefore);
                DropRenameMarker();
                return ResultErr.CreateFailure(ResultCode.Failure,
                    $"cause='HomeMoveFailed' message='Verzeichnis nicht umbenannt ({exception.GetType().Name}); nichts geaendert.{undone}'");
            }
        }

        // Schritt 3: Konto und Rechte umstellen und speichern; erst das macht den Umzug gueltig.
        string? fileBefore = storedAccounts;
        accounts.Remove(account.Name);
        accounts.Add(newName, account with { Name = newName });
        Action undoRights = Access.MoveTree(oldHome, newHome);
        var saved = Save();
        if (!saved.IsOK())
        {
            // Sauber gescheitert (Verwaltung offen): Speicher zuruecknehmen. Sonst hat Save gesperrt; dann zaehlt, was auf der Platte steht.
            bool unchanged = Access.IsReady;
            if (unchanged)
            {
                undoRights();
                accounts.Remove(newName);
                accounts.Add(account.Name, account);
            }
            else
            {
                var read = metadata.ReadText(MetadataFile, allowMissing: true, MaximumMetadataLength);
                unchanged = read.IsOK() && string.Equals(read.Value, fileBefore, StringComparison.Ordinal);
            }
            if (!unchanged)
                return ResultErr.CreateFailure(saved.Code, saved.Message +
                    $" Kontendatei unklar; das Verzeichnis liegt unter {(moveHome ? newHome : oldHome)}. Konten gesperrt, Recovery noetig.");
            if (moveHome)
            {
                try { MoveDirectory(newHome, oldHome); }
                catch (Exception exception) when (FileErrors.IsFileError(exception))
                {
                    // Die Kontendatei nennt weiter den alten Namen, das Verzeichnis liegt unter dem neuen: Daten bleiben, aber nicht erreichbar.
                    Lock();
                    return ResultErr.CreateFailure(ResultCode.Failure, saved.Message +
                        $" Zurueckbenennen gescheitert ({exception.GetType().Name}); Daten liegen unter {newHome}. Konten gesperrt.");
                }
                if (settingsBefore != null)
                {
                    string undone = RestoreSettings(HomeFiles(oldHome), settingsBefore);
                    DropRenameMarker();
                    return ResultErr.CreateFailure(saved.Code, saved.Message + undone);
                }
            }
            DropRenameMarker();
            return saved;
        }
        // Gespeichert: Die Kontendatei nennt den neuen Namen. Bleibt die Vormerkung liegen (Loeschen scheitert), erkennt Load das.
        DropRenameMarker();

        // Alle Sitzungen dieses Kontos tragen Name und Verzeichnis von vorher.
        lock (sessions)
            foreach (var session in sessions)
                if (session.UserId == account.Id) session.Logout();
        if (actor.UserId == account.Id) actor.Logout();
        return ResultErr.CreateSuccess();
    }

    /// <summary>Vormerkung eines Umbenennens (Review #1032 P2 a) neben der Kontendatei: Kennung, alter und neuer Name.</summary>
    internal const string RenameMarkerFile = ".zehos-rename.pending";
    private const string RenameMarkerHeader = "ZEHOS-RENAME-1\n";

    /// <summary>Gesetzt (Kernel): erster Mountpunkt auf oder unter dem Pfad, sonst null. Nur unter StorageLock.</summary>
    public Func<string, string?>? MountBelow { get; set; }

    private ResultErr Unmarked(ResultErr result)
    {
        DropRenameMarker();
        return result;
    }

    /// <summary>Scheitert das Loeschen, bleibt die Vormerkung; Load gleicht sie dann gegen den gespeicherten Stand ab (harmlos).</summary>
    private void DropRenameMarker() => renameMarker.DeleteFile(RenameMarkerFile);

    /// <summary>
    /// Review #1032 P2 (a), beim Laden nach Stromausfall: Massgeblich ist die Kontendatei. Nennt sie fuer die Kennung schon den neuen
    /// Namen, war das Umbenennen fertig. Nennt sie den alten, wird zurueckgerollt: das Verzeichnis unter dem neuen Namen wieder unter
    /// den alten (nur wenn der alte fehlt und kein Recht am neuen Pfad haengt) und das Hintergrundbild zurueck auf den alten Pfad.
    /// Liegen beide Verzeichnisse vor, bleibt alles stehen: Das FAT-Umbenennen in Cosmos legt erst den neuen Eintrag an und loescht
    /// dann den alten (FatInodeOperations.Rename); nach Ausfall dazwischen zeigen beide auf dieselben Cluster, und Loeschen eines der
    /// beiden zerstoerte die Daten. Die Vormerkung bleibt dann fuer die Hand des Administrators liegen, RenameNotice warnt davor, und
    /// ein neues Umbenennen auf den Namen scheitert an der Zielpruefung. Bleibt die Vormerkung aus anderem Grund liegen (Sperre,
    /// E/A-Fehler), steht der Grund ebenfalls in RenameNotice. Nur unter StorageLock, nach erfolgreichem Laden.
    /// </summary>
    private void ReconcileRename()
    {
        RenameNotice = null;
        var read = renameMarker.ReadText(RenameMarkerFile, allowMissing: true);
        if (!read.IsOK())
        {
            RenameNotice = $"Vormerkung {RenameMarkerFile} nicht lesbar ({read.Status.Message}); Umbenennen nicht abgeglichen.";
            return;
        }
        if (read.Value == null) return;
        string[] parts = read.Value.StartsWith(RenameMarkerHeader, StringComparison.Ordinal)
            ? read.Value[RenameMarkerHeader.Length..].TrimEnd('\n').Split('|') : [];
        Account? account = null;
        if (parts.Length == 3 && ValidName(parts[1]) && ValidName(parts[2]))
            foreach (var candidate in accounts.Values)
                if (candidate.Id == parts[0]) account = candidate;
        if (account == null || !string.Equals(account.Name, parts[1], StringComparison.Ordinal))
        {
            // Unlesbar, Konto weg oder schon unter dem neuen Namen gespeichert: nichts zurueckzunehmen.
            DropRenameMarker();
            return;
        }
        string oldHome = Home(parts[1]), newHome = Home(parts[2]);
        string pending = $"Umbenennen {parts[1]} -> {parts[2]} nicht abgeglichen";
        // Review #1032 P3: dieselben Sperren wie jede andere Mutation; der Abgleich holt das beim naechsten Laden nach.
        if (MutationBlocked() is { } blocked)
        {
            RenameNotice = $"{pending}: {blocked}";
            return;
        }
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null)
        {
            RenameNotice = pending + ": Schreiben gerade gesperrt; naechstes Laden versucht es erneut.";
            return;
        }
        var source = DirectoryOrMissing(oldHome);
        var target = DirectoryOrMissing(newHome);
        if (!source.IsOK() || !target.IsOK())
        {
            RenameNotice = $"{pending}: {(source.IsOK() ? target.Status.Message : source.Status.Message)}";
            return;
        }
        if (source.Value && target.Value)
        {
            // Review #1032 P2: Auf FAT ist das kein Doppel, sondern ein zweiter Verzeichniseintrag auf dieselben Cluster. Loeschen
            // eines der beiden Namen gibt die Cluster frei und zerstoert die Daten des Kontos. Ohne Cosmos-Funktion, die nur einen
            // Eintrag entfernt, ohne Cluster freizugeben, gibt es keine sichere Aufloesung; deshalb nur laut melden.
            RenameNotice = $"{oldHome} und {newHome} sind nach einem Stromausfall beim Umbenennen moeglicherweise DERSELBE Ordner " +
                $"(FAT-Alias, Konto {parts[1]}). {newHome} NICHT loeschen und nicht leeren: das loescht die Daten von {parts[1]}. " +
                $"Vormerkung {RenameMarkerFile} bleibt; Aufloesung nur von Hand nach Sicherung.";
            return;
        }
        if (target.Value)
        {
            if (Access.IsTaken(newHome) || MountBelow?.Invoke(newHome) != null)
            {
                RenameNotice = $"{pending}: {newHome} ist vergeben oder eingehaengt; Daten von {parts[1]} liegen unter {newHome}.";
                return;
            }
            try { MoveDirectory(newHome, oldHome); }
            catch (Exception exception) when (FileErrors.IsFileError(exception))
            {
                RenameNotice = $"{pending}: Zurueckbenennen gescheitert ({exception.GetType().Name}); Daten von {parts[1]} liegen unter {newHome}.";
                return;
            }
        }
        else if (!source.Value)
        {
            DropRenameMarker();
            return;
        }
        // Schritt 1 zuruecknehmen; RebaseImage aendert nur ein Bild, das unter dem neuen Pfad liegt.
        var settings = HomeFiles(oldHome);
        var text = settings.ReadText(SettingsFile, allowMissing: true);
        string? failed = text.IsOK() ? null : text.Status.Message;
        if (failed == null && text.Value != null)
        {
            var rebased = ProjektZeh.Graphics.DesktopSettings.RebaseImage(text.Value, newHome, oldHome, Access.Comparison);
            if (rebased.IsOK() && rebased.Value != null && settings.WriteText(SettingsFile, rebased.Value) is { } written && !written.IsOK())
                failed = written.Message;
        }
        if (failed != null)
        {
            RenameNotice = $"{pending}: zehos-desktop.conf von {parts[1]} nicht zurueckgesetzt ({failed}); Daten liegen unter {oldHome}.";
            return;
        }
        DropRenameMarker();
    }

    /// <summary>
    /// Review #1032 P2: Ergebnis des letzten Abgleichs, wenn eine Vormerkung offen bleibt (sonst null). Der Kernel schreibt es nach
    /// jedem Laden als Fehler ins Systemprotokoll, beim Boot zusaetzlich auf die Konsole; `user list` zeigt es Administratoren.
    /// </summary>
    public string? RenameNotice { get; private set; }

    /// <summary>Schreibt die alte Einstellungsdatei zurueck; liefert einen Zusatz fuer die Meldung, wenn das nicht gelingt.</summary>
    private static string RestoreSettings(FileService settings, string text) =>
        settings.WriteText(SettingsFile, text).IsOK() ? "" :
            " Hinweis: zehos-desktop.conf zeigt auf den neuen Pfad; das eigene Hintergrundbild muss neu gewaehlt werden.";

    private bool StillSame(UserSession actor, Account account, int generation) =>
        IsReady && actor.UserId == account.Id && actor.Generation == generation &&
        accounts.TryGetValue(account.Name, out var current) && ReferenceEquals(current, account);

    /// <summary>Gueltig, nicht vergeben (ohne Ruecksicht auf Gross-/Kleinschreibung wie bei der Anlage), Platz fuer das Konto.</summary>
    private ResultErr? CheckNewName(Account account, string newName)
    {
        if (!ValidName(newName))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Ungueltiger Name: 1 bis 32 Zeichen aus A-Z, a-z, 0-9, _ und -.");
        if (string.Equals(newName, account.Name, StringComparison.OrdinalIgnoreCase))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Der neue Name muss sich nicht nur in Gross-/Kleinschreibung unterscheiden.");
        if (accounts.ContainsKey(newName))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Der Name ist schon vergeben.");
        return null;
    }

    private static ResultErr WrongPassword() => ResultErr.CreateFailure(ResultCode.Failure, "Kennwort falsch; nichts geaendert.");

    /// <summary>Loescht ein fremdes Konto; seine Eintraege gehen an den ausfuehrenden Administrator.</summary>
    public ResultErr DeleteUser(UserSession actor, string name) => StorageLock.Run(() =>
    {
        if (!IsAdmin(actor) || !accounts.TryGetValue(name, out var target)) return FileAccessControl.Denied();
        // Der Ausfuehrende ist selbst Administrator; damit bleibt immer mindestens einer erhalten.
        if (target.Id == actor.UserId)
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Das eigene Konto kann nicht geloescht werden.");
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        accounts.Remove(name);
        Action restoreRights = Access.RemoveUser(target.Id, actor.UserId!);
        var saved = SaveOrUndo(() => { accounts.Add(target.Name, target); restoreRights(); });
        // Ohne gespeicherte Loeschung gibt es das Konto weiter, dann bleibt es auch angemeldet.
        if (!saved.IsOK()) return saved;
        lock (sessions)
            foreach (var session in sessions)
                if (session.UserId == target.Id) session.Logout();
        return saved;
    });

    /// <summary>Konten fuer die Seite „Benutzer“ (Bedienbarkeit S2): leer ohne Administrator, sortiert wie <see cref="LoginNames"/>.</summary>
    /// <remarks>Liest wie LoginNames ohne Sperre; Lock ersetzt das Woerterbuch nur.</remarks>
    public AccountInfo[] Accounts(UserSession actor)
    {
        if (!IsAdmin(actor)) return [];
        var current = accounts;
        var result = new List<AccountInfo>(current.Count);
        foreach (var account in current.Values) result.Add(new(account.Name, account.Administrator, account.Id == actor.UserId));
        result.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return result.ToArray();
    }

    /// <summary>
    /// Aendert die Rolle eines fremden Kontos (Bedienbarkeit S2). Abgelehnt: kein Administrator, unbekannter Name, eigenes Konto.
    /// Alle Sitzungen des Kontos (auch Terminalansichten) werden abgemeldet, damit keine Sitzung mit der alten Rolle weiterlaeuft.
    /// Gespeichert mit SaveOrUndo wie DeleteUser.
    /// </summary>
    public ResultErr SetRole(UserSession actor, string name, bool administrator) => StorageLock.Run(() =>
    {
        if (!IsAdmin(actor) || !accounts.TryGetValue(name, out var target)) return FileAccessControl.Denied();
        // Der Ausfuehrende ist selbst Administrator und darf sich nicht herabstufen; damit bleibt immer mindestens einer erhalten.
        if (target.Id == actor.UserId)
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Die eigene Rolle kann nicht geaendert werden.");
        if (target.Administrator == administrator) return ResultErr.CreateSuccess();
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        accounts[target.Name] = target with { Administrator = administrator };
        var saved = SaveOrUndo(() => accounts[target.Name] = target);
        // Ohne gespeicherte Aenderung gilt die alte Rolle weiter, dann bleiben die Sitzungen angemeldet.
        if (!saved.IsOK()) return saved;
        lock (sessions)
            foreach (var session in sessions)
                if (session.UserId == target.Id) session.Logout();
        return saved;
    });

    /// <summary>
    /// Prueft die Befehlstabelle. Ohne geladene Konten bleiben Einrichtung, Recovery und Energieaktionen erreichbar;
    /// die Befehle selbst pruefen dann weiterhin ihre eigenen Voraussetzungen.
    /// </summary>
    public ResultErr Authorize(UserSession actor, string command)
    {
        if (!IsReady || !administratorCommands.TryGetValue(command, out bool administrator) || !administrator || IsAdmin(actor))
            return ResultErr.CreateSuccess();
        return ResultErr.CreateFailure(ResultCode.Failure, $"{command}: Zugriff verweigert, nur fuer Administratoren.");
    }

    public ResultErr SetCommandAccess(UserSession actor, string command, bool administrator) => StorageLock.Run(() =>
    {
        if (!IsAdmin(actor)) return FileAccessControl.Denied();
        foreach (string fixedCommand in UnrestrictableCommands)
            if (string.Equals(fixedCommand, command, StringComparison.OrdinalIgnoreCase))
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, $"{command} bleibt fest geregelt.");
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        bool known = administratorCommands.TryGetValue(command, out bool previous);
        administratorCommands[command] = administrator;
        var saved = SaveCommands();
        if (saved.IsOK() || !Access.IsReady) return saved;
        if (known) administratorCommands[command] = previous;
        else administratorCommands.Remove(command);
        return saved;
    });

    public Func<ResultErr> PrepareLogin(UserSession session, string name, string password)
        => LoginWork(session, name, password)();

    public Func<Func<ResultErr>> LoginWork(UserSession session, string name, string password)
    {
        Account? account = null;
        if (IsReady) accounts.TryGetValue(name, out account);
        // Ein zwischenzeitliches An- oder Abmelden, etwa ueber das Desktopmenue, darf nicht nachtraeglich ueberschrieben werden.
        int generation = session.Generation;
        return () =>
        {
            // Unbekannte Namen rechnen gleich lange, damit die Antwortzeit keine Kontonamen verraet.
            bool matches = PasswordHasher.Verify(password, account?.PasswordHash ?? UnknownAccountHash);
            bool valid = account != null && matches;
            return () => StorageLock.Run(() =>
            {
                if (!valid || !IsReady || !accounts.TryGetValue(name, out var current) || !ReferenceEquals(current, account) ||
                    session.Generation != generation) return FileAccessControl.Denied();
                session.Login(account!.Id, account.Name, account.Administrator, Home(account.Name));
                return ResultErr.CreateSuccess();
            });
        };
    }

    public Func<ResultErr> PrepareCreateUser(UserSession actor, string name, bool administrator, string password)
        => CreateUserWork(actor, name, administrator, password)();

    public Func<Func<ResultErr>> CreateUserWork(UserSession actor, string name, bool administrator, string password)
    {
        if (!IsAdmin(actor) || !ValidName(name) || accounts.ContainsKey(name) || accounts.Count >= 32)
            return () => FileAccessControl.Denied;
        return () =>
        {
            string encoded = hasher.Hash(password);
            return () => StorageLock.Run(() =>
            {
            // Erst Rechte und Kontozustand erneut pruefen (ohne Dateisystemzugriff), dann die Home-Topologie vor jeder
            // Pruefung mit System.IO (folgt Links) und vor dem Speichern.
            if (!IsAdmin(actor) || accounts.ContainsKey(name) || accounts.Count >= 32)
                return FileAccessControl.Denied();
            using var writer = tryBeginWrite?.Invoke();
            if (tryBeginWrite != null && writer == null) return WriteBlocked();
            var topology = CheckHomeTopology(name);
            if (!topology.IsOK()) return topology;
            if (StorageLock.Run(() => Directory.Exists(Home(name))) || StorageLock.Run(() => File.Exists(Home(name))) || Access.IsTaken(Home(name))) return FileAccessControl.Denied();
            var account = new Account(Guid.NewGuid().ToString("N"), name, administrator, encoded);
            accounts.Add(name, account);
            var orphan = Access.Assign(Home(name), account.Id);
            void Undo() { accounts.Remove(name); Access.Unassign(Home(name), orphan); }
            var saved = SaveOrUndo(Undo);
            if (!saved.IsOK()) return saved;
            var created = CreateHome(name);
            if (created.IsOK() || !Access.IsReady) return created;
            // Das Konto steht schon in der Datei, nur sein Ordner fehlt (voller Datentraeger): wieder entfernen; gelingt das nicht, sperren.
            Undo();
            if (!Save().IsOK()) Lock();
            return created;
            });
        };
    }

    public Func<ResultErr> PrepareRecovery(UserSession actor, string name, string password)
        => RecoveryWork(actor, name, password)();

    public Func<Func<ResultErr>> RecoveryWork(UserSession actor, string name, string password)
    {
        if (!ValidName(name)) return () => FileAccessControl.Denied;
        return () =>
        {
            string encoded = hasher.Hash(password);
            return () => StorageLock.Run(() =>
            {
            // Vor jeder Mutation, auch wenn die Platte erst nach dem Boot (disk use) eingebunden wurde.
            using var writer = tryBeginWrite?.Invoke();
            if (tryBeginWrite != null && writer == null) return WriteBlocked();
            string? blocked = MutationBlocked();
            if (blocked != null) return ResultErr.CreateFailure(ResultCode.Failure, "Konten gesperrt: " + blocked);
            string metadataPath = Path.Combine(securityDirectory, MetadataFile);
            string recoveredPath = Path.Combine(securityDirectory, $".zehos-security-recovery-{Guid.NewGuid():N}.db");
            // Quelle, Ziel und Home-Topologie vor jeder Mutation pruefen (Etappe 3): nichts verschieben oder speichern,
            // wenn ein Teil davon ueber einen Symlink oder einen fremden Mount liefe.
            foreach (var guarded in new[] { Access.Guard(metadataPath, creating: true), Access.Guard(recoveredPath, creating: true), CheckHomeTopology(name) })
                if (!guarded.IsOK()) return guarded;
            if (StorageLock.Run(() => File.Exists(metadataPath)))
            {
                try
                {
                    // Auch beliebig beschaedigte Metadaten ohne das Shell-Textlimit erhalten.
                    StorageLock.Run(() => File.Move(metadataPath, recoveredPath, false));
                }
                catch (Exception exception) when (FileErrors.IsFileError(exception))
                { return ResultErr.CreateFromException(exception); }
            }
            Lock();
            Access.Initialize();
            var account = new Account(Guid.NewGuid().ToString("N"), name, true, encoded);
            accounts.Add(name, account);
            Access.Assign(Access.RootDirectory, account.Id);
            Access.Grant(Access.RootDirectory, "*", FilePermission.Read);
            string homes = Path.Combine(Access.RootDirectory, "home");
            Access.Assign(homes, account.Id);
            Access.Grant(homes, "*", FilePermission.Read);
            Access.Assign(Home(name), account.Id);
            var saved = Save();
            if (saved.IsOK()) saved = SaveCommands();
            // Die alte Datei ist schon beiseitegelegt: Hier gibt es keinen Stand, zu dem man zurueck koennte.
            if (!saved.IsOK()) { Lock(); return saved; }
            var created = CreateHome(name);
            if (!created.IsOK()) { Lock(); return created; }
            actor.Login(account.Id, name, true, Home(name));
            return ResultErr.CreateSuccess();
            });
        };
    }

    public ResultErr Grant(UserSession actor, string path, string name, FilePermission permission) => StorageLock.Run(() =>
    {
        if (!IsReady || actor.UserId == null || (!IsAdmin(actor) && !Access.IsOwner(path, actor.UserId)) ||
            !Access.Contains(path) || !accounts.TryGetValue(name, out var target)) return FileAccessControl.Denied();
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        var previous = Access.Grant(path, target.Id, permission);
        return SaveOrUndo(() => Access.Grant(path, target.Id, previous));
    });

    public ResultErr Adopt(UserSession actor, string path, string ownerName) => StorageLock.Run(() =>
    {
        if (!IsAdmin(actor) || !Access.IsManagedPath(path) || Access.Contains(path) || !accounts.TryGetValue(ownerName, out var owner)) return FileAccessControl.Denied();
        using var writer = tryBeginWrite?.Invoke();
        if (tryBeginWrite != null && writer == null) return WriteBlocked();
        try { _ = StorageLock.Run(() => File.GetAttributes(path)); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultErr.CreateFromException(exception); }
        Access.Assign(path, owner.Id);
        return SaveOrUndo(() => Access.Unassign(path));
    });

    private bool IsCurrentAccount(UserSession session)
    {
        foreach (var account in accounts.Values)
            if (account.Id == session.UserId) return account.Administrator == session.IsAdministrator;
        return false;
    }

    private bool IsAccountHome(string path, string id)
    {
        foreach (var account in accounts.Values)
            if (account.Id == id) return string.Equals(path, Home(account.Name), Access.Comparison);
        return false;
    }

    public bool IsAdmin(UserSession actor) => IsReady && actor.IsAdministrator && actor.UserId != null;

    public string[] ListUsers(UserSession actor)
    {
        if (!IsAdmin(actor)) return [];
        var result = new List<string>();
        foreach (var account in accounts.Values) result.Add($"{account.Name} {account.Id} {(account.Administrator ? "admin" : "user")}");
        if (RenameNotice != null) result.Add("WARNUNG: " + RenameNotice);
        return result.ToArray();
    }

    /// <summary>Kontonamen fuer die Auswahl im Anmeldefenster, ohne Anmeldung lesbar; keine Ids, keine Rollen.</summary>
    /// <remarks>
    /// Entscheidung E1 des Anmeldebildschirm-Plans: Am Desktop entfaellt damit der Schutz vor dem Erraten von Namen, den
    /// LoginWork fuer die Textshell weiter bietet. Liest wie die Hauptschleife ohne Sperre; Lock ersetzt das Woerterbuch nur.
    /// </remarks>
    public string[] LoginNames()
    {
        if (!IsReady) return [];
        var current = accounts;
        var names = new List<string>(current.Count);
        foreach (var account in current.Values) names.Add(account.Name);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names.ToArray();
    }

    /// <summary>Ob dieses Konto den Muenzwurf anbieten darf (E3 b: kein Administrator).</summary>
    public bool AllowsCoinLogin(string name) => IsReady && accounts.TryGetValue(name, out var account) && !account.Administrator;

    /// <summary>Meldet nach gewonnenem Muenzwurf ohne Kennwort an; verweigert alles, was AllowsCoinLogin verweigert.</summary>
    /// <remarks>Wie der letzte Schritt von LoginWork unter StorageLock, damit ein gleichzeitiges Sperren oder Loeschen gewinnt.</remarks>
    public ResultErr CoinLogin(UserSession session, string name) => StorageLock.Run(() =>
    {
        if (session.UserId != null || !AllowsCoinLogin(name) || !accounts.TryGetValue(name, out var account)) return FileAccessControl.Denied();
        session.Login(account.Id, account.Name, account.Administrator, Home(account.Name));
        return ResultErr.CreateSuccess();
    });

    /// <summary>
    /// Kurzer Grund fuer die Anzeige gesperrter Konten, einmal je Load/Lock ausgewertet (kein Speichersperre-Zugriff je Bild).
    /// Er leitet sich vom Einbindezustand ab, nicht von der Ursache der Sperre: Ist /data nicht eingebunden (Laufwerk fehlt,
    /// <c>disk unmount</c>, Einbinden gescheitert, mehrdeutige Platte), steht das so da; die genaue Ursache nennen <c>log</c>
    /// und die Ergebniszeile von Load. Sonst bleibt die ausdrueckliche Recovery der Weg. Hoechstens 42 Zeichen, die Breite
    /// des Anmeldefensters im Gast (680 px bei 16 px Glyphbreite, Gastfoto).
    /// </summary>
    public string LockedReason => lockedReason ??= IsDataMounted()
        ? "Konten fehlen/defekt: Recovery-Build."
        : "Datenlaufwerk /data nicht eingebunden.";

    private string? lockedReason;

    public void Lock() => StorageLock.Run(() =>
    {
        lockedReason = null;
        Access.Lock();
        accounts = new(StringComparer.OrdinalIgnoreCase);
        var commands = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string command in AdministrativeCommands) commands[command] = true;
        administratorCommands = commands;
        lock (sessions)
            foreach (var session in sessions) session.Logout();
    });

    private static ResultErr WriteBlocked() => ResultErr.CreateFailure(ResultCode.Failure, MigrationWriteGate.BusyMessage);

    /// <summary>Speichert; blieb die Datei nachweislich unveraendert (Save hat nicht gesperrt), nimmt <paramref name="undo"/> die Aenderung zurueck.</summary>
    private ResultErr SaveOrUndo(Action undo)
    {
        var saved = Save();
        if (!saved.IsOK() && Access.IsReady) undo();
        return saved;
    }

    /// <summary>
    /// Ein Fehler sperrt, ausser die gespeicherte Datei ist nachweislich noch die alte (<see cref="WriteFailed"/>). Dann liefert Save
    /// <see cref="FileAccessControl.UnsavedMessage"/>, und der Aufrufer muss seine Aenderung im Speicher zuruecknehmen.
    /// </summary>
    /// <param name="lockOnWriteFailure">
    /// false nur fuer <see cref="FileAccessControl.PersistAdopted"/>: Scheitert das Schreiben, bleibt die Verwaltung offen. Der Aufrufer
    /// nimmt seine Aenderung im Speicher zurueck, so steht dort wieder der zuletzt gespeicherte Stand. Sonst koennte ein Programm, das
    /// die Platte fuellt, ueber die Zuordnung seiner Dateien alle Konten bis zum Neustart sperren. Vorausgesetzt ist, dass ein
    /// gescheitertes WriteText die vorhandene Datei laesst, wie sie war (Ersetzen mit Sicherung im Dateidienst).
    /// Review #862, Befund 4: Das gilt nur fuer <see cref="ReplaceState.Unchanged"/>. Ist die neue Datei schon aktiv und scheiterte nur
    /// das Loeschen der Sicherung (<see cref="ReplaceState.Committed"/>), stimmen Speicher und Platte ueberein: Save meldet Erfolg, die
    /// Aenderung bleibt (zurueck bleibt eine verwaiste .zehos-*.bak mit dem Altstand). Ist der Stand unklar (<see cref="ReplaceState.Unclear"/>,
    /// die Kontendatei kann fehlen), sperrt Save immer; die Meldung nennt den Pfad der Sicherung.
    /// </param>
    private ResultErr Save(bool lockOnWriteFailure = true) => StorageLock.Run(() =>
    {
        var text = ComposeMetadata();
        // Vorab pruefen: Die gespeicherte Datei bleibt unveraendert, der Aufrufer verwirft nur seine Aenderung.
        if (text.Length > MaximumMetadataLength) return ResultErr.CreateFailure(ResultCode.Failure, FileAccessControl.FullMessage);
        string content = text.ToString();
        var result = metadata.WriteText(MetadataFile, content, MaximumMetadataLength, out ReplaceState state);
        if (!result.IsOK() && state != ReplaceState.Committed)
        {
            if (lockOnWriteFailure) return WriteFailed(result, state, MetadataFile, storedAccounts, MaximumMetadataLength);
            if (state == ReplaceState.Unclear) Lock();
            return result;
        }
        storedAccounts = content;
        Access.MarkSaved();
        NeedsSetup = false;
        Saved?.Invoke();
        return ResultErr.CreateSuccess();
    });

    // Inhalt der Kontendatei wie gespeichert; nur unter StorageLock.
    private StringBuilder ComposeMetadata()
    {
        var text = new StringBuilder(Header);
        foreach (var account in accounts.Values)
            text.Append(account.Id).Append('|').Append(account.Name).Append('|').Append(account.Administrator ? "admin" : "user").Append('|').Append(account.PasswordHash).Append('\n');
        return text.Append(Separator).Append(Access.Serialize());
    }

    /// <summary>
    /// Sauber gescheitert ist ein Speichern nur, wenn der Dateidienst das Ziel als unveraendert meldet (Temp anlegen, schreiben, spuelen,
    /// Laenge, Sicherung nicht begonnen oder zurueckbenannt) und die Datei beim Nachlesen genau den zuletzt gespeicherten Inhalt hat. Das
    /// Nachlesen faengt auch, was der Dateidienst nicht sieht: File.Move weicht unter Cosmos nach gescheitertem Umbenennen auf Kopieren
    /// aus, und ext2 kuerzt auf vollem Datentraeger still. Alles andere sperrt.
    /// </summary>
    private ResultErr WriteFailed(ResultErr result, ReplaceState state, string file, string? stored, int maximumLength)
    {
        if (state == ReplaceState.Unchanged)
        {
            var read = metadata.ReadText(file, allowMissing: true, maximumLength);
            if (read.IsOK() && string.Equals(read.Value, stored, StringComparison.Ordinal))
                return ResultErr.CreateFailure(ResultCode.Failure,
                    $"{FileAccessControl.UnsavedMessage} Ursache: {FileAccessControl.SplitCause(result.Message).Text}");
        }
        Lock();
        return result;
    }

    private ResultErr SaveCommands()
    {
        var text = new StringBuilder(CommandsHeader);
        foreach (var entry in administratorCommands) text.Append(entry.Key).Append('|').Append(entry.Value ? "admin" : "*").Append('\n');
        string content = text.ToString();
        var result = metadata.WriteText(CommandsFile, content, FileService.MaximumTextLength, out ReplaceState state);
        if (!result.IsOK() && state != ReplaceState.Committed)
            return WriteFailed(result, state, CommandsFile, storedCommands, FileService.MaximumTextLength);
        storedCommands = content;
        return ResultErr.CreateSuccess();
    }

    private void RestoreCommands(string text)
    {
        if (!text.StartsWith(CommandsHeader, StringComparison.Ordinal)) throw new FormatException();
        foreach (string line in text[CommandsHeader.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|');
            if (parts.Length != 2 || !ValidName(parts[0]) || parts[1] is not ("admin" or "*")) throw new FormatException();
            administratorCommands[parts[0]] = parts[1] == "admin";
        }
    }

    private string Home(string name) => Path.Combine(Access.RootDirectory, "home", name);

    /// <summary>home und home/&lt;name&gt; duerfen nur fehlen oder echte Verzeichnisse im Mount der Wurzel sein.</summary>
    private ResultErr CheckHomeTopology(string name)
    {
        var homes = DirectoryOrMissing(Path.Combine(Access.RootDirectory, "home"));
        if (!homes.IsOK()) return homes.Status;
        // Fehlt home, entstehen beide Stufen neu; CreateHome prueft jede Stufe vor dem Anlegen erneut.
        if (!homes.Value) return ResultErr.CreateSuccess();
        var home = DirectoryOrMissing(Home(name));
        return home.IsOK() ? ResultErr.CreateSuccess() : home.Status;
    }

    /// <summary>
    /// Nach dem Pfadwaechter: true fuer ein Verzeichnis, false fuer einen wirklich fehlenden Eintrag. Eine Datei oder ein
    /// anderer Eintrag an dieser Stelle wird abgelehnt; echte E/A-Fehler werden weitergegeben, nicht als "fehlt" gewertet.
    /// </summary>
    private ResultObject<bool> DirectoryOrMissing(string path)
    {
        var guarded = Access.Guard(path, creating: true);
        if (!guarded.IsOK()) return ResultObjectFactory.CreateFailure<bool>(guarded);
        try
        {
            return (StorageLock.Run(() => File.GetAttributes(path)) & FileAttributes.Directory) != 0
                ? ResultObjectFactory.CreateSuccess(true)
                : ResultObjectFactory.CreateFailure<bool>(ResultCode.Failure, $"cause='HomeNotDirectory' message='Kein Verzeichnis: {path}'");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ResultObjectFactory.CreateSuccess(false);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<bool>(exception);
        }
    }

    /// <summary>Legt home und home/&lt;name&gt; stufenweise an, jede Stufe erst nach dem Pfadwaechter.</summary>
    private ResultErr CreateHome(string name)
    {
        try
        {
            foreach (string directory in new[] { Path.Combine(Access.RootDirectory, "home"), Home(name) })
            {
                var guarded = Access.Guard(directory, creating: true);
                if (!guarded.IsOK()) { Lock(); return guarded; }
                StorageLock.Run(() => Directory.CreateDirectory(directory));
            }

            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultErr.CreateFromException(exception); }
    }

    internal static bool ValidName(string name)
    {
        if (name.Length is < 1 or > 32) return false;
        foreach (char character in name)
            if (!(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-')) return false;
        return true;
    }
}

/// <summary>Ein Konto, wie die Seite „Benutzer“ es zeigt; IsSelf = das Konto des Ausfuehrenden.</summary>
internal readonly record struct AccountInfo(string Name, bool Administrator, bool IsSelf);
