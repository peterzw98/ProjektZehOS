using System;
using System.Text;
using ProjektZeh.Network;

namespace ProjektZeh.Storage.Virtual;

/// <summary>Handbuch im System (Paket F12): die eingebetteten Dateien unter /sys/doc, plattformunabhaengig lesbar.</summary>
internal static class HandbookFiles
{
    public const string Directory = "/sys/doc";
    public static readonly string[] Names = ["apps.md", "bedienung.md"];

    /// <summary>Text der eingebetteten Ressource; Zeichen ausserhalb der Schrift ersetzt. null bei unbekanntem Pfad.</summary>
    public static string? Read(string path)
    {
        foreach (string name in Names)
        {
            if (!string.Equals(path, Directory + "/" + name, StringComparison.Ordinal)) continue;
            return Replace(Encoding.UTF8.GetString(TlsRoots.Read("ZehOS.Handbook." + name)));
        }

        return null;
    }

    // Die Schrift kennt nur Zeichen bis 255; alles Uebrige wird ersetzt, unbekanntes durch '?'.
    internal static string Replace(string text)
    {
        var result = new StringBuilder(text.Length + 64);
        foreach (char c in text)
        {
            if (c <= 255) result.Append(c);
            else result.Append(c switch
            {
                '„' or '“' or '”' => "\"",
                '–' or '—' => "-",
                '…' => "...",
                '×' => "x",
                '→' => "->",
                '↑' => "^",
                '↓' => "v",
                '□' => "[]",
                '€' => "EUR",
                _ => "?",
            });
        }

        return result.ToString();
    }
}
