namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Desktop & Taskleiste“: Huelle aus Bedienbarkeit S0, Inhalt in S10.</summary>
internal sealed class TaskbarPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "desktop";
    public override string Title => "Desktop & Taskleiste";
}
