namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Netzwerk“: Huelle aus Bedienbarkeit S0, Inhalt in S3.</summary>
internal sealed class NetworkPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "netzwerk";
    public override string Title => "Netzwerk";
}
