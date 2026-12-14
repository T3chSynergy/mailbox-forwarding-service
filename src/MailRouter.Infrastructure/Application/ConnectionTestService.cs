using System.Diagnostics;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailRouter.Infrastructure.Application;

/// <summary>Ein Prüfschritt eines Verbindungstests.</summary>
public sealed record ConnectionCheck(bool Ok, string Text);

/// <summary>
/// Verbindungstests der Administration: KI-Schnittstelle und IMAP-Zugang eines Postfachs. Es wird nichts verändert,
/// keine Mail gelesen und nichts protokolliert.
/// </summary>
public sealed class ConnectionTestService(
    IDbContextFactory<MailRouterDbContext> dbFactory,
    ISecretProtector secretProtector,
    IAiAnswerProvider aiProvider,
    IOptionsMonitor<MailRouterOptions> options)
{
    private static readonly TimeSpan ImapTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Stellt der KI eine feste Probefrage mit bekannter Antwort.</summary>
    public async Task<IReadOnlyList<ConnectionCheck>> TestAiAsync(UserAccess access, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        var ai = options.CurrentValue.Ai;
        var checks = new List<ConnectionCheck>
        {
            new(ai.Endpoint is not null && !string.IsNullOrWhiteSpace(ai.Model),
                ai.Endpoint is null
                    ? "Ai:Endpoint ist nicht eingestellt."
                    : $"Endpunkt {ai.Endpoint}, Modell '{ai.Model}', {(ai.UseProxy ? "über den Proxy des Dienstkontos" : "direkt ohne Proxy")}."),
        };
        if (!checks[0].Ok)
        {
            if (string.IsNullOrWhiteSpace(ai.Model))
            {
                checks.Add(new(false, "Ai:Model ist nicht eingestellt."));
            }

            return checks;
        }

        var mail = new IncomingMail
        {
            MessageId = "verbindungstest@mailrouter",
            From = "test@example.org",
            Subject = "Verbindungstest",
            BodyText = "Dies ist ein Verbindungstest von MailRouter. Bitte mit Ja antworten.",
        };
        var question = new AiQuestion { Prompt = "Ist dies ein Verbindungstest?", AnswerType = AiAnswerType.YesNo };
        var watch = Stopwatch.StartNew();
        try
        {
            var answer = await aiProvider.AskAsync(mail, question, cancellationToken).ConfigureAwait(false);
            var seconds = watch.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
            checks.Add(answer.IsUnknown
                ? new(true, $"Die KI ist erreichbar ({seconds} s), hat aber keine eindeutige Antwort gegeben. Modell prüfen.")
                : new(true, $"Die KI antwortet ({seconds} s): „{answer.Value}“ mit Konfidenz {answer.Confidence}."));
        }
        catch (AiUnavailableException ex)
        {
            var text = Describe(ex);
            checks.Add(new(false, text));
            if (AiHint(text, ai) is { } hint)
            {
                checks.Add(new(false, hint));
            }
        }

        return checks;
    }

    /// <summary>
    /// Prüft die IMAP-Daten aus dem Bearbeitungsformular, auch ungespeichert. Ohne neues Passwort gilt das gespeicherte.
    /// </summary>
    public async Task<IReadOnlyList<ConnectionCheck>> TestImapAsync(UserAccess access, MailboxEditModel model, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        ArgumentNullException.ThrowIfNull(model);

        var password = model.NewPassword;
        if (string.IsNullOrEmpty(password) && model.Id != 0)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var stored = await db.Mailboxes.AsNoTracking().Where(m => m.Id == model.Id)
                .Select(m => m.ImapPasswordProtected).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                password = SecretResolver.Resolve(null, stored, secretProtector);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                return [new(false, "Das gespeicherte Passwort lässt sich auf diesem Server nicht entschlüsseln. Passwort neu eingeben.")];
            }
        }

        var settings = new ImapSettings
        {
            Host = model.ImapHost.Trim(),
            Port = model.ImapPort,
            Security = model.ImapSecurity,
            Username = model.ImapUsername.Trim(),
            Password = password,
            Folder = string.IsNullOrWhiteSpace(model.ImapFolder) ? "INBOX" : model.ImapFolder.Trim(),
            DeleteMode = model.DeleteMode,
            DeletedItemsFolder = model.DeletedItemsFolder.Trim(),
            SimulationFolder = string.IsNullOrWhiteSpace(model.SimulationFolder) ? "Simulation" : model.SimulationFolder.Trim(),
        };
        return await TestImapAsync(settings, MailboxModes.From(model.Mode == MailboxMode.DryRun, model.Mode == MailboxMode.Simulation), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Anmelden, Ordner öffnen und zählen, Papierkorb bzw. Simulationsordner suchen. Ändert nichts.</summary>
    public static async Task<IReadOnlyList<ConnectionCheck>> TestImapAsync(ImapSettings settings, MailboxMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var checks = new List<ConnectionCheck>();
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Username))
        {
            checks.Add(new(false, "IMAP-Server und Benutzername müssen angegeben sein."));
            return checks;
        }

        if (string.IsNullOrEmpty(settings.Password))
        {
            checks.Add(new(false, "Kein Passwort eingegeben oder gespeichert."));
            return checks;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ImapTimeout);
        var ct = timeout.Token;
        using var client = new ImapClient { Timeout = (int)ImapTimeout.TotalMilliseconds };
        var step = $"Verbindung zu {settings.Host}:{settings.Port} ({settings.Security})";
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, settings.Security, ct).ConfigureAwait(false);
            checks.Add(new(true, $"{step} hergestellt{(client.IsSecure ? ", verschlüsselt" : ", unverschlüsselt")}."));

            step = $"Anmeldung als {settings.Username}";
            await client.AuthenticateAsync(settings.Username, settings.Password, ct).ConfigureAwait(false);
            checks.Add(new(true, $"{step} erfolgreich."));

            step = $"Ordner „{settings.Folder}“";
            var folder = await client.GetFolderAsync(settings.Folder, ct).ConfigureAwait(false);
            await folder.OpenAsync(FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            var count = (await folder.SearchAsync(SearchQuery.NotDeleted, ct).ConfigureAwait(false)).Count;
            checks.Add(new(true, $"{step} geöffnet: {count} Mails."));
            await folder.CloseAsync(false, ct).ConfigureAwait(false);

            if (mode == MailboxMode.Simulation)
            {
                step = $"Simulationsordner „{settings.SimulationFolder}“";
                var root = client.GetFolder(client.PersonalNamespaces[0]);
                try
                {
                    await root.GetSubfolderAsync(settings.SimulationFolder, ct).ConfigureAwait(false);
                    checks.Add(new(true, $"{step} vorhanden."));
                }
                catch (FolderNotFoundException)
                {
                    checks.Add(new(true, $"{step} gibt es noch nicht; er wird beim ersten Verschieben angelegt."));
                }
            }
            else if (mode == MailboxMode.Live && settings.DeleteMode == DeleteMode.MoveToDeletedItems)
            {
                step = "Papierkorb";
                if (client.Capabilities.HasFlag(ImapCapabilities.SpecialUse) && client.GetFolder(SpecialFolder.Trash) is { } trash)
                {
                    checks.Add(new(true, $"{step}: „{trash.FullName}“ (vom Server gemeldet)."));
                }
                else
                {
                    step = $"Papierkorb „{settings.DeletedItemsFolder}“";
                    await client.GetFolderAsync(settings.DeletedItemsFolder, ct).ConfigureAwait(false);
                    checks.Add(new(true, $"{step} gefunden."));
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            checks.Add(new(false, $"{step}: keine Antwort innerhalb von {ImapTimeout.TotalSeconds:0} Sekunden."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            checks.Add(new(false, $"{step} fehlgeschlagen: {Hint(ex)}"));
        }
        finally
        {
            if (client.IsConnected)
            {
                try
                {
                    await client.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ImapProtocolException or ImapCommandException)
                {
                    // Verbindung war ohnehin gestört.
                }
            }
        }

        return checks;
    }

    private static string? AiHint(string error, AiSettings ai)
    {
        if (error.Contains("HTTP 401", StringComparison.Ordinal) || error.Contains("HTTP 403", StringComparison.Ordinal))
        {
            return "Hinweis: API-Schlüssel prüfen (Ai:ApiKeyProtected) und ob das Konto in Open WebUI das Modell nutzen darf.";
        }

        if (error.Contains("HTTP 404", StringComparison.Ordinal))
        {
            return "Hinweis: Endpunkt prüfen, bei Open WebUI https://<server>/api/chat/completions, und die Modell-ID.";
        }

        if (error.Contains("HTTP 407", StringComparison.Ordinal) || (ai.UseProxy && error.Contains("proxy", StringComparison.OrdinalIgnoreCase)))
        {
            return "Hinweis: Der Proxy lässt die Verbindung nicht durch. Ist Open WebUI direkt erreichbar, Ai:UseProxy auf false setzen.";
        }

        if (error.Contains("HTTP 400", StringComparison.Ordinal) && ai.UseJsonSchema)
        {
            return "Hinweis: Unterstützt das Modell keine strukturierte Ausgabe, Ai:UseJsonSchema auf false setzen.";
        }

        if (error.Contains("SSL", StringComparison.OrdinalIgnoreCase) || error.Contains("certificate", StringComparison.OrdinalIgnoreCase))
        {
            return "Hinweis: Der Server vertraut dem Zertifikat von Open WebUI nicht. Ausstellende Stelle unter „Vertrauenswürdige Stammzertifizierungsstellen“ des Computers eintragen.";
        }

        return null;
    }

    private static string Hint(Exception ex) => ex switch
    {
        MailKit.Security.AuthenticationException =>
            "Benutzername oder Passwort falsch. Bei Exchange für ein Funktionspostfach: DOMÄNE\\dienstkonto\\postfach, und das Konto braucht Vollzugriff.",
        MailKit.Security.SslHandshakeException =>
            "TLS-Verbindung gescheitert. Vertraut der Server dem Zertifikat des Mailservers, und passt die Verschlüsselung zum Port?",
        FolderNotFoundException => "Ordner nicht gefunden. Bei deutschem Exchange heißen Ordner oft anders, z. B. „Gelöschte Elemente“.",
        System.Net.Sockets.SocketException s => $"{s.Message} Stimmen Servername und Port, und lässt die Firewall die Verbindung zu?",
        _ => ex.GetBaseException().Message,
    };

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (!parts.Contains(e.Message, StringComparer.Ordinal))
            {
                parts.Add(e.Message);
            }
        }

        return string.Join(" → ", parts);
    }

    private static void EnsureAdmin(UserAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.IsAdmin)
        {
            throw new UnauthorizedAccessException("Nur für die Administration.");
        }
    }
}
