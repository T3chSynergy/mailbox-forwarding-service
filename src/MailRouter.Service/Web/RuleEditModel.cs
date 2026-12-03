using MailRouter.Core.Model;

namespace MailRouter.Service.Web;

/// <summary>Bearbeitbare Form einer Regel für den Regel-Editor (Listen als Text, eine Adresse je Zeile).</summary>
internal sealed class RuleEditModel
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public ConditionMatchMode MatchMode { get; set; } = ConditionMatchMode.All;

    public List<ConditionEdit> Conditions { get; } = [];

    /// <summary>true = KI-Frage mit Zuordnungen, false = feste Ziele.</summary>
    public bool UsesAi { get; set; }

    public string Targets { get; set; } = string.Empty;

    public string Prompt { get; set; } = string.Empty;

    public AiAnswerType AnswerType { get; set; } = AiAnswerType.Letter;

    /// <summary>Antwortmöglichkeiten bei Auswahl, eine je Zeile.</summary>
    public string Options { get; set; } = string.Empty;

    public int MinConfidence { get; set; } = 80;

    public List<MappingEdit> Mappings { get; } = [];

    public static RuleEditModel From(RoutingRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var model = new RuleEditModel
        {
            Id = rule.Id,
            Name = rule.Name,
            Enabled = rule.Enabled,
            MatchMode = rule.ConditionMatchMode,
            UsesAi = rule.AiQuestion is not null,
            Targets = string.Join(Environment.NewLine, rule.Targets),
            Prompt = rule.AiQuestion?.Prompt ?? string.Empty,
            AnswerType = rule.AiQuestion?.AnswerType ?? AiAnswerType.Letter,
            Options = string.Join(Environment.NewLine, rule.AiQuestion?.Options ?? []),
            MinConfidence = rule.MinConfidence,
        };
        model.Conditions.AddRange(rule.Conditions.Select(c => new ConditionEdit
        {
            Field = c.Field,
            HeaderName = c.HeaderName ?? string.Empty,
            Operator = c.Operator,
            Value = c.Value,
        }));
        model.Mappings.AddRange(rule.Mappings.Select(m => new MappingEdit
        {
            MatchKind = m.MatchKind,
            Value = m.Value,
            Targets = string.Join(Environment.NewLine, m.Targets),
        }));
        return model;
    }

    public RoutingRule ToRule()
    {
        var rule = new RoutingRule
        {
            Id = Id,
            Name = Name.Trim(),
            Enabled = Enabled,
            ConditionMatchMode = MatchMode,
            MinConfidence = MinConfidence,
        };
        rule.Conditions.AddRange(Conditions.Select(c => new RuleCondition
        {
            Field = c.Field,
            HeaderName = c.Field == ConditionField.Header ? c.HeaderName.Trim() : null,
            Operator = c.Operator,
            Value = c.Value.Trim(),
        }));

        if (UsesAi)
        {
            var question = new AiQuestion { Prompt = Prompt.Trim(), AnswerType = AnswerType };
            if (AnswerType == AiAnswerType.Choice)
            {
                question.Options.AddRange(SplitLines(Options));
            }

            rule.AiQuestion = question;
            foreach (var m in Mappings)
            {
                var mapping = new AnswerMapping { MatchKind = m.MatchKind, Value = m.Value.Trim() };
                mapping.Targets.AddRange(SplitAddresses(m.Targets));
                rule.Mappings.Add(mapping);
            }
        }
        else
        {
            rule.Targets.AddRange(SplitAddresses(Targets));
        }

        return rule;
    }

    /// <summary>
    /// Legt je Buchstabe A–Z eine Zuordnung an, z. B. aus „sachbearbeiter-{buchstabe}@example.org“.
    /// Bestehende Zuordnungen für denselben Buchstaben bleiben erhalten.
    /// </summary>
    public void AddLetterMappings(string addressPattern)
    {
        ArgumentNullException.ThrowIfNull(addressPattern);
        for (var c = 'A'; c <= 'Z'; c++)
        {
            var letter = c.ToString();
            if (Mappings.Any(m => string.Equals(m.Value, letter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Mappings.Add(new MappingEdit
            {
                MatchKind = AnswerMatchKind.StartsWith,
                Value = letter,
                Targets = addressPattern.Replace("{buchstabe}", letter.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase),
            });
        }
    }

    internal static IEnumerable<string> SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static IEnumerable<string> SplitAddresses(string text) =>
        text.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

internal sealed class ConditionEdit
{
    public ConditionField Field { get; set; } = ConditionField.From;

    public string HeaderName { get; set; } = string.Empty;

    public ConditionOperator Operator { get; set; } = ConditionOperator.Contains;

    public string Value { get; set; } = string.Empty;
}

internal sealed class MappingEdit
{
    public AnswerMatchKind MatchKind { get; set; } = AnswerMatchKind.StartsWith;

    public string Value { get; set; } = string.Empty;

    /// <summary>Ziele, eine Adresse je Zeile oder durch Komma getrennt.</summary>
    public string Targets { get; set; } = string.Empty;
}
