using MailRouter.Core.Model;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;

namespace MailRouter.Infrastructure.Tests;

public sealed class ConfigurationTests
{
    /// <summary>Die Beispielkonfiguration des Dienstes muss sich vollständig einlesen lassen und gültig sein.</summary>
    [Fact]
    public void ServiceAppSettings_BindAndValidate()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.service.json"))
            .Build();

        var options = configuration.GetSection(MailRouterOptions.SectionName).Get<MailRouterOptions>()!;

        Assert.Equal(TimeSpan.FromMinutes(5), options.PollInterval);
        Assert.Equal(7, options.LogRetentionDays);
        Assert.Equal(["example.org"], options.AllowedTargetDomains);
        Assert.True(options.Ai.Enabled);
        Assert.Equal(new Uri("https://openwebui.example.org/api/chat/completions"), options.Ai.Endpoint);

        var mailbox = Assert.Single(options.Mailboxes);
        Assert.Equal(DeleteMode.MoveToDeletedItems, mailbox.Imap.DeleteMode);
        Assert.Equal("Gelöschte Elemente", mailbox.Imap.DeletedItemsFolder);
        Assert.True(mailbox.DryRun);

        var rule = Assert.Single(mailbox.Rules);
        Assert.Equal(80, rule.MinConfidence);
        Assert.Equal(AiAnswerType.Letter, rule.AiQuestion!.AnswerType);
        Assert.Equal(2, rule.Mappings.Count);
        Assert.Equal(AnswerMatchKind.LetterRange, rule.Mappings[0].MatchKind);
        Assert.Equal(["sachbearbeiter-k@example.org"], rule.Mappings[1].Targets);

        Assert.Empty(MailboxValidation.Validate(mailbox, new RuleValidator(options.AllowedTargetDomains)));
    }

    [Fact]
    public void Validation_FindsMailboxAndRuleErrors()
    {
        var mailbox = TestMails.Mailbox();
        mailbox.CatchAllAddress = mailbox.Address;
        mailbox.Rules[0].Mappings[0].Targets[0] = "extern@other.example";

        var errors = MailboxValidation.Validate(mailbox, new RuleValidator(["example.org"]));

        Assert.Contains(errors, e => e.Contains("Auffangadresse", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Regel 'Buchstabe'", StringComparison.Ordinal) && e.Contains("other.example", StringComparison.Ordinal));
    }
}
