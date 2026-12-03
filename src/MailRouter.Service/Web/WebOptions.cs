namespace MailRouter.Service.Web;

/// <summary>Einstellungen der Weboberfläche (Abschnitt <c>Web</c>).</summary>
public sealed class WebOptions
{
    public const string SectionName = "Web";

    /// <summary>AD-Gruppen mit vollem Zugriff (Administration), z. B. <c>DOMAENE\MailRouter-Admins</c>.</summary>
    public List<string> AdminGroups { get; } = [];

    /// <summary>
    /// Nur für die Entwicklung (Umgebung „Development“): feste Testperson statt Windows-Anmeldung.
    /// </summary>
    public DevUserOptions? DevUser { get; set; }
}

public sealed class DevUserOptions
{
    public string Name { get; set; } = "DEV\\entwickler";

    public List<string> Groups { get; } = [];
}
