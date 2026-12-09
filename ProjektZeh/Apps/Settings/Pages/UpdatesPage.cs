namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Updates“: Huelle aus Bedienbarkeit S0, Inhalt in S8.</summary>
internal sealed class UpdatesPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "updates";
    public override string Title => "Updates";
}
