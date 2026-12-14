using System.Security.Claims;
using MailRouter.Core.Model;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Application;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailRouter.Infrastructure.Tests;

public sealed class ApplicationServiceTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeAi _ai = new("K", 92);
    private readonly MailRouterOptions _options = new();
    private readonly MailboxStore _store;
    private readonly MailboxService _mailboxes;
    private readonly AdminService _admin;
    private readonly ConnectionTestService _connections;
    private readonly UserAccess _adminAccess = new("DOM\\admin", true, new Dictionary<int, DepartmentRole>());

    public ApplicationServiceTests()
    {
        _options.AllowedTargetDomains.Add("example.org");
        var monitor = new StaticOptionsMonitor(_options);
        _store = new MailboxStore(_db, new PrefixProtector(), _time);
        _mailboxes = new MailboxService(_db, new RoutingEngine(_ai), _store, monitor, _time);
        _admin = new AdminService(_db, new PrefixProtector(), _store, monitor, _time);
        _connections = new ConnectionTestService(_db, new PrefixProtector(), _ai, monitor);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Fact]
    public void RuleSerializer_RoundTripsAiRule()
    {
        var rule = LetterRule("Anträge");
        rule.Conditions.Add(new RuleCondition { Field = ConditionField.Subject, Operator = ConditionOperator.Contains, Value = "Antrag" });
        var entity = new RuleEntity { Id = 7, Name = rule.Name, Order = 20, Enabled = false, DefinitionJson = RuleSerializer.ToJson(rule) };

        var copy = RuleSerializer.ToRule(entity);

        Assert.Equal(7, copy.Id);
        Assert.False(copy.Enabled);
        Assert.Equal(AiAnswerType.Letter, copy.AiQuestion!.AnswerType);
        Assert.Equal("Mit welchem Buchstaben beginnt der Nachname?", copy.AiQuestion.Prompt);
        Assert.Single(copy.Conditions);
        Assert.Equal("sachbearbeiter-k@example.org", Assert.Single(copy.Mappings).Targets.Single());
        Assert.DoesNotContain("AllowedAnswers", entity.DefinitionJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_TakesMailboxesOnce_AndProtectsPasswords()
    {
        var settings = new MailboxSettings { Name = "Anträge", Address = "antraege@example.org", DepartmentId = 3, CatchAllAddress = "zentral@example.org" };
        settings.Imap.Host = "imap.example.org";
        settings.Imap.Username = "svc";
        settings.Imap.Password = "geheim";
        settings.Rules.Add(LetterRule("Buchstaben"));
        _options.Mailboxes.Add(settings);
        _options.Mailboxes.Add(new MailboxSettings { Name = "Zweites", Address = "zwei@example.org", CatchAllAddress = "zentral@example.org" });
        _options.Mailboxes.Add(new MailboxSettings { Name = "Drittes", Address = "drei@example.org", CatchAllAddress = "zentral@example.org" });

        Assert.Equal(3, await _store.ImportFromConfigurationAsync(_options, Ct));
        Assert.Equal(0, await _store.ImportFromConfigurationAsync(_options, Ct));

        await using var db = _db.CreateDbContext();
        var mailbox = await db.Mailboxes.Include(m => m.Rules).Include(m => m.Department).SingleAsync(m => m.Name == "Anträge", Ct);
        Assert.Equal("enc:geheim", mailbox.ImapPasswordProtected);
        Assert.Equal("Bereich 3", mailbox.Department!.Name);
        Assert.Single(mailbox.Rules);
        Assert.Equal(1, await db.Departments.CountAsync(d => d.Name == "Standard", Ct));

        var active = await _store.LoadActiveAsync(Ct);
        Assert.Equal(3, active.Count);
        Assert.Equal("Buchstaben", active.Single(a => a.Settings.Name == "Anträge").Settings.Rules.Single().Name);
    }

    [Fact]
    public async Task Access_IsDerivedFromAdGroups()
    {
        var (deptA, _) = await SeedAsync();
        await _admin.AddGroupAsync(_adminAccess, deptA, "DOM\\Lesen", DepartmentRole.Reader, Ct);
        await _admin.AddGroupAsync(_adminAccess, deptA, "DOM\\Regeln", DepartmentRole.RuleManager, Ct);
        var service = new AccessService(_db);

        var reader = await service.GetAccessAsync(User("DOM\\Lesen"), ["DOM\\Admins"], Ct);
        var manager = await service.GetAccessAsync(User("DOM\\Lesen", "DOM\\Regeln"), ["DOM\\Admins"], Ct);
        var admin = await service.GetAccessAsync(User("DOM\\Admins"), ["DOM\\Admins"], Ct);
        var nobody = await service.GetAccessAsync(User("DOM\\Andere"), ["DOM\\Admins"], Ct);
        var anonymous = await service.GetAccessAsync(new ClaimsPrincipal(new ClaimsIdentity()), ["DOM\\Admins"], Ct);

        Assert.True(reader.CanRead(deptA));
        Assert.False(reader.CanManageRules(deptA));
        Assert.True(manager.CanManageRules(deptA));
        Assert.True(admin.IsAdmin);
        Assert.False(nobody.HasAnyAccess);
        Assert.False(anonymous.HasAnyAccess);
    }

    [Fact]
    public async Task Readers_SeeOnlyTheirDepartment_AndCannotChangeRules()
    {
        var (deptA, deptB) = await SeedAsync();
        var reader = new UserAccess("DOM\\leser", false, new Dictionary<int, DepartmentRole> { [deptA] = DepartmentRole.Reader });
        await using (var db = _db.CreateDbContext())
        {
            db.RoutingLog.Add(LogEntry("A-Postfach", "Mail A"));
            db.RoutingLog.Add(LogEntry("B-Postfach", "Mail B"));
            await db.SaveChangesAsync(Ct);
        }

        var overview = await _mailboxes.GetOverviewAsync(reader, Ct);
        var log = await _mailboxes.QueryLogAsync(reader, new LogFilter(), Ct);
        var mailboxB = await MailboxIdAsync("B-Postfach");
        var mailboxA = await MailboxIdAsync("A-Postfach");

        Assert.Equal("A-Postfach", Assert.Single(overview).Name);
        Assert.False(overview[0].CanManage);
        Assert.Equal("Mail A", Assert.Single(log).Subject);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _mailboxes.GetMailboxAsync(reader, mailboxB, Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _mailboxes.SaveRuleAsync(reader, mailboxA, LetterRule("X"), Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _mailboxes.SetSwitchesAsync(reader, mailboxA, MailboxMode.Simulation, true, true, Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _admin.GetDepartmentsAsync(reader, Ct));
        Assert.Equal(deptB, (await _admin.GetMailboxesAsync(_adminAccess, Ct)).Single(m => m.Name == "B-Postfach").DepartmentId);
    }

    [Fact]
    public async Task RuleManager_SavesMovesAndDeletesRules_WithAudit()
    {
        var (deptA, _) = await SeedAsync();
        var manager = new UserAccess("DOM\\regeln", false, new Dictionary<int, DepartmentRole> { [deptA] = DepartmentRole.RuleManager });
        var mailboxId = await MailboxIdAsync("A-Postfach");

        var invalid = LetterRule("Falsch");
        invalid.Mappings[0].Targets[0] = "jemand@fremd.example";
        Assert.NotEmpty(await _mailboxes.SaveRuleAsync(manager, mailboxId, invalid, Ct));

        var first = LetterRule("Erste");
        var second = new RoutingRule { Name = "Zweite" };
        second.Targets.Add("buchhaltung@example.org");
        Assert.Empty(await _mailboxes.SaveRuleAsync(manager, mailboxId, first, Ct));
        Assert.Empty(await _mailboxes.SaveRuleAsync(manager, mailboxId, second, Ct));

        await _mailboxes.MoveRuleAsync(manager, mailboxId, second.Id, -1, Ct);
        await _mailboxes.SetRuleEnabledAsync(manager, mailboxId, first.Id, false, Ct);
        var (_, rules) = await _mailboxes.GetMailboxAsync(manager, mailboxId, Ct);
        Assert.Equal(["Zweite", "Erste"], rules.Select(r => r.Name));
        Assert.False(rules[1].Enabled);

        second.Name = "Zweite neu";
        Assert.Empty(await _mailboxes.SaveRuleAsync(manager, mailboxId, second, Ct));
        await _mailboxes.DeleteRuleAsync(manager, mailboxId, first.Id, Ct);
        (_, rules) = await _mailboxes.GetMailboxAsync(manager, mailboxId, Ct);
        Assert.Equal("Zweite neu", Assert.Single(rules).Name);

        var audit = await _mailboxes.GetAuditAsync(manager, 50, Ct);
        Assert.Contains(audit, a => a.Action.Contains("'Erste' gelöscht", StringComparison.Ordinal) && a.User == "DOM\\regeln");
        Assert.Contains(audit, a => a.Action.Contains("nach oben", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test_UsesUnsavedRule_AndHonoursGlobalAiSwitch()
    {
        await SeedAsync();
        var mailboxId = await MailboxIdAsync("A-Postfach");
        var mail = new IncomingMail { MessageId = "<t@test>", From = "max@example.net", BodyText = "Antrag von Herrn Krause" };

        var decision = await _mailboxes.TestAsync(_adminAccess, mailboxId, mail, LetterRule("Ungespeichert"), Ct);
        Assert.Equal(RoutingOutcome.RuleMatched, decision.Outcome);
        Assert.Equal("sachbearbeiter-k@example.org", Assert.Single(decision.Targets));

        await _admin.SetAiEnabledAsync(_adminAccess, false, Ct);
        Assert.False(await _admin.GetAiEnabledAsync(Ct));
        decision = await _mailboxes.TestAsync(_adminAccess, mailboxId, mail, LetterRule("Ungespeichert"), Ct);
        Assert.Equal(RoutingOutcome.CatchAll, decision.Outcome);
    }

    [Fact]
    public async Task Switches_ChangeMode_WithAudit_AndRefuseLiveWithoutSmtp()
    {
        var (deptA, _) = await SeedAsync();
        var manager = new UserAccess("DOM\\regeln", false, new Dictionary<int, DepartmentRole> { [deptA] = DepartmentRole.RuleManager });
        var id = await MailboxIdAsync("A-Postfach");

        Assert.Null(await _mailboxes.SetSwitchesAsync(manager, id, MailboxMode.Simulation, true, true, Ct));
        Assert.Equal(MailboxMode.Simulation, (await _mailboxes.GetOverviewAsync(manager, Ct)).Single().Mode);

        Assert.Equal(MailboxValidation.SmtpMissingMessage, await _mailboxes.SetSwitchesAsync(manager, id, MailboxMode.Live, true, true, Ct));
        Assert.Equal(MailboxMode.Simulation, (await _mailboxes.GetOverviewAsync(manager, Ct)).Single().Mode);

        _options.Smtp.Host = "smtp.example.org";
        Assert.Null(await _mailboxes.SetSwitchesAsync(manager, id, MailboxMode.Live, true, true, Ct));
        Assert.Equal(MailboxMode.Live, (await _mailboxes.GetOverviewAsync(manager, Ct)).Single().Mode);

        var audit = await _mailboxes.GetAuditAsync(manager, 10, Ct);
        Assert.Contains(audit, e => e.Action.Contains("Betriebsart Simulation", StringComparison.Ordinal));
        Assert.Contains(audit, e => e.Action.Contains("Betriebsart Umleiten", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Admin_ValidatesMailboxes_AndKeepsPasswordUnlessChanged()
    {
        var (deptA, _) = await SeedAsync();
        var model = new MailboxEditModel { Name = "Neu", Address = "kein-adresse", CatchAllAddress = "zentral@example.org", DepartmentId = deptA };
        Assert.NotEmpty(await _admin.SaveMailboxAsync(_adminAccess, model, Ct));

        model.Address = "neu@example.org";
        model.ImapHost = "imap.example.org";
        model.ImapUsername = "svc";
        model.NewPassword = "pw1";
        Assert.Empty(await _admin.SaveMailboxAsync(_adminAccess, model, Ct));
        Assert.True(model.HasPassword);

        var loaded = await _admin.GetMailboxAsync(_adminAccess, model.Id, Ct);
        Assert.Equal(MailboxMode.DryRun, loaded.Mode);

        // Ohne SMTP-Server lässt sich „Umleiten“ nicht speichern, Simulation schon.
        loaded.Mode = MailboxMode.Live;
        Assert.Equal(MailboxValidation.SmtpMissingMessage, Assert.Single(await _admin.SaveMailboxAsync(_adminAccess, loaded, Ct)));
        loaded.Mode = MailboxMode.Simulation;
        loaded.SimulationFolder = " Probelauf ";
        Assert.Empty(await _admin.SaveMailboxAsync(_adminAccess, loaded, Ct));
        await using (var check = _db.CreateDbContext())
        {
            var simulated = await check.Mailboxes.SingleAsync(m => m.Id == model.Id, Ct);
            Assert.True(simulated.Simulation);
            Assert.False(simulated.DryRun);
            Assert.Equal("Probelauf", simulated.SimulationFolder);
            Assert.Equal("Probelauf", MailboxStore.ToSettings(simulated).Imap.SimulationFolder);
        }

        _options.Smtp.Host = "smtp.example.org";
        loaded.Mode = MailboxMode.Live;
        Assert.Empty(await _admin.SaveMailboxAsync(_adminAccess, loaded, Ct));
        await using var db = _db.CreateDbContext();
        var entity = await db.Mailboxes.SingleAsync(m => m.Id == model.Id, Ct);
        Assert.Equal("enc:pw1", entity.ImapPasswordProtected);
        Assert.False(entity.DryRun);
        Assert.False(entity.Simulation);

        Assert.NotNull(await _admin.DeleteDepartmentAsync(_adminAccess, deptA, Ct));
        Assert.NotNull(await _admin.SaveDepartmentAsync(_adminAccess, 0, "B", Ct));
    }

    [Fact]
    public async Task RestartDryRun_ForgetsEvaluations_ButKeepsRedirected()
    {
        var (deptA, _) = await SeedAsync();
        var manager = new UserAccess("DOM\\regeln", false, new Dictionary<int, DepartmentRole> { [deptA] = DepartmentRole.RuleManager });
        var reader = new UserAccess("DOM\\leser", false, new Dictionary<int, DepartmentRole> { [deptA] = DepartmentRole.Reader });
        var id = await MailboxIdAsync("A-Postfach");
        await using (var db = _db.CreateDbContext())
        {
            db.ProcessedMessages.AddRange(
                new ProcessedMessage { Mailbox = "A-Postfach", MessageKey = "1", Status = ProcessingState.DryRun },
                new ProcessedMessage { Mailbox = "A-Postfach", MessageKey = "2", Status = ProcessingState.Pending, Attempts = 2 },
                new ProcessedMessage { Mailbox = "A-Postfach", MessageKey = "3", Status = ProcessingState.Redirected },
                new ProcessedMessage { Mailbox = "B-Postfach", MessageKey = "4", Status = ProcessingState.DryRun });
            await db.SaveChangesAsync(Ct);
        }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _mailboxes.RestartDryRunAsync(reader, id, Ct));
        Assert.Equal(2, await _mailboxes.RestartDryRunAsync(manager, id, Ct));

        await using (var db = _db.CreateDbContext())
        {
            Assert.Equal(["3", "4"], await db.ProcessedMessages.OrderBy(p => p.MessageKey).Select(p => p.MessageKey).ToListAsync(Ct));
        }

        Assert.Contains(await _mailboxes.GetAuditAsync(manager, 10, Ct), e => e.Action.Contains("Testmodus neu gestartet, 2 Mails", StringComparison.Ordinal));

        Assert.Null(await _mailboxes.SetSwitchesAsync(manager, id, MailboxMode.Simulation, true, true, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _mailboxes.RestartDryRunAsync(manager, id, Ct));
    }

    [Fact]
    public async Task AiConnectionTest_ReportsAnswer_OrErrorWithHint()
    {
        var reader = new UserAccess("DOM\\leser", false, new Dictionary<int, DepartmentRole>());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _connections.TestAiAsync(reader, Ct));

        var notConfigured = await _connections.TestAiAsync(_adminAccess, Ct);
        Assert.False(notConfigured[0].Ok);

        _options.Ai.Endpoint = new Uri("https://openwebui.example.org/api/chat/completions");
        _options.Ai.Model = "modell";
        var ok = await _connections.TestAiAsync(_adminAccess, Ct);
        Assert.All(ok, c => Assert.True(c.Ok));
        Assert.Contains("„K“ mit Konfidenz 92", ok[^1].Text, StringComparison.Ordinal);

        var failing = new ConnectionTestService(_db, new PrefixProtector(), new ThrowingAi("KI-Schnittstelle antwortet mit HTTP 407."), new StaticOptionsMonitor(_options));
        var failed = await failing.TestAiAsync(_adminAccess, Ct);
        Assert.Contains(failed, c => !c.Ok && c.Text.Contains("HTTP 407", StringComparison.Ordinal));
        Assert.Contains(failed, c => !c.Ok && c.Text.Contains("Ai:UseProxy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ImapConnectionTest_UsesStoredPassword_AndReportsUnreachableServer()
    {
        var (deptA, _) = await SeedAsync();
        var model = new MailboxEditModel { Name = "Neu", Address = "neu@example.org", CatchAllAddress = "zentral@example.org", DepartmentId = deptA, ImapHost = "imap" };
        model.ImapUsername = "svc";

        Assert.Contains("Passwort", Assert.Single(await _connections.TestImapAsync(_adminAccess, model, Ct)).Text, StringComparison.Ordinal);

        model.NewPassword = "pw1";
        Assert.Empty(await _admin.SaveMailboxAsync(_adminAccess, model, Ct));

        // Gespeichertes Passwort wird genommen; Port 1 auf dem eigenen Rechner nimmt keine Verbindung an.
        model.ImapHost = "127.0.0.1";
        model.ImapPort = 1;
        model.ImapSecurity = MailKit.Security.SecureSocketOptions.None;
        var check = Assert.Single(await _connections.TestImapAsync(_adminAccess, model, Ct));
        Assert.False(check.Ok);
        Assert.StartsWith("Verbindung zu 127.0.0.1:1", check.Text, StringComparison.Ordinal);
    }

    private sealed class ThrowingAi(string message) : MailRouter.Core.Ai.IAiAnswerProvider
    {
        public Task<MailRouter.Core.Ai.AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken) =>
            throw new MailRouter.Core.Ai.AiUnavailableException(message);
    }

    private async Task<(int DeptA, int DeptB)> SeedAsync()
    {
        await using var db = _db.CreateDbContext();
        var a = new Department { Name = "A" };
        var b = new Department { Name = "B" };
        db.Departments.AddRange(a, b);
        db.Mailboxes.Add(new MailboxEntity { Name = "A-Postfach", Address = "a@example.org", CatchAllAddress = "a-zentral@example.org", Department = a, ImapHost = "imap", ImapUsername = "a" });
        db.Mailboxes.Add(new MailboxEntity { Name = "B-Postfach", Address = "b@example.org", CatchAllAddress = "b-zentral@example.org", Department = b, ImapHost = "imap", ImapUsername = "b" });
        await db.SaveChangesAsync(Ct);
        return (a.Id, b.Id);
    }

    private async Task<int> MailboxIdAsync(string name)
    {
        await using var db = _db.CreateDbContext();
        return await db.Mailboxes.Where(m => m.Name == name).Select(m => m.Id).SingleAsync(Ct);
    }

    private RoutingLogEntry LogEntry(string mailbox, string subject) => new()
    {
        Timestamp = _time.GetUtcNow().UtcDateTime,
        Mailbox = mailbox,
        MessageId = "<" + subject + "@test>",
        From = "x@example.net",
        Subject = subject,
        Targets = "ziel@example.org",
        Status = RoutingStatus.Redirected,
    };

    private static RoutingRule LetterRule(string name)
    {
        var rule = new RoutingRule
        {
            Name = name,
            AiQuestion = new AiQuestion { Prompt = "Mit welchem Buchstaben beginnt der Nachname?", AnswerType = AiAnswerType.Letter },
        };
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.Equals, Value = "K" };
        mapping.Targets.Add("sachbearbeiter-k@example.org");
        rule.Mappings.Add(mapping);
        return rule;
    }

    private static ClaimsPrincipal User(params string[] groups)
    {
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "DOM\\person"), .. groups.Select(g => new Claim(ClaimTypes.Role, g))], "Test");
        return new ClaimsPrincipal(identity);
    }

    private sealed class PrefixProtector : ISecretProtector
    {
        public string Protect(string plainText) => "enc:" + plainText;

        public string Unprotect(string protectedText) => protectedText[4..];
    }

    private sealed class StaticOptionsMonitor(MailRouterOptions value) : IOptionsMonitor<MailRouterOptions>
    {
        public MailRouterOptions CurrentValue => value;

        public MailRouterOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<MailRouterOptions, string?> listener) => null;
    }
}
