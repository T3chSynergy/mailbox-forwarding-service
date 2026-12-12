using System.Globalization;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MailRouter.Infrastructure.Application;

/// <summary>
/// Liest Quellpostfächer, Regeln und den globalen KI-Schalter aus der Datenbank für die Verarbeitung.
/// </summary>
public sealed class MailboxStore(IDbContextFactory<MailRouterDbContext> dbFactory, ISecretProtector secretProtector, TimeProvider timeProvider)
{
    /// <summary>Alle aktiven Postfächer samt Regeln, im Format der Verarbeitung.</summary>
    public async Task<IReadOnlyList<(int Id, MailboxSettings Settings)>> LoadActiveAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailboxes = await db.Mailboxes.AsNoTracking()
            .Include(m => m.Rules)
            .Where(m => m.Enabled)
            .OrderBy(m => m.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. mailboxes.Select(m => (m.Id, ToSettings(m)))];
    }

    public static MailboxSettings ToSettings(MailboxEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var settings = new MailboxSettings
        {
            Name = entity.Name,
            Address = entity.Address,
            DepartmentId = entity.DepartmentId,
            Enabled = entity.Enabled,
            DryRun = entity.DryRun,
            Simulation = entity.Simulation,
            AiEnabled = entity.AiEnabled,
            RulesEnabled = entity.RulesEnabled,
            CatchAllAddress = entity.CatchAllAddress,
            Imap = new ImapSettings
            {
                Host = entity.ImapHost,
                Port = entity.ImapPort,
                Security = entity.ImapSecurity,
                Username = entity.ImapUsername,
                PasswordProtected = entity.ImapPasswordProtected,
                Folder = entity.ImapFolder,
                DeleteMode = entity.DeleteMode,
                DeletedItemsFolder = entity.DeletedItemsFolder,
                SimulationFolder = entity.SimulationFolder,
            },
        };
        settings.Rules.AddRange(entity.Rules.Select(RuleSerializer.ToRule).OrderBy(r => r.Order));
        return settings;
    }

    /// <summary>Globaler KI-Schalter; ohne Eintrag in der Datenbank gilt der Wert aus der Konfiguration.</summary>
    public async Task<bool> GetAiEnabledAsync(bool fallback, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var setting = await db.Settings.FindAsync([AppSetting.AiEnabled], cancellationToken).ConfigureAwait(false);
        return setting is null ? fallback : bool.Parse(setting.Value);
    }

    public async Task RecordRunAsync(int mailboxId, string? error, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Mailboxes.Where(m => m.Id == mailboxId).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.LastRunUtc, timeProvider.GetUtcNow().UtcDateTime)
                  .SetProperty(m => m.LastRunError, error == null ? null : error.Length > 2000 ? error.Substring(0, 2000) : error),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Übernimmt Postfächer aus <c>appsettings.json</c> einmalig in die Datenbank, solange dort noch keine
    /// Postfächer stehen. Klartext-Passwörter werden dabei verschlüsselt.
    /// </summary>
    /// <returns>Anzahl übernommener Postfächer.</returns>
    public async Task<int> ImportFromConfigurationAsync(MailRouterOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Mailboxes.Count == 0)
        {
            return 0;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await db.Mailboxes.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var settings in options.Mailboxes)
        {
            var departmentName = settings.DepartmentId > 0
                ? "Bereich " + settings.DepartmentId.ToString(CultureInfo.InvariantCulture)
                : "Standard";
            var department = settings.DepartmentId > 0
                ? await db.Departments.FindAsync([settings.DepartmentId], cancellationToken).ConfigureAwait(false)
                : await db.Departments.FirstOrDefaultAsync(d => d.Name == departmentName, cancellationToken).ConfigureAwait(false);
            if (department is null)
            {
                department = new Department
                {
                    Id = settings.DepartmentId > 0 ? settings.DepartmentId : 0,
                    Name = departmentName,
                };
                db.Departments.Add(department);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var password = settings.Imap.PasswordProtected;
            if (string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(settings.Imap.Password))
            {
                password = secretProtector.Protect(settings.Imap.Password);
            }

            var mailbox = new MailboxEntity
            {
                Name = settings.Name,
                Address = settings.Address,
                DepartmentId = department.Id,
                Enabled = settings.Enabled,
                DryRun = settings.DryRun,
                Simulation = settings.Simulation,
                AiEnabled = settings.AiEnabled,
                RulesEnabled = settings.RulesEnabled,
                CatchAllAddress = settings.CatchAllAddress,
                ImapHost = settings.Imap.Host,
                ImapPort = settings.Imap.Port,
                ImapSecurity = settings.Imap.Security,
                ImapUsername = settings.Imap.Username,
                ImapPasswordProtected = password,
                ImapFolder = settings.Imap.Folder,
                DeleteMode = settings.Imap.DeleteMode,
                DeletedItemsFolder = settings.Imap.DeletedItemsFolder,
                SimulationFolder = settings.Imap.SimulationFolder,
            };
            var order = 0;
            foreach (var rule in settings.Rules.OrderBy(r => r.Order))
            {
                mailbox.Rules.Add(new RuleEntity
                {
                    Name = rule.Name,
                    Order = order += 10,
                    Enabled = rule.Enabled,
                    DefinitionJson = RuleSerializer.ToJson(rule),
                    ChangedUtc = now,
                    ChangedBy = "Übernahme aus appsettings.json",
                });
            }

            db.Mailboxes.Add(mailbox);
            db.Audit.Add(new AuditEntry
            {
                TimestampUtc = now,
                User = "System",
                DepartmentId = department.Id,
                Action = $"Postfach '{settings.Name}' mit {settings.Rules.Count} Regeln aus appsettings.json übernommen.",
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return options.Mailboxes.Count;
    }
}
