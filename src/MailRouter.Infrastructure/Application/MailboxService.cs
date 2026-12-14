using MailRouter.Core.Model;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailRouter.Infrastructure.Application;

public sealed record MailboxOverview(
    int Id,
    string Name,
    string Address,
    int DepartmentId,
    string DepartmentName,
    bool Enabled,
    MailboxMode Mode,
    bool AiEnabled,
    bool RulesEnabled,
    string CatchAllAddress,
    int RuleCount,
    DateTime? LastRunUtc,
    string? LastRunError,
    IReadOnlyDictionary<RoutingStatus, int> StatusCounts,
    bool CanManage);

public sealed record LogFilter(int? MailboxId = null, RoutingStatus? Status = null, string? Search = null, DateTime? FromUtc = null, int Max = 500);

/// <summary>
/// Anwendungsfälle der Weboberfläche für Bereiche: Übersicht, Protokoll, Regeln und Schalter.
/// Jede Methode prüft die Rechte serverseitig.
/// </summary>
public sealed class MailboxService(
    IDbContextFactory<MailRouterDbContext> dbFactory,
    RoutingEngine engine,
    MailboxStore store,
    IOptionsMonitor<MailRouterOptions> options,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<MailboxOverview>> GetOverviewAsync(UserAccess access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var readable = access.ReadableDepartments;
        var mailboxes = await db.Mailboxes.AsNoTracking()
            .Include(m => m.Department)
            .Include(m => m.Rules)
            .Where(m => readable == null || readable.Contains(m.DepartmentId))
            .OrderBy(m => m.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var names = mailboxes.Select(m => m.Name).ToList();
        var counts = await db.RoutingLog.AsNoTracking()
            .Where(e => names.Contains(e.Mailbox))
            .GroupBy(e => new { e.Mailbox, e.Status })
            .Select(g => new { g.Key.Mailbox, g.Key.Status, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. mailboxes.Select(m => new MailboxOverview(
            m.Id, m.Name, m.Address, m.DepartmentId, m.Department?.Name ?? string.Empty,
            m.Enabled, MailboxModes.From(m.DryRun, m.Simulation), m.AiEnabled, m.RulesEnabled, m.CatchAllAddress, m.Rules.Count,
            m.LastRunUtc, m.LastRunError,
            counts.Where(c => c.Mailbox == m.Name).ToDictionary(c => c.Status, c => c.Count),
            access.CanManageRules(m.DepartmentId)))];
    }

    public async Task<IReadOnlyList<RoutingLogEntry>> QueryLogAsync(UserAccess access, LogFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(filter);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var readable = access.ReadableDepartments;
        var mailboxNames = await db.Mailboxes.AsNoTracking()
            .Where(m => readable == null || readable.Contains(m.DepartmentId))
            .Where(m => filter.MailboxId == null || m.Id == filter.MailboxId)
            .Select(m => m.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var query = db.RoutingLog.AsNoTracking().Where(e => mailboxNames.Contains(e.Mailbox));
        if (filter.Status is { } status)
        {
            query = query.Where(e => e.Status == status);
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(e => e.Timestamp >= from);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            query = query.Where(e => EF.Functions.Like(e.Subject, $"%{search}%")
                || EF.Functions.Like(e.From, $"%{search}%")
                || EF.Functions.Like(e.Targets, $"%{search}%")
                || (e.RuleName != null && EF.Functions.Like(e.RuleName, $"%{search}%")));
        }

        return await query.OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Take(filter.Max).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Postfach mit Regeln (in Reihenfolge). Wirft, wenn die Person den Bereich nicht sehen darf.</summary>
    public async Task<(MailboxEntity Mailbox, IReadOnlyList<RoutingRule> Rules)> GetMailboxAsync(UserAccess access, int mailboxId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await db.Mailboxes.AsNoTracking().Include(m => m.Department).Include(m => m.Rules)
            .FirstOrDefaultAsync(m => m.Id == mailboxId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Postfach nicht gefunden.");
        EnsureCanRead(access, mailbox.DepartmentId);
        return (mailbox, [.. mailbox.Rules.OrderBy(r => r.Order).Select(RuleSerializer.ToRule)]);
    }

    /// <returns>Fehlermeldung, wenn die Betriebsart nicht möglich ist; sonst <c>null</c>.</returns>
    public async Task<string?> SetSwitchesAsync(UserAccess access, int mailboxId, MailboxMode mode, bool aiEnabled, bool rulesEnabled, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);
        var changes = new List<string>();
        var modeChanged = MailboxModes.From(mailbox.DryRun, mailbox.Simulation) != mode;
        if (modeChanged)
        {
            if (mode == MailboxMode.Live && !options.CurrentValue.Smtp.IsConfigured)
            {
                return MailboxValidation.SmtpMissingMessage;
            }

            changes.Add($"Betriebsart {ModeName(mode)}");
        }

        if (mailbox.AiEnabled != aiEnabled)
        {
            changes.Add($"KI {(aiEnabled ? "an" : "aus")}");
        }

        if (mailbox.RulesEnabled != rulesEnabled)
        {
            changes.Add($"Regelbasis {(rulesEnabled ? "an" : "aus")}");
        }

        if (changes.Count == 0)
        {
            return null;
        }

        if (modeChanged)
        {
            mailbox.DryRun = mode == MailboxMode.DryRun;
            mailbox.Simulation = mode == MailboxMode.Simulation;
        }

        mailbox.AiEnabled = aiEnabled;
        mailbox.RulesEnabled = rulesEnabled;
        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': {string.Join(", ", changes)}.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Testmodus neu starten: vergisst, welche Mails des Postfachs schon bewertet wurden, sodass beim nächsten
    /// Durchlauf alle Mails im Eingangsordner wie neue bewertet werden (z. B. nach einer Regeländerung).
    /// Bereits umgeleitete Mails bleiben gesperrt, damit nichts doppelt versendet wird. Nur im Testmodus.
    /// </summary>
    /// <returns>Anzahl zurückgesetzter Mails.</returns>
    public async Task<int> RestartDryRunAsync(UserAccess access, int mailboxId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);
        if (MailboxModes.From(mailbox.DryRun, mailbox.Simulation) != MailboxMode.DryRun)
        {
            throw new InvalidOperationException("Neu starten geht nur im Testmodus.");
        }

        var count = await db.ProcessedMessages
            .Where(p => p.Mailbox == mailbox.Name && p.Status != ProcessingState.Redirected)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Testmodus neu gestartet, {count} Mails werden neu bewertet.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }

    public static string ModeName(MailboxMode mode) => mode switch
    {
        MailboxMode.DryRun => "Testmodus",
        MailboxMode.Simulation => "Simulation",
        _ => "Umleiten",
    };

    /// <summary>Prüft und speichert eine Regel (neu, wenn <see cref="RoutingRule.Id"/> 0 ist).</summary>
    /// <returns>Fehlermeldungen; leer, wenn gespeichert wurde.</returns>
    public async Task<IReadOnlyList<string>> SaveRuleAsync(UserAccess access, int mailboxId, RoutingRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);

        var validator = new RuleValidator(options.CurrentValue.AllowedTargetDomains);
        var errors = validator.Validate(rule, MailboxStore.ToSettings(mailbox).ToSourceMailbox());
        if (errors.Count > 0)
        {
            return errors;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        RuleEntity entity;
        if (rule.Id == 0)
        {
            entity = new RuleEntity
            {
                Name = rule.Name,
                DefinitionJson = string.Empty,
                Order = mailbox.Rules.Count == 0 ? 10 : mailbox.Rules.Max(r => r.Order) + 10,
            };
            mailbox.Rules.Add(entity);
            Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Regel '{rule.Name}' angelegt.");
        }
        else
        {
            entity = mailbox.Rules.FirstOrDefault(r => r.Id == rule.Id) ?? throw new KeyNotFoundException("Regel nicht gefunden.");
            Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Regel '{entity.Name}' geändert{(entity.Name == rule.Name ? string.Empty : $" (neuer Name '{rule.Name}')")}.");
        }

        entity.Name = rule.Name.Trim();
        entity.Enabled = rule.Enabled;
        entity.DefinitionJson = RuleSerializer.ToJson(rule);
        entity.ChangedUtc = now;
        entity.ChangedBy = access.UserName;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        rule.Id = entity.Id;
        return [];
    }

    public async Task DeleteRuleAsync(UserAccess access, int mailboxId, int ruleId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);
        var rule = mailbox.Rules.FirstOrDefault(r => r.Id == ruleId) ?? throw new KeyNotFoundException("Regel nicht gefunden.");
        db.Rules.Remove(rule);
        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Regel '{rule.Name}' gelöscht.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetRuleEnabledAsync(UserAccess access, int mailboxId, int ruleId, bool enabled, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);
        var rule = mailbox.Rules.FirstOrDefault(r => r.Id == ruleId) ?? throw new KeyNotFoundException("Regel nicht gefunden.");
        if (rule.Enabled == enabled)
        {
            return;
        }

        rule.Enabled = enabled;
        rule.ChangedUtc = timeProvider.GetUtcNow().UtcDateTime;
        rule.ChangedBy = access.UserName;
        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Regel '{rule.Name}' {(enabled ? "aktiviert" : "deaktiviert")}.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verschiebt eine Regel in der Reihenfolge nach oben (-1) oder unten (+1).</summary>
    public async Task MoveRuleAsync(UserAccess access, int mailboxId, int ruleId, int direction, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await LoadForManageAsync(db, access, mailboxId, cancellationToken).ConfigureAwait(false);
        var ordered = mailbox.Rules.OrderBy(r => r.Order).ToList();
        var index = ordered.FindIndex(r => r.Id == ruleId);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= ordered.Count)
        {
            return;
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = (i + 1) * 10;
        }

        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}': Regel '{ordered[target].Name}' {(direction < 0 ? "nach oben" : "nach unten")} verschoben.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Regeltest: prüft eine Beispielmail gegen die gespeicherte Regelbasis oder nur gegen eine (ungespeicherte) Regel.
    /// Nutzt die echte KI, leitet aber nichts um.
    /// </summary>
    public async Task<RoutingDecision> TestAsync(UserAccess access, int mailboxId, IncomingMail mail, RoutingRule? onlyRule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var (entity, rules) = await GetMailboxAsync(access, mailboxId, cancellationToken).ConfigureAwait(false);
        var mailbox = MailboxStore.ToSettings(entity).ToSourceMailbox();
        if (onlyRule is not null)
        {
            mailbox.Rules.Clear();
            var copy = RuleSerializer.Clone(onlyRule);
            copy.Enabled = true;
            mailbox.Rules.Add(copy);
        }

        var aiEnabled = await store.GetAiEnabledAsync(options.CurrentValue.Ai.Enabled, cancellationToken).ConfigureAwait(false);
        return await engine.DecideAsync(mailbox, mail, aiEnabled, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(UserAccess access, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var readable = access.ReadableDepartments;
        return await db.Audit.AsNoTracking()
            .Where(a => readable == null || (a.DepartmentId != null && readable.Contains(a.DepartmentId.Value)))
            .OrderByDescending(a => a.Id).Take(max)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<MailboxEntity> LoadForManageAsync(MailRouterDbContext db, UserAccess access, int mailboxId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        var mailbox = await db.Mailboxes.Include(m => m.Rules)
            .FirstOrDefaultAsync(m => m.Id == mailboxId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Postfach nicht gefunden.");
        if (!access.CanManageRules(mailbox.DepartmentId))
        {
            throw new UnauthorizedAccessException("Keine Berechtigung, die Regeln dieses Postfachs zu ändern.");
        }

        return mailbox;
    }

    private static void EnsureCanRead(UserAccess access, int departmentId)
    {
        if (!access.CanRead(departmentId))
        {
            throw new UnauthorizedAccessException("Keine Berechtigung für dieses Postfach.");
        }
    }

    private void Audit(MailRouterDbContext db, UserAccess access, int departmentId, string action) =>
        db.Audit.Add(new AuditEntry
        {
            TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
            User = access.UserName,
            DepartmentId = departmentId,
            Action = action.Length > 2000 ? action[..2000] : action,
        });
}
