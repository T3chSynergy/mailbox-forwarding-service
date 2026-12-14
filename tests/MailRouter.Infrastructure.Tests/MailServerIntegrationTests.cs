using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Application;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using MailRouter.Infrastructure.Processing;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailRouter.Infrastructure.Tests;

/// <summary>
/// Ende-zu-Ende gegen einen echten Test-Mailserver (GreenMail): zustellen, per IMAP abholen, per SMTP umleiten,
/// Original löschen. Läuft in der CI immer; lokal nur, wenn <c>MAILROUTER_TEST_MAILSERVER</c> gesetzt ist, z. B.:
/// <code>
/// docker run -d -p 3025:3025 -p 3143:3143 -e GREENMAIL_OPTS="-Dgreenmail.setup.test.smtp -Dgreenmail.setup.test.imap
///   -Dgreenmail.hostname=0.0.0.0 -Dgreenmail.auth.disabled" greenmail/standalone:2.1.5
/// MAILROUTER_TEST_MAILSERVER=localhost dotnet test --solution MailRouter.slnx
/// </code>
/// </summary>
public sealed class MailServerIntegrationTests : IDisposable
{
    private const int SmtpPort = 3025;
    private const int ImapPort = 3143;

    private readonly string _host;
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];
    private readonly InMemoryDb _db = new();

    public MailServerIntegrationTests()
    {
        var host = Environment.GetEnvironmentVariable("MAILROUTER_TEST_MAILSERVER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(host), "MAILROUTER_TEST_MAILSERVER nicht gesetzt (Test-Mailserver nicht verfügbar).");
        _host = host!;
    }

    public void Dispose() => _db.Dispose();

    private string Address(string local) => $"{local}-{_run}@example.org";

    [Theory]
    [InlineData(DeleteMode.Permanent)]
    [InlineData(DeleteMode.MoveToDeletedItems)]
    public async Task DeliversFetchesRedirectsAndDeletes(DeleteMode deleteMode)
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Address("antraege");
        var target = Address("sb-k");
        var mailbox = TestMails.Mailbox();
        mailbox.Address = source;
        mailbox.CatchAllAddress = Address("zentral");
        mailbox.Rules[0].Mappings[0].Targets[0] = target;
        mailbox.Imap = new ImapSettings
        {
            Host = _host,
            Port = ImapPort,
            Security = SecureSocketOptions.None,
            Username = source,
            Password = "egal",
            DeleteMode = deleteMode,
            DeletedItemsFolder = "Deleted Items",
        };

        if (deleteMode == DeleteMode.MoveToDeletedItems)
        {
            await WithImapAsync(source, async client =>
                await client.GetFolder(client.PersonalNamespaces[0]).CreateAsync("Deleted Items", true, ct), ct);
        }

        var original = TestMails.Create($"{_run}@example.com", "Sehr geehrte Damen und Herren, anbei mein Antrag. Karl Krause");
        original.To.Clear();
        original.To.Add(MailboxAddress.Parse(source));
        await SendAsync(original, ct);

        var smtp = new SmtpSettings { Host = _host, Port = SmtpPort, Security = SecureSocketOptions.None };
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var processor = new MailboxProcessor(
            new ImapMailSourceFactory(new PlainProtector()),
            new SmtpRedirector(smtp, new PlainProtector(), time),
            new RoutingEngine(new FakeAi("K", 97)),
            _db,
            time,
            NullLogger<MailboxProcessor>.Instance);

        var result = await processor.ProcessAsync(mailbox, new MailRouterOptions(), true, ct);

        Assert.Equal(1, result.Fetched);
        Assert.Equal(1, result.Redirected);

        // Original ist aus dem Posteingang verschwunden …
        Assert.Equal(0, await CountAsync(source, "INBOX", ct));
        if (deleteMode == DeleteMode.MoveToDeletedItems)
        {
            Assert.Equal(1, await CountAsync(source, "Deleted Items", ct));
        }

        // … und beim Ziel unverändert angekommen, mit Resent-Kopfzeilen und Hop-Zähler.
        var redirected = await WaitForSingleMessageAsync(target, ct);
        Assert.Equal("buerger@example.com", redirected.From.Mailboxes.Single().Address);
        Assert.Equal(source, redirected.To.Mailboxes.Single().Address);
        Assert.Equal(original.Subject, redirected.Subject);
        Assert.Equal($"{_run}@example.com", redirected.MessageId);
        Assert.Equal(source, redirected.ResentFrom.Mailboxes.Single().Address);
        Assert.Equal(target, redirected.ResentTo.Mailboxes.Single().Address);
        Assert.Equal("1", redirected.Headers[LoopGuard.HopHeader]);
        Assert.Contains("Karl Krause", redirected.TextBody, StringComparison.Ordinal);

        using var db = _db.CreateDbContext();
        Assert.Equal(RoutingStatus.Redirected, Assert.Single(db.RoutingLog).Status);

        // Zweiter Durchlauf: nichts mehr zu tun.
        var second = await processor.ProcessAsync(mailbox, new MailRouterOptions(), true, ct);
        Assert.Equal(0, second.Fetched);
    }

    [Fact]
    public async Task Simulation_MovesIntoFoldersPerRule_AndSendsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = Address("simulation");
        var target = Address("sim-sb-k");
        var mailbox = TestMails.Mailbox(simulation: true);
        mailbox.Address = source;
        mailbox.CatchAllAddress = Address("sim-zentral");
        mailbox.Rules[0].Mappings[0].Targets[0] = target;
        mailbox.Imap = new ImapSettings { Host = _host, Port = ImapPort, Security = SecureSocketOptions.None, Username = source, Password = "egal" };

        var matching = TestMails.Create($"sim1-{_run}@example.com");
        var other = TestMails.Create($"sim2-{_run}@example.com", "Anfrage ohne Namen", "Anfrage");
        foreach (var message in new[] { matching, other })
        {
            message.To.Clear();
            message.To.Add(MailboxAddress.Parse(source));
            await SendAsync(message, ct);
        }

        // Kein SMTP-Server eingestellt: Die Simulation darf ihn nicht brauchen.
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var processor = new MailboxProcessor(
            new ImapMailSourceFactory(new PlainProtector()),
            new SmtpRedirector(new SmtpSettings(), new PlainProtector(), time),
            new RoutingEngine(new SubjectAi()),
            _db,
            time,
            NullLogger<MailboxProcessor>.Instance);

        await WaitForCountAsync(source, 2, ct);
        var result = await processor.ProcessAsync(mailbox, new MailRouterOptions(), true, ct);

        Assert.Equal(2, result.Fetched);
        Assert.Equal(2, result.Simulated);
        Assert.Equal(0, result.Errors);
        Assert.Equal(0, await CountAsync(source, "INBOX", ct));

        // Ordner je Regel und Ziel; das Trennzeichen des Servers wird im Namen ersetzt.
        var folders = new Dictionary<string, string>();
        await WithImapAsync(source, async client =>
        {
            var root = await client.GetFolder(client.PersonalNamespaces[0]).GetSubfolderAsync("Simulation", ct);
            foreach (var rule in await root.GetSubfoldersAsync(false, ct))
            {
                foreach (var leaf in await rule.GetSubfoldersAsync(false, ct))
                {
                    await leaf.OpenAsync(FolderAccess.ReadOnly, ct);
                    folders[$"{rule.Name}/{leaf.Name}"] = (await leaf.GetMessageAsync(0, ct)).MessageId ?? string.Empty;
                    Assert.Equal(1, leaf.Count);
                    await leaf.CloseAsync(false, ct);
                }
            }
        }, ct);
        var separator = await SeparatorAsync(source, ct);
        Assert.Equal(2, folders.Count);
        Assert.Equal(matching.MessageId, folders[$"Buchstabe/{SimulationFolders.Sanitize(target, separator)}"]);
        Assert.Equal(other.MessageId, folders[$"Auffangregel/{SimulationFolders.Sanitize(mailbox.CatchAllAddress, separator)}"]);

        // Beim Ziel ist nichts angekommen.
        Assert.Equal(0, await CountAsync(target, "INBOX", ct));

        using var db = _db.CreateDbContext();
        Assert.Equal(
            [RoutingStatus.Simulated, RoutingStatus.SimulatedCatchAll],
            db.RoutingLog.Select(e => e.Status).AsEnumerable().Order().ToArray());

        // Zweiter Durchlauf mit einer weiteren Mail: vorhandene Ordner werden wiederverwendet.
        var third = TestMails.Create($"sim3-{_run}@example.com");
        third.To.Clear();
        third.To.Add(MailboxAddress.Parse(source));
        await SendAsync(third, ct);
        await WaitForCountAsync(source, 1, ct);
        var second = await processor.ProcessAsync(mailbox, new MailRouterOptions(), true, ct);
        Assert.Equal(1, second.Simulated);
        Assert.Equal(2, await CountAsync(source, $"Simulation{separator}Buchstabe{separator}{SimulationFolders.Sanitize(target, separator)}", ct));
    }

    [Fact]
    public async Task ImapConnectionTest_OpensFolder_AndReportsMissingFolder()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = Address("verbindung");
        var message = TestMails.Create($"conn-{_run}@example.com");
        message.To.Clear();
        message.To.Add(MailboxAddress.Parse(user));
        await SendAsync(message, ct);
        await WaitForCountAsync(user, 1, ct);
        var settings = new ImapSettings { Host = _host, Port = ImapPort, Security = SecureSocketOptions.None, Username = user, Password = "egal" };

        var ok = await ConnectionTestService.TestImapAsync(settings, MailboxMode.Simulation, ct);

        Assert.All(ok, c => Assert.True(c.Ok, c.Text));
        Assert.Contains(ok, c => c.Text.Contains("1 Mails", StringComparison.Ordinal));
        Assert.Contains(ok, c => c.Text.Contains("Simulationsordner", StringComparison.Ordinal));
        Assert.Equal(1, await CountAsync(user, "INBOX", ct));

        settings.Folder = "GibtEsNicht";
        var missing = await ConnectionTestService.TestImapAsync(settings, MailboxMode.DryRun, ct);
        Assert.False(missing[^1].Ok);
        Assert.Contains("GibtEsNicht", missing[^1].Text, StringComparison.Ordinal);
    }

    private async Task<char> SeparatorAsync(string user, CancellationToken ct)
    {
        var separator = '/';
        await WithImapAsync(user, client =>
        {
            separator = client.Inbox.DirectorySeparator;
            return Task.CompletedTask;
        }, ct);
        return separator;
    }

    private async Task WaitForCountAsync(string user, int expected, CancellationToken ct)
    {
        for (var i = 0; i < 50; i++)
        {
            if (await CountAsync(user, "INBOX", ct) == expected)
            {
                return;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException($"Erwartet {expected} Mails bei {user}.");
    }

    private async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        using var client = new SmtpClient();
        await client.ConnectAsync(_host, SmtpPort, SecureSocketOptions.None, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }

    private async Task WithImapAsync(string user, Func<ImapClient, Task> action, CancellationToken ct)
    {
        using var client = new ImapClient();
        await client.ConnectAsync(_host, ImapPort, SecureSocketOptions.None, ct);
        await client.AuthenticateAsync(user, "egal", ct);
        await action(client);
        await client.DisconnectAsync(true, ct);
    }

    private async Task<int> CountAsync(string user, string folderName, CancellationToken ct)
    {
        var count = 0;
        await WithImapAsync(user, async client =>
        {
            var folder = await client.GetFolderAsync(folderName, ct);
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);
            count = (await folder.SearchAsync(MailKit.Search.SearchQuery.NotDeleted, ct)).Count;
        }, ct);
        return count;
    }

    private async Task<MimeMessage> WaitForSingleMessageAsync(string user, CancellationToken ct)
    {
        for (var i = 0; i < 50; i++)
        {
            MimeMessage? message = null;
            await WithImapAsync(user, async client =>
            {
                await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
                if (client.Inbox.Count == 1)
                {
                    message = await client.Inbox.GetMessageAsync(0, ct);
                }
            }, ct);

            if (message is not null)
            {
                return message;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException($"Keine Mail bei {user} angekommen.");
    }

    /// <summary>Antwortet „K“ für Anträge, sonst nichts Passendes.</summary>
    private sealed class SubjectAi : IAiAnswerProvider
    {
        public Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken) =>
            Task.FromResult(new AiAnswer(mail.Subject == "Antrag" ? "K" : "Z", 95));
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plainText) => plainText;

        public string Unprotect(string protectedText) => protectedText;
    }
}
