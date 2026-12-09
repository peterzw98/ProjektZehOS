using System;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Network;

/// <summary>Gespeicherte Netzwerkwahl der Seite „Netzwerk“. Vertrag Bedienbarkeit S0, Inhalt (Parse, Serialize, Pruefung) in S3.</summary>
internal sealed record NetworkSettings
{
    public bool Dhcp { get; init; } = true;
    public string Address { get; init; } = "";
    public string Mask { get; init; } = "";
    public string Gateway { get; init; } = "";
    public string Dns { get; init; } = "";
    /// <summary>Hoechstens 253 Zeichen, nur Buchstaben, Ziffern, '.', '-' (Pruefung in S3).</summary>
    public string TimeServer { get; init; } = NetworkAutoConfiguration.TimeServer;

    /// <summary>Zeilen schluessel=wert, version=1. Huelle: nur die Versionszeile; S3 fuellt sie und entfernt die Unterdrueckung (CA1822).</summary>
#pragma warning disable CA1822
    public string Serialize() => "version=1\n";
#pragma warning restore CA1822

    /// <summary>Defekte Werte fallen einzeln auf den Standard. Huelle: immer der Standard.</summary>
    public static NetworkSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new();
    }
}

/// <summary>
/// Liest und schreibt .zehos-network.conf neben der Kontendatei (accounts.MetadataFiles; durch das Praefix .zehos- fuer Benutzer gesperrt).
/// Huelle aus S0: Load liefert den Standard, Apply speichert noch nichts; S3 fuellt beides.
/// </summary>
internal sealed class NetworkPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-network.conf";
    public NetworkSettings Settings { get; private set; } = new();

    /// <summary>Fehlende Datei = Standard.</summary>
    public ResultErr Load()
    {
        Settings = new();
        return ResultErr.CreateSuccess();
    }

    /// <summary>Denied() ohne Administratorrechte.</summary>
    public ResultErr Apply(UserSession actor, NetworkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!accounts.IsAdmin(actor)) return FileAccessControl.Denied();
        return ResultErr.CreateFailure(ResultCode.Failure, "Netzwerkeinstellungen speichern ist noch nicht umgesetzt.");
    }
}
