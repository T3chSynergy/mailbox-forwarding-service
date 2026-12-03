namespace MailRouter.Core.Routing;

public enum RoutingOutcome
{
    /// <summary>Eine Regel hat gegriffen.</summary>
    RuleMatched,

    /// <summary>Keine Regel hat gegriffen, Umleitung an die Auffangadresse.</summary>
    CatchAll,

    /// <summary>KI nicht erreichbar: Mail bleibt im Postfach und wird später erneut geprüft.</summary>
    Deferred,

    /// <summary>Weiterleitungsschleife erkannt: Mail bleibt unverändert im Postfach.</summary>
    LoopDetected,
}

/// <summary>Ergebnis der Regelprüfung für eine Mail, inkl. Nachvollziehbarkeit für das Routing-Protokoll.</summary>
public sealed record RoutingDecision
{
    public required RoutingOutcome Outcome { get; init; }

    public IReadOnlyList<string> Targets { get; init; } = [];

    public int? RuleId { get; init; }

    public string? RuleName { get; init; }

    /// <summary>Antwort der KI bei der getroffenen Regel (z. B. "K"), für das Protokoll.</summary>
    public string? AiAnswer { get; init; }

    /// <summary>Konfidenz der KI-Antwort (0–100) bei der getroffenen Regel.</summary>
    public int? AiConfidence { get; init; }

    /// <summary>Kurzbeschreibung je geprüfter Regel, z. B. "Regel 'Anträge': KI-Antwort 'Müller' → keine Zuordnung".</summary>
    public IReadOnlyList<string> Trace { get; init; } = [];

    /// <summary>Ob die Mail umgeleitet werden soll.</summary>
    public bool ShouldRedirect => Outcome is RoutingOutcome.RuleMatched or RoutingOutcome.CatchAll;
}
