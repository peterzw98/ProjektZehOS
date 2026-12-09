namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Datum & Zeit“: Huelle aus Bedienbarkeit S0, Inhalt in S4.</summary>
internal sealed class TimePage(SettingsServices services) : SettingsPageShell(services)
{
    public override string Id => "zeit";
    public override string Title => "Datum & Zeit";
}
