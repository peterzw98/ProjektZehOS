namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Bedienhilfen“: Huelle aus Bedienbarkeit S0, Inhalt in S9.</summary>
internal sealed class AccessibilityPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "bedienhilfen";
    public override string Title => "Bedienhilfen";
}
