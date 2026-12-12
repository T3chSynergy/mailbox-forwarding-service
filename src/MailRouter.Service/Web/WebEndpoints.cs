using System.Security.Cryptography.X509Certificates;

namespace MailRouter.Service.Web;

/// <summary>Wie die Weboberfläche erreichbar ist.</summary>
internal enum EndpointMode
{
    /// <summary>Adressen stehen ausdrücklich in der Konfiguration (<c>Urls</c> oder <c>Kestrel:Endpoints</c>).</summary>
    Configured,

    /// <summary>HTTPS mit einem Zertifikat aus dem Zertifikatsspeicher des Servers.</summary>
    Https,

    /// <summary>Unverschlüsselt; nur für Testserver.</summary>
    Http,
}

/// <summary>
/// Richtet die Adressen der Weboberfläche ein. Vorgabe ist HTTPS; ohne Zertifikat startet der Dienst nur, wenn
/// HTTP ausdrücklich erlaubt wurde. In der Oberfläche werden Passwörter eingegeben, die nicht unverschlüsselt
/// übers Netz gehen sollen.
/// </summary>
internal static class WebEndpoints
{
    public const string MissingCertificateMessage =
        "Für die Weboberfläche ist kein Zertifikat eingestellt. In appsettings.json im Datenordner entweder " +
        "Web:CertificateThumbprint setzen (Fingerabdruck eines Zertifikats aus „Lokaler Computer → Eigene " +
        "Zertifikate“, siehe Set-MailRouterHttps.ps1) oder für einen Testserver Web:AllowHttp auf true stellen.";

    public static EndpointMode Decide(IConfiguration configuration, WebOptions options)
    {
        if (!string.IsNullOrWhiteSpace(configuration["Urls"]) || configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
        {
            return EndpointMode.Configured;
        }

        if (!string.IsNullOrWhiteSpace(options.CertificateThumbprint))
        {
            return EndpointMode.Https;
        }

        return options.AllowHttp ? EndpointMode.Http : throw new InvalidOperationException(MissingCertificateMessage);
    }

    public static void Configure(WebApplicationBuilder builder, WebOptions options)
    {
        switch (Decide(builder.Configuration, options))
        {
            case EndpointMode.Https:
                var certificate = FindCertificate(options.CertificateThumbprint!);
                builder.WebHost.ConfigureKestrel(kestrel =>
                    kestrel.ListenAnyIP(options.HttpsPort, listen => listen.UseHttps(certificate)));
                break;
            case EndpointMode.Http:
                builder.WebHost.UseUrls($"http://*:{options.HttpPort}");
                break;
            default:
                break;
        }
    }

    /// <summary>Fingerabdruck ohne Leerzeichen und unsichtbare Zeichen (beim Kopieren aus der Zertifikatsanzeige).</summary>
    public static string NormalizeThumbprint(string thumbprint) =>
        new([.. thumbprint.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant)]);

    private static X509Certificate2 FindCertificate(string thumbprint)
    {
        var normalized = NormalizeThumbprint(thumbprint);
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, normalized, validOnly: false);
        if (found.Count == 0)
        {
            throw new InvalidOperationException(
                $"Das Zertifikat mit dem Fingerabdruck {normalized} (Web:CertificateThumbprint) wurde unter " +
                "„Lokaler Computer → Eigene Zertifikate“ nicht gefunden.");
        }

        var certificate = found[0];
        return certificate.HasPrivateKey
            ? certificate
            : throw new InvalidOperationException(
                $"Zum Zertifikat {normalized} fehlt der private Schlüssel oder das Dienstkonto darf ihn nicht lesen " +
                "(Set-MailRouterHttps.ps1 vergibt das Leserecht).");
    }
}
