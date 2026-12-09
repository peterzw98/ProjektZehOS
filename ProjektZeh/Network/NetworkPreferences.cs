using System;
using System.Text;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Network;

/// <summary>Gespeicherte Netzwerkwahl der Seite „Netzwerk“ (Bedienbarkeit S0/S3). Unveraenderlich: Leser ausserhalb der
/// Hauptschleife (Netzwerkautomatik) bekommen immer einen vollstaendigen Satz.</summary>
internal sealed record NetworkSettings
{
    public const int MaximumTimeServer = 253;
    public bool Dhcp { get; init; } = true;
    public string Address { get; init; } = "";
    public string Mask { get; init; } = "";
    public string Gateway { get; init; } = "";
    public string Dns { get; init; } = "";
    /// <summary>Hoechstens 253 Zeichen, nur ASCII-Buchstaben, Ziffern, '.', '-'.</summary>
    public string TimeServer { get; init; } = NetworkAutoConfiguration.TimeServer;

    /// <summary>Die vier Adressen in der Reihenfolge von net static.</summary>
    public string[] StaticArguments => [Address, Mask, Gateway, Dns];

    /// <summary>Zeilen schluessel=wert, version=1; die Adressen nur bei gueltiger statischer Wahl, sonst DHCP.</summary>
    public string Serialize()
    {
        var text = new StringBuilder("version=1\n");
        // Nur gepruefte Adressen schreiben: sonst koennte ein Wert mit Zeilenumbruch eine weitere Zeile einschleusen.
        bool fixedAddress = !Dhcp && IsValidStatic(StaticArguments);
        text.Append("dhcp=").Append(fixedAddress ? "false" : "true").Append('\n');
        if (fixedAddress)
            text.Append("address=").Append(Address).Append('\n').Append("mask=").Append(Mask).Append('\n')
                .Append("gateway=").Append(Gateway).Append('\n').Append("dns=").Append(Dns).Append('\n');
        // Ungueltige Werte (etwa mit Zeilenumbruch) duerfen keine weitere Zeile einschleusen; sie werden zum Standard.
        text.Append("timeServer=").Append(IsValidTimeServer(TimeServer) ? TimeServer : NetworkAutoConfiguration.TimeServer).Append('\n');
        return text.ToString();
    }

    /// <summary>Defekte Werte fallen einzeln auf den Standard; statisch nur, wenn Ipv4Configuration.Validate die vier Adressen annimmt,
    /// sonst DHCP ohne Adressen. Unbekannte Schluessel werden uebergangen.</summary>
    public static NetworkSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool dhcp = true;
        string address = "", mask = "", gateway = "", dns = "", timeServer = NetworkAutoConfiguration.TimeServer;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            int equals = line.IndexOf('=');
            if (equals <= 0) continue;
            string key = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
            switch (key)
            {
                case "dhcp": if (value is "false") dhcp = false; break;
                case "address": address = value; break;
                case "mask": mask = value; break;
                case "gateway": gateway = value; break;
                case "dns": dns = value; break;
                case "timeServer": if (IsValidTimeServer(value)) timeServer = value; break;
            }
        }
        if (!dhcp && !IsValidStatic([address, mask, gateway, dns])) dhcp = true;
        return dhcp ? new() { TimeServer = timeServer }
            : new() { Dhcp = false, Address = address, Mask = mask, Gateway = gateway, Dns = dns, TimeServer = timeServer };
    }

    /// <summary>Ein Rechnername fuer SNTP; IPv4-Adressen passen ebenfalls. Weitere Pruefung macht der Abgleich (NetworkTarget).</summary>
    public static bool IsValidTimeServer(string value)
    {
        if (value.Length is < 1 or > MaximumTimeServer) return false;
        foreach (char c in value)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-')) return false;
        return true;
    }

    /// <summary>Dieselbe Pruefung wie net static; die Meldung landet in error.</summary>
    public static bool IsValidStatic(string[] addresses, out string error)
    {
        try { Ipv4Configuration.Validate(addresses); error = ""; return true; }
        catch (ArgumentException exception) { error = exception.Message; return false; }
    }

    private static bool IsValidStatic(string[] addresses) => IsValidStatic(addresses, out _);
}

/// <summary>
/// Liest und schreibt .zehos-network.conf neben der Kontendatei (accounts.MetadataFiles; durch das Praefix .zehos- fuer Benutzer
/// gesperrt, wie .zehos-login.conf). Load und Apply laufen auf der Hauptschleife; <see cref="Settings"/> darf jeder Thread lesen.
/// </summary>
internal sealed class NetworkPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-network.conf";
    private NetworkSettings settings = new();

    /// <summary>Unveraenderlicher Satz, per Volatile veroeffentlicht: die Netzwerkautomatik liest ihn auf ihrem Worker.</summary>
    public NetworkSettings Settings => System.Threading.Volatile.Read(ref settings);

    /// <summary>Fehlende Datei = Standard und Erfolg; ein Lesefehler setzt ebenfalls den Standard und meldet ihn.</summary>
    public ResultErr Load()
    {
        var read = accounts.MetadataFiles.ReadText(FileName, allowMissing: true);
        Use(read.IsOK() && read.Value != null ? NetworkSettings.Parse(read.Value) : new NetworkSettings());
        return read.Status;
    }

    /// <summary>Denied() ohne Administratorrechte. Ungueltige Werte werden abgelehnt statt still auf DHCP gesetzt;
    /// erst nach erfolgreichem Schreiben gilt die neue Wahl.</summary>
    public ResultErr Apply(UserSession actor, NetworkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!accounts.IsAdmin(actor)) return FileAccessControl.Denied();
        if (!NetworkSettings.IsValidTimeServer(settings.TimeServer))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Zeitserver ungueltig (1 bis 253 Zeichen: Buchstaben, Ziffern, '.', '-').");
        if (!settings.Dhcp && !NetworkSettings.IsValidStatic(settings.StaticArguments, out string error))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, error);
        var cleaned = NetworkSettings.Parse(settings.Serialize());
        var written = accounts.MetadataFiles.WriteText(FileName, cleaned.Serialize());
        if (!written.IsOK()) return written;
        Use(cleaned);
        return ResultErr.CreateSuccess();
    }

    private void Use(NetworkSettings value) => System.Threading.Volatile.Write(ref settings, value);
}
