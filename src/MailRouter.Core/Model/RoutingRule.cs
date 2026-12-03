namespace MailRouter.Core.Model;

/// <summary>
/// Eine Regel der Regelbasis eines Quellpostfachs. Die erste passende Regel gewinnt.
/// </summary>
/// <remarks>
/// Eine Regel besteht aus
/// <list type="number">
/// <item>optionalen <see cref="Conditions"/> als Vorfilter (z. B. Absender-Domain), die ohne KI geprüft werden, und</item>
/// <item>entweder festen <see cref="Targets"/> oder einer <see cref="AiQuestion"/>, deren Antwort (festes Ergebnis
/// plus Konfidenz) über die <see cref="Mappings"/> deterministisch auf ein Ziel abgebildet wird.</item>
/// </list>
/// Liefert die KI keine Antwort, liegt die Konfidenz unter <see cref="MinConfidence"/> oder passt keine Zuordnung,
/// gilt die Regel als nicht getroffen und die nächste Regel wird geprüft. Am Ende greift die Auffangregel.
/// </remarks>
public sealed class RoutingRule
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public int Order { get; set; }

    public bool Enabled { get; set; } = true;

    public ConditionMatchMode ConditionMatchMode { get; set; } = ConditionMatchMode.All;

    public List<RuleCondition> Conditions { get; } = [];

    /// <summary>Feste Ziele, wenn die Regel keine KI-Frage hat.</summary>
    public List<string> Targets { get; } = [];

    public AiQuestion? AiQuestion { get; set; }

    /// <summary>
    /// Mindest-Konfidenz der KI-Antwort (0–100). Liegt die Konfidenz darunter, gilt die Regel als nicht getroffen.
    /// </summary>
    public int MinConfidence { get; set; } = 80;

    /// <summary>Zuordnung der KI-Antwort zu Zielen, die erste passende Zuordnung gewinnt.</summary>
    public List<AnswerMapping> Mappings { get; } = [];
}

public enum ConditionMatchMode
{
    /// <summary>Alle Bedingungen müssen zutreffen.</summary>
    All,

    /// <summary>Mindestens eine Bedingung muss zutreffen.</summary>
    Any,
}
