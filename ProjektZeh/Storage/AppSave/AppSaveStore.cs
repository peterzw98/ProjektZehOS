using System;
using System.Collections.Generic;
using System.IO;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Storage.AppSave;

/// <summary>WASI-Fehlernummern (wasi_snapshot_preview1), die der App-Speicher meldet.</summary>
internal static class AppSaveErrno
{
    public const int Success = 0, Access = 2, BadFile = 8, Busy = 10, Exists = 20, FileTooLarge = 22, Invalid = 28, Io = 29,
        IsDirectory = 31, TooManyFiles = 33, NotFound = 44, NoSpace = 51, NotDirectory = 54, NotEmpty = 55;
}

/// <summary>Grenzen je App und Konto (Spec 2026-11-17-app-storage-13-4.md §1).</summary>
internal sealed record AppSaveLimits(long TotalBytes = 64L * 1024 * 1024, int Entries = 1024, int FileBytes = 16 * 1024 * 1024,
    int BufferBytes = 16 * 1024 * 1024, int WritableFiles = 8);

/// <summary>
/// Schreibender App-Speicher /save einer App-Instanz (Etappe 13.4). Plattformunabhaengig; der Kernel bindet ihn an die
/// WASI-Hostfunktionen. Jede geoeffnete Datei liegt vollstaendig im Speicher und wird bei Sync bzw. Close als Ganzes ueber
/// <see cref="FileService.WriteBytes"/> (Temp + Rename mit Sicherung) ersetzt; so bleibt nach einem Abbruch die alte oder
/// die neue Fassung, nie eine halbe. Alle Ergebnisse sind WASI-Fehlernummern, nie Ausnahmen.
/// </summary>
internal sealed class AppSaveStore
{
    private sealed class Entry(string path, bool directory, bool writable)
    {
        // Review #862 Befund 8: Ein offenes Handle gehoert zur Datei, nicht zum Namen. Rename fuehrt den Pfad nach, Unlink
        // (oder ein Ersetzen per Rename) trennt das Handle vom Namen; Sync/Close schreiben dann nichts mehr.
        public string Path { get; set; } = path;
        public bool Unlinked { get; set; }
        public bool Directory { get; } = directory;
        public bool Writable { get; } = writable;
        public byte[] Data { get; set; } = [];
        public int Length { get; set; }
        public bool Dirty { get; set; }
    }

    private readonly string root;
    private readonly Func<bool> writesBlocked;
    private readonly Func<string, bool, ResultErr>? pathGuard;
    private readonly Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? diskSpace;
    private readonly AppSaveLimits limits;
    private readonly Func<int, byte[]?> allocate;
    private readonly Func<Func<int>, int> disk;
    private readonly StringComparison comparison;
    private readonly FileService files;
    // Ordner belegen auf FAT mindestens einen Cluster; ohne diesen Anteil liessen sich ueber leere Ordner rund 32 MiB
    // jenseits der Quote belegen (Review).
    private const long DirectoryBytes = 32 * 1024;
    private readonly Dictionary<int, Entry> open = [];
    private int nextHandle = 1;
    private long buffered;

    /// <param name="disk">
    /// Fuehrt jede Plattenoperation unter der gemeinsamen Schreibsperre aus (<see cref="AppStorageGate.Run"/>), damit
    /// Aushaengen und Energieaktionen nicht mitten in ein Ersetzen fallen; ohne Angabe direkt.
    /// </param>
    public AppSaveStore(string root, Func<bool> writesBlocked, Func<string, bool, ResultErr>? pathGuard = null,
        Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? diskSpace = null, AppSaveLimits? limits = null,
        Func<Func<int>, int>? disk = null, StringComparison comparison = StringComparison.OrdinalIgnoreCase,
        Func<int, byte[]?>? allocate = null)
    {
        this.allocate = allocate ?? BufferAllocation.TryAllocate;
        // Pfadvergleich des Dateisystems: FAT (Legacy) ohne, ext2 (Root) mit Gross-/Kleinschreibung.
        this.comparison = comparison;
        this.disk = disk ?? (operation => operation());
        this.root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        this.writesBlocked = writesBlocked;
        this.pathGuard = pathGuard;
        this.diskSpace = diskSpace;
        this.limits = limits ?? new AppSaveLimits();
        // Ohne Rechteverwaltung wie die Kontendatei: der Waechter prueft Symlinks und Mountgrenzen.
        files = new FileService(this.root, pathGuard: pathGuard, diskSpace: diskSpace) { AllocateBuffer = this.allocate };
    }

    /// <summary>
    /// true, wenn der letzte NoSpace-Fehler die Quote der App (Gesamtgroesse oder Eintraege) traf statt Puffer oder Datentraeger;
    /// native Laeufe melden dann -EDQUOT, Wasm bleibt bei NoSpace (WASI-Verhalten unveraendert).
    /// </summary>
    public bool LastNoSpaceWasQuota { get; private set; }

    private int QuotaExceeded()
    {
        LastNoSpaceWasQuota = true;
        return AppSaveErrno.NoSpace;
    }

    private int NoRoom()
    {
        LastNoSpaceWasQuota = false;
        return AppSaveErrno.NoSpace;
    }

    /// <summary>Speicherbedarf der offenen Dateien; begrenzt den Kernel-Heap je Instanz.</summary>
    public long BufferedBytes => buffered;

    public int Open(string relative, bool create, bool exclusive, bool truncate, bool directory, bool write, out int handle)
    {
        handle = 0;
        if ((create || truncate || write) && writesBlocked()) return AppSaveErrno.Busy;
        int status = Resolve(relative, out string path);
        if (status != AppSaveErrno.Success) return status;
        if (directory)
        {
            if (create || truncate || write) return AppSaveErrno.Invalid;
            if (!DirectoryExists(path)) return FileExists(path) ? AppSaveErrno.NotDirectory : AppSaveErrno.NotFound;
            handle = Add(new Entry(path, true, false));
            return AppSaveErrno.Success;
        }
        if (DirectoryExists(path)) return AppSaveErrno.IsDirectory;
        bool exists = FileExists(path);
        if (exists && create && exclusive) return AppSaveErrno.Exists;
        if (!exists && !create) return AppSaveErrno.NotFound;
        if (write && CountWritable() >= limits.WritableFiles) return AppSaveErrno.TooManyFiles;
        if (!exists && Usage().Entries >= limits.Entries) return QuotaExceeded();

        byte[] data = [];
        if (exists && !truncate)
        {
            long size = FileLength(path);
            if (size > limits.FileBytes) return AppSaveErrno.FileTooLarge;
            if (buffered + size > limits.BufferBytes) return NoRoom();
            var read = files.ReadBytes(path, limits.FileBytes);
            if (!read.IsOK()) return Failed(read.Status);
            data = read.Value!;
        }
        var entry = new Entry(path, false, write) { Data = data, Length = data.Length };
        // O_CREAT legt eine fehlende Datei sofort an (sichtbar wie unter POSIX). O_TRUNC leert dagegen nur den Puffer: die
        // alte Fassung bleibt auf der Platte, bis Sync bzw. Close die neue schreibt, damit ein gescheitertes Speichern
        // nichts zerstoert (Review).
        entry.Dirty = truncate && exists;
        if (!exists)
        {
            entry.Dirty = true;
            status = Persist(entry);
            if (status != AppSaveErrno.Success) return status;
        }
        buffered += data.Length;
        handle = Add(entry);
        return AppSaveErrno.Success;
    }

    public int Read(int handle, long offset, Span<byte> target, out int read)
    {
        read = 0;
        if (!open.TryGetValue(handle, out var entry) || entry.Directory) return AppSaveErrno.BadFile;
        if (offset < 0) return AppSaveErrno.Invalid;
        if (offset >= entry.Length) return AppSaveErrno.Success;
        read = (int)Math.Min(target.Length, entry.Length - offset);
        entry.Data.AsSpan((int)offset, read).CopyTo(target);
        return AppSaveErrno.Success;
    }

    public int Write(int handle, long offset, ReadOnlySpan<byte> data, out int written)
    {
        written = 0;
        if (!open.TryGetValue(handle, out var entry) || entry.Directory || !entry.Writable) return AppSaveErrno.BadFile;
        if (offset < 0) return AppSaveErrno.Invalid;
        if (writesBlocked()) return AppSaveErrno.Busy;
        // Review #862 P14: Ein Offset nahe long.MaxValue ließe offset + Länge überlaufen; vorher mit FileTooLarge ablehnen.
        if (offset > limits.FileBytes) return AppSaveErrno.FileTooLarge;
        long end = offset + data.Length;
        int status = Grow(entry, Math.Max(end, entry.Length));
        if (status != AppSaveErrno.Success) return status;
        data.CopyTo(entry.Data.AsSpan((int)offset));
        entry.Length = (int)Math.Max(end, entry.Length);
        entry.Dirty = true;
        written = data.Length;
        return AppSaveErrno.Success;
    }

    public long Size(int handle) => open.TryGetValue(handle, out var entry) && !entry.Directory ? entry.Length : -1;

    public int SetSize(int handle, long size)
    {
        if (!open.TryGetValue(handle, out var entry) || entry.Directory || !entry.Writable) return AppSaveErrno.BadFile;
        if (size < 0) return AppSaveErrno.Invalid;
        if (writesBlocked()) return AppSaveErrno.Busy;
        int status = Grow(entry, size);
        if (status != AppSaveErrno.Success) return status;
        if (size < entry.Length) entry.Data.AsSpan((int)size, entry.Length - (int)size).Clear();
        entry.Length = (int)size;
        entry.Dirty = true;
        return AppSaveErrno.Success;
    }

    /// <summary>fd_filestat_get: Zeit je offenem Handle; Cosmos liefert keine Aenderungszeit, daher 0 = unbekannt.</summary>
    public int Fstat(int handle, out ulong modifiedNs)
    {
        modifiedNs = 0;
        return open.ContainsKey(handle) ? AppSaveErrno.Success : AppSaveErrno.BadFile;
    }

    public int Sync(int handle)
    {
        if (!open.TryGetValue(handle, out var entry)) return AppSaveErrno.BadFile;
        return entry.Dirty ? Persist(entry) : AppSaveErrno.Success;
    }

    /// <summary>Schreibt ausstehende Aenderungen und gibt den Puffer in jedem Fall frei.</summary>
    public int Close(int handle)
    {
        if (!open.TryGetValue(handle, out var entry)) return AppSaveErrno.BadFile;
        int status = entry.Dirty ? Persist(entry) : AppSaveErrno.Success;
        buffered -= entry.Data.Length;
        open.Remove(handle);
        return status;
    }

    /// <summary>Gibt alle Puffer frei und versucht ausstehende Aenderungen zu schreiben (Ende des Laufs).</summary>
    public void CloseAll()
    {
        foreach (int handle in new List<int>(open.Keys)) Close(handle);
    }

    public int Stat(string relative, out long size, out bool directory)
    {
        size = 0;
        directory = false;
        int status = Resolve(relative, out string path);
        if (status != AppSaveErrno.Success) return status;
        if (DirectoryExists(path)) { directory = true; return AppSaveErrno.Success; }
        if (!FileExists(path)) return AppSaveErrno.NotFound;
        size = FileLength(path);
        return AppSaveErrno.Success;
    }

    /// <summary>Eintraege eines geoeffneten Ordners, ohne interne .zehos--Dateien des Dateidienstes.</summary>
    public int List(int handle, out (string Name, bool Directory)[] entries)
    {
        entries = [];
        if (!open.TryGetValue(handle, out var entry) || !entry.Directory) return AppSaveErrno.BadFile;
        return List(entry.Path, out entries);
    }

    public int CreateDirectory(string relative)
    {
        if (writesBlocked()) return AppSaveErrno.Busy;
        int status = Resolve(relative, out string path);
        if (status != AppSaveErrno.Success) return status;
        if (path == root) return AppSaveErrno.Exists;
        if (DirectoryExists(path) || FileExists(path)) return AppSaveErrno.Exists;
        if (!DirectoryExists(Path.GetDirectoryName(path)!)) return AppSaveErrno.NotFound;
        var usage = Usage();
        if (usage.Entries >= limits.Entries || usage.Bytes + DirectoryBytes > limits.TotalBytes) return QuotaExceeded();
        return disk(() =>
        {
            var created = files.CreateDirectory(path);
            return created.IsOK() ? AppSaveErrno.Success : Failed(created);
        });
    }

    public int RemoveDirectory(string relative)
    {
        if (writesBlocked()) return AppSaveErrno.Busy;
        int status = Resolve(relative, out string path);
        if (status != AppSaveErrno.Success) return status;
        if (path == root) return AppSaveErrno.Access;
        if (!DirectoryExists(path)) return FileExists(path) ? AppSaveErrno.NotDirectory : AppSaveErrno.NotFound;
        status = List(path, out var children);
        if (status != AppSaveErrno.Success) return status;
        if (children.Length != 0) return AppSaveErrno.NotEmpty;
        return disk(() =>
        {
            var removed = files.DeleteDirectory(path);
            return removed.IsOK() ? AppSaveErrno.Success : Failed(removed);
        });
    }

    public int Unlink(string relative)
    {
        if (writesBlocked()) return AppSaveErrno.Busy;
        int status = Resolve(relative, out string path);
        if (status != AppSaveErrno.Success) return status;
        if (DirectoryExists(path)) return AppSaveErrno.IsDirectory;
        if (!FileExists(path)) return AppSaveErrno.NotFound;
        status = disk(() =>
        {
            var removed = files.DeleteFile(path);
            return removed.IsOK() ? AppSaveErrno.Success : Failed(removed);
        });
        if (status == AppSaveErrno.Success) Detach(path);
        return status;
    }

    /// <summary>
    /// Benennt innerhalb von /save um. Ein vorhandenes Ziel wird atomar ersetzt (Temp + Rename des Dateidienstes), damit
    /// Apps ihre Spielstaende nach dem Muster "Temp schreiben, dann umbenennen" sichern koennen.
    /// </summary>
    public int Rename(string fromRelative, string toRelative)
    {
        if (writesBlocked()) return AppSaveErrno.Busy;
        int status = Resolve(fromRelative, out string from);
        if (status != AppSaveErrno.Success) return status;
        status = Resolve(toRelative, out string target);
        if (status != AppSaveErrno.Success) return status;
        if (from == root || target == root) return AppSaveErrno.Access;
        // Gleicher Name (auf FAT auch nur in anderer Schreibweise): nichts zu tun. Sonst loeschte das Ersetzen unten die
        // einzige Fassung (Review). Eine reine Aenderung der Schreibweise bleibt damit ohne Wirkung.
        if (string.Equals(from, target, comparison))
            return FileExists(from) || DirectoryExists(from) ? AppSaveErrno.Success : AppSaveErrno.NotFound;
        if (target.StartsWith(from + Path.DirectorySeparatorChar, comparison)) return AppSaveErrno.Invalid;
        if (DirectoryExists(from))
        {
            if (DirectoryExists(target) || FileExists(target)) return AppSaveErrno.Exists;
            status = MovedDirectory(from, target);
            if (status == AppSaveErrno.Success) Follow(from, target, directory: true);
            return status;
        }
        if (!FileExists(from)) return AppSaveErrno.NotFound;
        if (DirectoryExists(target)) return AppSaveErrno.IsDirectory;
        if (!DirectoryExists(Path.GetDirectoryName(target)!)) return AppSaveErrno.NotFound;
        if (!FileExists(target))
        {
            status = Moved(from, target);
            if (status == AppSaveErrno.Success) Follow(from, target, directory: false);
            return status;
        }
        long size = FileLength(from);
        if (size > limits.FileBytes) return AppSaveErrno.FileTooLarge;
        if (buffered + size > limits.BufferBytes) return NoRoom();
        var data = files.ReadBytes(from, limits.FileBytes);
        if (!data.IsOK()) return Failed(data.Status);
        if (!HasDiskSpace(data.Value!.Length)) return NoRoom();
        bool replacedTarget = false;
        status = disk(() =>
        {
            var replaced = files.WriteBytes(target, data.Value!);
            if (!replaced.IsOK()) return Failed(replaced);
            replacedTarget = true;
            var removed = files.DeleteFile(from);
            return removed.IsOK() ? AppSaveErrno.Success : Failed(removed);
        });
        // Erst die alte Zieldatei abtrennen, dann die Handles der Quelle auf das Ziel umhaengen. Scheitert nur das Loeschen der
        // Quelle, gibt es beide Namen; die Handles der Quelle bleiben dann bei ihr.
        if (replacedTarget) Detach(target);
        if (status == AppSaveErrno.Success) Follow(from, target, directory: false);
        return status;
    }

    /// <summary>Trennt offene Dateihandles vom geloeschten oder ersetzten Namen; ihr Puffer bleibt bis Close lesbar.</summary>
    private void Detach(string path)
    {
        foreach (var entry in open.Values)
            if (!entry.Directory && !entry.Unlinked && string.Equals(entry.Path, path, comparison)) entry.Unlinked = true;
    }

    /// <summary>Fuehrt die Pfade offener Handles nach einem Umbenennen nach (bei Ordnern auch alles darunter).</summary>
    private void Follow(string from, string to, bool directory)
    {
        string prefix = from + Path.DirectorySeparatorChar;
        foreach (var entry in open.Values)
        {
            if (entry.Unlinked) continue;
            if (string.Equals(entry.Path, from, comparison)) entry.Path = to;
            else if (directory && entry.Path.StartsWith(prefix, comparison)) entry.Path = to + entry.Path[from.Length..];
        }
    }

    private int Moved(string from, string to) => disk(() =>
    {
        var moved = files.MoveFile(from, to);
        return moved.IsOK() ? AppSaveErrno.Success : Failed(moved);
    });

    // FileService verschiebt nur Dateien; beide Pfade sind ueber Resolve geprueft und bewacht.
    private int MovedDirectory(string from, string to)
    {
        if (!DirectoryExists(Path.GetDirectoryName(to)!)) return AppSaveErrno.NotFound;
        return disk(() =>
        {
            try
            {
                StorageLock.Run(() => Directory.Move(from, to));
                return AppSaveErrno.Success;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return DirectoryExists(root) ? AppSaveErrno.Io : AppSaveErrno.NotFound;
            }
        });
    }

    private int Add(Entry entry)
    {
        int handle = nextHandle++;
        open[handle] = entry;
        return handle;
    }

    private int CountWritable()
    {
        int count = 0;
        foreach (var entry in open.Values) if (entry.Writable) count++;
        return count;
    }

    // Prueft Datei-, Puffer- und Quotengrenzen, bevor der Puffer waechst; erst danach wird Speicher angefordert.
    private int Grow(Entry entry, long size)
    {
        if (size > limits.FileBytes) return AppSaveErrno.FileTooLarge;
        if (size <= entry.Data.Length) return AppSaveErrno.Success;
        long capacity = Math.Min(limits.FileBytes, Math.Max(size, entry.Data.Length * 2L));
        if (buffered - entry.Data.Length + capacity > limits.BufferBytes)
        {
            capacity = size;
            if (buffered - entry.Data.Length + capacity > limits.BufferBytes) return NoRoom();
        }
        // Scheitert die Verdopplung, genuegt vielleicht die exakte Groesse. Ohne Puffer vom Kernel-Heap meldet die App ENOSPC wie
        // bei ausgeschoepftem Pufferbudget; Eintrag und Zaehler bleiben.
        byte[]? data = allocate((int)capacity);
        if (data is null && capacity > size) data = allocate((int)(capacity = size));
        if (data is null) return NoRoom();
        entry.Data.AsSpan(0, entry.Length).CopyTo(data);
        buffered += capacity - entry.Data.Length;
        entry.Data = data;
        return AppSaveErrno.Success;
    }

    private int Persist(Entry entry)
    {
        // Geloeschte Datei: Inhalt lebt nur im Puffer, wie unter POSIX nach unlink eines offenen Deskriptors.
        if (entry.Unlinked) { entry.Dirty = false; return AppSaveErrno.Success; }
        if (writesBlocked()) return AppSaveErrno.Busy;
        if (!DirectoryExists(root)) return AppSaveErrno.NotFound;
        long existing = FileExists(entry.Path) ? FileLength(entry.Path) : 0;
        if (Usage().Bytes - existing + entry.Length > limits.TotalBytes) return QuotaExceeded();
        if (!HasDiskSpace(entry.Length)) return NoRoom();
        // Ohne Kopie (bis 16 MiB, Audit-Befund): der Puffer aendert sich waehrend des synchronen Schreibens nicht.
        ReadOnlyMemory<byte> content = entry.Data.AsMemory(0, entry.Length);
        int status = disk(() =>
        {
            var written = files.WriteBytes(entry.Path, content);
            return written.IsOK() ? AppSaveErrno.Success : Failed(written);
        });
        if (status == AppSaveErrno.Success) entry.Dirty = false;
        return status;
    }

    // Vorab statt aus der Fehlermeldung: FileService unterscheidet einen vollen Datentraeger nicht von anderen Fehlern.
    private bool HasDiskSpace(long bytes)
    {
        if (diskSpace == null) return true;
        var space = diskSpace(root);
        return !space.IsOK() || space.Value.AvailableBytes >= bytes + 64 * 1024;
    }

    private (long Bytes, int Entries) Usage() => StorageLock.Run(UsageStorageLocked);

    private (long Bytes, int Entries) UsageStorageLocked()
    {
        long bytes = 0;
        int entries = 0;
        if (!DirectoryExists(root)) return (0, 0);
        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path).StartsWith(".zehos-", StringComparison.OrdinalIgnoreCase)) continue;
            entries++;
            bytes += FileExists(path) ? FileLength(path) : DirectoryBytes;
        }
        return (bytes, entries);
    }

    private int List(string path, out (string Name, bool Directory)[] entries)
    {
        (string Name, bool Directory)[] listed = [];
        int status = StorageLock.Run(() => ListStorageLocked(path, out listed));
        entries = listed;
        return status;
    }

    private int ListStorageLocked(string path, out (string Name, bool Directory)[] entries)
    {
        entries = [];
        var guarded = FileAccessControl.RunGuard(pathGuard, path, false);
        if (!guarded.IsOK()) return AppSaveErrno.Access;
        try
        {
            var result = new List<(string, bool)>();
            foreach (string child in Directory.EnumerateFileSystemEntries(path))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".zehos-", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add((name, DirectoryExists(child)));
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
            entries = result.ToArray();
            return AppSaveErrno.Success;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DirectoryExists(root) ? AppSaveErrno.Io : AppSaveErrno.NotFound;
        }
    }

    /// <summary>
    /// Relativer WASI-Pfad unter /save; jede Komponente nach den Regeln fuer Nutzerpfade (kein .., kein .zehos-). "." steht
    /// fuer /save selbst, weil die WASI-libc einen Ordner per path_open(".") oeffnet; veraendern laesst er sich nicht.
    /// </summary>
    private int Resolve(string relative, out string path)
    {
        path = root;
        if (relative == ".") return DirectoryExists(root) ? AppSaveErrno.Success : AppSaveErrno.NotFound;
        if (relative.Length is 0 or > 255 || relative[0] == '/') return AppSaveErrno.Access;
        foreach (string part in relative.Split('/'))
            if (!PathComponent.IsValid(part)) return AppSaveErrno.Access;
        if (!DirectoryExists(root)) return AppSaveErrno.NotFound;
        path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        var guarded = FileAccessControl.RunGuard(pathGuard, path, true);
        return guarded.IsOK() ? AppSaveErrno.Success : AppSaveErrno.Access;
    }

    // Einzelpruefungen unter der Speicher-Sperre (Diagnoselauf 13); Pruefen und spaeteres Handeln bleiben wie zuvor zwei
    // Schritte, die Mutation selbst sperrt der Dateidienst.
    private static bool DirectoryExists(string path) => StorageLock.Run(() => Directory.Exists(path));

    private static bool FileExists(string path) => StorageLock.Run(() => File.Exists(path));

    private static long FileLength(string path) => StorageLock.Run(() => new FileInfo(path).Length);

    private int Failed(ResultErr result) => !DirectoryExists(root) ? AppSaveErrno.NotFound :
        result.Code == ResultCode.NotFound ? AppSaveErrno.NotFound : AppSaveErrno.Io;
}
