namespace MailRouter.Core.Model;

/// <summary>
/// Die für das Routing relevanten Daten einer eingehenden Mail, unabhängig von IMAP.
/// </summary>
public sealed record IncomingMail
{
    public required string MessageId { get; init; }

    /// <summary>Absenderadresse aus dem From-Header.</summary>
    public required string From { get; init; }

    public IReadOnlyList<string> To { get; init; } = [];

    public IReadOnlyList<string> Cc { get; init; } = [];

    public string Subject { get; init; } = string.Empty;

    /// <summary>Textinhalt (bei HTML-Mails in Text umgewandelt).</summary>
    public string BodyText { get; init; } = string.Empty;

    public IReadOnlyList<string> AttachmentNames { get; init; } = [];

    /// <summary>Kopfzeilen, Name ohne Beachtung der Groß-/Kleinschreibung.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string? GetHeader(string name)
    {
        foreach (var (key, value) in Headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}
