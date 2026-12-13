using System;
using System.Text;
using ProjektZeh.Shared;
using ProjektZeh.Update;

namespace ProjektZeh.Installer;

internal interface IInstallTarget
{
    ResultErr Partition();
    ResultErr Format();
    ResultErr Complete();
    ResultErr Abort();
    ResultErr WriteFileChunk(string path, byte[] data, int offset, int count, bool first, bool last);
}

internal sealed class InstallJob : IInstallJob
{
    private const int ChunkSize = 64 * 1024;
    private readonly IInstallTarget target;
    // K1c: Beide Startplaetze bekommen denselben Kernel, damit der zweite Menueeintrag schon vor dem ersten Update startet.
    internal static readonly string[] Paths =
        ["/EFI/BOOT/BOOTX64.EFI", "/" + BootSlots.KernelPath('a'), "/" + BootSlots.KernelPath('b'), "/" + BootSlots.StatePath];
    private readonly string[] paths = Paths;
    private readonly byte[][] files;
    private int fileIndex;
    private int fileOffset;
    private ResultErr? failure;
    // K1c: zwei gleichwertige Eintraege, Platz A ist der Standard; die Auswahlpause bleibt fuer die Wahl von Hand.
    internal static readonly byte[] BootConfig = BootSlotConfig.Text('a');

    public InstallJob(IInstallTarget target, byte[] efi, byte[] kernel, string version)
    {
        this.target = target;
        files = Files(efi, kernel, version);
    }

    /// <summary>Dateiinhalte in der Reihenfolge von <see cref="Paths"/>; auch der GPT-Weg kopiert genau diese.</summary>
    internal static byte[][] Files(byte[] efi, byte[] kernel, string version) =>
        [efi, kernel, kernel, new BootSlots('a', version, version, null, 0, null).Format()];

    public InstallStage Stage { get; private set; } = InstallStage.Partitioning;
    public int Percent => Stage switch
    {
        InstallStage.Partitioning => 0,
        InstallStage.Formatting => 10,
        InstallStage.CopyingFiles => 20 + (int)(70L * BytesCopied() / TotalBytes()),
        InstallStage.WritingBootConfig => 90,
        _ => 100
    };
    public bool IsCompleted => Stage == InstallStage.Completed;

    public ResultErr Step()
    {
        if (failure != null) return failure;
        ResultErr result;
        switch (Stage)
        {
            case InstallStage.Partitioning:
                result = target.Partition();
                if (result.IsOK()) Stage = InstallStage.Formatting;
                break;
            case InstallStage.Formatting:
                result = target.Format();
                if (result.IsOK()) Stage = InstallStage.CopyingFiles;
                break;
            case InstallStage.CopyingFiles:
                byte[] file = files[fileIndex];
                int count = Math.Min(ChunkSize, file.Length - fileOffset);
                result = target.WriteFileChunk(paths[fileIndex], file, fileOffset, count, fileOffset == 0, fileOffset + count == file.Length);
                if (result.IsOK())
                {
                    fileOffset += count;
                    if (fileOffset == file.Length)
                    {
                        fileIndex++;
                        fileOffset = 0;
                        if (fileIndex == files.Length) Stage = InstallStage.WritingBootConfig;
                    }
                }
                break;
            case InstallStage.WritingBootConfig:
                result = target.WriteFileChunk("/boot/limine/limine.conf", BootConfig, 0, BootConfig.Length, true, true);
                if (result.IsOK()) result = target.Complete();
                if (result.IsOK()) Stage = InstallStage.Completed;
                break;
            default:
                return ResultErr.CreateSuccess();
        }
        if (!result.IsOK())
        {
            var cleanup = target.Abort();
            failure = cleanup.IsOK() ? result : ResultErr.CreateFailure(ResultCode.Failure,
                result + " Bereinigung fehlgeschlagen: " + cleanup);
            return failure;
        }
        return result;
    }

    private long TotalBytes() => (long)files[0].Length + files[1].Length + files[2].Length;
    private long BytesCopied()
    {
        long total = fileOffset;
        for (int index = 0; index < fileIndex; index++) total += files[index].Length;
        return total;
    }
}
