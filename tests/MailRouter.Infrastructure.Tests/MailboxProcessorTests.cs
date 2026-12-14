using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using MailRouter.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailRouter.Infrastructure.Tests;

public sealed class MailboxProcessorTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeMailSource _source = new();
    private readonly FakeRedirector _redirector = new();
    private readonly FakeAi _ai = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly MailRouterOptions _options = new() { MaxAttempts = 3 };

    public void Dispose() => _db.Dispose();

    private MailboxProcessor Processor() =>
        new(_source, _redirector, new RoutingEngine(_ai), _db, _time, NullLogger<MailboxProcessor>.Instance);

    private Task<MailboxRunResult> RunAsync(MailboxSettings? mailbox = null) =>
        Processor().ProcessAsync(mailbox ?? TestMails.Mailbox(), _options, _options.Ai.Enabled, TestContext.Current.CancellationToken);

    [Fact]
    public async Task MatchingRule_RedirectsDeletesAndLogs()
    {
        _source.Add(TestMails.Create("1@example.com"));

        var result = await RunAsync();

        Assert.Equal(1, result.Redirected);
        var sent = Assert.Single(_redirector.Sent);
        Assert.Equal("antraege@example.org", sent.Source);
        Assert.Equal(["sb-k@example.org"], sent.Targets);
        Assert.Empty(_source.Inbox);

        using var db = _db.CreateDbContext();
        var entry = Assert.Single(db.RoutingLog);
        Assert.Equal(RoutingStatus.Redirected, entry.Status);
        Assert.Equal("Buchstabe", entry.RuleName);
        Assert.Equal("K", entry.AiAnswer);
        Assert.Equal(95, entry.AiConfidence);
        Assert.Equal("sb-k@example.org", entry.Targets);
        Assert.Equal("buerger@example.com", entry.From);
        Assert.Equal("Antrag", entry.Subject);
        Assert.Equal(ProcessingState.Redirected, Assert.Single(db.ProcessedMessages).Status);
    }

    [Fact]
    public async Task NoMatch_GoesToCatchAll_AndIsDeleted()
    {
        _source.Add(TestMails.Create("1@example.com"));
        var processor = new MailboxProcessor(_source, _redirector, new RoutingEngine(new FakeAi("Z")), _db, _time, NullLogger<MailboxProcessor>.Instance);

        await processor.ProcessAsync(TestMails.Mailbox(), _options, true, TestContext.Current.CancellationToken);

        Assert.Equal(["zentral@example.org"], Assert.Single(_redirector.Sent).Targets);
        Assert.Empty(_source.Inbox);
        using var db = _db.CreateDbContext();
        Assert.Equal(RoutingStatus.RedirectedCatchAll, Assert.Single(db.RoutingLog).Status);
    }

    [Fact]
    public async Task DryRun_LogsOnlyOnce_AndProcessesNormallyWhenSwitchedOff()
    {
        _source.Add(TestMails.Create("1@example.com"));

        await RunAsync(TestMails.Mailbox(dryRun: true));
        await RunAsync(TestMails.Mailbox(dryRun: true));

        Assert.Empty(_redirector.Sent);
        Assert.Single(_source.Inbox);
        using (var db = _db.CreateDbContext())
        {
            var entry = Assert.Single(db.RoutingLog);
            Assert.Equal(RoutingStatus.DryRun, entry.Status);
            Assert.True(entry.DryRun);
            Assert.Equal("sb-k@example.org", entry.Targets);
        }

        await RunAsync(TestMails.Mailbox(dryRun: false));

        Assert.Single(_redirector.Sent);
        Assert.Empty(_source.Inbox);
    }

    [Fact]
    public async Task DryRun_AfterResetOfState_EvaluatesMailAgain()
    {
        _source.Add(TestMails.Create("1@example.com"));
        await RunAsync(TestMails.Mailbox(dryRun: true));
        await using (var db = _db.CreateDbContext())
        {
            await db.ProcessedMessages.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        var again = await RunAsync(TestMails.Mailbox(dryRun: true));

        Assert.Equal(1, again.DryRun);
        using var check = _db.CreateDbContext();
        Assert.Equal(2, check.RoutingLog.Count());
    }

    [Fact]
    public async Task Simulation_MovesToFolderPerRuleAndTarget_WithoutSending()
    {
        _source.Add(TestMails.Create("1@example.com"));

        var result = await RunAsync(TestMails.Mailbox(simulation: true));

        Assert.Equal(1, result.Simulated);
        Assert.Equal(0, result.Redirected);
        Assert.Empty(_redirector.Sent);
        Assert.Empty(_source.Inbox);
        Assert.Empty(_source.Deleted);
        Assert.Single(_source.Simulation["Buchstabe/sb-k@example.org"]);

        using var db = _db.CreateDbContext();
        var entry = Assert.Single(db.RoutingLog);
        Assert.Equal(RoutingStatus.Simulated, entry.Status);
        Assert.Equal("Buchstabe", entry.RuleName);
        Assert.Equal("sb-k@example.org", entry.Targets);
        Assert.Equal(ProcessingState.Simulated, Assert.Single(db.ProcessedMessages).Status);
    }

    [Fact]
    public async Task Simulation_CatchAllGoesToItsOwnFolder()
    {
        _source.Add(TestMails.Create("1@example.com"));
        var processor = new MailboxProcessor(_source, _redirector, new RoutingEngine(new FakeAi("Z")), _db, _time, NullLogger<MailboxProcessor>.Instance);

        var result = await processor.ProcessAsync(TestMails.Mailbox(simulation: true), _options, true, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Simulated);
        Assert.Empty(_redirector.Sent);
        Assert.Single(_source.Simulation["Auffangregel/zentral@example.org"]);
        using var db = _db.CreateDbContext();
        Assert.Equal(RoutingStatus.SimulatedCatchAll, Assert.Single(db.RoutingLog).Status);
    }

    [Fact]
    public async Task Simulation_MoveFails_RetriesAndGivesUpLikeRedirect()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _source.FailMove = true;

        var first = await RunAsync(TestMails.Mailbox(simulation: true));
        await RunAsync(TestMails.Mailbox(simulation: true));
        await RunAsync(TestMails.Mailbox(simulation: true));
        _source.FailMove = false;
        var afterGivingUp = await RunAsync(TestMails.Mailbox(simulation: true));

        Assert.Equal(1, first.Errors);
        Assert.Equal(1, afterGivingUp.Skipped);
        Assert.Single(_source.Inbox);
        Assert.Empty(_source.Simulation);
        using var db = _db.CreateDbContext();
        Assert.Equal(
            [RoutingStatus.Error, RoutingStatus.Error, RoutingStatus.Failed],
            db.RoutingLog.OrderBy(e => e.Id).Select(e => e.Status).ToArray());
        Assert.Contains("Simulationsordner", db.RoutingLog.First().Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Simulation_MailMovedBackIsRedirectedOnceLive()
    {
        var mail = _source.Add(TestMails.Create("1@example.com"));
        await RunAsync(TestMails.Mailbox(simulation: true));

        // Jemand legt die Mail zurück in den Posteingang und schaltet auf Umleiten.
        _source.Inbox.Add(mail);
        var live = await RunAsync(TestMails.Mailbox());

        Assert.Equal(1, live.Redirected);
        Assert.Single(_redirector.Sent);
        Assert.Empty(_source.Inbox);
    }

    [Fact]
    public async Task DryRunWinsOverSimulation_NothingIsMoved()
    {
        _source.Add(TestMails.Create("1@example.com"));

        var result = await RunAsync(TestMails.Mailbox(dryRun: true, simulation: true));

        Assert.Equal(1, result.DryRun);
        Assert.Single(_source.Inbox);
        Assert.Empty(_source.Simulation);
    }

    [Theory]
    [InlineData("Anträge A–C", '/', "Anträge A–C")]
    [InlineData("Ein/Ausgang", '/', "Ein_Ausgang")]
    [InlineData("sb-k@example.org", '.', "sb-k@example_org")]
    [InlineData("  %*\"  ", '/', "___")]
    [InlineData("   ", '/', "Ohne Namen")]
    public void SimulationFolderNames_AreSafe(string name, char separator, string expected) =>
        Assert.Equal(expected, SimulationFolders.Sanitize(name, separator));

    [Fact]
    public void SimulationFolderNames_AreLimitedInLength() =>
        Assert.Equal(SimulationFolders.MaxNameLength, SimulationFolders.Sanitize(new string('x', 500), '/').Length);

    [Fact]
    public async Task AiUnavailable_LeavesMailAndLogsOnce_ThenRedirectsWhenBack()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _ai.Unavailable = true;

        var first = await RunAsync();
        await RunAsync();

        Assert.Equal(1, first.Deferred);
        Assert.Empty(_redirector.Sent);
        Assert.Single(_source.Inbox);
        using (var db = _db.CreateDbContext())
        {
            Assert.Equal(RoutingStatus.Deferred, Assert.Single(db.RoutingLog).Status);
        }

        _ai.Unavailable = false;
        await RunAsync();

        Assert.Equal(["sb-k@example.org"], Assert.Single(_redirector.Sent).Targets);
        Assert.Empty(_source.Inbox);
    }

    [Fact]
    public async Task AiSwitchedOffGlobally_GoesToCatchAllWithoutAskingAi()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _options.Ai.Enabled = false;

        await RunAsync();

        Assert.Equal(0, _ai.Calls);
        Assert.Equal(["zentral@example.org"], Assert.Single(_redirector.Sent).Targets);
    }

    [Fact]
    public async Task RedirectFailure_IsRetried_ThenMarkedFailed_AndLeftInMailbox()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _redirector.FailuresRemaining = 10;

        for (var i = 0; i < 5; i++)
        {
            await RunAsync();
        }

        Assert.Empty(_redirector.Sent);
        Assert.Single(_source.Inbox);
        using var db = _db.CreateDbContext();
        Assert.Equal(
            [RoutingStatus.Error, RoutingStatus.Error, RoutingStatus.Failed],
            db.RoutingLog.OrderBy(e => e.Id).Select(e => e.Status).ToList());
        var state = Assert.Single(db.ProcessedMessages);
        Assert.Equal(ProcessingState.Failed, state.Status);
        Assert.Equal(3, state.Attempts);
        Assert.Contains("Versuch 3/3", db.RoutingLog.OrderBy(e => e.Id).Last().Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedirectFailure_ThenSuccess_OnNextRun()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _redirector.FailuresRemaining = 1;

        await RunAsync();
        await RunAsync();

        Assert.Single(_redirector.Sent);
        Assert.Empty(_source.Inbox);
    }

    [Fact]
    public async Task DeleteFailure_DoesNotRedirectTwice()
    {
        _source.Add(TestMails.Create("1@example.com"));
        _source.FailDelete = true;

        await RunAsync();
        await RunAsync();
        Assert.Single(_redirector.Sent);
        Assert.Single(_source.Inbox);

        _source.FailDelete = false;
        await RunAsync();

        Assert.Single(_redirector.Sent);
        Assert.Empty(_source.Inbox);
        using var db = _db.CreateDbContext();
        Assert.Single(db.RoutingLog);
    }

    [Fact]
    public async Task Loop_IsLoggedAndLeftInMailbox()
    {
        var message = TestMails.Create("1@example.com");
        message.Headers[LoopGuard.HopHeader] = "3";
        _source.Add(message);

        await RunAsync();
        await RunAsync();

        Assert.Empty(_redirector.Sent);
        Assert.Single(_source.Inbox);
        using var db = _db.CreateDbContext();
        Assert.Equal(RoutingStatus.LoopDetected, Assert.Single(db.RoutingLog).Status);
    }

    [Fact]
    public async Task RetentionCleaner_DeletesOldEntries()
    {
        _source.Add(TestMails.Create("1@example.com"));
        await RunAsync();
        var cleaner = new RetentionCleaner(_db, _time);

        _time.Now = _time.Now.AddDays(6);
        Assert.Equal((0, 0), await cleaner.CleanAsync(_options, TestContext.Current.CancellationToken));

        _time.Now = _time.Now.AddDays(2);
        Assert.Equal((1, 0), await cleaner.CleanAsync(_options, TestContext.Current.CancellationToken));

        _time.Now = _time.Now.AddDays(30);
        Assert.Equal((0, 1), await cleaner.CleanAsync(_options, TestContext.Current.CancellationToken));
    }
}
