namespace MailRouter.Core.Model;

/// <summary>
/// Frage, die die KI zu einer Mail beantwortet, z. B.
/// "Wie lautet der Nachname der antragstellenden Person?".
/// </summary>
public sealed class AiQuestion
{
    /// <summary>Frage bzw. Anweisung in natürlicher Sprache.</summary>
    public required string Prompt { get; set; }

    public AiAnswerType AnswerType { get; set; } = AiAnswerType.Text;

    /// <summary>Erlaubte Antworten bei <see cref="AiAnswerType.Choice"/>.</summary>
    public List<string> Options { get; } = [];
}

public enum AiAnswerType
{
    /// <summary>Freier Wert, z. B. ein Nachname oder ein Anfangsbuchstabe.</summary>
    Text,

    /// <summary>Genau eine der vorgegebenen <see cref="AiQuestion.Options"/>.</summary>
    Choice,

    /// <summary>"Ja" oder "Nein".</summary>
    YesNo,
}
