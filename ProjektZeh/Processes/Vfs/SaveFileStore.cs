using System;
using ProjektZeh.Storage.AppSave;
using System.Collections.Generic;
using ProjektZeh.Packages;

namespace ProjektZeh.Processes.Vfs;

/// <summary>
/// App-Speicher <c>/save</c> eines nativen Laufs (N5-B): Dieselbe Ablage und dieselben Grenzen wie bei Wasm, weil beide den gemeinsamen Speicher
/// <see cref="AppSaveStore"/> selbst benutzt (64 MiB gesamt, 16 MiB je Datei, 1024 Einträge, 8 zugleich zum Schreiben offene
/// Dateien, 16 MiB Schreibpuffer; Ersetzen über Temp und Rename mit Sicherung des Dateidienstes). Hier werden nur die WASI-Fehler
/// auf Linux-Nummern abgebildet und die Pfade des Dateisystems (relativ zu <c>/save</c>) an den Speicher gereicht.
/// <para>
/// Grenzen: Jede geöffnete Datei hat einen eigenen Puffer und wird beim Schließen als Ganzes zurückgeschrieben; zwei gleichzeitig
/// offene Handles derselben Datei sehen Änderungen erst nach dem Schließen, die letzte Schließung gewinnt. Symlinks gibt es nicht
/// (-EPERM). Eine Überschreitung der Quote (Gesamtgröße, Einträge) meldet -EDQUOT, ein voller Puffer oder Datenträger -ENOSPC.
/// </para>
/// Alle Aufrufe laufen unter einer Sperre: Die Threads eines Laufs teilen das Dateisystem, der Speicher darunter ist es nicht.
/// </summary>
internal sealed class SaveFileStore : ILinuxFileStore
{
    private readonly AppSaveStore store;
    private readonly object gate = new();

    public SaveFileStore(AppSaveStore store, StringComparison comparison = StringComparison.Ordinal)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        NameComparison = comparison;
    }

    public StringComparison NameComparison { get; }

    public string NameKey(string path) => LinuxNameKey.Of(path, NameComparison);

    /// <summary>Schreibt noch offene Dateien zurück und gibt die Puffer frei (Ende des Laufs).</summary>
    public void CloseAll()
    {
        lock (gate) store.CloseAll();
    }

    /// <summary>Bytes in offenen Puffern (Prüfung der Quote in Tests).</summary>
    public long BufferedBytes
    {
        get { lock (gate) return store.BufferedBytes; }
    }

    internal static long Errno(int wasi) => wasi switch
    {
        AppSaveErrno.Success => 0,
        AppSaveErrno.Access => -LinuxErrno.EACCES,
        AppSaveErrno.BadFile => -LinuxErrno.EBADF,
        AppSaveErrno.Busy => -LinuxErrno.EBUSY,
        AppSaveErrno.Exists => -LinuxErrno.EEXIST,
        AppSaveErrno.FileTooLarge => -LinuxErrno.EFBIG,
        AppSaveErrno.Invalid => -LinuxErrno.EINVAL,
        AppSaveErrno.IsDirectory => -LinuxErrno.EISDIR,
        AppSaveErrno.TooManyFiles => -LinuxErrno.EMFILE,
        AppSaveErrno.NotFound => -LinuxErrno.ENOENT,
        AppSaveErrno.NoSpace => -LinuxErrno.ENOSPC,
        AppSaveErrno.NotDirectory => -LinuxErrno.ENOTDIR,
        AppSaveErrno.NotEmpty => -LinuxErrno.ENOTEMPTY,
        _ => -LinuxErrno.EIO,
    };

    /// <summary>
    /// Wie <see cref="Errno"/>, trennt aber die Quote der App (-EDQUOT) vom vollen Puffer oder Datenträger (-ENOSPC);
    /// der Speicher merkt sich, welche Grenze zuletzt traf.
    /// </summary>
    private long Err(int status)
    {
        lock (gate) return Err(status, store.LastNoSpaceWasQuota);
    }

    /// <summary>Mit Status und Quoten-Merker, die im selben Lock gelesen wurden (kein Dazwischenfunken anderer Threads).</summary>
    private static long Err(int status, bool quota) => status == AppSaveErrno.NoSpace && quota ? -LinuxErrno.EDQUOT : Errno(status);

    // "" ist /save selbst; AppSaveStore kennt dafür ".".
    private static string Relative(string path) => path.Length == 0 ? "." : path;

    public void BeginResolve()
    {
    }

    public void EndResolve()
    {
    }

    public long Lookup(string path, out LinuxStoreNode node)
    {
        node = new LinuxStoreNode(LinuxNodeKind.Missing, 0, 0, 0);
        int status;
        long size;
        bool directory;
        bool quota;
        lock (gate)
        {
            status = store.Stat(Relative(path), out size, out directory);
            quota = store.LastNoSpaceWasQuota;
        }
        // Namen, die der Speicher als Nutzerpfad ablehnt (".zehos-…", ":"), gelten wie bei der Datenplatte als fehlend.
        if (status is AppSaveErrno.NotFound or AppSaveErrno.Access) return 0;
        if (status != AppSaveErrno.Success) return Err(status, quota);
        node = directory
            ? new LinuxStoreNode(LinuxNodeKind.Directory, 0, 0x1ED, DirectoryFileStore.UnknownFileTimeNanos)
            : new LinuxStoreNode(LinuxNodeKind.File, size, 0x1A4, DirectoryFileStore.UnknownFileTimeNanos);
        return 0;
    }

    public long ReadLink(string path, out string target)
    {
        target = string.Empty;
        long status = Lookup(path, out LinuxStoreNode node);
        if (status < 0) return status;
        return node.Kind == LinuxNodeKind.Missing ? -LinuxErrno.ENOENT : -LinuxErrno.EINVAL;
    }

    public long List(string path, out string[] names)
    {
        names = [];
        lock (gate)
        {
            int status = store.Open(Relative(path), false, false, false, true, false, out int handle);
            if (status != AppSaveErrno.Success) return Err(status);
            try
            {
                status = store.List(handle, out var entries);
                if (status != AppSaveErrno.Success) return Err(status);
                names = new string[entries.Length];
                for (int i = 0; i < entries.Length; i++) names[i] = entries[i].Name;
                Array.Sort(names, StringComparer.Ordinal);
                return 0;
            }
            finally
            {
                store.Close(handle);
            }
        }
    }

    public long OpenFile(string path, bool write, out ILinuxStoreFile? file)
    {
        file = null;
        if (path.Length == 0) return -LinuxErrno.EISDIR;
        int status, handle;
        bool quota;
        lock (gate)
        {
            status = store.Open(path, false, false, false, false, write, out handle);
            quota = store.LastNoSpaceWasQuota;
        }
        if (status != AppSaveErrno.Success) return Err(status, quota);
        file = new SaveFile(this, handle);
        return 0;
    }

    public long CreateFile(string path, uint mode, out ILinuxStoreFile? file)
    {
        file = null;
        if (path.Length == 0) return -LinuxErrno.EEXIST;
        int status, handle;
        bool quota;
        lock (gate)
        {
            status = store.Open(path, true, true, false, false, true, out handle);
            quota = store.LastNoSpaceWasQuota;
        }
        if (status != AppSaveErrno.Success) return Err(status, quota);
        file = new SaveFile(this, handle);
        return 0;
    }

    public long CreateDirectory(string path, uint mode)
    {
        if (path.Length == 0) return -LinuxErrno.EEXIST;
        lock (gate) return Err(store.CreateDirectory(path));
    }

    public long CreateSymlink(string path, string target) => -LinuxErrno.EPERM;

    public long DeleteFile(string path)
    {
        if (path.Length == 0) return -LinuxErrno.EISDIR;
        lock (gate) return Err(store.Unlink(path));
    }

    public long DeleteDirectory(string path)
    {
        if (path.Length == 0) return -LinuxErrno.EBUSY;
        lock (gate) return Err(store.RemoveDirectory(path));
    }

    public long Rename(string from, string to)
    {
        if (from.Length == 0 || to.Length == 0) return -LinuxErrno.EBUSY;
        lock (gate) return Err(store.Rename(from, to));
    }

    private sealed class SaveFile(SaveFileStore owner, int handle) : ILinuxStoreFile
    {
        private bool closed;

        public long Length()
        {
            lock (owner.gate)
            {
                if (closed) return -LinuxErrno.EBADF;
                long size = owner.store.Size(handle);
                return size < 0 ? -LinuxErrno.EBADF : size;
            }
        }

        public long ReadAt(long offset, Span<byte> dst)
        {
            lock (owner.gate)
            {
                if (closed) return -LinuxErrno.EBADF;
                int status = owner.store.Read(handle, offset, dst, out int read);
                return status == AppSaveErrno.Success ? read : owner.Err(status);
            }
        }

        public long WriteAt(long offset, ReadOnlySpan<byte> src)
        {
            lock (owner.gate)
            {
                if (closed) return -LinuxErrno.EBADF;
                int status = owner.store.Write(handle, offset, src, out int written);
                return status == AppSaveErrno.Success ? written : owner.Err(status);
            }
        }

        public long SetLength(long length)
        {
            lock (owner.gate) return closed ? -LinuxErrno.EBADF : owner.Err(owner.store.SetSize(handle, length));
        }

        public long Sync()
        {
            lock (owner.gate) return closed ? -LinuxErrno.EBADF : owner.Err(owner.store.Sync(handle));
        }

        public long Close()
        {
            lock (owner.gate)
            {
                if (closed) return 0;
                closed = true;
                return owner.Err(owner.store.Close(handle));
            }
        }
    }
}

/// <summary>
/// Hängt <c>/save</c> in die Wurzel eines Laufs ein (N5-B): Pfade <c>save</c> und <c>save/…</c> gehen an <see cref="SaveFileStore"/>,
/// alles andere an den Speicher darunter. Die Wurzel listet <c>save</c> mit, ein gleichnamiger Eintrag darunter ist verdeckt.
/// Umbenennen über die Grenze ist -EXDEV, <c>/save</c> selbst lässt sich weder umbenennen noch entfernen (-EBUSY).
/// </summary>
internal sealed class SaveMountStore : ILinuxFileStore
{
    internal const string MountName = "save";

    private readonly ILinuxFileStore below;
    private readonly SaveFileStore save;

    public SaveMountStore(ILinuxFileStore below, SaveFileStore save)
    {
        this.below = below ?? throw new ArgumentNullException(nameof(below));
        this.save = save ?? throw new ArgumentNullException(nameof(save));
    }

    public StringComparison NameComparison => below.NameComparison;

    /// <summary>Befund 9: Teile unter <c>/save</c> nach der Regel des Spielstandspeichers, der Rest nach der darunter.</summary>
    public string NameKey(string path)
    {
        if (!IsMount(path, out string inner)) return below.NameKey(path);
        string mount = below.NameKey(path[..MountName.Length]);
        return inner.Length == 0 ? mount : mount + "/" + save.NameKey(inner);
    }

    private bool IsMount(string path, out string inner)
    {
        inner = string.Empty;
        if (!path.StartsWith(MountName, below.NameComparison)) return false;
        if (path.Length == MountName.Length) return true;
        if (path[MountName.Length] != '/') return false;
        inner = path[(MountName.Length + 1)..];
        return true;
    }

    public void BeginResolve() => below.BeginResolve();

    public void EndResolve() => below.EndResolve();

    public long Lookup(string path, out LinuxStoreNode node) =>
        IsMount(path, out string inner) ? save.Lookup(inner, out node) : below.Lookup(path, out node);

    public long ReadLink(string path, out string target) =>
        IsMount(path, out string inner) ? save.ReadLink(inner, out target) : below.ReadLink(path, out target);

    public long List(string path, out string[] names)
    {
        if (IsMount(path, out string inner)) return save.List(inner, out names);
        long status = below.List(path, out names);
        if (status < 0 || path.Length != 0) return status;
        var merged = new List<string>(names.Length + 1) { MountName };
        foreach (string name in names)
            if (!string.Equals(name, MountName, below.NameComparison)) merged.Add(name);
        merged.Sort(StringComparer.Ordinal);
        names = [.. merged];
        return 0;
    }

    public long OpenFile(string path, bool write, out ILinuxStoreFile? file) =>
        IsMount(path, out string inner) ? save.OpenFile(inner, write, out file) : below.OpenFile(path, write, out file);

    public long CreateFile(string path, uint mode, out ILinuxStoreFile? file) =>
        IsMount(path, out string inner) ? save.CreateFile(inner, mode, out file) : below.CreateFile(path, mode, out file);

    public long CreateDirectory(string path, uint mode) =>
        IsMount(path, out string inner) ? save.CreateDirectory(inner, mode) : below.CreateDirectory(path, mode);

    public long CreateSymlink(string path, string target) =>
        IsMount(path, out string inner) ? save.CreateSymlink(inner, target) : below.CreateSymlink(path, target);

    public long DeleteFile(string path) =>
        IsMount(path, out string inner) ? save.DeleteFile(inner) : below.DeleteFile(path);

    public long DeleteDirectory(string path) =>
        IsMount(path, out string inner) ? save.DeleteDirectory(inner) : below.DeleteDirectory(path);

    public long Rename(string from, string to)
    {
        bool fromMount = IsMount(from, out string innerFrom), toMount = IsMount(to, out string innerTo);
        // Der Einhaengepunkt selbst ist wie unter Linux belegt (EBUSY), vor der Grenzpruefung.
        if ((fromMount && innerFrom.Length == 0) || (toMount && innerTo.Length == 0)) return -LinuxErrno.EBUSY;
        if (fromMount != toMount) return -LinuxErrno.EXDEV;
        return fromMount ? save.Rename(innerFrom, innerTo) : below.Rename(from, to);
    }

    /// <summary>
    /// Paket, das die Datei <paramref name="exePath"/> (Pfad im Paketindex) mitbringt, mit <c>capability=storage</c>; sonst null.
    /// Nur diese Fähigkeit schaltet <c>/save</c> frei. Gleiche Schreibweise der Pfade wie der Index (ohne Groß-/Kleinschreibung).
    /// </summary>
    internal static string? StoragePackageOf(PackageIndex2 index, string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var resolved = index.Resolve(exePath.TrimStart('/'));
        if (!resolved.IsOK() || resolved.Value!.PackageId is not { } id) return null;
        foreach (var package in index.Packages)
            if (string.Equals(package.Manifest.Id, id, StringComparison.Ordinal))
                return package.Manifest.AllowsStorage ? id : null;
        return null;
    }
}
