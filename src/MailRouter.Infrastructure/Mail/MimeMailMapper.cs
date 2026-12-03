using System.Security.Cryptography;
using System.Text;
using MailRouter.Core.Model;
using MimeKit;
using System.Net;
using System.Text.RegularExpressions;

namespace MailRouter.Infrastructure.Mail;

/// <summary>Wandelt eine MIME-Nachricht in die für das Routing relevanten Daten um.</summary>
public static partial class MimeMailMapper
{
    public static IncomingMail Map(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in message.Headers)
        {
            headers.TryAdd(header.Field, header.Value);
        }

        return new IncomingMail
        {
            MessageId = GetKey(message),
            From = message.From.Mailboxes.FirstOrDefault()?.Address ?? string.Empty,
            To = [.. message.To.Mailboxes.Select(m => m.Address)],
            Cc = [.. message.Cc.Mailboxes.Select(m => m.Address)],
            Subject = message.Subject ?? string.Empty,
            BodyText = GetBodyText(message),
            AttachmentNames = [.. message.Attachments.Select(a => a.ContentDisposition?.FileName ?? a.ContentType.Name).OfType<string>()],
            Headers = headers,
        };
    }

    /// <summary>
    /// Eindeutiger Schlüssel einer Mail: die Message-ID, sonst ein Hash aus Datum, Absender und Betreff.
    /// </summary>
    public static string GetKey(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!string.IsNullOrWhiteSpace(message.MessageId))
        {
            return message.MessageId;
        }

        var raw = $"{message.Date:O}|{message.From}|{message.Subject}";
        return "hash:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
    }

    /// <summary>Textinhalt; bei reinen HTML-Mails wird das HTML in Text umgewandelt.</summary>
    public static string GetBodyText(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!string.IsNullOrWhiteSpace(message.TextBody))
        {
            return message.TextBody.Trim();
        }

        return string.IsNullOrWhiteSpace(message.HtmlBody)
            ? string.Empty
            : HtmlToText(message.HtmlBody);
    }

    /// <summary>Einfache HTML-zu-Text-Umwandlung: Skripte/Styles entfernen, Umbrüche erhalten, Entities auflösen.</summary>
    public static string HtmlToText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = ScriptOrStyle().Replace(html, " ");
        text = LineBreakTags().Replace(text, "\n");
        text = Tags().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = HorizontalWhitespace().Replace(text, " ");
        text = BlankLines().Replace(text, "\n\n");
        return string.Join('\n', text.Split('\n').Select(l => l.Trim())).Trim();
    }

    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex(@"<\s*(br|/p|/div|/tr|/li|/h[1-6])\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTags();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex HorizontalWhitespace();

    [GeneratedRegex(@"\n\s*\n+")]
    private static partial Regex BlankLines();
}
