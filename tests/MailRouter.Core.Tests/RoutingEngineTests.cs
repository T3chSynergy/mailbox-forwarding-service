using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Core.Routing;

namespace MailRouter.Core.Tests;

public sealed class RoutingEngineTests
{
    private const string CatchAll = "posteingang-zentral@example.org";

    [Theory]
    [InlineData("Krause", "sachbearbeiter-k@example.org")]
    [InlineData("Albers", "sachbearbeiter-a-c@example.org")]
    [InlineData("Özdemir", "sachbearbeiter-o@example.org")]
    [InlineData("Schulz", "sachbearbeiter-sch@example.org")]
    [InlineData("Sommer", "sachbearbeiter-s@example.org")]
    public async Task AiRule_RoutesByInitialLetterOfApplicant(string surname, string expectedTarget)
    {
        var engine = new RoutingEngine(new FakeAi(surname));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.RuleMatched, decision.Outcome);
        Assert.Equal([expectedTarget], decision.Targets);
        Assert.Equal(surname, decision.AiAnswer);
        Assert.Equal("Anträge nach Buchstabe", decision.RuleName);
    }

    [Fact]
    public async Task AiRule_UnknownAnswer_FallsThroughToCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi(null));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal([CatchAll], decision.Targets);
        Assert.Contains(decision.Trace, t => t.Contains("keine eindeutige Antwort", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AiRule_AnswerWithoutMapping_FallsThroughToCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi("Zimmermann"));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
    }

    [Fact]
    public async Task AiUnavailable_DefersInsteadOfCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi(throwUnavailable: true));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.Deferred, decision.Outcome);
        Assert.False(decision.ShouldRedirect);
    }

    [Fact]
    public async Task FirstMatchingRuleWins_AndAiIsNotAskedForLaterRules()
    {
        var ai = new FakeAi("Krause");
        var mailbox = MailboxWithLetterRule();
        var fixedRule = new RoutingRule { Id = 1, Name = "Rechnungen", Order = 0 };
        fixedRule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Rechnung" });
        fixedRule.Targets.Add("buchhaltung@example.org");
        mailbox.Rules.Add(fixedRule);

        var decision = await new RoutingEngine(ai).DecideAsync(
            mailbox, Mail(subject: "Ihre Rechnung 4711"), TestContext.Current.CancellationToken);

        Assert.Equal("Rechnungen", decision.RuleName);
        Assert.Equal(["buchhaltung@example.org"], decision.Targets);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task DisabledRulesAreIgnored()
    {
        var mailbox = MailboxWithLetterRule();
        mailbox.Rules[0].Enabled = false;

        var decision = await new RoutingEngine(new FakeAi("Krause")).DecideAsync(mailbox, Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
    }

    [Fact]
    public async Task PrefilterNotMet_SkipsAiQuestion()
    {
        var ai = new FakeAi("Krause");
        var mailbox = MailboxWithLetterRule();
        mailbox.Rules[0].Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Antrag" });

        var decision = await new RoutingEngine(ai).DecideAsync(mailbox, Mail(subject: "Newsletter"), TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task AutoReply_GoesToCatchAllWithoutAi()
    {
        var ai = new FakeAi("Krause");
        var mail = Mail(headers: new() { ["Auto-Submitted"] = "auto-replied" });

        var decision = await new RoutingEngine(ai).DecideAsync(MailboxWithLetterRule(), mail, TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task TooManyHops_IsTreatedAsLoop()
    {
        var mail = Mail(headers: new() { [LoopGuard.HopHeader] = LoopGuard.MaxHops.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        var decision = await new RoutingEngine(new FakeAi("Krause")).DecideAsync(MailboxWithLetterRule(), mail, TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.LoopDetected, decision.Outcome);
        Assert.False(decision.ShouldRedirect);
    }

    private static SourceMailbox MailboxWithLetterRule()
    {
        var mailbox = new SourceMailbox { Name = "Anträge", Address = "antraege@example.org", CatchAllAddress = CatchAll };
        var rule = new RoutingRule
        {
            Id = 2,
            Name = "Anträge nach Buchstabe",
            Order = 10,
            AiQuestion = new AiQuestion { Prompt = "Wie lautet der Nachname der antragstellenden Person?" },
        };
        rule.Mappings.Add(Map(AnswerMatchKind.LetterRange, "A-C", "sachbearbeiter-a-c@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.StartsWith, "K", "sachbearbeiter-k@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.LetterRange, "O", "sachbearbeiter-o@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.StartsWith, "Sch", "sachbearbeiter-sch@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.StartsWith, "S", "sachbearbeiter-s@example.org"));
        mailbox.Rules.Add(rule);
        return mailbox;
    }

    private static AnswerMapping Map(AnswerMatchKind kind, string value, string target)
    {
        var mapping = new AnswerMapping { MatchKind = kind, Value = value };
        mapping.Targets.Add(target);
        return mapping;
    }

    private static IncomingMail Mail(string subject = "Antrag auf Förderung", Dictionary<string, string>? headers = null) => new()
    {
        MessageId = "<1@example.org>",
        From = "buerger@example.com",
        Subject = subject,
        BodyText = "Sehr geehrte Damen und Herren, ...",
        Headers = headers ?? [],
    };

    private sealed class FakeAi(string? answer = null, bool throwUnavailable = false) : IAiAnswerProvider
    {
        public int Calls { get; private set; }

        public Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken)
        {
            Calls++;
            if (throwUnavailable)
            {
                throw new AiUnavailableException("Testausfall");
            }

            return Task.FromResult(answer is null ? AiAnswer.Unknown() : new AiAnswer(answer));
        }
    }
}
