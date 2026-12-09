#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

// L0: Teil von CosmosLinuxRun (Dateien des Laufs: Paketdateien lesen, Wurzel bestimmen). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>Liest eine Paketdatei ueber die Prozesswurzel (geprueft gegen das Manifest), hoechstens <see cref="MaxFileSize"/>.</summary>
    private static ResultObject<byte[]> ReadPackageFile(PackageRootStore store, string path)
    {
        long opened = store.OpenFile(path, false, out ILinuxStoreFile? file);
        if (opened < 0)
        {
            return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " nicht lesbar (errno " + (-opened) + ")");
        }

        try
        {
            long length = file!.Length();
            if (length > MaxFileSize)
            {
                return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " ist zu gross");
            }

            var bytes = new byte[length];
            for (long at = 0; at < length;)
            {
                long read = file.ReadAt(at, bytes.AsSpan((int)at));
                if (read <= 0)
                {
                    return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " nicht lesbar");
                }

                at += read;
            }

            return ResultObjectFactory.CreateSuccess(bytes);
        }
        finally
        {
            file!.Close();
        }
    }

    /// <summary>
    /// Prozesswurzel für <c>run</c> aus dem Verzeichnis der Shell; null (Arbeitsspeicher) für "/" und für einen Einhängepunkt selbst.
    /// "/" nimmt <see cref="DirectoryFileStore"/> nicht an, und ein ganzes Laufwerk (etwa <c>/data</c>) gäbe dem Programm die
    /// Systemdateien darauf (Konten, Pakete); erst ein Unterordner wie <c>/data/s1</c> wird Wurzel.
    /// </summary>
    private static string? RootFor(string directory)
    {
        string root = directory.TrimEnd('/');
        if (root.Length == 0)
        {
            return null;
        }

        bool mountPoint = StorageLock.Run(() =>
        {
            foreach (Cosmos.Kernel.System.FileSystem.VfsMount mount in Cosmos.Kernel.System.FileSystem.VfsManager.Mounts)
            {
                if (string.Equals(mount.MountPoint.TrimEnd('/'), root, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        });
        return mountPoint ? null : root;
    }

    /// <summary>
    /// V25: liest den Interpreter des ersten Programms aus der Prozesswurzel (Kernelpfad). Das Dateisystem des Prozesses gibt es zu
    /// diesem Zeitpunkt noch nicht; deshalb direkt über die Datenplatte. Grenze: Verweise der Prozesswurzel (CosmosLinuxDiskLinks) folgt
    /// das nicht; Alpines ld-musl-x86_64.so.1 ist eine gewöhnliche Datei. Spätere execve lesen über das Dateisystem des Prozesses.
    /// </summary>
    private static long ReadFromRoot(string root, string path, out byte[] content)
    {
        content = [];
        const long ENOENT = 2, EACCES = 13, ENOMEM = 12;
        // Je Komponente: ".." aus der Wurzel heraus ist nie erlaubt, auch nicht mitten im Pfad (/lib/../../x) oder hinter "//".
        foreach (string part in path.Split('/'))
        {
            if (part == "..")
            {
                return -EACCES;
            }
        }

        string full = root + path;
        bool tooLarge = false;
        byte[]? bytes = StorageLock.Run(() =>
        {
            if (!File.Exists(full))
            {
                return null;
            }

            if (new FileInfo(full).Length > LinuxUserProcess.MaxExecFileSize)
            {
                tooLarge = true;
                return [];
            }

            return File.ReadAllBytes(full);
        });
        if (bytes == null)
        {
            return -ENOENT;
        }

        if (tooLarge)
        {
            return -ENOMEM; // wie ReadExecutable bei Größe über MaxExecFileSize
        }

        // Eine leere Datei ist kein ELF-Abbild: der Lader meldet ENOEXEC (wie Linux), nicht ENOMEM.
        content = bytes;
        return 0;
    }

    /// <summary>
    /// N5-A: Paket der gestarteten Datei (run --pkg, Start aus dem Menü) oder null für einen Lauf von der Datenplatte. Liest den Indexstand der
    /// Bindung des Laufs, also dasselbe Manifest, aus dem die Datei geladen wurde.
    /// </summary>
    internal static ProjektZeh.Packages.PackageManifest2? PackageOf(string? exePath, IDisposable? lease)
    {
        if (exePath == null || lease is not ProjektZeh.Packages.PackageIndexLease bound)
        {
            return null;
        }

        var entry = bound.Index.Resolve(exePath);
        if (!entry.IsOK() || entry.Value!.PackageId == null)
        {
            return null;
        }

        foreach (ProjektZeh.Packages.ActivePackage2 package in bound.Index.Packages)
        {
            if (package.Manifest.Id == entry.Value.PackageId)
            {
                return package.Manifest;
            }
        }

        return null;
    }
}
#endif
