using MailRouter.Core.Model;
using MailRouter.Core.Routing;

namespace MailRouter.Core.Tests;

public sealed class RuleValidatorTests
{
    private static readonly SourceMailbox Mailbox = new()
    {
        Name = "Anträge",
        Address = "antraege@example.org",
        CatchAllAddress = "zentral@example.org",
    };

    private readonly RuleValidator _validator = new(["example.org"]);

    [Fact]
    public void ValidAiRule_HasNoErrors()
    {
        var rule = new RoutingRule { Name = "Buchstaben", AiQuestion = new AiQuestion { Prompt = "Nachname?" } };
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.LetterRange, Value = "A-C" };
        mapping.Targets.Add("sb-a-c@example.org");
        rule.Mappings.Add(mapping);

        Assert.Empty(_validator.Validate(rule, Mailbox));
    }

    [Fact]
    public void TargetOutsideAllowedDomains_IsRejected()
    {
        var rule = new RoutingRule { Name = "Extern" };
        rule.Targets.Add("jemand@extern.example.com");

        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("extern.example.com", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetIsSourceMailbox_IsRejected()
    {
        var rule = new RoutingRule { Name = "Schleife" };
        rule.Targets.Add("ANTRAEGE@example.org");

        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("Schleife", StringComparison.Ordinal));
    }

    [Fact]
    public void AiRule_WithoutMappings_AndInvalidRange_IsRejected()
    {
        var rule = new RoutingRule { Name = "KI", AiQuestion = new AiQuestion { Prompt = "Nachname?" } };
        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("Zuordnung", StringComparison.Ordinal));

        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.LetterRange, Value = "1-3" };
        mapping.Targets.Add("sb@example.org");
        rule.Mappings.Add(mapping);
        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("Buchstabenbereich", StringComparison.Ordinal));
    }

    [Fact]
    public void ChoiceWithoutOptions_IsRejected()
    {
        var rule = new RoutingRule
        {
            Name = "Kategorie",
            AiQuestion = new AiQuestion { Prompt = "Art des Anliegens?", AnswerType = AiAnswerType.Choice },
        };
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.Equals, Value = "Antrag" };
        mapping.Targets.Add("sb@example.org");
        rule.Mappings.Add(mapping);

        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("Antwortmöglichkeiten", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidRegex_IsRejected()
    {
        var rule = new RoutingRule { Name = "Regex" };
        rule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Operator = ConditionOperator.Regex, Value = "([" });
        rule.Targets.Add("sb@example.org");

        Assert.Contains(_validator.Validate(rule, Mailbox), e => e.Contains("regulärer Ausdruck", StringComparison.Ordinal));
    }
}
