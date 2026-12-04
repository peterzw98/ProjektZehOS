using System;
using System.Collections.Generic;

namespace ProjektZeh.Processes.Vfs;

/// <summary>
/// N7-home: hängt einen Speicher unter einem mehrteiligen Pfad der Wurzel ein (etwa <c>home/peter/.ladybird</c>), wie
/// <see cref="SaveMountStore"/> für <c>save</c>. Pfade am oder unter dem Einhängepunkt gehen an <c>mounted</c>, alles andere an den
/// Speicher darunter. Der Elternordner muss darunter existieren (der Kernel legt ihn vor dem Start an); er listet den Namen des
/// Einhängepunkts mit, ein gleichnamiger Eintrag darunter ist verdeckt. Umbenennen über die Grenze ist -EXDEV. Der Einhängepunkt
/// und jeder Ordner auf dem Weg dorthin lassen sich weder umbenennen noch entfernen (-EBUSY): Die Einhängung hängt am Pfad, ein
/// verschobener Elternordner ließe sie sonst an alter Stelle stehen.
/// <para>
/// <see cref="BeginResolve"/> geht nur an den Speicher darunter. Ein Plattenspeicher als <c>mounted</c> nimmt dann je Abfrage seine
/// Sperre selbst (richtig, nur ohne den Ordner-Zwischenstand einer geklammerten Auflösung); so hält eine Auflösung im
/// Arbeitsspeicher nie die Plattensperre.
/// </para>
/// </summary>
internal sealed class MountPointStore : ILinuxFileStore
{
    private readonly ILinuxFileStore below;
    private readonly ILinuxFileStore mounted;
    private readonly string mountPath;
    private readonly string parentPath;
    private readonly string mountName;

    /// <param name="mountPath">Pfad relativ zur Wurzel ohne führendes oder abschließendes '/', ohne leere, "."- oder ".."-Teile.</param>
    public MountPointStore(ILinuxFileStore below, string mountPath, ILinuxFileStore mounted)
    {
        this.below = below ?? throw new ArgumentNullException(nameof(below));
        this.mounted = mounted ?? throw new ArgumentNullException(nameof(mounted));
        ArgumentNullException.ThrowIfNull(mountPath);
        foreach (string part in mountPath.Split('/'))
        {
            if (part.Length == 0 || part == "." || part == "..")
            {
                throw new ArgumentException("Einhängepunkt ist kein kanonischer relativer Pfad: " + mountPath, nameof(mountPath));
            }
        }

        this.mountPath = mountPath;
        int slash = mountPath.LastIndexOf('/');
        parentPath = slash < 0 ? string.Empty : mountPath[..slash];
        mountName = mountPath[(slash + 1)..];
    }

    public StringComparison NameComparison => below.NameComparison;

    /// <summary>
    /// Review #862 Befund 9: Teile am und unter dem Einhängepunkt nach der Regel von <c>mounted</c> (FAT-Home ohne Groß-/Kleinschreibung),
    /// der Weg dorthin nach der darunter. Vorher bekam dieselbe FAT-Datei je Schreibweise eigene Knoten, Sperren und MAP_SHARED-Seiten.
    /// </summary>
    public string NameKey(string path)
    {
        if (!IsMount(path, out string inner)) return below.NameKey(path);
        string mount = below.NameKey(path[..mountPath.Length]);
        return inner.Length == 0 ? mount : mount + "/" + mounted.NameKey(inner);
    }

    private bool IsMount(string path, out string inner)
    {
        inner = string.Empty;
        if (!path.StartsWith(mountPath, below.NameComparison)) return false;
        if (path.Length == mountPath.Length) return true;
        if (path[mountPath.Length] != '/') return false;
        inner = path[(mountPath.Length + 1)..];
        return true;
    }

    /// <summary>true für den Einhängepunkt selbst und jeden Ordner auf dem Weg dorthin (auch die Wurzel "").</summary>
    private bool IsOnMountPath(string path)
    {
        if (path.Length == 0) return true;
        if (!mountPath.StartsWith(path, below.NameComparison)) return false;
        return path.Length == mountPath.Length || mountPath[path.Length] == '/';
    }

    public void BeginResolve() => below.BeginResolve();

    public void EndResolve() => below.EndResolve();

    public long Lookup(string path, out LinuxStoreNode node) =>
        IsMount(path, out string inner) ? mounted.Lookup(inner, out node) : below.Lookup(path, out node);

    public long ReadLink(string path, out string target) =>
        IsMount(path, out string inner) ? mounted.ReadLink(inner, out target) : below.ReadLink(path, out target);

    public long List(string path, out string[] names)
    {
        if (IsMount(path, out string inner)) return mounted.List(inner, out names);
        long status = below.List(path, out names);
        if (status < 0 || !string.Equals(path, parentPath, below.NameComparison)) return status;
        var merged = new List<string>(names.Length + 1) { mountName };
        foreach (string name in names)
            if (!string.Equals(name, mountName, below.NameComparison)) merged.Add(name);
        merged.Sort(StringComparer.Ordinal);
        names = [.. merged];
        return 0;
    }

    public long OpenFile(string path, bool write, out ILinuxStoreFile? file) =>
        IsMount(path, out string inner) ? mounted.OpenFile(inner, write, out file) : below.OpenFile(path, write, out file);

    public long CreateFile(string path, uint mode, out ILinuxStoreFile? file) =>
        IsMount(path, out string inner) ? mounted.CreateFile(inner, mode, out file) : below.CreateFile(path, mode, out file);

    public long CreateDirectory(string path, uint mode) =>
        IsMount(path, out string inner) ? mounted.CreateDirectory(inner, mode) : below.CreateDirectory(path, mode);

    public long CreateSymlink(string path, string target) =>
        IsMount(path, out string inner) ? mounted.CreateSymlink(inner, target) : below.CreateSymlink(path, target);

    public long DeleteFile(string path) =>
        IsMount(path, out string inner) ? mounted.DeleteFile(inner) : below.DeleteFile(path);

    public long DeleteDirectory(string path)
    {
        if (IsOnMountPath(path)) return -LinuxErrno.EBUSY;
        return IsMount(path, out string inner) ? mounted.DeleteDirectory(inner) : below.DeleteDirectory(path);
    }

    public long Rename(string from, string to)
    {
        // Einhängepunkt und Weg dorthin sind belegt (EBUSY), vor der Grenzprüfung; auch als Ziel, damit nichts sie ersetzt.
        if (IsOnMountPath(from) || IsOnMountPath(to)) return -LinuxErrno.EBUSY;
        bool fromMount = IsMount(from, out string innerFrom), toMount = IsMount(to, out string innerTo);
        if (fromMount != toMount) return -LinuxErrno.EXDEV;
        return fromMount ? mounted.Rename(innerFrom, innerTo) : below.Rename(from, to);
    }
}
