namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „System“: Huelle aus Bedienbarkeit S0, Inhalt in S1.</summary>
internal sealed class SystemPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "system";
    public override string Title => "System";
}
