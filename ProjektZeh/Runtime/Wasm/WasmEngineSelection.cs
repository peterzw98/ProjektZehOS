using System;
using System.IO;
using ProjektZeh.Packages;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime.Wasm;

/// <summary>
/// Findet und liest das .aot einer Paket-App (AOT-Plan Etappen D und E). Seit N5-K Stufe 1 ist WAMR-AOT die einzige
/// Wasm-Laufzeit: Ein v1-Paket startet nur, wenn der Kernel WAMR enthaelt und das Paket ein .aot mit der eigenen Kennung
/// enthaelt, dessen Bytes zum signierten Manifest passen; sonst lehnt der Start mit <see cref="WithoutAotMessage"/> ab.
/// </summary>
internal static class WasmEngineSelection
{
    /// <summary>
    /// Kennung der eigenen AOT-ABI im Dateinamen <c>&lt;entry ohne .wasm&gt;.&lt;AotAbi&gt;.aot</c>: WAMR 2.4.5,
    /// AOT-Format 5, Ziel x86-64, Speicher-/Stackpruefung (wamrc-Schalter in Native/AotProbe/fixture/compile-aot.sh) und
    /// nrz: wamrc mit fixture/wamrc-noredzone.patch, ohne Red Zone (Cosmos-Interrupts ueberschrieben sonst Werte unter
    /// RSP). Aendert sich einer davon, aendert sich die Kennung; aeltere .aot werden dann nicht mehr gefunden und die App
    /// startet nicht mehr.
    /// </summary>
    internal const string AotAbi = "wamr245-aot5-x64-bc-nrz";

    // Obergrenze des .aot (frueher wie die des .wasm in WasmGameApp); es wird vollstaendig in den Speicher gelesen.
    internal const int MaximumAotBytes = 64 * 1024 * 1024;

// Eigenschaft statt Konstante: sonst meldet der Compiler je nach Build unerreichbaren Code (Warnungen als Fehler).
#if ZEHOS_WASM_AOT
    internal static bool AotBuiltIn => true;
#else
    // Ohne WAMR (Hostbuild der Tests, -p:ZehOSWasmAot=false) startet keine Wasm-App.
    internal static bool AotBuiltIn => false;
#endif

// Native Pakete (Format 2) startet nur ein Bau mit Linux-Lauf (seit #932 Standard, aus mit -p:ZehOSLinuxRun=false); nur dort fuehrt der Hinweis darauf weiter.
#if ZEHOS_LINUX_RUN
    internal static bool NativeRunBuiltIn => true;
#else
    internal static bool NativeRunBuiltIn => false;
#endif

    /// <summary>
    /// Meldung im Fenster und im Log, wenn ein v1-Paket kein passendes .aot hat (oder der Kernel kein WAMR enthaelt): Das
    /// Paket bleibt installiert, nur der Start wird abgelehnt. Den Weg ueber <c>pkg install</c> (waehlt mit LinuxRun die native Version, PKG-B) nennt sie nur in
    /// einem Kernel, der native Pakete startet (PR #862, Befund 13); im Bau ohne Linux-Lauf fuehrte er ins Leere.
    /// </summary>
    public static string WithoutAotMessage(string packageId) => WithoutAotMessage(packageId, NativeRunBuiltIn);

    internal static string WithoutAotMessage(string packageId, bool nativeRunBuiltIn)
    {
        string reason = $"{packageId}: Paket ohne voruebersetzte AOT-Datei (.aot) fuer diesen Kernel; ohne Wasm-Interpreter startet die App nicht.";
        return nativeRunBuiltIn
            ? $"{reason} Native Version: pkg install {packageId}"
            : $"{reason} Eine Paketversion mit .aot installiert pkg upgrade {packageId}, sobald sie veroeffentlicht ist.";
    }

    /// <summary>Dateiname des .aot zu einem Einstieg; das Manifest garantiert die Endung .wasm.</summary>
    public static string AotPath(string entry) => entry[..^".wasm".Length] + "." + AotAbi + ".aot";

    /// <summary>
    /// Die .aot-Datei des Einstiegs mit genau der eigenen Kennung, oder null: AOT nicht enthalten, keine passende Datei
    /// oder laut signiertem Manifest leer bzw. groesser als <see cref="MaximumAotBytes"/>; dann startet die App nicht. Ein
    /// .aot fremder Kennung wird wie jede andere Paketdatei als Daten behandelt.
    /// </summary>
    public static PackageFile? FindAot(PackageManifest manifest, bool aotBuiltIn)
    {
        if (!aotBuiltIn) return null;
        string path = AotPath(manifest.Entry);
        var file = Array.Find(manifest.Files, entry => string.Equals(entry.Path, path, StringComparison.Ordinal));
        return file is { Size: > 0 and <= MaximumAotBytes } ? file : null;
    }

    /// <summary>
    /// Liest das von <see cref="FindAot"/> gelieferte .aot genau einmal ueber einen einzigen Dateizugriff und prueft genau
    /// diese Bytes gegen den SHA-256 aus dem signierten Manifest. Nur der zurueckgegebene Puffer darf an WAMR gehen:
    /// PackageStore.VerifyOnce prueft je Paketversion nur einmal je Kernellauf, eine spaetere Aenderung der Datei bliebe
    /// sonst unbemerkt.
    /// </summary>
    public static ResultObject<byte[]> ReadAot(string filesDirectory, PackageFile file)
    {
        // Grenze auch hier: ein direkter Aufruf ohne FindAot soll nicht bis zur Paketgrenze von 128 MiB allokieren.
        if (file.Size is <= 0 or > MaximumAotBytes)
            return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, $"AOT-Datei {file.Path} hat eine ungueltige Groesse.");
        byte[] bytes = new byte[file.Size];
        try
        {
            var stream = StorageLock.Run(() => new FileStream(Path.Combine(filesDirectory, file.Path), FileMode.Open, FileAccess.Read));
            try
            {
                if (StorageLock.Run(() => stream.Length) != file.Size) return Modified(file.Path);
                // In 1-MiB-Abschnitten: bis 64 MiB unter einer Sperre hielten Desktop und Dateidienst an.
                StorageLock.ReadExactly(stream, bytes);
            }
            finally
            {
                StorageLock.Run(stream.Dispose);
            }
        }
        catch (Exception exception) when (FileErrors.IsFileError(exception))
        {
            return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, $"AOT-Datei {file.Path} nicht lesbar: {exception.Message}");
        }
        if (!string.Equals(PackageTrust.Sha256Hex(bytes), file.Sha256, StringComparison.Ordinal)) return Modified(file.Path);
        return ResultObjectFactory.CreateSuccess(bytes);
    }

    // Gleicher Text wie PackageStore.VerifyFiles: eine veraenderte signierte Datei sperrt den Start.
    private static ResultObject<byte[]> Modified(string path) =>
        ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, $"Paketdatei {path} wurde veraendert; Start gesperrt.");
}
