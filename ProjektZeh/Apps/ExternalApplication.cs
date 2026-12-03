using System;
using ProjektZeh.UI;

namespace ProjektZeh.Apps;

/// <summary>
/// Startmenueeintrag einer installierten Paket-App. <see cref="Create"/> liefert null, wenn die App gerade nicht
/// starten kann, etwa weil der gemeinsame Wasm-Worker bereits eine andere App ausfuehrt.
/// </summary>
/// <remarks>
/// N3-F: Native Paket-Apps (Paketformat v2) haben <paramref name="Launch"/> statt eines Fensters: Der Start bekommt den Fensterhost des
/// Desktops und liefert null oder eine Fehlermeldung; Fenster entstehen erst, wenn das Programm <c>/dev/zehos</c> öffnet und ein Bild zeigt.
/// N5-H: <paramref name="Shadowed"/> markiert eine Wasm-App, deren <c>id</c> nativ installiert ist; sie fehlt im Menü und startet nur mit <c>run --pkg &lt;id&gt; --wasm</c>.
/// </remarks>
internal sealed record ExternalApplication(string Id, string Name, Func<UiPainter, IApplication?> Create,
    Func<ProjektZeh.Processes.Syscalls.IZehosWindowHost, string?>? Launch = null, bool Shadowed = false);

/// <summary>
/// N5-H: Startmenü bei gleicher <c>id</c> in Format 1 (Wasm) und Format 2 (nativ): Der Eintrag von Format 2 gewinnt, ein Eintrag von
/// Format 1 bleibt nur, wenn der Index v2 die <c>id</c> nicht enthält (nicht installiert oder Index beschädigt, dann zeigt das Menü v1 weiter).
/// </summary>
internal static class ExternalApplicationList
{
    /// <summary>Zuerst die v1-Einträge (überdeckte mit <c>Shadowed</c>), dann die nativen. <paramref name="nativeIds"/> sind alle <c>id</c> im gültigen Index v2.</summary>
    public static ExternalApplication[] Merge(ExternalApplication[] wasm, ExternalApplication[] native, System.Collections.Generic.ICollection<string> nativeIds)
    {
        var merged = new System.Collections.Generic.List<ExternalApplication>(wasm.Length + native.Length);
        foreach (var app in wasm) merged.Add(nativeIds.Contains(app.Id) ? app with { Shadowed = true } : app);
        merged.AddRange(native);
        return [.. merged];
    }
}

/// <summary>
/// N5-H: <c>run --pkg &lt;id&gt; --wasm</c> in einem Terminal des Desktops bittet den Desktop, die Wasm-Version (Format 1) zu öffnen, auch wenn
/// dieselbe <c>id</c> nativ installiert ist. Der Desktop holt die Anforderungen in <c>Update</c> ab.
/// </summary>
internal static class WasmLaunchRequests
{
    private const int Capacity = 8;
    private static readonly System.Collections.Generic.Queue<string> pending = new();

    // Gesetzt, solange ein Desktop Anforderungen abholt; ohne Desktop bliebe eine Anforderung sonst unbegrenzt in der Queue.
    // Nur unter der Sperre von pending gelesen und geschrieben, damit nach MarkDesktopInactive keine Anforderung mehr nachrutscht.
    private static bool desktopActive;

    public static void MarkDesktopActive() { lock (pending) desktopActive = true; }

    /// <summary>
    /// Review #792 P3(2): Beim Verlassen des Desktops (F4/Esc in die Textshell) verfallen offene Anforderungen, und neue werden abgelehnt,
    /// bis der Desktop wieder abholt. Sonst öffnete ein <c>run --pkg &lt;id&gt; --wasm</c> aus der Textshell die App später unerwartet.
    /// </summary>
    public static void MarkDesktopInactive() { lock (pending) { desktopActive = false; pending.Clear(); } }

    /// <summary>
    /// Genau <c>--pkg &lt;id&gt; --wasm</c> mit gültiger Paketkennung (Kleinbuchstaben, Ziffern, Bindestrich, ohne <c>/</c>) ist eine Wasm-Anforderung.
    /// Ein Programmpfad mit <c>/</c> (<c>run --pkg /usr/bin/x --wasm</c>) geht mit <c>--wasm</c> als Argument an das native Programm.
    /// </summary>
    public static bool IsWasmRunRequest(string[] arguments) =>
        arguments.Length == 3 && arguments[0] == "--pkg" && arguments[2] == "--wasm" && ProjektZeh.Packages.PackageManifest.IsValidId(arguments[1]);

    public static bool Request(string id)
    {
        lock (pending)
        {
            if (!desktopActive || pending.Count >= Capacity) return false;
            pending.Enqueue(id);
            return true;
        }
    }

    public static bool TryTake(out string id)
    {
        lock (pending)
        {
            if (pending.Count > 0) { id = pending.Dequeue(); return true; }
        }
        id = "";
        return false;
    }

    internal static void Clear() => MarkDesktopInactive();
}
