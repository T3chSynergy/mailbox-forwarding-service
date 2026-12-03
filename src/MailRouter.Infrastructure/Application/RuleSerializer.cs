using System.Text.Json;
using System.Text.Json.Serialization;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Persistence;

namespace MailRouter.Infrastructure.Application;

/// <summary>Wandelt Regeln zwischen Fachmodell und Datenbank (JSON-Spalte) um.</summary>
public static class RuleSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Inhalt einer Regel ohne Name, Reihenfolge und Aktiv-Schalter (die stehen in eigenen Spalten).</summary>
    private sealed class Definition
    {
        public ConditionMatchMode ConditionMatchMode { get; set; }

        public List<RuleCondition> Conditions { get; } = [];

        public List<string> Targets { get; } = [];

        public AiQuestion? AiQuestion { get; set; }

        public int MinConfidence { get; set; } = 80;

        public List<AnswerMapping> Mappings { get; } = [];
    }

    public static string ToJson(RoutingRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var definition = new Definition
        {
            ConditionMatchMode = rule.ConditionMatchMode,
            AiQuestion = rule.AiQuestion,
            MinConfidence = rule.MinConfidence,
        };
        definition.Conditions.AddRange(rule.Conditions);
        definition.Targets.AddRange(rule.Targets);
        definition.Mappings.AddRange(rule.Mappings);
        return JsonSerializer.Serialize(definition, Options);
    }

    public static RoutingRule ToRule(RuleEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var definition = JsonSerializer.Deserialize<Definition>(entity.DefinitionJson, Options) ?? new Definition();
        var rule = new RoutingRule
        {
            Id = entity.Id,
            Name = entity.Name,
            Order = entity.Order,
            Enabled = entity.Enabled,
            ConditionMatchMode = definition.ConditionMatchMode,
            AiQuestion = definition.AiQuestion,
            MinConfidence = definition.MinConfidence,
        };
        rule.Conditions.AddRange(definition.Conditions);
        rule.Targets.AddRange(definition.Targets);
        rule.Mappings.AddRange(definition.Mappings);
        return rule;
    }

    /// <summary>Tiefe Kopie, z. B. für den Editor.</summary>
    public static RoutingRule Clone(RoutingRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return ToRule(new RuleEntity
        {
            Id = rule.Id,
            Name = rule.Name,
            Order = rule.Order,
            Enabled = rule.Enabled,
            DefinitionJson = ToJson(rule),
        });
    }
}
