using System.Globalization;
using MailKit.Net.Smtp;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Configuration;
using MimeKit;
using MimeKit.Utils;

namespace MailRouter.Infrastructure.Mail;

/// <summary>
/// Leitet eine Mail per SMTP um ("Redirect"): Inhalt, Absender und Antwortadresse bleiben unverändert, es werden
/// nur <c>Resent-*</c>-Kopfzeilen nach RFC 5322 und der Hop-Zähler ergänzt. Antworten gehen so direkt an den
/// ursprünglichen Absender.
/// </summary>
public sealed class SmtpRedirector(SmtpSettings settings, ISecretProtector secretProtector, TimeProvider timeProvider) : IMailRedirector
{
    public async Task RedirectAsync(MimeMessage message, string sourceAddress, IReadOnlyList<string> targets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            throw new ArgumentException("Keine Ziele angegeben.", nameof(targets));
        }

        PrepareForRedirect(message, sourceAddress, targets, timeProvider.GetUtcNow());

        using var client = new SmtpClient();
        await client.ConnectAsync(settings.Host, settings.Port, settings.Security, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(settings.Username))
        {
            var password = SecretResolver.Resolve(settings.Password, settings.PasswordProtected, secretProtector) ?? string.Empty;
            await client.AuthenticateAsync(settings.Username, password, cancellationToken).ConfigureAwait(false);
        }

        // Umschlag-Absender ist das Quellpostfach (Unzustellbarkeitsberichte landen dort),
        // Umschlag-Empfänger sind nur die Ziele, nicht die ursprünglichen An/Cc-Empfänger.
        await client.SendAsync(
            message,
            MailboxAddress.Parse(sourceAddress),
            targets.Select(MailboxAddress.Parse),
            cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Setzt Resent-Kopfzeilen und zählt den Hop-Zähler hoch.</summary>
    public static void PrepareForRedirect(MimeMessage message, string sourceAddress, IReadOnlyList<string> targets, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(targets);

        // Frühere Resent-Felder (z. B. aus einer vorherigen Umleitung) ersetzen, damit der Block konsistent bleibt.
        message.ResentFrom.Clear();
        message.ResentTo.Clear();
        message.ResentFrom.Add(MailboxAddress.Parse(sourceAddress));
        message.ResentTo.AddRange(targets.Select(MailboxAddress.Parse));
        message.ResentDate = now;
        message.ResentMessageId = MimeUtils.GenerateMessageId(MailboxAddress.Parse(sourceAddress).Domain);

        var hops = int.TryParse(message.Headers[LoopGuard.HopHeader], out var h) && h > 0 ? h : 0;
        message.Headers[LoopGuard.HopHeader] = (hops + 1).ToString(CultureInfo.InvariantCulture);
    }
}
