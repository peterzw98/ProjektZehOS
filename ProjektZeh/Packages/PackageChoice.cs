using System;

namespace ProjektZeh.Packages;

/// <summary>Ergebnis der Auswahlregel fuer <c>pkg install &lt;id&gt;</c>.</summary>
internal enum PackageChoiceKind
{
    /// <summary>Die id steht in keinem geladenen Katalog; der ganze Auftrag bricht vor jeder Aenderung ab.</summary>
    NotInCatalog,
    /// <summary>Wasm-Paket (Format 1, <c>PackageStore</c>, <c>catalog</c>).</summary>
    Wasm,
    /// <summary>Natives Paket (Format 2, <c>PackageService2</c>, <c>catalog2</c>).</summary>
    Native,
    /// <summary>Nur nativ verfuegbar, dieser Kernel startet aber keine nativen Pakete (Bau ohne LinuxRun); ablehnen.</summary>
    NativeNotRunnable,
}

/// <summary>Bestaende, in denen eine id installiert ist (fuer <c>pkg remove</c> und <c>pkg upgrade &lt;id&gt;</c>).</summary>
[Flags]
internal enum PackageFormats
{
    None = 0,
    Wasm = 1,
    Native = 2,
}

/// <summary>
/// PKG-A (Entwurf docs/superpowers/specs/2026-12-06-pkg-vereinheitlichen.md, Abschnitt 4): entscheidet, in welchem Format
/// <c>pkg</c> eine Paketkennung bedient, ohne dass der Benutzer es angibt. Rein und plattformunabhaengig; die Shell ruft nur diese Regel.
/// <list type="bullet">
/// <item>Mit LinuxRun: nativ, sobald die id im Katalog v2 steht (auch wenn es sie als Wasm gibt; entschieden von Peter am 6. Dezember), sonst Wasm.</item>
/// <item>Ohne LinuxRun: Wasm, wenn die id im Katalog v1 steht, sonst ablehnen. Der Katalog v2 traegt kein <c>entry</c>, und ohne LinuxRun
/// startet kein natives Programm und nutzt keines eine native Bibliothek; ein Download waere dort nur toter Platz.</item>
/// </list>
/// Ein schon installiertes Format aendert die Wahl nicht: Mit LinuxRun gewinnt ohnehin nativ, ohne LinuxRun installiert der Kernel nichts Natives
/// neu. Bestehende Installationen bleiben davon unberuehrt (<see cref="Installed"/> fuer remove und upgrade).
/// </summary>
internal static class PackageChoice
{
    public static PackageChoiceKind Select(string id, PackageCatalog? catalog1, PackageCatalog2? catalog2, bool nativeRunBuiltIn)
    {
        if (id == null) return PackageChoiceKind.NotInCatalog;
        return Select(catalog1?.Find(id) != null, catalog2?.Find(id) != null, nativeRunBuiltIn);
    }

    public static PackageChoiceKind Select(bool inCatalog1, bool inCatalog2, bool nativeRunBuiltIn)
    {
        if (inCatalog2 && nativeRunBuiltIn) return PackageChoiceKind.Native;
        if (inCatalog1) return PackageChoiceKind.Wasm;
        return inCatalog2 ? PackageChoiceKind.NativeNotRunnable : PackageChoiceKind.NotInCatalog;
    }

    /// <summary>
    /// <c>pkg remove &lt;id&gt;</c> entfernt die id aus jedem Bestand, in dem sie liegt (der Benutzer meint die App, nicht ein Format);
    /// <c>pkg upgrade &lt;id&gt;</c> erneuert sie in jedem dieser Bestaende, ohne das Format zu wechseln. Beides unabhaengig vom Kernelbau.
    /// </summary>
    public static PackageFormats Installed(bool installed1, bool installed2) =>
        (installed1 ? PackageFormats.Wasm : PackageFormats.None) | (installed2 ? PackageFormats.Native : PackageFormats.None);
}
