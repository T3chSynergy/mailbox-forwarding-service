using System.Globalization;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Application;
using MailRouter.Infrastructure.Persistence;

namespace MailRouter.Service.Web;

/// <summary>Anzeigehilfen für die Oberfläche (deutsche Texte, Ortszeit des Servers).</summary>
internal static class Display
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string Time(DateTime? utc) =>
        utc is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", German) : "–";

    public static string Status(RoutingStatus status) => status switch
    {
        RoutingStatus.Redirected => "Umgeleitet",
        RoutingStatus.RedirectedCatchAll => "Auffangregel",
        RoutingStatus.DryRun => "Testmodus",
        RoutingStatus.Deferred => "Zurückgestellt",
        RoutingStatus.Error => "Fehler (Wiederholung)",
        RoutingStatus.Failed => "Fehlgeschlagen",
        RoutingStatus.LoopDetected => "Schleife",
        RoutingStatus.Simulated => "Simuliert",
        RoutingStatus.SimulatedCatchAll => "Simuliert (Auffangregel)",
        _ => status.ToString(),
    };

    public static string StatusClass(RoutingStatus status) => status switch
    {
        RoutingStatus.Redirected or RoutingStatus.Simulated => "ok",
        RoutingStatus.RedirectedCatchAll or RoutingStatus.SimulatedCatchAll or RoutingStatus.DryRun => "info",
        RoutingStatus.Deferred or RoutingStatus.Error => "warn",
        _ => "bad",
    };

    public static string Mode(MailboxMode mode) => MailboxService.ModeName(mode);

    public static string Role(DepartmentRole role) => role == DepartmentRole.RuleManager ? "Regelverwaltung" : "Lesen";

    public static string AnswerType(AiAnswerType type) => type switch
    {
        AiAnswerType.Letter => "Buchstabe (A–Z)",
        AiAnswerType.YesNo => "Ja/Nein",
        _ => "Auswahl",
    };

    public static string MatchKind(AnswerMatchKind kind) => kind switch
    {
        AnswerMatchKind.LetterRange => "Buchstabenbereich",
        AnswerMatchKind.StartsWith => "beginnt mit",
        _ => "ist gleich",
    };

    public static string Field(ConditionField field) => field switch
    {
        ConditionField.From => "Absender",
        ConditionField.To => "An",
        ConditionField.Cc => "Cc",
        ConditionField.Subject => "Betreff",
        ConditionField.Body => "Text",
        ConditionField.AttachmentName => "Anhangname",
        _ => "Kopfzeile",
    };

    public static string Operator(ConditionOperator op) => op switch
    {
        ConditionOperator.Contains => "enthält",
        ConditionOperator.Equals => "ist gleich",
        ConditionOperator.StartsWith => "beginnt mit",
        ConditionOperator.EndsWith => "endet mit",
        _ => "Regex",
    };

    /// <summary>Kurzbeschreibung einer Regel für die Liste.</summary>
    public static string Summary(RoutingRule rule)
    {
        var parts = new List<string>();
        if (rule.Conditions.Count > 0)
        {
            var joiner = rule.ConditionMatchMode == ConditionMatchMode.All ? " und " : " oder ";
            parts.Add("Wenn " + string.Join(joiner, rule.Conditions.Select(c => $"{Field(c.Field)} {Operator(c.Operator)} „{c.Value}“")));
        }

        if (rule.AiQuestion is { } q)
        {
            parts.Add($"KI: „{q.Prompt}“ ({AnswerType(q.AnswerType)}, ab {rule.MinConfidence} %)");
            parts.Add(string.Join("; ", rule.Mappings.Select(m => $"{Display.MatchKind(m.MatchKind)} {m.Value} → {string.Join(", ", m.Targets)}")));
        }
        else
        {
            parts.Add("→ " + string.Join(", ", rule.Targets));
        }

        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }
}
