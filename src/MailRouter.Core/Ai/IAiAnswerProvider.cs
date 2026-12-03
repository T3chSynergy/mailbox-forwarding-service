using MailRouter.Core.Model;

namespace MailRouter.Core.Ai;

/// <summary>
/// Beantwortet eine <see cref="AiQuestion"/> zu einer Mail mithilfe eines Sprachmodells.
/// </summary>
public interface IAiAnswerProvider
{
    /// <summary>
    /// Liefert die Antwort oder <see cref="AiAnswer.Unknown"/>, wenn die KI keine eindeutige Antwort findet.
    /// </summary>
    /// <exception cref="AiUnavailableException">Die KI ist nicht erreichbar oder antwortet fehlerhaft.</exception>
    Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken);
}

/// <summary>
/// Antwort der KI: festes Ergebnis aus <see cref="AiQuestion.AllowedAnswers"/> und Konfidenz 0–100.
/// <see cref="Value"/> ist <c>null</c>, wenn keine gültige Antwort möglich war.
/// </summary>
public sealed record AiAnswer(string? Value, int Confidence, string? Reasoning = null)
{
    public static AiAnswer Unknown(string? reasoning = null) => new(null, 0, reasoning);

    public bool IsUnknown => string.IsNullOrWhiteSpace(Value);
}

/// <summary>
/// Die KI konnte nicht befragt werden. Die Mail wird dann nicht geroutet, sondern später erneut versucht,
/// damit ein KI-Ausfall nicht alle Mails in die Auffangregel schickt.
/// </summary>
public sealed class AiUnavailableException : Exception
{
    public AiUnavailableException()
    {
    }

    public AiUnavailableException(string message)
        : base(message)
    {
    }

    public AiUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
