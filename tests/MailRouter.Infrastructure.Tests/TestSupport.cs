using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace MailRouter.Infrastructure.Tests;

/// <summary>SQLite im Arbeitsspeicher, mit den echten Migrationen.</summary>
internal sealed class InMemoryDb : IDbContextFactory<MailRouterDbContext>, IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<MailRouterDbContext> _options;

    public InMemoryDb()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<MailRouterDbContext>().UseSqlite(_connection).Options;
        using var db = CreateDbContext();
        db.Database.Migrate();
    }

    public MailRouterDbContext CreateDbContext() => new(_options);

    public void Dispose() => _connection.Dispose();
}

internal sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeAi(string? answer = "K", int confidence = 95) : IAiAnswerProvider
{
    public bool Unavailable { get; set; }

    public int Calls { get; private set; }

    public Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken)
    {
        Calls++;
        if (Unavailable)
        {
            throw new AiUnavailableException("Testausfall");
        }

        return Task.FromResult(answer is null ? AiAnswer.Unknown() : new AiAnswer(answer, confidence));
    }
}

/// <summary>Postfach im Arbeitsspeicher.</summary>
internal sealed class FakeMailSource : IMailSourceFactory, IMailSourceSession
{
    private uint _nextUid = 1;

    public List<FetchedMessage> Inbox { get; } = [];

    public List<uint> Deleted { get; } = [];

    /// <summary>Simulationsordner (Unterordner mit „/“ verbunden) und die dorthin verschobenen Mails.</summary>
    public Dictionary<string, List<FetchedMessage>> Simulation { get; } = [];

    public bool FailDelete { get; set; }

    public bool FailMove { get; set; }

    public FetchedMessage Add(MimeMessage message)
    {
        var fetched = new FetchedMessage(_nextUid++, message);
        Inbox.Add(fetched);
        return fetched;
    }

    public Task<IMailSourceSession> OpenAsync(MailboxSettings mailbox, CancellationToken cancellationToken) =>
        Task.FromResult<IMailSourceSession>(this);

    public Task<IReadOnlyList<FetchedMessage>> FetchAsync(int maxMessages, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FetchedMessage>>([.. Inbox.Take(maxMessages)]);

    public Task DeleteAsync(FetchedMessage message, CancellationToken cancellationToken)
    {
        if (FailDelete)
        {
            throw new IOException("Löschen fehlgeschlagen");
        }

        Inbox.Remove(message);
        Deleted.Add(message.Uid);
        return Task.CompletedTask;
    }

    public Task MoveToSimulationAsync(FetchedMessage message, IReadOnlyList<string> subfolders, CancellationToken cancellationToken)
    {
        if (FailMove)
        {
            throw new IOException("Ordner nicht erreichbar");
        }

        Inbox.Remove(message);
        var path = string.Join("/", subfolders);
        if (!Simulation.TryGetValue(path, out var list))
        {
            Simulation[path] = list = [];
        }

        list.Add(message);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeRedirector : IMailRedirector
{
    public List<(string MessageId, string Source, IReadOnlyList<string> Targets)> Sent { get; } = [];

    public int FailuresRemaining { get; set; }

    public Task RedirectAsync(MimeMessage message, string sourceAddress, IReadOnlyList<string> targets, CancellationToken cancellationToken)
    {
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw new IOException("SMTP nicht erreichbar");
        }

        Sent.Add((message.MessageId ?? string.Empty, sourceAddress, targets));
        return Task.CompletedTask;
    }
}

internal static class TestMails
{
    public static MimeMessage Create(string messageId, string body = "Antrag von Karl Krause", string subject = "Antrag")
    {
        var message = new MimeMessage { MessageId = messageId, Subject = subject, Body = new TextPart("plain") { Text = body } };
        message.From.Add(MailboxAddress.Parse("buerger@example.com"));
        message.To.Add(MailboxAddress.Parse("antraege@example.org"));
        return message;
    }

    public static MailboxSettings Mailbox(bool dryRun = false, bool simulation = false)
    {
        var settings = new MailboxSettings
        {
            Name = "Anträge",
            Address = "antraege@example.org",
            CatchAllAddress = "zentral@example.org",
            DryRun = dryRun,
            Simulation = simulation,
            Imap = new ImapSettings { Host = "imap.example.org", Username = "svc" },
        };
        var rule = new RoutingRule
        {
            Name = "Buchstabe",
            AiQuestion = new AiQuestion { Prompt = "Anfangsbuchstabe des Nachnamens?" },
        };
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.Equals, Value = "K" };
        mapping.Targets.Add("sb-k@example.org");
        rule.Mappings.Add(mapping);
        settings.Rules.Add(rule);
        return settings;
    }
}
