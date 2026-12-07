namespace ProjektZeh.Security;

internal sealed class UserSession
{
    private sealed record Identity(string UserId, string UserName, bool Administrator, string HomeDirectory);

    // Als Ganzes getauscht: AccountService.Lock kann auf dem Worker eines Dateiauftrags abmelden (#926), waehrend die Hauptschleife kopiert.
    private volatile Identity? identity;
    public string? UserId => identity?.UserId;
    public string? UserName => identity?.UserName;
    public bool IsAdministrator => identity?.Administrator ?? false;
    public string? HomeDirectory => identity?.HomeDirectory;
    /// <summary>Aendert sich bei jedem An- und Abmelden, damit Oberflaechen Sitzungsdaten verwerfen koennen.</summary>
    public int Generation { get; private set; }

    public UserSession() { }

    internal UserSession(string userId, string userName, bool administrator, string homeDirectory) =>
        Login(userId, userName, administrator, homeDirectory);

    internal void Login(string userId, string userName, bool administrator, string homeDirectory)
    {
        identity = new Identity(userId, userName, administrator, homeDirectory);
        Generation++;
    }

    /// <summary>Uebernimmt die Identitaet einer anderen Sitzung, etwa fuer ein neues Terminal des angemeldeten Desktops.</summary>
    internal void LoginAs(UserSession other)
    {
        if (other.identity is not { } current) return;
        identity = current;
        Generation++;
    }

    /// <summary>Feste Kopie der Identitaet fuer Arbeit auf anderen Threads; ohne Anmeldung eine leere Sitzung.</summary>
    internal UserSession Snapshot()
    {
        var copy = new UserSession();
        copy.LoginAs(this);
        return copy;
    }

    public void Logout()
    {
        if (identity == null) return;
        identity = null;
        Generation++;
    }
}
