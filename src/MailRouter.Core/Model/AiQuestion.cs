using System.Text.Json.Serialization;

namespace MailRouter.Core.Model;

/// <summary>
/// Frage, die die KI zum Mailtext beantwortet. Die Antwort ist immer ein festes Ergebnis aus einer vorgegebenen
/// Menge (Buchstabe, Auswahl oder Ja/Nein) plus ein Konfidenzwert, damit die Regeln sie deterministisch auswerten
/// können.
/// </summary>
public sealed class AiQuestion
{
    /// <summary>
    /// Frage bzw. Anweisung in natürlicher Sprache, z. B.
    /// "Mit welchem Buchstaben beginnt der Nachname der antragstellenden Person?".
    /// </summary>
    public required string Prompt { get; set; }

    public AiAnswerType AnswerType { get; set; } = AiAnswerType.Letter;

    /// <summary>Erlaubte Antworten bei <see cref="AiAnswerType.Choice"/>.</summary>
    public List<string> Options { get; } = [];

    /// <summary>Die erlaubten Antworten für diesen Antworttyp.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AllowedAnswers => AnswerType switch
    {
        AiAnswerType.Letter => Letters,
        AiAnswerType.YesNo => YesNo,
        _ => Options,
    };

    private static readonly string[] Letters = [.. Enumerable.Range('A', 26).Select(c => ((char)c).ToString())];

    private static readonly string[] YesNo = ["Ja", "Nein"];
}

public enum AiAnswerType
{
    /// <summary>Ein Buchstabe A–Z, z. B. der Anfangsbuchstabe eines Nachnamens.</summary>
    Letter,

    /// <summary>Genau eine der vorgegebenen <see cref="AiQuestion.Options"/>, z. B. "Antrag", "Beschwerde".</summary>
    Choice,

    /// <summary>"Ja" oder "Nein" (einfaches Kennzeichen).</summary>
    YesNo,
}
