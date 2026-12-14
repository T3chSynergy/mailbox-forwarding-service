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
        Assert.True(options.Ai.UseProxy);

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

        Assert.Empty(MailboxValidation.Validate(mailbox, new RuleValidator(options.AllowedTargetDomains), options.Smtp.IsConfigured));
    }

    [Fact]
    public async Task AiOptions_UnreadableKey_DoesNotThrow_ButEveryRequestReportsIt()
    {
        var settings = new AiSettings
        {
            Endpoint = new Uri("https://openwebui.example.org/api/chat/completions"),
            Model = "m",
            ApiKeyProtected = "sk-klartext-statt-verschluesselt",
        };

        var options = settings.ToOptions(new FailingProtector());

        Assert.Null(options.ApiKey);
        Assert.Contains("ApiKeyProtected", options.ConfigurationError, StringComparison.Ordinal);
        var provider = new MailRouter.Infrastructure.Ai.OpenAiCompatibleAnswerProvider(new HttpClient(), options);
        var mail = new IncomingMail { MessageId = "1", From = "a@example.org" };
        var ex = await Assert.ThrowsAsync<MailRouter.Core.Ai.AiUnavailableException>(
            () => provider.AskAsync(mail, new AiQuestion { Prompt = "?" }, TestContext.Current.CancellationToken));
        Assert.Contains("protect", ex.Message, StringComparison.Ordinal);

        Assert.Contains("Ai:Endpoint", new AiSettings { Model = "m" }.ToOptions(new FailingProtector()).ConfigurationError, StringComparison.Ordinal);
        Assert.Null(new AiSettings { Endpoint = settings.Endpoint, Model = "m", ApiKey = "k" }.ToOptions(new FailingProtector()).ConfigurationError);
    }

    private sealed class FailingProtector : ISecretProtector
    {
        public string Protect(string plainText) => plainText;

        public string Unprotect(string protectedText) => throw new FormatException("kein Base64");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AiHandler_UsesProxyOnlyWhenConfigured(bool useProxy)
    {
        using var handler = new AiSettings { UseProxy = useProxy }.CreateHttpHandler();

        Assert.Equal(useProxy, Assert.IsType<HttpClientHandler>(handler).UseProxy);
    }

    [Fact]
    public void Validation_FindsMailboxAndRuleErrors()
    {
        var mailbox = TestMails.Mailbox();
        mailbox.CatchAllAddress = mailbox.Address;
        mailbox.Rules[0].Mappings[0].Targets[0] = "extern@other.example";

        var errors = MailboxValidation.Validate(mailbox, new RuleValidator(["example.org"]), smtpConfigured: true);

        Assert.Contains(errors, e => e.Contains("Auffangadresse", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Regel 'Buchstabe'", StringComparison.Ordinal) && e.Contains("other.example", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Validation_WithoutSmtp_AllowsOnlyDryRunAndSimulation(bool dryRun, bool simulation, bool valid)
    {
        var mailbox = TestMails.Mailbox(dryRun, simulation);
        var validator = new RuleValidator(["example.org"]);

        var errors = MailboxValidation.Validate(mailbox, validator, smtpConfigured: false);

        Assert.Equal(valid, errors.Count == 0);
        if (!valid)
        {
            Assert.Equal(MailboxValidation.SmtpMissingMessage, Assert.Single(errors));
        }

        Assert.Empty(MailboxValidation.Validate(mailbox, validator, smtpConfigured: true));
    }

    [Fact]
    public void Mode_DryRunWinsOverSimulation()
    {
        Assert.Equal(MailboxMode.DryRun, TestMails.Mailbox(dryRun: true, simulation: true).ToSourceMailbox().Mode);
        Assert.Equal(MailboxMode.Simulation, TestMails.Mailbox(simulation: true).ToSourceMailbox().Mode);
        Assert.Equal(MailboxMode.Live, TestMails.Mailbox().ToSourceMailbox().Mode);
    }

    [Fact]
    public void DataDirectory_IsConfiguredOrContentRootOutsideWindowsService()
    {
        var root = Path.Combine(Path.GetTempPath(), "mailrouter-root");

        Assert.Equal(Path.Combine(root, "daten"), DataPaths.ResolveDataDirectory(" daten ", root, isDevelopment: false));
        Assert.Equal(root, DataPaths.ResolveDataDirectory(null, root, isDevelopment: true));
        var standard = DataPaths.ResolveDataDirectory(null, root, isDevelopment: false);
        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith(Path.Combine("ProgramData", "MailRouter"), standard, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal(root, standard);
        }
    }

    /// <summary>Ein Windows-Dienst hat System32 als Arbeitsordner; die Datenbank muss trotzdem im Datenordner landen.</summary>
    [Fact]
    public void ConnectionString_RelativeFileGoesToDataDirectory()
    {
        var data = Path.Combine(Path.GetTempPath(), "mailrouter-data");
        var absolute = Path.Combine(Path.GetTempPath(), "woanders", "x.db");

        Assert.Equal($"Data Source={Path.Combine(data, "mailrouter.db")}", DataPaths.ResolveConnectionString("Data Source=mailrouter.db", data));
        Assert.Equal($"Data Source={Path.Combine(data, "mailrouter.db")}", DataPaths.ResolveConnectionString(null, data));
        Assert.Equal($"Data Source={absolute}", DataPaths.ResolveConnectionString($"Data Source={absolute}", data));
        Assert.Equal("Data Source=:memory:", DataPaths.ResolveConnectionString("Data Source=:memory:", data));
        Assert.Contains("Pooling=False", DataPaths.ResolveConnectionString("Data Source=a.db;Pooling=false", data), StringComparison.Ordinal);
    }
}
