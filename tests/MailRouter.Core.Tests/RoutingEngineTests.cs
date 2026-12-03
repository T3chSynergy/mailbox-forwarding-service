using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Core.Routing;

namespace MailRouter.Core.Tests;

public sealed class RoutingEngineTests
{
    private const string CatchAll = "posteingang-zentral@example.org";

    [Theory]
    [InlineData("K", "sachbearbeiter-k@example.org")]
    [InlineData("A", "sachbearbeiter-a-c@example.org")]
    [InlineData("C", "sachbearbeiter-a-c@example.org")]
    [InlineData("O", "sachbearbeiter-o@example.org")]
    public async Task AiRule_RoutesByInitialLetterOfApplicant(string letter, string expectedTarget)
    {
        var engine = new RoutingEngine(new FakeAi(letter, confidence: 95));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.RuleMatched, decision.Outcome);
        Assert.Equal([expectedTarget], decision.Targets);
        Assert.Equal(letter, decision.AiAnswer);
        Assert.Equal(95, decision.AiConfidence);
        Assert.Equal("Anträge nach Buchstabe", decision.RuleName);
    }

    [Theory]
    [InlineData(79, RoutingOutcome.CatchAll)]
    [InlineData(80, RoutingOutcome.RuleMatched)]
    public async Task AiRule_ConfidenceBelowMinimum_FallsThroughToCatchAll(int confidence, RoutingOutcome expected)
    {
        var engine = new RoutingEngine(new FakeAi("K", confidence));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, decision.Outcome);
        if (expected == RoutingOutcome.CatchAll)
        {
            Assert.Contains(decision.Trace, t => t.Contains("Konfidenz 79 unter Mindestwert 80", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task YesNoFlag_RoutesOnlyOnYesWithEnoughConfidence()
    {
        var mailbox = new SourceMailbox { Name = "Post", Address = "post@example.org", CatchAllAddress = CatchAll };
        var rule = new RoutingRule
        {
            Name = "Rechnungen",
            MinConfidence = 90,
            AiQuestion = new AiQuestion { Prompt = "Enthält die Mail eine Rechnung?", AnswerType = AiAnswerType.YesNo },
        };
        rule.Mappings.Add(Map(AnswerMatchKind.Equals, "Ja", "buchhaltung@example.org"));
        mailbox.Rules.Add(rule);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(["buchhaltung@example.org"], (await new RoutingEngine(new FakeAi("Ja", 92)).DecideAsync(mailbox, Mail(), cancellationToken: ct)).Targets);
        Assert.Equal([CatchAll], (await new RoutingEngine(new FakeAi("Nein", 99)).DecideAsync(mailbox, Mail(), cancellationToken: ct)).Targets);
        Assert.Equal([CatchAll], (await new RoutingEngine(new FakeAi("Ja", 60)).DecideAsync(mailbox, Mail(), cancellationToken: ct)).Targets);
    }

    [Fact]
    public async Task AiSwitchedOffGlobally_AllMailsGoToCatchAllWithoutAi()
    {
        var ai = new FakeAi("K");

        var decision = await new RoutingEngine(ai).DecideAsync(
            MailboxWithLetterRule(), Mail(), aiEnabled: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal(0, ai.Calls);
        Assert.Contains(decision.Trace, t => t.Contains("KI ist ausgeschaltet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RuleBaseDisabled_AllMailsGoToCatchAll()
    {
        var ai = new FakeAi("K");
        var mailbox = MailboxWithLetterRule();
        mailbox.RulesEnabled = false;
        var fixedRule = new RoutingRule { Name = "Rechnungen", Order = 0 };
        fixedRule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Rechnung" });
        fixedRule.Targets.Add("buchhaltung@example.org");
        mailbox.Rules.Add(fixedRule);

        var decision = await new RoutingEngine(ai).DecideAsync(mailbox, Mail(subject: "Rechnung 1"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal([CatchAll], decision.Targets);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task AiSwitchedOffForMailbox_RulesWithoutAiStillApply()
    {
        var ai = new FakeAi("K");
        var mailbox = MailboxWithLetterRule();
        mailbox.AiEnabled = false;
        var fixedRule = new RoutingRule { Name = "Rechnungen", Order = 20 };
        fixedRule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Rechnung" });
        fixedRule.Targets.Add("buchhaltung@example.org");
        mailbox.Rules.Add(fixedRule);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal([CatchAll], (await new RoutingEngine(ai).DecideAsync(mailbox, Mail(), cancellationToken: ct)).Targets);
        Assert.Equal(["buchhaltung@example.org"], (await new RoutingEngine(ai).DecideAsync(mailbox, Mail(subject: "Rechnung 1"), cancellationToken: ct)).Targets);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task AiRule_UnknownAnswer_FallsThroughToCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi(null));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal([CatchAll], decision.Targets);
        Assert.Contains(decision.Trace, t => t.Contains("keine gültige Antwort", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AiRule_AnswerWithoutMapping_FallsThroughToCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi("Z"));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
    }

    [Fact]
    public async Task AiUnavailable_DefersInsteadOfCatchAll()
    {
        var engine = new RoutingEngine(new FakeAi(throwUnavailable: true));

        var decision = await engine.DecideAsync(MailboxWithLetterRule(), Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.Deferred, decision.Outcome);
        Assert.False(decision.ShouldRedirect);
    }

    [Fact]
    public async Task FirstMatchingRuleWins_AndAiIsNotAskedForLaterRules()
    {
        var ai = new FakeAi("K");
        var mailbox = MailboxWithLetterRule();
        var fixedRule = new RoutingRule { Id = 1, Name = "Rechnungen", Order = 0 };
        fixedRule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Rechnung" });
        fixedRule.Targets.Add("buchhaltung@example.org");
        mailbox.Rules.Add(fixedRule);

        var decision = await new RoutingEngine(ai).DecideAsync(
            mailbox, Mail(subject: "Ihre Rechnung 4711"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("Rechnungen", decision.RuleName);
        Assert.Equal(["buchhaltung@example.org"], decision.Targets);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task DisabledRulesAreIgnored()
    {
        var mailbox = MailboxWithLetterRule();
        mailbox.Rules[0].Enabled = false;

        var decision = await new RoutingEngine(new FakeAi("K")).DecideAsync(mailbox, Mail(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
    }

    [Fact]
    public async Task PrefilterNotMet_SkipsAiQuestion()
    {
        var ai = new FakeAi("K");
        var mailbox = MailboxWithLetterRule();
        mailbox.Rules[0].Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Value = "Antrag" });

        var decision = await new RoutingEngine(ai).DecideAsync(mailbox, Mail(subject: "Newsletter"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task AutoReply_GoesToCatchAllWithoutAi()
    {
        var ai = new FakeAi("K");
        var mail = Mail(headers: new() { ["Auto-Submitted"] = "auto-replied" });

        var decision = await new RoutingEngine(ai).DecideAsync(MailboxWithLetterRule(), mail, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
        Assert.Equal(0, ai.Calls);
    }

    [Fact]
    public async Task TooManyHops_IsTreatedAsLoop()
    {
        var mail = Mail(headers: new() { [LoopGuard.HopHeader] = LoopGuard.MaxHops.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        var decision = await new RoutingEngine(new FakeAi("K")).DecideAsync(MailboxWithLetterRule(), mail, cancellationToken: TestContext.Current.CancellationToken);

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
            AiQuestion = new AiQuestion { Prompt = "Mit welchem Buchstaben beginnt der Nachname der antragstellenden Person?" },
        };
        rule.Mappings.Add(Map(AnswerMatchKind.LetterRange, "A-C", "sachbearbeiter-a-c@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.Equals, "K", "sachbearbeiter-k@example.org"));
        rule.Mappings.Add(Map(AnswerMatchKind.LetterRange, "O", "sachbearbeiter-o@example.org"));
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

    private sealed class FakeAi(string? answer = null, int confidence = 90, bool throwUnavailable = false) : IAiAnswerProvider
    {
        public int Calls { get; private set; }

        public Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken)
        {
            Calls++;
            if (throwUnavailable)
            {
                throw new AiUnavailableException("Testausfall");
            }

            return Task.FromResult(answer is null ? AiAnswer.Unknown() : new AiAnswer(answer, confidence));
        }
    }
}
