namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Tastenkuerzel“: Huelle aus Bedienbarkeit S0, Inhalt in S11.</summary>
internal sealed class ShortcutsPage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "kuerzel";
    public override string Title => "Tastenkuerzel";
}
