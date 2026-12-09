using System;
using System.IO;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Update;

/// <summary>Bootpfade sind relativ zur EFI-Partition (Legacy: /data, Root-Profil: /boot/efi).</summary>
/// <param name="persist">Root-Profil: Sync der ESP nach dem Austausch (Spec 7b §0.3); Legacy braucht keinen.</param>
/// <param name="pathGuard">Root-Profil: Waechter fuer /boot/efi (Spec 7b §1), sperrt Symlinks und fremde Mounts.</param>
/// <param name="isMounted">Root-Profil: ohne eingehaengte ESP landeten Marker und Kernel im Verzeichnis /boot/efi des Root.</param>
/// <param name="slots">K1b: zwei Startplaetze statt einer Kerneldatei mit Sicherung; false behaelt das bisherige Verhalten.</param>
/// <param name="runningSlot">K1b: Platz, aus dem der Kernel laeuft; null fuer das alte Layout.</param>
/// <param name="runningVersion">K1b: Version des laufenden Kernels fuer die Zustandsdatei.</param>
internal sealed class FileUpdateTarget(string root = "/data", Func<string, int?>? directoryEntryLimit = null,
    Func<IDisposable?>? tryBeginWrite = null, Func<ResultErr>? persist = null, Func<string, bool, ResultErr>? pathGuard = null,
    Func<bool>? isMounted = null, bool slots = false, char? runningSlot = null, string? runningVersion = null) : IUpdateTarget
{
    private const string LegacyKernel = "boot/ProjektZeh.elf";
    private const string LegacyVersion = "boot/zehos-version.txt";
    private readonly FileService files = new(root, pathGuard: pathGuard, directoryEntryLimit: directoryEntryLimit, tryBeginWrite: tryBeginWrite);
    private string? pendingVersion;

    public ResultErr Persist() => persist?.Invoke() ?? ResultErr.CreateSuccess();

    public ResultErr ReplaceKernel(byte[] kernel, bool rotateBackup) =>
        Missing() ?? (slots ? ReplaceSlot(kernel, rotateBackup) : files.WriteBytes(Full(LegacyKernel), kernel, rotateBackup));

    public ResultErr WriteVersion(string version)
    {
        var missing = Missing();
        if (missing != null) return missing;
        if (!slots) return files.WriteText(Full(LegacyVersion), version + "\n");
        pendingVersion = version;
        return ResultErr.CreateSuccess();
    }

    public ResultObject<string> ReadVersion()
    {
        if (!slots) return files.ReadText(Full(LegacyVersion), allowMissing: true);
        var state = ReadState();
        if (!state.IsOK()) return ResultObjectFactory.CreateFailure<string>(state.Status);
        if (state.Value == null) return files.ReadText(Full(LegacyVersion), allowMissing: true);
        if (runningSlot == null)
        {
            var legacyVersion = files.ReadText(Full(LegacyVersion), allowMissing: true);
            if (!legacyVersion.IsOK() || legacyVersion.Value != null) return legacyVersion;
        }
        return ResultObjectFactory.CreateSuccess(state.Value.VersionOf(state.Value.Active));
    }

    private string Full(string relative) => Path.Combine(root, relative);

    private ResultErr Write(string relative, byte[] data)
    {
        var written = files.WriteBytes(Full(relative), data);
        return written.IsOK() ? Persist() : written;
    }

    private ResultErr WriteState(BootSlots state) => Write(BootSlots.StatePath, state.Format());

    private ResultObject<BootSlots> ReadState()
    {
        var text = files.ReadText(Full(BootSlots.StatePath), allowMissing: true, maximumLength: BootSlots.MaximumBytes, allowMissingDirectory: true);
        if (!text.IsOK()) return ResultObjectFactory.CreateFailure<BootSlots>(text.Status);
        return text.Value == null ? ResultObjectFactory.CreateSuccess<BootSlots>(null!) : BootSlots.Parse(Encoding.ASCII.GetBytes(text.Value));
    }

    private ResultErr ReplaceSlot(byte[] kernel, bool runningFromMain)
    {
        if (pendingVersion == null || runningVersion == null)
            return ResultErr.CreateFailure(ResultCode.Failure, "Version fuer den Startplatz fehlt; Update abgebrochen.");
        var read = ReadState();
        if (!read.IsOK()) return read.Status;
        if (runningSlot is not { } running) return Migrate(kernel, runningFromMain, read.Value == null);
        if (read.Value is not { } state)
            return ResultErr.CreateFailure(ResultCode.Failure, "Zustandsdatei der Startplaetze fehlt, obwohl der Kernel aus einem Startplatz laeuft; Update gesperrt.");
        char target = BootSlots.Other(running);
        var step = (state with { Active = running, Trial = null, Tries = 0 }).WithVersion(running, runningVersion).WithVersion(target, null);
        var result = WriteState(step);
        if (result.IsOK()) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text(running));
        if (result.IsOK()) result = Write(BootSlots.KernelPath(target), kernel);
        if (result.IsOK()) result = WriteState(step = step.WithVersion(target, pendingVersion));
        if (result.IsOK()) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text(target));
        if (result.IsOK()) result = WriteState(step with { Active = target });
        return result;
    }

    // Bis zur neuen Bootkonfiguration bleibt das alte Layout startbar; danach haelt der Zustand den neuen Platz fest.
    private ResultErr Migrate(byte[] kernel, bool runningFromMain, bool noSlotState)
    {
        string source = runningFromMain ? LegacyKernel : LegacyKernel + ".bak";
        var size = files.GetFileSize(Full(source));
        if (!size.IsOK())
        {
            if (size.Status.Code != ResultCode.NotFound || !noSlotState) return size.Status;
            string otherSource = runningFromMain ? LegacyKernel + ".bak" : LegacyKernel;
            var otherSize = files.GetFileSize(Full(otherSource));
            if (otherSize.IsOK() || otherSize.Status.Code != ResultCode.NotFound)
                return otherSize.IsOK() ? size.Status : otherSize.Status;
            // Start vom ISO mit Datenplatte: kein installiertes System und kein Slotzustand.
            var marked = files.WriteText(Full(LegacyVersion), pendingVersion + "\n");
            return marked.IsOK() ? files.WriteBytes(Full(LegacyKernel), kernel, runningFromMain) : marked;
        }
        var old = files.ReadBytes(Full(source), UpdateManifest.MaximumKernelBytes);
        if (!old.IsOK())
            return ResultErr.CreateFailure(ResultCode.Failure, "Laufender Kernel " + source + " nicht lesbar; Update gesperrt: " + old.Status.Message);
        var state = new BootSlots('a', runningVersion, pendingVersion, null, 0, null);
        var result = Write(BootSlots.KernelPath('a'), old.Value!);
        if (result.IsOK()) result = Write(BootSlots.KernelPath('b'), kernel);
        if (result.IsOK()) result = WriteState(state);
        if (result.IsOK()) result = Write(BootSlotConfig.ConfigPath, BootSlotConfig.Text('b'));
        if (result.IsOK()) result = WriteState(state with { Active = 'b' });
        if (!result.IsOK()) return result;
        _ = files.DeleteFile(Full(LegacyKernel));
        _ = files.DeleteFile(Full(LegacyKernel + ".bak"));
        _ = files.DeleteFile(Full(LegacyVersion));
        return result;
    }

    private ResultErr? Missing() => isMounted == null || isMounted() ? null
        : ResultErr.CreateFailure(ResultCode.Failure, $"cause='UpdateRootMissing' message='{root} ist nicht eingehaengt; Updates gesperrt.'");
}
