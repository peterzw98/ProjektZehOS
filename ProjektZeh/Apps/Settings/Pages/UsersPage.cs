namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Benutzer“: Huelle aus Bedienbarkeit S0, Inhalt in S2.</summary>
internal sealed class UsersPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "benutzer";
    public override string Title => "Benutzer";
}
