namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Speicher“: Huelle aus Bedienbarkeit S0, Inhalt in S5.</summary>
internal sealed class StoragePage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "speicher";
    public override string Title => "Speicher";
}
