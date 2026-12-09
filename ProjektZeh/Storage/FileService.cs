using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage.Migration;
using ProjektZeh.Storage.Virtual;

namespace ProjektZeh.Storage;

/// <summary>
/// Dateizugriff mit eigenem Arbeitsverzeichnis und gemeinsamen Fehlerergebnissen.
/// </summary>
internal sealed class FileService
{
    internal const int MaximumTextLength = 65536;
    // Produktgrenze 65.536 je ext2-Verzeichnis (Lead-Entscheid E2-P7, 19.11.2026), ein Platz Reserve fuer Rename wie zuvor.
    // Cosmos selbst begrenzt seit TryParseDirectory (cosmos #345) nur noch auf 4096 Bloecke/16 MiB; geprueft im Gast bis 20.000 (Lauf 16 mit 20.000 Eintraegen, Pin zehos.6 mit P8).
    internal const int MaximumExt2DirectoryEntries = 65535;
    private Action<string, string, bool> moveFile;
    private readonly Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? diskSpace;
    private readonly Func<string, int?>? directoryEntryLimit;
    private readonly Func<IDisposable?>? tryBeginWrite;
    private readonly FileAccessControl? access;
    /// <summary>Vergleich von Pfaden wie das Laufwerk der Rechteverwaltung (ext2 Ordinal); ohne Rechteverwaltung vorsichtig ohne Gross-/Kleinschreibung (FAT).</summary>
    internal StringComparison PathComparison => access?.Comparison ?? StringComparison.OrdinalIgnoreCase;
    private readonly UserSession? session;
    // Laufender Auftrag eines FileJob (#926): das Konto, mit dem er begann (Abbruch: operationToken).
    private UserSession? operationSession;
    // Ohne Rechteverwaltung (Kontendatei) prueft dieser Waechter Symlinks und Mountgrenzen; mit Rechteverwaltung deren eigener.
    private readonly Func<string, bool, ResultErr>? pathGuard;
    // Erzeuger der /proc- und /sys-Dateien (normalisierter Pfad -> Snapshot); der Kernel liefert ihn aus Cosmos-Werten.
    private readonly Func<string, ResultObject<byte[]>>? virtualSource;

    /// <summary>Grosse Lesepuffer (Bilder, App-Speicher bis 16 MiB) mit Null-Abwehr; Tests setzen eine Allokation, die null liefert.</summary>
    internal Func<int, byte[]?> AllocateBuffer { get; init; } = BufferAllocation.TryAllocate;
    /// <summary>Oeffnet die ungepufferte Temp-Datei; Tests liefern einen Stream, der Schreibzugriffe still kuerzt.</summary>
    internal Func<string, FileStream>? OpenTemporary { private get; set; }
    /// <summary>Lease fuer cp statt des allgemeinen Schreibrechts (Kernel: <see cref="AppStorageGate.TryBeginCopy"/>).</summary>
    internal Func<IDisposable?>? TryBeginCopy { get; init; }
    /// <summary>Tests: Umbenennen und Loeschen beim Ersetzen nachbilden (scheiternde Wiederherstellung, nicht loeschbare Sicherung).</summary>
    internal Action<string, string, bool> ReplaceMove { set => moveFile = value; }
    internal Action<string> ReplaceDelete { private get; set; } = File.Delete;
    // Typquelle fuer Kopier-/Verschiebequellen (Spec §0.8); im Kernel VfsManager.TryStat + VfsStat.IsRegularFile.
    private readonly Func<string, bool> isRegularFile;

    /// <summary>
    /// Abbruch der laufenden Operation; ohne Auftrag nie ausgeloest. Geprueft wird vor jeder Operation und zwischen den Abschnitten langer
    /// Operationen; der Dienst wirft dann <see cref="OperationCanceledException"/>, nachdem er aufgeraeumt hat.
    /// </summary>
    internal CancellationToken operationToken = CancellationToken.None;

    public string CurrentDirectory { get; private set; }

    /// <summary>Sitzung des Aufrufers dieses Dienstes (null ohne Rechteverwaltung); Paketläufe binden Home und /save daran.</summary>
    internal UserSession? Session => session;

    /// <summary>Konto fuer Rechtepruefungen: im Auftrag die Momentaufnahme, damit er nach einem Kontowechsel nicht als neues Konto weiterlaeuft.</summary>
    private UserSession? ActiveSession => operationSession ?? session;

    /// <summary>Auf dem Worker vor der Arbeit; gilt fuer alle Zugriffe dieses Dienstes bis <see cref="EndOperation"/>.</summary>
    internal void BeginOperation(UserSession? snapshot, CancellationToken token)
    {
        operationToken = token;
        operationSession = snapshot;
    }

    /// <summary>Auf der Ereignisschleife, nachdem die Arbeit beendet ist.</summary>
    internal void EndOperation()
    {
        BeginOperation(null, CancellationToken.None);
        ReportCopied(0, 0);
    }

    private long copiedBytes;
    private long copyTotalBytes;

    /// <summary>Fortschritt des laufenden cp fuer die Anzeige auf der Ereignisschleife; (0, 0) ohne cp.</summary>
    internal (long Copied, long Total) CopyProgress => (Volatile.Read(ref copiedBytes), Volatile.Read(ref copyTotalBytes));

    /// <summary>Meldet der Kopierende nach jedem Block.</summary>
    internal void ReportCopied(long copied, long total)
    {
        Volatile.Write(ref copiedBytes, copied);
        Volatile.Write(ref copyTotalBytes, total);
    }

    public FileService(string initialDirectory, Action<string, string, bool>? moveFile = null,
        FileAccessControl? access = null, UserSession? session = null,
        Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? diskSpace = null,
        Func<string, bool, ResultErr>? pathGuard = null, Func<string, int?>? directoryEntryLimit = null,
        Func<string, ResultObject<byte[]>>? virtualSource = null,
        Func<string, bool>? isRegularFile = null,
        Func<IDisposable?>? tryBeginWrite = null)
    {
        this.virtualSource = virtualSource;
        this.isRegularFile = isRegularFile ?? IsRegularHostFile;
        this.pathGuard = pathGuard ?? access?.PathGuard;
        CurrentDirectory = initialDirectory;
        this.moveFile = moveFile ?? File.Move;
        this.diskSpace = diskSpace;
        this.directoryEntryLimit = directoryEntryLimit;
        this.tryBeginWrite = tryBeginWrite ?? access?.TryBeginWrite;
        this.access = access;
        this.session = session;
    }

    /// <summary>
    /// Listet Dateien und Unterverzeichnisse.
    /// </summary>
    public ResultObject<string[]> ListEntries(string? path)
    {
        try
        {
            var listed = StorageLock.Run(() => ListNamesStorageLocked(path));
            if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<string[]>(listed.Status);
            var visible = new List<string>();
            foreach (string entry in listed.Value.Names)
            {
                PauseBetweenSections();
                if (StorageLock.Run(() => Visible(entry))) visible.Add(entry);
            }

            StorageLock.Run(() => RequireListableStorageLocked(listed.Value.Directory));
            return ResultObjectFactory.CreateSuccess(visible.ToArray());
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<string[]>(exception);
        }
    }

    public ResultObject<FileEntry[]> ListDirectory(string? path)
    {
        try
        {
            var listed = StorageLock.Run(() => ListNamesStorageLocked(path));
            if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<FileEntry[]>(listed.Status);
            var entries = new List<FileEntry>();
            foreach (string name in listed.Value.Names)
            {
                PauseBetweenSections();
                if (StorageLock.Run(() => VisibleAttributesStorageLocked(name)) is { } attributes)
                    entries.Add(new(name, (attributes & FileAttributes.Directory) != 0));
            }

            StorageLock.Run(() => RequireListableStorageLocked(listed.Value.Directory));
            entries.Sort(static (left, right) =>
            {
                int type = right.IsDirectory.CompareTo(left.IsDirectory);
                return type != 0 ? type : string.Compare(left.Path, right.Path, StringComparison.Ordinal);
            });
            return ResultObjectFactory.CreateSuccess(entries.ToArray());
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<FileEntry[]>(exception);
        }
    }

    // Nur die Namen am Stueck (#926): Rechte, Pfadwaechter und Attribute kosten je Eintrag Millisekunden und laufen in eigenen Abschnitten.
    private ResultObject<(string Directory, string[] Names)> ListNamesStorageLocked(string? path)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<(string, string[])>(resolved.Status);
        AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
        return ResultObjectFactory.CreateSuccess((resolved.Value!, Directory.GetFileSystemEntries(resolved.Value!)));
    }

    /// <summary>Attribute eines gelisteten Eintrags; null, wenn er nicht sichtbar oder seit dem Auflisten verschwunden ist.</summary>
    private FileAttributes? VisibleAttributesStorageLocked(string entry)
    {
        try
        {
            // Sichtbarkeit zuerst: Cosmos folgt in GetAttributes Symlinks.
            return Visible(entry) ? File.GetAttributes(entry) : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    // Verschwinden Ordner, Laufwerk oder Anmeldung zwischen den Abschnitten, wuerden alle Eintraege uebersprungen: Fehler statt leerer Liste.
    private void RequireListableStorageLocked(string directory)
    {
        AuthorizeStorageLocked(directory, FilePermission.Read);
        _ = File.GetAttributes(directory);
    }

    private void PauseBetweenSections()
    {
        operationToken.ThrowIfCancellationRequested();
        StorageLock.YieldToWaiters();
    }

    internal const int MaximumCompletions = 4096;

    /// <summary>
    /// Sichtbare Eintraege von <paramref name="directory"/>, deren Name mit <paramref name="prefix"/> beginnt (Tab). Holt erst nur die
    /// Namen: Rechte und Typ kosten unter Cosmos einige Millisekunden je Eintrag und werden deshalb nur fuer Treffer gefragt (#926).
    /// </summary>
    internal ResultObject<FileEntry[]> CompleteNames(string? directory, string prefix)
    {
        var resolved = StorageLock.Run(() => ResolvePath(directory));
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<FileEntry[]>(resolved.Status);
        try
        {
            string[] paths = StorageLock.Run(() =>
            {
                AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
                return Directory.GetFileSystemEntries(resolved.Value!);
            });
            Array.Sort(paths, StringComparer.Ordinal);
            var found = new List<FileEntry>();
            foreach (string path in paths)
            {
                if (!Path.GetFileName(path.TrimEnd('/', '\\')).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                PauseBetweenSections();
                try
                {
                    if (StorageLock.Run(() => Visible(path) ? new FileEntry(path, (File.GetAttributes(path) & FileAttributes.Directory) != 0) : (FileEntry?)null) is { } entry)
                        found.Add(entry);
                }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { } // inzwischen geloescht
                if (found.Count > MaximumCompletions)
                    return ResultObjectFactory.CreateFailure<FileEntry[]>(ResultCode.InvalidArgument, "Zu viele Treffer.");
            }
            return ResultObjectFactory.CreateSuccess(found.ToArray());
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<FileEntry[]>(exception);
        }
    }

    /// <summary>
    /// Liest eine Textdatei und schliesst sie anschliessend. Mit <paramref name="allowMissing"/> liefert eine fehlende
    /// Datei Erfolg ohne Wert; alle anderen Fehler, auch ein fehlendes Verzeichnis, bleiben Fehler, ausser mit
    /// <paramref name="allowMissingDirectory"/> (nur wo ein fehlender Ordner wie "keine Datei" gelten darf, nicht fuer Sicherheitsdaten).
    /// </summary>
    public ResultObject<string> ReadText(string? path, bool allowMissing = false, int maximumLength = MaximumTextLength, bool allowMissingDirectory = false) => StorageLock.Run(() => ReadTextStorageLocked(path, allowMissing, maximumLength, allowMissingDirectory));

    private ResultObject<string> ReadTextStorageLocked(string? path, bool allowMissing, int maximumLength, bool allowMissingDirectory)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, creating: allowMissing);
        if (!resolved.IsOK())
        {
            return resolved;
        }

        try
        {
            if (allowMissing && access != null && !access.IsTaken(resolved.Value!))
            {
                if (ActiveSession == null || !access.Check(ActiveSession, resolved.Value!, FilePermission.Write, true).IsOK())
                    throw new UnauthorizedAccessException("Zugriff verweigert.");
                // Nur ein wirklich fehlendes Ziel darf ohne Rechtezuordnung als leer gelten.
                _ = File.GetAttributes(resolved.Value!);
                throw new UnauthorizedAccessException("Vorhandener Eintrag ohne Rechtezuordnung.");
            }
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            // Streng und ohne BOM-Umschaltung: ungueltige Bytes waeren sonst U+FFFD und beim Zurueckschreiben verloren (#201).
            using var reader = new StreamReader(resolved.Value!, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            var text = ReadToEnd(reader, maximumLength);
            return text == null
                ? ResultObjectFactory.CreateFailure<string>(TextTooLarge(maximumLength))
                : ResultObjectFactory.CreateSuccess(text);
        }
        catch (Exception exception) when (allowMissing && (exception is FileNotFoundException || allowMissingDirectory && exception is DirectoryNotFoundException))
        {
            return ResultObjectFactory.CreateSuccess<string>(null);
        }
        catch (DecoderFallbackException)
        {
            return ResultObjectFactory.CreateFailure<string>(ResultCode.InvalidArgument,
                "cause='NotUtf8' message='Die Datei ist kein gueltiges UTF-8 und wird nicht als Text gelesen oder veraendert.'");
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<string>(exception);
        }
    }

    /// <summary>Liest bis EOF (nicht nach Stream.Length: /proc-Dateien melden 0); null, wenn mehr als <paramref name="maximumLength"/> Zeichen kommen.</summary>
    internal static string? ReadToEnd(TextReader reader, int maximumLength)
    {
        var text = new StringBuilder();
        var chunk = new char[4096];
        int read;
        while ((read = reader.Read(chunk, 0, (int)Math.Min(chunk.Length, (long)maximumLength + 1 - text.Length))) > 0)
        {
            text.Append(chunk, 0, read);
            if (text.Length > maximumLength)
            {
                return null;
            }
        }

        return text.ToString();
    }

    public ResultObject<byte[]> ReadBytes(string? path, int maximumLength) => StorageLock.Run(() => ReadBytesStorageLocked(path, maximumLength));

    /// <summary>
    /// V28: liest von einem ELF-Programm nur den Teil, den der Lader braucht (<see cref="Processes.ElfFile.LoadedLength"/>); die Grenze
    /// gilt für diesen Teil. Ladybirds WebContent (175 MB, davon 117 MB ladbar) passt so unter 128 MiB, ohne die Debugabschnitte zu lesen.
    /// </summary>
    public ResultObject<byte[]> ReadExecutable(string? path, int maximumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumLength);

        // Pruefen und Oeffnen unter der Sperre, das Lesen (bis 128 MiB) blockweise wie PackageStore2.Intact: Auch ein Lesen auf dem
        // Desktopthread oder im Programmstart haelt die Platte nie laenger als einen Block von 1 MiB (Review 862 Punkt 23).
        StorageLockReadStream? stream = null;
        try
        {
            ResultObject<StorageLockReadStream?> opened = StorageLock.Run(() => OpenExecutableStorageLocked(path));
            if (!opened.IsOK()) return ResultObjectFactory.CreateFailure<byte[]>(opened.Status);
            stream = opened.Value!;
            long ReadAt(long offset, Span<byte> dst)
            {
                stream.Position = offset;
                return stream.Read(dst);
            }

            _ = Processes.ElfFile.LoadedLength(stream.Length, ReadAt, out long needed);
            if (needed < 0 || needed > maximumLength)
                return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, "Das Programm ist zu gross (ladbarer Teil ueber " + maximumLength + " Bytes).");
            if (AllocateBuffer((int)needed) is not { } data) return OutOfMemory<byte[]>();
            long read = Processes.ElfFile.ReadFull(ReadAt, 0, data);
            return ResultObjectFactory.CreateSuccess(read == data.Length ? data : data.AsSpan(0, (int)read).ToArray());
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<byte[]>(exception);
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private ResultObject<StorageLockReadStream?> OpenExecutableStorageLocked(string? path)
    {
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<StorageLockReadStream?>(resolved.Status);
        try
        {
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            return ResultObjectFactory.CreateSuccess<StorageLockReadStream?>(
                new StorageLockReadStream(new FileStream(resolved.Value!, FileMode.Open, FileAccess.Read, FileShare.Read)));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<StorageLockReadStream?>(exception);
        }
    }

    private ResultObject<byte[]> ReadBytesStorageLocked(string? path, int maximumLength)
    {
        operationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumLength);
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<byte[]>(resolved.Status);
        try
        {
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            using var stream = new FileStream(resolved.Value!, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length < 0 || length > maximumLength)
                return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, "Die Bilddatei ist zu gross.");
            // Laenge 0 kann auch "unbekannt" heissen (virtuelle Dateien wie unter Linux): dann begrenzt bis EOF lesen.
            if (length == 0) return ReadUntilEnd(stream, maximumLength, AllocateBuffer);
            if (AllocateBuffer((int)length) is not { } data) return OutOfMemory<byte[]>();
            stream.ReadExactly(data);
            return ResultObjectFactory.CreateSuccess(data);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<byte[]>(exception);
        }
    }

    /// <summary>
    /// Liest bis EOF; mehr als <paramref name="maximumLength"/> Bytes sind ein Fehler statt einer gekuerzten Datei. Gelesen wird in
    /// Bloecken und erst am Ende in einen Puffer passender Groesse kopiert; jede Anforderung laeuft ueber
    /// <paramref name="allocate"/>, damit ein ausgeschoepfter Kernel-Heap als OutOfMemory endet statt als Absturz.
    /// </summary>
    internal static ResultObject<byte[]> ReadUntilEnd(Stream stream, int maximumLength, Func<int, byte[]?>? allocate = null)
    {
        allocate ??= BufferAllocation.TryAllocate;
        const int BlockLength = 4096;
        var blocks = new List<byte[]>();
        long total = 0;
        while (true)
        {
            if (allocate(BlockLength) is not { } block) return OutOfMemory<byte[]>();
            int filled = 0, read;
            while (filled < block.Length
                   && (read = stream.Read(block, filled, (int)Math.Min(block.Length - filled, (long)maximumLength + 1 - total - filled))) > 0)
                filled += read;
            total += filled;
            if (total > maximumLength)
                return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, "Die Bilddatei ist zu gross.");
            if (filled > 0) blocks.Add(block);
            if (filled < block.Length) break;
        }

        if (allocate((int)total) is not { } data) return OutOfMemory<byte[]>();
        int offset = 0;
        foreach (byte[] block in blocks)
        {
            int count = (int)Math.Min(block.Length, total - offset);
            block.AsSpan(0, count).CopyTo(data.AsSpan(offset));
            offset += count;
        }

        return ResultObjectFactory.CreateSuccess(data);
    }

    /// <summary>Gehoert der Pfad (nach Normalisierung gegen das Arbeitsverzeichnis) zu /proc, /sys oder /dev?</summary>
    public bool IsVirtualPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && VirtualTree.IsVirtualPath(VirtualTree.Normalize(path, CurrentDirectory));

    /// <summary>
    /// Liest eine virtuelle Datei direkt aus dem Erzeuger, nie ueber System.IO (Spec E5b/E6b §0.5): auch wenn unter Root eine
    /// gleichnamige Datei liegt, wird sie nicht gelesen. /dev/zero endet wie ReadText mit dem Grenzfehler.
    /// </summary>
    public ResultObject<string> ReadVirtual(string? path, int maximumLength = MaximumTextLength)
    {
        var node = VirtualNodeFor(path, write: false);
        if (!node.IsOK()) return ResultObjectFactory.CreateFailure<string>(node.Status);
        var bytes = ReadVirtualBytes(node.Value!, maximumLength);
        if (!bytes.IsOK()) return ResultObjectFactory.CreateFailure<string>(bytes.Status);
        return bytes.Value!.Length > maximumLength
            ? ResultObjectFactory.CreateFailure<string>(TextTooLarge(maximumLength))
            : ResultObjectFactory.CreateSuccess(Encoding.UTF8.GetString(bytes.Value));
    }

    /// <summary>Gemeinsame Weiche fuer Textleser (cat, Filter, Betrachter): virtuelle Pfade aus dem Erzeuger, sonst <see cref="ReadText"/>.</summary>
    public ResultObject<string> ReadTextOrVirtual(string? path) => IsVirtualPath(path) ? ReadVirtual(path) : ReadText(path);

    /// <summary>Kinder eines virtuellen Verzeichnisses als absolute Pfade, Verzeichnisse zuerst wie <see cref="ListDirectory"/>.</summary>
    public ResultObject<FileEntry[]> ListVirtual(string? path)
    {
        var node = VirtualNodeFor(path, write: false);
        if (!node.IsOK()) return ResultObjectFactory.CreateFailure<FileEntry[]>(node.Status);
        var names = VirtualTree.List(node.Value!.Path);
        if (!names.IsOK()) return ResultObjectFactory.CreateFailure<FileEntry[]>(names.Status);
        var entries = new List<FileEntry>();
        foreach (string name in names.Value!)
        {
            string child = node.Value.Path + "/" + name;
            entries.Add(new(child, VirtualTree.Find(child)!.Kind == VirtualKind.Directory));
        }

        entries.Sort(static (left, right) =>
        {
            int type = right.IsDirectory.CompareTo(left.IsDirectory);
            return type != 0 ? type : string.Compare(left.Path, right.Path, StringComparison.Ordinal);
        });
        return ResultObjectFactory.CreateSuccess(entries.ToArray());
    }

    /// <summary>Schreiben auf /dev/null: die Daten werden verworfen; jeder andere virtuelle Pfad ist nur lesbar.</summary>
    public ResultErr WriteNull(string? path)
    {
        var node = VirtualNodeFor(path, write: true);
        return node.IsOK() ? ResultErr.CreateSuccess() : node.Status;
    }

    private ResultObject<VirtualNode> VirtualNodeFor(string? path, bool write)
    {
        if (string.IsNullOrWhiteSpace(path))
            return ResultObjectFactory.CreateFailure<VirtualNode>(ResultCode.InvalidArgument, "cause='InvalidPath' message='Ein Pfad muss angegeben werden.'");
        // Ohne Anmeldung zuerst ablehnen, damit auch die Existenz eines Namens nicht erkennbar ist.
        if (ActiveSession?.UserId == null) return ResultObjectFactory.CreateFailure<VirtualNode>(FileAccessControl.Denied());
        var node = VirtualTree.Find(VirtualTree.Normalize(path, CurrentDirectory));
        if (node is null)
            return ResultObjectFactory.CreateFailure<VirtualNode>(ResultCode.NotFound, "cause='NotFound' message='Nicht gefunden.'");
        var allowed = VirtualAccess.Check(node, ActiveSession, write);
        return allowed.IsOK() ? ResultObjectFactory.CreateSuccess(node) : ResultObjectFactory.CreateFailure<VirtualNode>(allowed);
    }

    /// <summary>Hoechstens <paramref name="maximumLength"/> + 1 Bytes, damit der Aufrufer die Ueberschreitung erkennt.</summary>
    private ResultObject<byte[]> ReadVirtualBytes(VirtualNode node, int maximumLength)
    {
        if (node.Kind == VirtualKind.Directory)
            return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, "cause='IsDirectory' message='Ist ein Verzeichnis.'");
        if (node.Kind == VirtualKind.CharacterDevice)
        {
            var handle = DeviceFileSystem.Open(node.Path["/dev/".Length..]);
            if (!handle.IsOK()) return ResultObjectFactory.CreateFailure<byte[]>(handle.Status);
            if (AllocateBuffer(maximumLength + 1) is not { } data) return OutOfMemory<byte[]>();
            int total = 0;
            try
            {
                while (total < data.Length)
                {
                    var read = handle.Value!.Read(data.AsSpan(total));
                    if (!read.IsOK()) return ResultObjectFactory.CreateFailure<byte[]>(read.Status);
                    if (read.Value == 0) break;
                    total += read.Value;
                }
            }
            finally
            {
                handle.Value!.Close();
            }

            return ResultObjectFactory.CreateSuccess(data[..total]);
        }

        var unavailable = ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure,
            "cause='SystemDataUnavailable' message='Systemdaten nicht verfuegbar.'");
        try
        {
            var snapshot = virtualSource?.Invoke(node.Path);
            return snapshot != null && snapshot.IsOK() && snapshot.Value != null ? snapshot : unavailable;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Ein werfender Erzeuger darf die Shell nicht beenden (Spec §2); die Ausnahme bleibt als Diagnose im Ergebnis.
            return ResultObjectFactory.CreateFromException<byte[]>(exception);
        }
    }

    /// <summary>
    /// Ersetzt den Inhalt einer Textdatei.
    /// </summary>
    public ResultErr WriteText(string? path, string? text, int maximumLength = MaximumTextLength) =>
        WriteText(path, text, maximumLength, out _);

    /// <summary>
    /// Wie oben; <paramref name="state"/> sagt bei einem Fehler, was am Ziel steht (Review #862, Befund 4). Wer Speicher und Platte
    /// gleich halten muss (Rechtedatei), entscheidet danach: Altstand zurueckrollen, Neustand behalten oder bei unklarem Stand sperren.
    /// </summary>
    internal ResultErr WriteText(string? path, string? text, int maximumLength, out ReplaceState state)
    {
        state = ReplaceState.Unchanged;
        if (text is null)
        {
            return ResultErr.CreateFailure(ResultCode.MissingArgument,
                "cause='InvalidInput' message='Der Dateiinhalt fehlt.'");
        }

        if (text.Length > maximumLength)
        {
            return TextTooLarge(maximumLength);
        }

        var reported = ReplaceState.Unchanged;
        var result = StorageLock.Run(() => WriteDataStorageLocked(path, () => new UTF8Encoding(false, true).GetBytes(text), false,
            outcome => reported = outcome));
        state = reported;
        return result;
    }

    /// <summary>Schreibt gepruefte Binaerdaten; auf Wunsch bleibt das Original als feste .bak-Datei erhalten.</summary>
    internal ResultErr WriteBytes(string path, byte[] data, bool keepBackup = false) => WriteBytes(path, data.AsMemory(), keepBackup);

    /// <summary>Wie oben fuer einen Ausschnitt eines Puffers, ohne ihn vorher zu kopieren (App-Speicher bis 16 MiB).</summary>
    internal ResultErr WriteBytes(string path, ReadOnlyMemory<byte> data, bool keepBackup = false)
    {
        return StorageLock.Run(() => WriteDataStorageLocked(path, () => data, keepBackup));
    }

    private ResultErr WriteDataStorageLocked(string? path, Func<ReadOnlyMemory<byte>> getData, bool keepBackup,
        Action<ReplaceState>? report = null)
    {
        operationToken.ThrowIfCancellationRequested();
        // /proc, /sys und /dev sind nie Ziel von System.IO: im Gast meldete der Pfadwaechter sonst nur 'ForeignMount' (FE Befund 2),
        // auf dem Host laege die Datei unter der Wurzel.
        if (IsVirtualPath(path))
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "cause='VirtualReadOnly' message='/proc, /sys und /dev sind nur lesbar.'");
        }

        var resolved = ResolvePath(path, creating: true);
        if (!resolved.IsOK())
        {
            return resolved.Status;
        }

        string? temporaryPath = null;
        bool temporaryCreated = false;
        FileStream? temporaryStream = null;
        bool registered = false;
        bool backupRegistered = false;
        IDisposable? writer = null;
        try
        {
            writer = BeginWrite();
            registered = AuthorizeStorageLocked(resolved.Value!, FilePermission.Write, true);
            if (keepBackup) backupRegistered = AuthorizeStorageLocked(resolved.Value! + ".bak", FilePermission.Write, true);
            ReadOnlyMemory<byte> data = getData();
            temporaryPath = Path.Combine(Path.GetDirectoryName(resolved.Value!)!, $".zehos-{Guid.NewGuid():N}.tmp");
            EnsureDirectoryEntryAvailableStorageLocked(temporaryPath);
            // Ungepuffert, damit Schreibfehler vor dem Schliessen des Handles auftreten.
            using (var stream = OpenTemporary?.Invoke(temporaryPath) ?? new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                temporaryStream = stream;
                temporaryCreated = true;
                stream.Write(data.Span);
                stream.Flush(true);
                // Cosmos meldet bei vollem ext2 keinen Fehler, sondern kuerzt still (E5-H l2: Original wurde durch eine leere Datei ersetzt).
                RequireComplete(stream.Length, data.Length);
            }

            ReplaceFileStorageLocked(temporaryPath, resolved.Value!, keepBackup);
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            var state = (exception as ReplaceException)?.State ?? ReplaceState.Unchanged;
            report?.Invoke(state);
            // Die neue Fassung liegt schon am Ziel, nur das Aufraeumen der Sicherung scheiterte: Die Datei existiert, ihre Rechte
            // bleiben; die Temp-Datei ist bereits umbenannt.
            if (state == ReplaceState.Committed) return ResultErr.CreateFromException(exception);
            try
            {
                if (temporaryCreated)
                {
                    // shortcut: Bei ENOSPC bleibt der Stream in Cosmos 3.0.94 offen; nach Runtime-Update erneut pruefen.
                    temporaryStream!.Dispose();
                    File.Delete(temporaryPath!);
                }
            }
            catch (Exception cleanupException) when (FileErrors.IsFileError(cleanupException))
            {
                return ResultErr.CreateFromException(new AggregateException(exception, cleanupException));
            }
            finally
            {
                // Erst nach dem Loeschen: Auf voller Platte braucht das Speichern der Rechte den Platz der Temp-Datei.
                if (registered) access!.ForgetCreated(resolved.Value!);
                if (backupRegistered) access!.ForgetCreated(resolved.Value! + ".bak");
            }

            return ResultErr.CreateFromException(exception);
        }
        finally { writer?.Dispose(); }
    }

    internal static void RequireComplete(long written, long expected)
    {
        if (written != expected) throw new IOException($"Schreiben unvollstaendig ({written} von {expected} Bytes); Datentraeger voll?");
    }

    /// <summary>Wie File.WriteAllBytes, prueft aber die gespeicherte Laenge (Cosmos kuerzt bei vollem ext2 still); Aufrufer halten den Speicherzugriff selbst.</summary>
    internal static void WriteAllBytesCompleteStorageLocked(string path, byte[] data)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1);
            stream.Write(data);
            stream.Flush(true);
            RequireComplete(stream.Length, data.Length);
        }
        catch (IOException)
        {
            // Ziel ist immer eine Temp- oder neue Datei: ein gekuerzter Rest darf nicht liegen bleiben (z. B. als .new, die Restore uebernimmt).
            try { File.Delete(path); } catch (IOException) { /* Der naechste Lauf ueberschreibt oder Reconcile raeumt auf. */ }
            throw;
        }
    }

    /// <summary>Haengt an oder legt an (first) und prueft die gespeicherte Laenge; Cosmos kuerzt bei vollem Datentraeger still. Aufrufer halten den Speicherzugriff.</summary>
    internal static void WriteChunkCompleteStorageLocked(FileStream stream, byte[] data, int offset, int count)
    {
        long expected = stream.Length + count;
        stream.Write(data, offset, count);
        stream.Flush(true);
        RequireComplete(stream.Length, expected);
    }

    private IDisposable? BeginWrite() => Begin(tryBeginWrite);

    private static IDisposable? Begin(Func<IDisposable?>? lease) => lease == null ? null :
        lease() ?? throw new IOException(MigrationWriteGate.BusyMessage);

    private void ReplaceFileStorageLocked(string temporaryPath, string targetPath, bool keepBackup = false)
    {
        if (!File.Exists(targetPath))
        {
            moveFile(temporaryPath, targetPath, false);
            return;
        }

        // Cosmos haengt beim Ueberschreiben einen festen Sicherungsnamen an das Ziel an.
        string backupPath = keepBackup ? targetPath + ".bak" :
            Path.Combine(Path.GetDirectoryName(targetPath)!, $".zehos-{Guid.NewGuid():N}.bak");
        string? previousBackup = null;
        if (keepBackup && File.Exists(backupPath))
        {
            previousBackup = Path.Combine(Path.GetDirectoryName(targetPath)!, $".zehos-{Guid.NewGuid():N}.bak");
            moveFile(backupPath, previousBackup, false);
        }
        try
        {
            moveFile(targetPath, backupPath, false);
            try
            {
                moveFile(temporaryPath, targetPath, false);
            }
            catch (Exception exception) when (FileErrors.IsFileError(exception))
            {
                try { moveFile(backupPath, targetPath, false); }
                catch (Exception restoreException) when (FileErrors.IsFileError(restoreException))
                {
                    throw new ReplaceException(ReplaceState.Unclear,
                        $"Wiederherstellung fehlgeschlagen. Die Originaldatei liegt unter '{backupPath}'.",
                        new AggregateException(exception, restoreException));
                }
                throw;
            }
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            // Cosmos legt beim Umbenennen erst den neuen Namen an und entfernt dann den alten: Bricht das dazwischen ab (Geraetefehler),
            // teilen sich Ziel und Sicherung dieselben Datenbloecke, und das Ziel ist nicht mehr verlaesslich.
            if (exception is not ReplaceException && File.Exists(backupPath))
                throw new ReplaceException(ReplaceState.Unclear, $"Umbenennen unvollstaendig; die Originaldatei liegt auch unter '{backupPath}'.", exception);
            // Liegt das Original nach gescheiterter Wiederherstellung noch unter backupPath, bleibt die aeltere Sicherung unter ihrem Ausweichnamen.
            if (previousBackup != null && !File.Exists(backupPath))
            {
                try { moveFile(previousBackup, backupPath, false); }
                catch (Exception restoreException) when (FileErrors.IsFileError(restoreException))
                {
                    // Der Zustand des Ziels bleibt der des ersten Fehlers; beide Pfade stehen in der Meldung.
                    string message = $"{exception.Message} Vorherige Sicherung liegt unter '{previousBackup}'.";
                    var both = new AggregateException(exception, restoreException);
                    if (exception is ReplaceException { State: ReplaceState.Unclear }) throw new ReplaceException(ReplaceState.Unclear, message, both);
                    throw new IOException(message, both);
                }
            }
            throw;
        }

        // Ab hier ist die neue Fassung aktiv. Scheitert nur noch das Loeschen einer Sicherung, darf der Aufrufer das nicht als
        // "Altstand" lesen (Review #862, Befund 4): Die Rechteverwaltung naehme sonst Eintraege zurueck, die schon auf der Platte stehen.
        try
        {
            if (!keepBackup) ReplaceDelete(backupPath);
            if (previousBackup != null) ReplaceDelete(previousBackup);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            throw new ReplaceException(ReplaceState.Committed,
                $"Neue Fassung gespeichert, Sicherung nicht entfernt: '{(keepBackup ? previousBackup : backupPath)}'.", exception);
        }
    }

    /// <summary>
    /// Erstellt ein Verzeichnis samt fehlenden Elternverzeichnissen.
    /// </summary>
    public ResultErr CreateDirectory(string? path) => StorageLock.Run(() => CreateDirectoryStorageLocked(path));

    private ResultErr CreateDirectoryStorageLocked(string? path)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, creating: true);
        if (!resolved.IsOK())
        {
            return resolved.Status;
        }

        bool registered = false;
        IDisposable? writer = null;
        try
        {
            writer = BeginWrite();
            registered = AuthorizeStorageLocked(resolved.Value!, FilePermission.Write, true);
            EnsureDirectoryEntryAvailableStorageLocked(resolved.Value!, createParents: true);
            Directory.CreateDirectory(resolved.Value!);
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            if (registered) access!.ForgetCreated(resolved.Value!);
            return ResultErr.CreateFromException(exception);
        }
        finally { writer?.Dispose(); }
    }

    /// <summary>
    /// Wechselt nur bei einem erreichbaren Verzeichnis den Shellpfad.
    /// </summary>
    public ResultErr ChangeDirectory(string? path) => StorageLock.Run(() => ChangeDirectoryStorageLocked(path));

    private ResultErr ChangeDirectoryStorageLocked(string? path)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path);
        if (!resolved.IsOK())
        {
            return resolved.Status;
        }

        try
        {
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            FileAttributes attributes = File.GetAttributes(resolved.Value!);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                return ResultErr.CreateFailure(ResultCode.InvalidArgument,
                    $"cause='NotDirectory' message='Kein Verzeichnis: {resolved.Value}'");
            }

            CurrentDirectory = resolved.Value!;
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFromException(exception);
        }
    }

    public ResultErr CopyFile(string? source, string? target) => TransferFile(source, target, false);

    // Umbenennen bewegt keine Daten und bleibt ein Abschnitt.
    public ResultErr MoveFile(string? source, string? target) => StorageLock.Run(() => TransferFile(source, target, true));

    /// <summary>
    /// Vorbereiten, blockweise kopieren, abschliessen (#926): Beim Kopieren ist die Speicher-Sperre zwischen den Bloecken frei, das
    /// Schreibrecht auf das Laufwerk bleibt durchgehend belegt (Aushaengen lehnt ab) und haengt am Thread. Abbrechbar bis zum Abschluss.
    /// </summary>
    private ResultErr TransferFile(string? source, string? target, bool moving)
    {
        string from = "", to = "";
        bool registered = false;
        string? temporary = null;
        FileStream? input = null, output = null;
        IDisposable? writer = null;
        long length = 0;
        try
        {
            var prepared = StorageLock.Run(() =>
            {
                operationToken.ThrowIfCancellationRequested();
                var resolvedSource = ResolvePath(source);
                if (!resolvedSource.IsOK()) return resolvedSource.Status;
                var resolvedTarget = ResolvePath(target, creating: true);
                if (!resolvedTarget.IsOK()) return resolvedTarget.Status;
                from = resolvedSource.Value!;
                to = resolvedTarget.Value!;
                writer = moving ? BeginWrite() : Begin(TryBeginCopy ?? tryBeginWrite);
                AuthorizeStorageLocked(from, moving ? FilePermission.Read | FilePermission.Write : FilePermission.Read);
                if (moving) AuthorizeStorageLocked(Path.GetDirectoryName(from)!, FilePermission.Write);
                // Oeffnen prueft auch fehlende Quellen, bevor Zielrechte angelegt werden.
                input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read);
                // Geraete liefern kein EOF (/dev/zero wuerde die Platte fuellen); geprueft vor jedem Ziel oder Rechte-Eintrag.
                if (!isRegularFile(from)) throw new IOException("Keine regulaere Datei (Geraet oder Sonderdatei).");
                if (access != null && (ActiveSession == null || !access.Check(ActiveSession, to, FilePermission.Write, true).IsOK()))
                    throw new UnauthorizedAccessException("Zugriff verweigert.");
                if (File.Exists(to) || Directory.Exists(to) || (access?.IsTaken(to) ?? false))
                    throw new IOException("Das Ziel existiert bereits.");
                // Gleichverzeichniges Rename verbraucht dauerhaft keinen weiteren Eintrag.
                if (moving && !string.Equals(Path.GetDirectoryName(from), Path.GetDirectoryName(to), StringComparison.Ordinal))
                    EnsureDirectoryEntryAvailableStorageLocked(to);
                if (moving && access != null)
                {
                    RequireSaved(access.PrepareMove(from, to));
                    registered = true;
                }
                else
                {
                    registered = AuthorizeStorageLocked(to, FilePermission.Write, true);
                    if (registered) access!.CopyTargets.Add(to);
                }
                if (!moving)
                {
                    length = input.Length;
                    temporary = Path.Combine(Path.GetDirectoryName(to)!, $".zehos-{Guid.NewGuid():N}.tmp");
                    EnsureDirectoryEntryAvailableStorageLocked(temporary);
                    output = OpenTemporary?.Invoke(temporary) ?? new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
                }
                return ResultErr.CreateSuccess();
            });
            if (!prepared.IsOK()) return prepared;

            if (!moving)
            {
                byte[] buffer = AllocateBuffer((int)Math.Clamp(length, 1, StorageLock.CopyChunkBytes))
                    ?? throw new IOException("Kein Speicher fuer den Kopierpuffer.");
                long copied = 0;
                int read;
                do
                {
                    PauseBetweenSections();
                    read = StorageLock.Run(() =>
                    {
                        int count = input!.Read(buffer, 0, buffer.Length);
                        output!.Write(buffer, 0, count);
                        return count;
                    });
                    copied += read;
                    ReportCopied(copied, length);
                }
                while (read > 0 && copied <= length); // Eine wachsende Quelle endet hier statt die Platte zu fuellen.

                PauseBetweenSections();
                StorageLock.Run(() =>
                {
                    output!.Flush(true);
                    RequireComplete(output.Length, copied);
                    if (copied != length || input!.Length != length) throw new IOException("Quelle wurde waehrend des Kopierens geaendert.");
                });
                PauseBetweenSections();
            }

            return StorageLock.Run(() =>
            {
                input!.Dispose();
                output?.Dispose();
                if (!moving)
                {
                    // Seit dem Vorbereiten koennen Freigaben, Konto oder Pfad (Symlink, Mount) sich geaendert haben.
                    if (access != null && (!access.Contains(to) || !access.Check(ActiveSession!, to, FilePermission.Write, true).IsOK()))
                        throw new UnauthorizedAccessException("Rechte am Ziel wurden waehrend des Kopierens zurueckgenommen.");
                    if (File.Exists(to) || Directory.Exists(to)) throw new IOException("Das Ziel existiert bereits.");
                }
                moveFile(moving ? from : temporary!, to, false);
                temporary = null;
                access?.CopyTargets.Remove(to);
                return moving && access != null ? access.RemoveEntry(from) : ResultErr.CreateSuccess();
            });
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception) || exception is OperationCanceledException)
        {
            try
            {
                StorageLock.Run(() =>
                {
                    try
                    {
                        if (temporary == null) return;
                        output?.Dispose();
                        File.Delete(temporary);
                    }
                    finally
                    {
                        // Erst nach dem Loeschen: Auf voller Platte braucht das Speichern der Rechte den Platz der Temp-Datei.
                        // Entstand waehrend des Kopierens eine Datei am Ziel, gehoert der Eintrag jetzt zu ihr.
                        if (registered) access!.CopyTargets.Remove(to);
                        if (registered && !File.Exists(to) && !Directory.Exists(to)) access!.ForgetCreated(to);
                    }
                });
            }
            catch (Exception cleanupException) when (FileErrors.IsFileError(cleanupException))
            {
                return ResultErr.CreateFromException(new AggregateException(exception, cleanupException));
            }
            if (exception is OperationCanceledException) throw;
            return ResultErr.CreateFromException(exception);
        }
        finally
        {
            // Auch Schliessen ist ein Plattenzugriff.
            try { StorageLock.Run(() => { input?.Dispose(); output?.Dispose(); }); }
            finally { writer?.Dispose(); }
        }
    }

    public ResultErr DeleteFile(string? path) => StorageLock.Run(() => DeleteEntryStorageLocked(path, false));
    public ResultErr DeleteDirectory(string? path) => StorageLock.Run(() => DeleteEntryStorageLocked(path, true));

    private ResultErr DeleteEntryStorageLocked(string? path, bool directory)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return resolved.Status;
        try
        {
            using var writer = BeginWrite();
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Write);
            AuthorizeStorageLocked(Path.GetDirectoryName(resolved.Value!)!, FilePermission.Write);
            StringComparison comparison = access?.Comparison ?? StringComparison.OrdinalIgnoreCase;
            if (directory && (string.Equals(resolved.Value, CurrentDirectory, comparison) ||
                CurrentDirectory.StartsWith(Path.TrimEndingDirectorySeparator(resolved.Value!) + Path.DirectorySeparatorChar, comparison)))
                throw new IOException("Das Arbeitsverzeichnis oder dessen Elternverzeichnis darf nicht geloescht werden.");
            FileAttributes attributes = File.GetAttributes(resolved.Value!);
            if (((attributes & FileAttributes.Directory) != 0) != directory)
                throw new IOException(directory ? "Kein Verzeichnis." : "Keine Datei.");
            if (directory) Directory.Delete(resolved.Value!, false);
            else File.Delete(resolved.Value!);
            return access?.RemoveEntry(resolved.Value!) ?? ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultErr.CreateFromException(exception); }
    }

    /// <param name="createNew">Schlaegt bei vorhandener Datei fehl (kein Race zwischen Pruefung und Anlegen).</param>
    public ResultErr Touch(string? path, bool createNew = false) => StorageLock.Run(() => TouchStorageLocked(path, createNew));

    private ResultErr TouchStorageLocked(string? path, bool createNew)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, creating: true);
        if (!resolved.IsOK()) return resolved.Status;
        bool registered = false;
        IDisposable? writer = null;
        try
        {
            writer = BeginWrite();
            registered = AuthorizeStorageLocked(resolved.Value!, FilePermission.Write, true);
            EnsureDirectoryEntryAvailableStorageLocked(resolved.Value!);
            using (var stream = new FileStream(resolved.Value!, createNew ? FileMode.CreateNew : FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                stream.Flush(true);
            // Cosmos 3.0.94 bestaetigt Zeitstempel ohne Aenderung; auf dem Host werden sie aktualisiert.
            File.SetLastWriteTimeUtc(resolved.Value!, DateTime.UtcNow);
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            if (registered) access!.ForgetCreated(resolved.Value!);
            return ResultErr.CreateFromException(exception);
        }
        finally { writer?.Dispose(); }
    }

    public ResultObject<long> GetFileSize(string? path) => StorageLock.Run(() => GetFileSizeStorageLocked(path));

    private ResultObject<long> GetFileSizeStorageLocked(string? path)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<long>(resolved.Status);
        try
        {
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            using var stream = new FileStream(resolved.Value!, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ResultObjectFactory.CreateSuccess(stream.Length);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        { return ResultObjectFactory.CreateFailure<long>(ResultCode.NotFound, "cause='NotFound' message='Nicht gefunden.'"); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultObjectFactory.CreateFromException<long>(exception); }
    }

    public ResultObject<(long TotalBytes, long AvailableBytes)> GetDiskSpace(string? path) => StorageLock.Run(() => GetDiskSpaceStorageLocked(path));

    private ResultObject<(long TotalBytes, long AvailableBytes)> GetDiskSpaceStorageLocked(string? path)
    {
        operationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path);
        if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<(long, long)>(resolved.Status);
        try
        {
            AuthorizeStorageLocked(resolved.Value!, FilePermission.Read);
            _ = File.GetAttributes(resolved.Value!);
            return diskSpace?.Invoke(resolved.Value!) ??
                ResultObjectFactory.CreateFailure<(long, long)>(ResultCode.Failure, "Speicherstatistik ist ohne Dateisystemadapter nicht verfuegbar.");
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultObjectFactory.CreateFromException<(long, long)>(exception); }
    }

    internal const int MaximumSearchEntries = 1024;

    public ResultObject<FileEntry[]> FindEntries(string? path, string name = "")
    {
        var pending = new Stack<string>();
        var found = new List<FileEntry>();
        int visited = 0;
        try
        {
            var resolved = StorageLock.Run(() => ResolvePath(path));
            if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<FileEntry[]>(resolved.Status);
            string root = resolved.Value!;
            pending.Push(root);
            while (pending.Count > 0)
            {
                PauseBetweenSections();
                string directory = pending.Pop();
                int remaining = MaximumSearchEntries - visited;
                foreach (string entryPath in StorageLock.Run(() => SearchNamesStorageLocked(directory, directory != root, remaining + 1)))
                {
                    if (++visited > MaximumSearchEntries)
                        return ResultObjectFactory.CreateFailure<FileEntry[]>(ResultCode.InvalidArgument, "Suche auf 1024 Eintraege begrenzt.");
                    PauseBetweenSections();
                    if (StorageLock.Run(() => VisibleAttributesStorageLocked(entryPath)) is not { } attributes) continue;
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var entry = new FileEntry(entryPath, (attributes & FileAttributes.Directory) != 0);
                    if (Path.GetFileName(entry.Path).Contains(name, StringComparison.OrdinalIgnoreCase)) found.Add(entry);
                    if (entry.IsDirectory) pending.Push(entry.Path);
                }
            }

            StorageLock.Run(() => RequireListableStorageLocked(root));
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultObjectFactory.CreateFromException<FileEntry[]>(exception); }
        return ResultObjectFactory.CreateSuccess(found.ToArray());
    }

    /// <summary>Hoechstens <paramref name="maximum"/> Namen: Auch unsichtbare Eintraege duerfen das Arbeitsbudget nicht umgehen.</summary>
    private List<string> SearchNamesStorageLocked(string directory, bool nested, int maximum)
    {
        var names = new List<string>();
        // Ein Unterordner darf seit seinem Fund verschwunden sein, der Startordner nicht.
        if (nested && VisibleAttributesStorageLocked(directory) == null) return names;
        AuthorizeStorageLocked(directory, FilePermission.Read);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Die Suche folgt keinen Verknuepfungen.");
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            names.Add(entry);
            if (names.Count >= maximum) break;
        }

        return names;
    }

    public ResultObject<long> GetDirectorySize(string? path)
    {
        try
        {
            var (resolved, isFile) = StorageLock.Run(() =>
            {
                operationToken.ThrowIfCancellationRequested();
                var full = ResolvePath(path);
                if (!full.IsOK()) return (full, false);
                AuthorizeStorageLocked(full.Value!, FilePermission.Read);
                return (full, (File.GetAttributes(full.Value!) & FileAttributes.Directory) == 0);
            });
            if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<long>(resolved.Status);
            if (isFile) return GetFileSize(resolved.Value);
            var entries = FindEntries(resolved.Value);
            if (!entries.IsOK()) return ResultObjectFactory.CreateFailure<long>(entries.Status);
            long size = 0;
            foreach (var entry in entries.Value!)
            {
                if (entry.IsDirectory) continue;
                PauseBetweenSections();
                var length = StorageLock.Run(() =>
                {
                    var current = GetFileSizeStorageLocked(entry.Path);
                    return current.IsOK() || VisibleAttributesStorageLocked(entry.Path) != null ? current : ResultObjectFactory.CreateSuccess(0L);
                });
                if (!length.IsOK()) return length;
                size += length.Value;
            }

            StorageLock.Run(() => RequireListableStorageLocked(resolved.Value!));
            return ResultObjectFactory.CreateSuccess(size);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultObjectFactory.CreateFromException<long>(exception); }
    }

    /// <summary>
    /// Grenzen rekursiver Aufträge (F1, Entscheidung FE2): Jeder angelegte oder gelöschte Eintrag speichert die Rechtedatei einzeln
    /// neu, und ein Auftrag ist nicht atomar. Die Tiefe begrenzt zusätzlich Pfadlänge und Stapel. 300 statt 500 hält die 60-s-Vorgabe
    /// (F2-Gast, QEMU KVM: cp -r mit 499 Einträgen 41-66 s).
    /// </summary>
    internal const int MaximumTreeEntries = 300, MaximumTreeDepth = 32;

    // Platz je Rechteeintrag neben dem Base64-Pfad: "P|", "|", Kontokennung (32 Zeichen) und Zeilenende, mit Reserve.
    private const int RightsEntryOverhead = 64;

    /// <summary>Zählt Dateien und Ordner unterhalb von <paramref name="path"/> (ohne <paramref name="path"/> selbst). Fehler bei mehr
    /// als <see cref="MaximumTreeEntries"/>, tiefer als <see cref="MaximumTreeDepth"/> oder wenn der Baum eine Verknüpfung oder
    /// Sonderdatei enthält. Beim Zaehlen vor einfachem Ordnerloeschen gilt eine unverfolgte Host-Verknuepfung
    /// als leer. Ein ablehnender Pfadwaechter hat weiterhin Vorrang.</summary>
    public ResultObject<int> CountTree(string? path, bool countLinkRootAsEmpty = false)
    {
        try
        {
            var resolved = StorageLock.Run(() =>
            {
                operationToken.ThrowIfCancellationRequested();
                return ResolvePath(path);
            });
            if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<int>(resolved.Status);
            return ResultObjectFactory.CreateSuccess(ScanTree(TreePath(resolved.Value!), countLinkRootAsEmpty).Count);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        { return ResultObjectFactory.CreateFromException<int>(exception); }
    }

    /// <summary>
    /// Kopiert einen Ordner samt Inhalt. Abgelehnt ohne Änderung: Quelle ist kein Ordner, Ziel existiert, Ziel liegt in der Quelle,
    /// Baum über den Grenzen oder mit Verknüpfung/Sonderdatei, zu wenig Platz in der Rechtedatei. Danach je Eintrag
    /// <see cref="CreateDirectory"/> bzw. <see cref="CopyFile"/> mit absoluten Pfaden, Eltern vor Kindern. Liefert die Zahl der
    /// angelegten Einträge einschließlich des Zielordners; bei Fehler oder Abbruch steht sie in der Meldung („… nach N Eintraegen“),
    /// das bis dahin Angelegte bleibt (FE2).
    /// </summary>
    public ResultObject<int> CopyTree(string? source, string? target)
    {
        int created = 0;
        try
        {
            // Einmal aufgelöst: Ändert sich das Arbeitsverzeichnis während des Auftrags, bleiben Quelle und Ziel dieselben.
            var resolved = StorageLock.Run(() =>
            {
                operationToken.ThrowIfCancellationRequested();
                var from = ResolvePath(source);
                if (!from.IsOK()) return ResultObjectFactory.CreateFailure<(string, string)>(from.Status);
                var to = ResolvePath(target, creating: true);
                if (!to.IsOK()) return ResultObjectFactory.CreateFailure<(string, string)>(to.Status);
                return ResultObjectFactory.CreateSuccess((TreePath(from.Value!), TreePath(to.Value!)));
            });
            if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<int>(resolved.Status);
            var (from, to) = resolved.Value;
            StorageLock.Run(() => RequireCopyTargetStorageLocked(from, to));
            List<FileEntry> entries = ScanTree(from);
            var targets = new string[entries.Count];
            for (int index = 0; index < entries.Count; index++)
                targets[index] = Path.Combine(to, entries[index].Path[from.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            StorageLock.Run(() =>
            {
                // Der Baum kann sich seit der ersten Prüfung geändert haben; das Ziel auch.
                RequireCopyTargetStorageLocked(from, to);
                RequireRightsCapacityStorageLocked(to, targets);
            });

            // Ab hier nicht atomar (FE2): Jeder Schritt ist eine eigene Operation mit eigener Sperre, Rechteprüfung und Abbruchstelle.
            var step = StorageLock.Run(() => CreateNewDirectoryStorageLocked(to));
            if (!step.IsOK()) return ResultObjectFactory.CreateFailure<int>(step);
            created = 1;
            for (int index = 0; index < entries.Count; index++)
            {
                PauseBetweenSections();
                string destination = targets[index];
                step = entries[index].IsDirectory ? StorageLock.Run(() => CreateNewDirectoryStorageLocked(destination)) : CopyFile(entries[index].Path, destination);
                if (!step.IsOK()) return PartialTree(step, created, entries[index].Path);
                created++;
            }
            return ResultObjectFactory.CreateSuccess(created);
        }
        catch (OperationCanceledException) { return CancelledTree(created); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            var failed = ResultErr.CreateFromException(exception);
            return PartialTree(failed, created);
        }
    }

    /// <summary>
    /// Löscht einen Ordner samt Inhalt, Kinder vor ihren Eltern, über <see cref="DeleteFile"/> und <see cref="DeleteDirectory"/>.
    /// Abgelehnt ohne Änderung: kein Ordner; Arbeitsverzeichnis des Dienstes oder dessen Elternordner; ein Pfad ohne Elternordner ("/");
    /// die Verwaltungswurzel; ein Benutzerverzeichnis oder ein Baum, der eines enthält; Baum über den Grenzen oder mit
    /// Verknüpfung/Sonderdatei. Liefert die Zahl der gelöschten Einträge einschließlich des Ordners; bei Fehler oder Abbruch steht sie in
    /// der Meldung, der Rest bleibt (FE2).
    /// </summary>
    public ResultObject<int> DeleteTree(string? path)
    {
        int deleted = 0;
        try
        {
            var resolved = StorageLock.Run(() =>
            {
                operationToken.ThrowIfCancellationRequested();
                var full = ResolvePath(path);
                if (full.IsOK()) RequireDeletableTreeStorageLocked(TreePath(full.Value!));
                return full;
            });
            if (!resolved.IsOK()) return ResultObjectFactory.CreateFailure<int>(resolved.Status);
            string root = TreePath(resolved.Value!);
            // Auch wenn der Aufrufer schon gezählt hat: Der Baum kann sich seitdem geändert haben.
            List<FileEntry> entries = ScanTree(root);
            StorageLock.Run(() =>
            {
                RequireDeletableTreeStorageLocked(root);
                if (access == null) return;
                foreach (var entry in entries)
                    if (entry.IsDirectory && access.IsHome(entry.Path))
                        throw new IOException($"cause='ProtectedTree' message='Der Ordner enthaelt ein Benutzerverzeichnis: {entry.Path}'");
                // Dieselbe Pruefung wie DeleteFile/DeleteDirectory, aber vorab: Fremde Eintraege und liegengebliebene Temp-Dateien
                // (.zehos-*, nie verwaltbar) brechen ab, bevor etwas geloescht ist, und die Meldung nennt den Eintrag.
                foreach (var entry in entries)
                    try
                    {
                        AuthorizeStorageLocked(entry.Path, FilePermission.Write);
                        AuthorizeStorageLocked(Path.GetDirectoryName(entry.Path)!, FilePermission.Write);
                    }
                    catch (UnauthorizedAccessException)
                    { throw new UnauthorizedAccessException($"Zugriff verweigert: {entry.Path}"); }
            });

            // Umgekehrte Fundreihenfolge: Jeder Eintrag steht in der Liste hinter seinem Elternordner, also kommen Kinder zuerst.
            for (int index = entries.Count - 1; index >= 0; index--)
            {
                PauseBetweenSections();
                var step = entries[index].IsDirectory ? DeleteDirectory(entries[index].Path) : DeleteFile(entries[index].Path);
                if (!step.IsOK()) return PartialTree(step, deleted, entries[index].Path);
                deleted++;
            }
            PauseBetweenSections();
            var last = DeleteDirectory(root);
            if (!last.IsOK()) return PartialTree(last, deleted, root);
            return ResultObjectFactory.CreateSuccess(deleted + 1);
        }
        catch (OperationCanceledException) { return CancelledTree(deleted); }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            var failed = ResultErr.CreateFromException(exception);
            return PartialTree(failed, deleted);
        }
    }

    /// <summary>
    /// Alle Einträge unterhalb des aufgelösten Ordners <paramref name="root"/>, jeder hinter seinem Elternordner. Wirft bei Grenzen,
    /// Verknüpfungen, Sonderdateien und unlesbaren Ordnern. Auflisten wie <see cref="FindEntries"/> in Abschnitten, nicht über
    /// <see cref="ListDirectory"/>: Das folgt Verknüpfungen und überginge unsichtbare Einträge, die ein Löschen dann nicht fände.
    /// </summary>
    private List<FileEntry> ScanTree(string root, bool countLinkRootAsEmpty = false)
    {
        bool scan = StorageLock.Run(() =>
        {
            AuthorizeStorageLocked(root, FilePermission.Read);
            // Nur ohne VFS-Pfadwaechter: Hostattribute erkennen den Link selbst, Cosmos folgt ihm.
            if (countLinkRootAsEmpty && pathGuard == null && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return false;
            if (!IsTreeDirectoryStorageLocked(root))
                throw new IOException($"cause='NotDirectory' message='Kein Verzeichnis: {root}'");
            return true;
        });
        if (!scan) return [];
        var entries = new List<FileEntry>();
        var pending = new Stack<(string Directory, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            PauseBetweenSections();
            var (directory, depth) = pending.Pop();
            // Eins über dem Rest reicht, um die Grenze zu erkennen; mehr Namen holt auch ein riesiger Ordner nicht.
            int maximum = MaximumTreeEntries - entries.Count + 1;
            string[] names = StorageLock.Run(() =>
            {
                AuthorizeStorageLocked(directory, FilePermission.Read);
                var found = new List<string>();
                foreach (string name in Directory.EnumerateFileSystemEntries(directory))
                {
                    found.Add(name);
                    if (found.Count >= maximum) break;
                }
                return found.ToArray();
            });
            Array.Sort(names, StringComparer.Ordinal);
            foreach (string entry in names)
            {
                if (entries.Count >= MaximumTreeEntries)
                    throw new IOException($"cause='TreeTooLarge' message='Rekursiv hoechstens {MaximumTreeEntries} Eintraege.'");
                if (depth >= MaximumTreeDepth)
                    throw new IOException($"cause='TreeTooDeep' message='Rekursiv hoechstens {MaximumTreeDepth} Ebenen.'");
                PauseBetweenSections();
                bool isDirectory = StorageLock.Run(() => IsTreeDirectoryStorageLocked(entry));
                entries.Add(new(entry, isDirectory));
                if (isDirectory) pending.Push((entry, depth + 1));
            }
        }

        StorageLock.Run(() => RequireListableStorageLocked(root));
        return entries;
    }

    /// <returns>true für einen Ordner, false für eine reguläre Datei; alles andere wirft.</returns>
    private bool IsTreeDirectoryStorageLocked(string entry)
    {
        // Zuerst der Pfadwaechter (Symlinks, fremde Einhaengepunkte): Cosmos folgt in GetAttributes Symlinks.
        var guarded = FileAccessControl.RunGuard(pathGuard, entry, false);
        if (!guarded.IsOK()) throw new NotSupportedException(guarded.Message);
        FileAttributes attributes = File.GetAttributes(entry);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException($"cause='Symlink' message='Verknuepfungen werden nicht rekursiv bearbeitet: {entry}'");
        if ((attributes & FileAttributes.Directory) != 0) return true;
        if ((attributes & FileAttributes.Device) != 0 || !isRegularFile(entry))
            throw new NotSupportedException($"cause='SpecialFile' message='Sonderdateien werden nicht rekursiv bearbeitet: {entry}'");
        return false;
    }

    private void RequireCopyTargetStorageLocked(string from, string to)
    {
        StringComparison comparison = access?.Comparison ?? StringComparison.OrdinalIgnoreCase;
        if (string.Equals(from, to, comparison) || to.StartsWith(ChildPrefix(from), comparison))
            throw new IOException("cause='TargetInsideSource' message='Das Ziel liegt im kopierten Ordner.'");
        if (File.Exists(to) || Directory.Exists(to) || (access?.IsTaken(to) ?? false))
            throw new IOException("Das Ziel existiert bereits.");
        // CreateDirectory legte fehlende Eltern an (mkdir -p); kopiert wird nur in einen vorhandenen Ordner.
        if (Path.GetDirectoryName(to) is not { } parent || !Directory.Exists(parent))
            throw new IOException($"cause='MissingParent' message='Zielordner fehlt: {Path.GetDirectoryName(to)}'");
    }

    // Jeder kopierte Eintrag bekommt eine Zeile in der Rechtedatei; läuft sie mitten im Auftrag über, bleibt ein halber Baum.
    private void RequireRightsCapacityStorageLocked(string to, string[] targets)
    {
        if (access?.FreeCharacters is not { } free) return;
        int longest = Encoding.UTF8.GetByteCount(to);
        foreach (string path in targets) longest = Math.Max(longest, Encoding.UTF8.GetByteCount(path));
        long needed = (long)(targets.Length + 1) * ((longest + 2) / 3 * 4 + RightsEntryOverhead);
        if (needed > free())
            throw new IOException($"cause='RightsFull' message='Rechtedatenbank hat nicht genug Platz fuer {targets.Length + 1} Eintraege.'");
    }

    private ResultErr CreateNewDirectoryStorageLocked(string path)
    {
        // Ein Ordner, den inzwischen jemand anders angelegt hat, wird nicht still mitbenutzt.
        if (File.Exists(path) || Directory.Exists(path) || (access?.IsTaken(path) ?? false))
            return ResultErr.CreateFailure(ResultCode.Failure, $"cause='TargetExists' message='Das Ziel existiert bereits: {path}'");
        if (Path.GetDirectoryName(path) is not { } parent || !Directory.Exists(parent))
            return ResultErr.CreateFailure(ResultCode.Failure, $"cause='MissingParent' message='Zielordner fehlt: {Path.GetDirectoryName(path)}'");
        return CreateDirectoryStorageLocked(path);
    }

    private void RequireDeletableTreeStorageLocked(string path)
    {
        StringComparison comparison = access?.Comparison ?? StringComparison.OrdinalIgnoreCase;
        if (Path.GetDirectoryName(path) == null)
            throw new IOException("cause='ProtectedTree' message='Die Wurzel wird nicht rekursiv geloescht.'");
        if (access != null && string.Equals(path, access.RootDirectory, comparison))
            throw new IOException("cause='ProtectedTree' message='Die Verwaltungswurzel wird nicht rekursiv geloescht.'");
        if (access != null && access.IsHome(path))
            throw new IOException("cause='ProtectedTree' message='Ein Benutzerverzeichnis wird nicht rekursiv geloescht.'");
        if (string.Equals(path, CurrentDirectory, comparison) ||
            CurrentDirectory.StartsWith(ChildPrefix(path), comparison))
            throw new IOException("Das Arbeitsverzeichnis oder dessen Elternverzeichnis darf nicht geloescht werden.");
    }

    // Path.GetDirectoryName("a/b/") liefert "a/b"; ohne Normalisierung meldete "cp -r a b/" einen fehlenden Zielordner. Die Wurzel bleibt.
    private static string TreePath(string path) => Path.TrimEndingDirectorySeparator(path);

    // Fuer die Wurzel "/" ist das Praefix "/" selbst, nicht "//" (wie FileAccessControl.IsManagedPath).
    private static string ChildPrefix(string directory) =>
        Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;

    // Vor der ersten Aenderung nur die Meldung; danach mit Zahl und dem Eintrag, an dem es scheiterte.
    private static ResultObject<int> PartialTree(ResultErr failed, int count, string? entry = null) => count == 0
        ? ResultObjectFactory.CreateFailure<int>(failed)
        : ResultObjectFactory.CreateFailure<int>(failed.Code, entry == null
            ? $"{failed.Message} (nach {count} Eintraegen)"
            : $"{failed.Message} (bei {entry}, nach {count} Eintraegen)");

    private static ResultObject<int> CancelledTree(int count) =>
        ResultObjectFactory.CreateFailure<int>(ResultCode.Failure, $"cause='Cancelled' message='Abgebrochen nach {count} Eintraegen.'");

    /// <summary>
    /// Absoluter Pfad, erst nach dem Pfadwaechter (Etappe 3): jeder Symlink und jede fremde Mountgrenze wird abgelehnt,
    /// ein fehlendes Blatt nur bei <paramref name="creating"/>. Restrisiko: zwischen Pruefung und IO kann sich der Baum aendern
    /// (ZehOS selbst legt keine Symlinks an).
    /// </summary>
    internal ResultObject<string> ResolvePath(string? path, bool creating = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ResultObjectFactory.CreateFailure<string>(ResultCode.InvalidArgument,
                "cause='InvalidPath' message='Ein Pfad muss angegeben werden.'");
        }

        try
        {
            string full = Path.GetFullPath(path, CurrentDirectory);
            var guarded = FileAccessControl.RunGuard(pathGuard, full, creating);
            return guarded.IsOK() ? ResultObjectFactory.CreateSuccess(full) : ResultObjectFactory.CreateFailure<string>(guarded);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFromException<string>(exception);
        }
    }

    /// <summary>Hoststandard: vorhandener Eintrag ohne Verzeichnis-, Geraete- oder Reparse-Kennung; Fehler gelten als nicht regulaer.</summary>
    private static bool IsRegularHostFile(string path)
    {
        try
        {
            return StorageLock.Run(() => (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) == 0);
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return false;
        }
    }

    private void EnsureDirectoryEntryAvailableStorageLocked(string path, bool createParents = false)
    {
        if (directoryEntryLimit == null || File.Exists(path) || Directory.Exists(path)) return;
        string? parent = Path.GetDirectoryName(path);
        // mkdir -p benoetigt nur im ersten vorhandenen Elternordner einen neuen Eintrag; darunter sind die Ordner neu.
        while (createParents && parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
        if (parent == null || !Directory.Exists(parent)) return;
        int? maximum = directoryEntryLimit(parent);
        if (maximum == null) return;
        int count = 0;
        foreach (string _ in Directory.EnumerateFileSystemEntries(parent))
        {
            if (++count >= maximum.Value)
                throw new IOException($"cause='DirectoryEntryLimit' message='Verzeichnis {parent} ist auf {maximum.Value} Eintraege begrenzt; zuerst einen Eintrag entfernen oder einen anderen Ordner verwenden.'");
        }
    }

    private static ResultObject<T> OutOfMemory<T>() =>
        ResultObjectFactory.CreateFailure<T>(ResultCode.Failure, "cause='OutOfMemory' message='Kein Speicher fuer den Lesepuffer.'");

    /// <returns>true, wenn dafuer ein neuer Rechte-Eintrag angelegt wurde.</returns>
    private bool AuthorizeStorageLocked(string path, FilePermission permission, bool creating = false)
    {
        if (access == null) return false;
        if (ActiveSession == null || !access.Check(ActiveSession, path, permission, creating).IsOK())
            throw new UnauthorizedAccessException("Zugriff verweigert.");
        if (!creating || access.IsTaken(path)) return false;
        // Vorhandene, auch ueber FAT-Kurznamen erreichbare Eintraege muessen explizit zugeordnet sein.
        if (File.Exists(path) || Directory.Exists(path))
            throw new UnauthorizedAccessException("Vorhandener Eintrag ohne Rechtezuordnung.");
        RequireSaved(access.RegisterCreated(ActiveSession, path));
        return true;
    }

    private static void RequireSaved(ResultErr saved)
    {
        if (FileAccessControl.FileIsUnchanged(saved)) throw new IOException(saved.Message);
        if (!saved.IsOK()) throw new UnauthorizedAccessException("Rechte konnten nicht gespeichert werden; Zugriff gesperrt.");
    }

    internal void ResetDirectory(string directory) => CurrentDirectory = directory;

    /// <summary>Höchstzahl der Einträge, die <see cref="AuthorizeProcessRoot(string, out int)"/> je Aufruf einem Konto zuordnet.</summary>
    internal const int MaximumAdoptedEntries = 256;

    /// <summary>Höchstzahl der Einträge, die <see cref="AuthorizeProcessRoot"/> unter einer Prozesswurzel prüft.</summary>
    internal const int MaximumProcessRootEntries = 4096;

    /// <summary>
    /// Ladybird V8 (Review V8, P1): Darf <c>run</c> <paramref name="directory"/> als Prozesswurzel nehmen? Das Programm schreibt im
    /// ganzen Unterbaum ohne eigene Rechteprüfung; deshalb gilt hier mehr als für <c>cd</c> (nur Lesen): angemeldete Sitzung, Pfad
    /// unter der Verwaltungswurzel, aber nicht sie selbst, kein Systempfad (<see cref="IsProcessRootForbidden"/>), Schreibrecht auf
    /// die Wurzel und Verwaltungsrecht (Eigentümer oder Administrator) auf die Wurzel und jeden zugeordneten Eintrag darunter.
    /// Einträge ohne Rechtezuordnung sind für Nicht-Administratoren über den Dateidienst ohnehin unsichtbar; sie stammen von früheren
    /// Läufen (der Prozess legt keine Rechteeinträge an) und bleiben erlaubt. Restrisiko: zwischen Prüfung und Lauf kann sich der
    /// Baum ändern (etwa ein fremder Eintrag mit Schreibfreigabe des Eigentümers).
    /// </summary>
    public ResultErr AuthorizeProcessRoot(string directory) => StorageLock.Run(() => AuthorizeProcessRootStorageLocked(directory, null));

    /// <summary>
    /// Review #862, Befund 21: wie <see cref="AuthorizeProcessRoot(string)"/>, ordnet dabei aber die Einträge ohne Rechtezuordnung
    /// unter der Wurzel dem Konto der Sitzung zu. Sie stammen von Läufen des Programms, das dort ohne Rechteprüfung schreibt; ohne
    /// Zuordnung zeigt der Dateidienst sie nicht, und der Benutzer kann seine Downloads weder öffnen noch löschen. Derselbe Durchlauf
    /// und dieselbe Grenze wie die Prüfung; Verknüpfungen und Mountgrenzen (Pfadwächter) und Namen mit <c>.zehos</c> am Anfang bleiben
    /// ohne Zuordnung. Je Aufruf höchstens <see cref="MaximumAdoptedEntries"/>: Die Rechtedatei ist für alle Konten zusammen
    /// begrenzt, und ein Programm soll sie nicht mit einem Lauf füllen; der Rest folgt bei den nächsten Aufrufen. Das Ergebnis ist das
    /// der Prüfung: Scheitert nur das Speichern der Zuordnung (Rechtedatei voll, Schreibfehler, /data gesperrt), bleibt die Wurzel
    /// erlaubt und <paramref name="adopted"/> ist -1; ohne Einträge zum Zuordnen 0.
    /// </summary>
    public ResultErr AuthorizeProcessRoot(string directory, out int adopted)
    {
        int count = 0;
        ResultErr allowed = StorageLock.Run(() =>
        {
            var unassigned = new List<string>();
            ResultErr checkedRoot = AuthorizeProcessRootStorageLocked(directory, unassigned);
            if (!checkedRoot.IsOK() || unassigned.Count == 0) return checkedRoot;
            count = -1;
            using var writer = access!.TryBeginWrite?.Invoke();
            if (access.TryBeginWrite != null && writer == null) return checkedRoot; // Aushängen oder Migration: beim nächsten Mal
            var registered = access.RegisterAdopted(ActiveSession!.UserId!, unassigned);
            if (registered.IsOK()) count = registered.Value;
            return checkedRoot;
        });
        adopted = count;
        return allowed;
    }

    private ResultErr AuthorizeProcessRootStorageLocked(string directory, List<string>? unassigned)
    {
        if (access == null || ActiveSession?.UserId == null) return FileAccessControl.Denied();
        var resolved = ResolvePath(directory);
        if (!resolved.IsOK()) return resolved.Status;
        string root = resolved.Value!;
        StringComparison rootComparison = access.Comparison;
        if (string.Equals(root, access.RootDirectory, rootComparison) || !access.IsManagedPath(root) || IsProcessRootForbidden(root))
            return ProcessRootDenied(root, "Verwaltungswurzel oder Systempfad");
        if (!access.Check(ActiveSession, root, FilePermission.Write).IsOK() || !Manages(root))
            return ProcessRootDenied(root, "Schreib- und Verwaltungsrecht fehlen");

        // Zugeordnet wird nur dem Eigentümer der Wurzel: Ein Administrator, der eine fremde Wurzel verwalten darf, bekäme sonst die
        // Dateien des anderen Kontos.
        bool adopt = unassigned != null && access.IsOwner(root, ActiveSession.UserId);
        var pending = new Stack<(string Directory, bool Adopt)>();
        pending.Push((root, adopt));
        int visited = 0;
        try
        {
            while (pending.Count > 0)
            {
                (string directoryPath, bool adoptHere) = pending.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(directoryPath))
                {
                    if (++visited > MaximumProcessRootEntries)
                        return ProcessRootDenied(root, "mehr als " + MaximumProcessRootEntries + " Einträge");
                    if (access.Contains(entry) && !Manages(entry))
                        return ProcessRootDenied(root, "fremder Eintrag " + entry);
                    // Vor GetAttributes: Cosmos folgt dort Symlinks. Verknüpfungen und Mountgrenzen löst der Prozess selbst
                    // innerhalb der Wurzel auf (DirectoryFileStore); hier wird nicht hineingegangen.
                    if (!FileAccessControl.RunGuard(pathGuard, entry, false).IsOK()) continue;
                    // Namen mit .zehos am Anfang sind Systemdaten: Weder der Eintrag noch etwas darunter wird zugeordnet. Geprüft
                    // (fremde Einträge, Grenze) wird darunter trotzdem.
                    // Unter einem Ordner, der schon einem anderen Konto zugeordnet ist (ein Administrator darf ihn verwalten), auch nicht.
                    bool adoptEntry = adoptHere && !Path.GetFileName(entry).StartsWith(".zehos", StringComparison.OrdinalIgnoreCase) &&
                        (!access.Contains(entry) || access.IsOwner(entry, ActiveSession.UserId));
                    if (adoptEntry && !access.Contains(entry) && access.IsManagedPath(entry) && unassigned!.Count < MaximumAdoptedEntries)
                        unassigned.Add(entry);
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) == 0 && (attributes & FileAttributes.Directory) != 0) pending.Push((entry, adoptEntry));
                }
            }
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultErr.CreateFromException(exception);
        }

        return ResultErr.CreateSuccess();
    }

    // Verwaltungsrecht wie bei Rechtevergabe (AccountService.Grant): Administrator oder Eigentümer des Eintrags.
    private bool Manages(string path) => ActiveSession!.IsAdministrator || access!.IsOwner(path, ActiveSession.UserId!);

    /// <summary>
    /// Systempfade, die nie Prozesswurzel werden: jede Komponente mit <c>.zehos</c> am Anfang (Legacy-Systemdaten unter /data) und,
    /// wenn die Verwaltungswurzel das Dateisystem selbst ist (Root-Profil), alles unter /etc, /var und /boot. Strenger als
    /// <see cref="FileAccessControl.IsManagedPath"/>, das nur /etc/zehos und /var/lib/zehos sperrt: Ein Programm bekäme dort
    /// sonst als "/zehos" die Systemdaten.
    /// </summary>
    private bool IsProcessRootForbidden(string path)
    {
        StringComparison rootComparison = access!.Comparison;
        string prefix = Path.EndsInDirectorySeparator(access.RootDirectory) ? access.RootDirectory : access.RootDirectory + Path.DirectorySeparatorChar;
        string[] parts = path[prefix.Length..].Split(Path.DirectorySeparatorChar);
        foreach (string part in parts)
            if (part.StartsWith(".zehos", StringComparison.OrdinalIgnoreCase)) return true;
        bool fileSystemRoot = string.Equals(access.RootDirectory, Path.GetPathRoot(access.RootDirectory), rootComparison);
        return fileSystemRoot && (string.Equals(parts[0], "etc", rootComparison) || string.Equals(parts[0], "var", rootComparison) ||
            string.Equals(parts[0], "boot", rootComparison));
    }

    private static ResultErr ProcessRootDenied(string root, string reason) =>
        ResultErr.CreateFailure(ResultCode.Failure, $"cause='ProcessRootDenied' message='{root} ist als Prozesswurzel gesperrt: {reason}.'");

    /// <summary>Ein Listeneintrag ist sichtbar nach Rechten, ohne Rechteverwaltung nach dem Pfadwaechter.</summary>
    private bool Visible(string entry) => access != null
        ? access.Check(ActiveSession!, entry, FilePermission.Read).IsOK()
        : FileAccessControl.RunGuard(pathGuard, entry, false).IsOK();

    private static ResultErr TextTooLarge(int maximumLength)
    {
        return ResultErr.CreateFailure(ResultCode.InvalidArgument,
            $"cause='TextTooLarge' message='Textdateien sind auf {maximumLength} Zeichen begrenzt.'");
    }
}

/// <summary>Was nach einem gescheiterten Ersetzen am Ziel steht (Review #862, Befund 4).</summary>
internal enum ReplaceState
{
    /// <summary>Das Ziel hat seinen alten Inhalt (oder fehlte schon vorher).</summary>
    Unchanged,
    /// <summary>Das Ziel hat den neuen Inhalt; nur das Entfernen der Sicherung scheiterte.</summary>
    Committed,
    /// <summary>Das Ziel kann fehlen; die Originaldatei liegt unter dem in der Meldung genannten Sicherungspfad.</summary>
    Unclear,
}

internal sealed class ReplaceException(ReplaceState state, string message, Exception inner) : IOException(message, inner)
{
    internal ReplaceState State { get; } = state;
}
