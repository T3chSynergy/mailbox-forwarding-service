namespace MailRouter.Service.Web;

/// <summary>Einstellungen der Weboberfläche (Abschnitt <c>Web</c>).</summary>
public sealed class WebOptions
{
    public const string SectionName = "Web";

    /// <summary>AD-Gruppen mit vollem Zugriff (Administration), z. B. <c>DOMAENE\MailRouter-Admins</c>.</summary>
    public List<string> AdminGroups { get; } = [];

    /// <summary>
    /// Fingerabdruck des Zertifikats für HTTPS aus „Lokaler Computer → Eigene Zertifikate“. Das Dienstkonto braucht
    /// Leserecht auf den privaten Schlüssel.
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>Port für HTTPS (Standard 443).</summary>
    public int HttpsPort { get; set; } = 443;

    /// <summary>Nur für Testserver: Weboberfläche ohne Zertifikat über HTTP anbieten.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Port für HTTP, wenn <see cref="AllowHttp"/> gesetzt ist (Standard 5080).</summary>
    public int HttpPort { get; set; } = 5080;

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
