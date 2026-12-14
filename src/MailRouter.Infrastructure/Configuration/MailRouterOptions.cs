using MailKit.Security;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Ai;

namespace MailRouter.Infrastructure.Configuration;

/// <summary>
/// Konfiguration des Dienstes (Abschnitt <c>MailRouter</c> in <c>appsettings.json</c>).
/// </summary>
/// <remarks>
/// Quellpostfächer und Regeln werden in der Weboberfläche gepflegt und stehen in der Datenbank.
/// <see cref="Mailboxes"/> dient nur der einmaligen Übernahme, solange die Datenbank noch keine Postfächer hat.
/// </remarks>
public sealed class MailRouterOptions
{
    public const string SectionName = "MailRouter";

    /// <summary>Abholung aktiv. Aus = nur Weboberfläche (z. B. für Tests oder eine zweite Instanz).</summary>
    public bool WorkerEnabled { get; set; } = true;

    /// <summary>Abrufintervall für alle Quellpostfächer.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Höchstzahl Mails je Postfach und Durchlauf.</summary>
    public int MaxMessagesPerRun { get; set; } = 200;

    /// <summary>Fehlversuche beim Umleiten, danach wird eine Mail nicht mehr angefasst.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Aufbewahrung des Routing-Protokolls in Tagen.</summary>
    public int LogRetentionDays { get; set; } = 7;

    /// <summary>
    /// Aufbewahrung des Verarbeitungsstands (nur Message-ID und Status) in Tagen, gerechnet ab dem letzten Mal,
    /// an dem die Mail im Postfach gesehen wurde.
    /// </summary>
    public int StateRetentionDays { get; set; } = 30;

    /// <summary>Domains, an die umgeleitet werden darf. Leer = keine Einschränkung.</summary>
    public List<string> AllowedTargetDomains { get; } = [];

    public SmtpSettings Smtp { get; set; } = new();

    public AiSettings Ai { get; set; } = new();

    public List<MailboxSettings> Mailboxes { get; } = [];
}

/// <summary>KI-Anbindung (Open WebUI bzw. OpenAI-kompatibel) und globaler KI-Schalter.</summary>
public sealed class AiSettings
{
    /// <summary>Globaler KI-Schalter. Aus = KI-Regeln werden übersprungen.</summary>
    public bool Enabled { get; set; } = true;

    public Uri? Endpoint { get; set; }

    public string Model { get; set; } = string.Empty;

    /// <summary>API-Schlüssel im Klartext (nur für Tests) …</summary>
    public string? ApiKey { get; set; }

    /// <summary>… oder per DPAPI verschlüsselt (empfohlen, siehe <c>MailRouter.Service protect</c>).</summary>
    public string? ApiKeyProtected { get; set; }

    public int MaxBodyCharacters { get; set; } = 8000;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    public bool UseJsonSchema { get; set; } = true;

    /// <summary>
    /// Proxy der Windows-Interneteinstellungen des Dienstkontos benutzen (Vorgabe). Aus = Open WebUI direkt ansprechen,
    /// z. B. wenn der Proxy interne Adressen nicht erreicht.
    /// </summary>
    public bool UseProxy { get; set; } = true;

    /// <summary>HTTP-Handler für die KI-Verbindung, mit oder ohne Proxy.</summary>
    public HttpMessageHandler CreateHttpHandler() => new HttpClientHandler { UseProxy = UseProxy };

    /// <summary>
    /// Verbindungsdaten für die KI. Wirft nicht: Fehler in der Konfiguration stehen in
    /// <see cref="OpenAiCompatibleOptions.ConfigurationError"/> und werden bei jeder KI-Anfrage gemeldet.
    /// </summary>
    public OpenAiCompatibleOptions ToOptions(ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        string? apiKey = null;
        string? error = null;
        if (Endpoint is null || !Endpoint.IsAbsoluteUri)
        {
            error = "Ai:Endpoint ist nicht eingestellt (Open WebUI: https://<server>/api/chat/completions).";
        }

        try
        {
            apiKey = SecretResolver.Resolve(ApiKey, ApiKeyProtected, protector);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or PlatformNotSupportedException)
        {
            error ??= "Ai:ApiKeyProtected lässt sich auf diesem Server nicht entschlüsseln. Dort gehört der Wert hin, den "
                + "„MailRouter.Service.exe protect <Schlüssel>“ auf diesem Server ausgibt, nicht der Schlüssel selbst.";
        }

        return new OpenAiCompatibleOptions
        {
            Endpoint = Endpoint is { IsAbsoluteUri: true } endpoint ? endpoint : new Uri("http://localhost/"),
            Model = Model,
            ApiKey = apiKey,
            ConfigurationError = error,
            MaxBodyCharacters = MaxBodyCharacters,
            Timeout = Timeout,
            UseJsonSchema = UseJsonSchema,
        };
    }
}

/// <summary>SMTP-Server, über den umgeleitet wird (Exchange-Empfangsconnector).</summary>
public sealed class SmtpSettings
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 25;

    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.StartTlsWhenAvailable;

    /// <summary>Leer = ohne Anmeldung (z. B. Connector, der den Server des Dienstes per IP zulässt).</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? PasswordProtected { get; set; }

    /// <summary>Ohne SMTP-Server kann nicht umgeleitet werden; Testmodus und Simulation arbeiten trotzdem.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);
}

/// <summary>IMAP-Zugang zu einem Quellpostfach.</summary>
public sealed class ImapSettings
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 993;

    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.SslOnConnect;

    /// <summary>
    /// Bei Exchange für ein Funktionspostfach mit Vollzugriff: <c>DOMÄNE\dienstkonto\funktionspostfach</c>.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    public string? Password { get; set; }

    public string? PasswordProtected { get; set; }

    /// <summary>Ordner, aus dem abgeholt wird.</summary>
    public string Folder { get; set; } = "INBOX";

    public DeleteMode DeleteMode { get; set; } = DeleteMode.MoveToDeletedItems;

    /// <summary>
    /// Ordner für <see cref="DeleteMode.MoveToDeletedItems"/>, falls der Server keinen Papierkorb (SPECIAL-USE \Trash)
    /// meldet. Bei deutschem Exchange meist „Gelöschte Elemente“.
    /// </summary>
    public string DeletedItemsFolder { get; set; } = "Deleted Items";

    /// <summary>
    /// Ordner auf oberster Ebene des Postfachs, in den die Simulation verschiebt (Unterordner je Regel und Ziel
    /// werden bei Bedarf angelegt).
    /// </summary>
    public string SimulationFolder { get; set; } = "Simulation";
}

public enum DeleteMode
{
    /// <summary>In „Gelöschte Elemente“ verschieben; Exchange bewahrt die Mail dort noch eine Weile auf.</summary>
    MoveToDeletedItems,

    /// <summary>Endgültig löschen (als gelöscht markieren und Expunge).</summary>
    Permanent,
}

/// <summary>Ein Quellpostfach mit Zugang und Regelbasis.</summary>
public sealed class MailboxSettings
{
    public string Name { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public int DepartmentId { get; set; }

    public bool Enabled { get; set; } = true;

    public bool DryRun { get; set; }

    /// <summary>Simulation: statt umzuleiten im Postfach in Ordner je Regel verschieben (kein SMTP nötig).</summary>
    public bool Simulation { get; set; }

    public bool AiEnabled { get; set; } = true;

    public bool RulesEnabled { get; set; } = true;

    public string CatchAllAddress { get; set; } = string.Empty;

    public ImapSettings Imap { get; set; } = new();

    public List<RoutingRule> Rules { get; } = [];

    public SourceMailbox ToSourceMailbox()
    {
        var mailbox = new SourceMailbox
        {
            Name = Name,
            Address = Address,
            DepartmentId = DepartmentId,
            Enabled = Enabled,
            DryRun = DryRun,
            Simulation = Simulation,
            AiEnabled = AiEnabled,
            RulesEnabled = RulesEnabled,
            CatchAllAddress = CatchAllAddress,
        };
        mailbox.Rules.AddRange(Rules);
        return mailbox;
    }
}
