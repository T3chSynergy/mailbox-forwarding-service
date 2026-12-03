namespace MailRouter.Core.Model;

/// <summary>
/// Bildet eine KI-Antwort auf Ziele ab, z. B. "Anfangsbuchstabe K" → sachbearbeiter-k@….
/// </summary>
public sealed class AnswerMapping
{
    public AnswerMatchKind MatchKind { get; set; } = AnswerMatchKind.StartsWith;

    /// <summary>
    /// Vergleichswert. Bei <see cref="AnswerMatchKind.LetterRange"/> ein Bereich wie "A-C" oder "A–C".
    /// </summary>
    public required string Value { get; set; }

    public List<string> Targets { get; } = [];
}

public enum AnswerMatchKind
{
    /// <summary>Antwort ist gleich dem Wert.</summary>
    Equals,

    /// <summary>Antwort beginnt mit dem Wert, z. B. "Sch" oder "K".</summary>
    StartsWith,

    /// <summary>Erster Buchstabe der Antwort liegt im Bereich, z. B. "A-C".</summary>
    LetterRange,
}
