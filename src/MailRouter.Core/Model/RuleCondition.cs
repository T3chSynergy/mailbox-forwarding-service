namespace MailRouter.Core.Model;

/// <summary>
/// Einfache, ohne KI prüfbare Bedingung, z. B. "Absender endet mit @beispiel.de".
/// </summary>
public sealed class RuleCondition
{
    public ConditionField Field { get; set; }

    /// <summary>Name der Kopfzeile, nur bei <see cref="ConditionField.Header"/>.</summary>
    public string? HeaderName { get; set; }

    public ConditionOperator Operator { get; set; } = ConditionOperator.Contains;

    public required string Value { get; set; }
}

public enum ConditionField
{
    From,
    To,
    Cc,
    Subject,
    Body,
    AttachmentName,
    Header,
}

public enum ConditionOperator
{
    Contains,
    Equals,
    StartsWith,
    EndsWith,
    Regex,
}
