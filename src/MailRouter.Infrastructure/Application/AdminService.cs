using System.Net.Mail;
using MailRouter.Core.Model;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailRouter.Infrastructure.Application;

/// <summary>Bearbeitbare Daten eines Postfachs in der Administration (Passwort nur bei Änderung).</summary>
public sealed class MailboxEditModel
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public int DepartmentId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Neue Postfächer starten im Testmodus.</summary>
    public MailboxMode Mode { get; set; } = MailboxMode.DryRun;

    public bool AiEnabled { get; set; } = true;

    public bool RulesEnabled { get; set; } = true;

    public string CatchAllAddress { get; set; } = string.Empty;

    public string ImapHost { get; set; } = string.Empty;

    public int ImapPort { get; set; } = 993;

    public MailKit.Security.SecureSocketOptions ImapSecurity { get; set; } = MailKit.Security.SecureSocketOptions.SslOnConnect;

    public string ImapUsername { get; set; } = string.Empty;

    /// <summary>Neues Passwort; leer = unverändert.</summary>
    public string? NewPassword { get; set; }

    public bool HasPassword { get; set; }

    public string ImapFolder { get; set; } = "INBOX";

    public DeleteMode DeleteMode { get; set; } = DeleteMode.MoveToDeletedItems;

    public string DeletedItemsFolder { get; set; } = "Gelöschte Elemente";

    public string SimulationFolder { get; set; } = "Simulation";
}

/// <summary>Anwendungsfälle der Administration: Bereiche, AD-Gruppen, Postfächer, globaler KI-Schalter.</summary>
public sealed class AdminService(
    IDbContextFactory<MailRouterDbContext> dbFactory,
    ISecretProtector secretProtector,
    MailboxStore store,
    IOptionsMonitor<MailRouterOptions> options,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<Department>> GetDepartmentsAsync(UserAccess access, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Departments.AsNoTracking().Include(d => d.Groups).Include(d => d.Mailboxes)
            .OrderBy(d => d.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> SaveDepartmentAsync(UserAccess access, int id, string name, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        name = name.Trim();
        if (name.Length == 0)
        {
            return "Der Bereich braucht einen Namen.";
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await db.Departments.AnyAsync(d => d.Name == name && d.Id != id, cancellationToken).ConfigureAwait(false))
        {
            return $"Einen Bereich '{name}' gibt es schon.";
        }

        if (id == 0)
        {
            db.Departments.Add(new Department { Name = name });
            Audit(db, access, null, $"Bereich '{name}' angelegt.");
        }
        else
        {
            var department = await db.Departments.FindAsync([id], cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Bereich nicht gefunden.");
            Audit(db, access, id, $"Bereich '{department.Name}' umbenannt in '{name}'.");
            department.Name = name;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<string?> DeleteDepartmentAsync(UserAccess access, int id, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var department = await db.Departments.Include(d => d.Mailboxes).FirstOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Bereich nicht gefunden.");
        if (department.Mailboxes.Count > 0)
        {
            return "Der Bereich hat noch Postfächer und kann nicht gelöscht werden.";
        }

        db.Departments.Remove(department);
        Audit(db, access, null, $"Bereich '{department.Name}' gelöscht.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<string?> AddGroupAsync(UserAccess access, int departmentId, string groupName, DepartmentRole role, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        groupName = groupName.Trim();
        if (groupName.Length == 0)
        {
            return "Bitte eine AD-Gruppe angeben, z. B. DOMAENE\\Gruppe.";
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.DepartmentGroups.FirstOrDefaultAsync(g => g.DepartmentId == departmentId && g.GroupName == groupName, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            existing.Role = role;
        }
        else
        {
            db.DepartmentGroups.Add(new DepartmentGroup { DepartmentId = departmentId, GroupName = groupName, Role = role });
        }

        Audit(db, access, departmentId, $"AD-Gruppe '{groupName}' mit Rolle {RoleName(role)} zugeordnet.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task RemoveGroupAsync(UserAccess access, int groupId, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var group = await db.DepartmentGroups.FindAsync([groupId], cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return;
        }

        db.DepartmentGroups.Remove(group);
        Audit(db, access, group.DepartmentId, $"AD-Gruppe '{group.GroupName}' entfernt.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<MailboxEditModel> GetMailboxAsync(UserAccess access, int id, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var m = await db.Mailboxes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Postfach nicht gefunden.");
        return new MailboxEditModel
        {
            Id = m.Id,
            Name = m.Name,
            Address = m.Address,
            DepartmentId = m.DepartmentId,
            Enabled = m.Enabled,
            Mode = MailboxModes.From(m.DryRun, m.Simulation),
            AiEnabled = m.AiEnabled,
            RulesEnabled = m.RulesEnabled,
            CatchAllAddress = m.CatchAllAddress,
            ImapHost = m.ImapHost,
            ImapPort = m.ImapPort,
            ImapSecurity = m.ImapSecurity,
            ImapUsername = m.ImapUsername,
            HasPassword = !string.IsNullOrEmpty(m.ImapPasswordProtected),
            ImapFolder = m.ImapFolder,
            DeleteMode = m.DeleteMode,
            DeletedItemsFolder = m.DeletedItemsFolder,
            SimulationFolder = m.SimulationFolder,
        };
    }

    /// <returns>Fehlermeldungen; leer, wenn gespeichert wurde.</returns>
    public async Task<IReadOnlyList<string>> SaveMailboxAsync(UserAccess access, MailboxEditModel model, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        ArgumentNullException.ThrowIfNull(model);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(model.Name))
        {
            errors.Add("Das Postfach braucht einen Namen.");
        }

        if (!MailAddress.TryCreate(model.Address, out _))
        {
            errors.Add("Die Adresse des Postfachs ist ungültig.");
        }

        if (!MailAddress.TryCreate(model.CatchAllAddress, out _))
        {
            errors.Add("Die Auffangadresse ist ungültig.");
        }
        else if (string.Equals(model.CatchAllAddress.Trim(), model.Address.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Die Auffangadresse darf nicht das Postfach selbst sein.");
        }

        if (string.IsNullOrWhiteSpace(model.ImapHost) || string.IsNullOrWhiteSpace(model.ImapUsername))
        {
            errors.Add("IMAP-Server und Benutzername müssen angegeben sein.");
        }

        if (model.ImapPort is < 1 or > 65535)
        {
            errors.Add("Der IMAP-Port ist ungültig.");
        }

        if (model.Mode == MailboxMode.Live && !options.CurrentValue.Smtp.IsConfigured)
        {
            errors.Add(MailboxValidation.SmtpMissingMessage);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Departments.AnyAsync(d => d.Id == model.DepartmentId, cancellationToken).ConfigureAwait(false))
        {
            errors.Add("Bitte einen Bereich auswählen.");
        }

        if (await db.Mailboxes.AnyAsync(m => m.Name == model.Name.Trim() && m.Id != model.Id, cancellationToken).ConfigureAwait(false))
        {
            errors.Add($"Ein Postfach '{model.Name.Trim()}' gibt es schon.");
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        MailboxEntity entity;
        if (model.Id == 0)
        {
            entity = new MailboxEntity { Name = model.Name.Trim(), Address = model.Address.Trim(), CatchAllAddress = model.CatchAllAddress.Trim() };
            db.Mailboxes.Add(entity);
        }
        else
        {
            entity = await db.Mailboxes.FindAsync([model.Id], cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Postfach nicht gefunden.");
        }

        entity.Name = model.Name.Trim();
        entity.Address = model.Address.Trim();
        entity.DepartmentId = model.DepartmentId;
        entity.Enabled = model.Enabled;
        entity.DryRun = model.Mode == MailboxMode.DryRun;
        entity.Simulation = model.Mode == MailboxMode.Simulation;
        entity.AiEnabled = model.AiEnabled;
        entity.RulesEnabled = model.RulesEnabled;
        entity.CatchAllAddress = model.CatchAllAddress.Trim();
        entity.ImapHost = model.ImapHost.Trim();
        entity.ImapPort = model.ImapPort;
        entity.ImapSecurity = model.ImapSecurity;
        entity.ImapUsername = model.ImapUsername.Trim();
        entity.ImapFolder = string.IsNullOrWhiteSpace(model.ImapFolder) ? "INBOX" : model.ImapFolder.Trim();
        entity.DeleteMode = model.DeleteMode;
        entity.DeletedItemsFolder = model.DeletedItemsFolder.Trim();
        entity.SimulationFolder = string.IsNullOrWhiteSpace(model.SimulationFolder) ? "Simulation" : model.SimulationFolder.Trim();
        if (!string.IsNullOrEmpty(model.NewPassword))
        {
            entity.ImapPasswordProtected = secretProtector.Protect(model.NewPassword);
        }

        Audit(db, access, model.DepartmentId, $"Postfach '{entity.Name}' {(model.Id == 0 ? "angelegt" : "geändert")}{(string.IsNullOrEmpty(model.NewPassword) ? string.Empty : " (neues Passwort)")}.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        model.Id = entity.Id;
        model.NewPassword = null;
        model.HasPassword = !string.IsNullOrEmpty(entity.ImapPasswordProtected);
        return [];
    }

    public async Task DeleteMailboxAsync(UserAccess access, int id, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mailbox = await db.Mailboxes.FindAsync([id], cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Postfach nicht gefunden.");
        db.Mailboxes.Remove(mailbox);
        Audit(db, access, mailbox.DepartmentId, $"Postfach '{mailbox.Name}' samt Regeln gelöscht.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MailboxEntity>> GetMailboxesAsync(UserAccess access, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Mailboxes.AsNoTracking().Include(m => m.Department).OrderBy(m => m.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> GetAiEnabledAsync(CancellationToken cancellationToken) =>
        store.GetAiEnabledAsync(options.CurrentValue.Ai.Enabled, cancellationToken);

    public async Task SetAiEnabledAsync(UserAccess access, bool enabled, CancellationToken cancellationToken)
    {
        EnsureAdmin(access);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var setting = await db.Settings.FindAsync([AppSetting.AiEnabled], cancellationToken).ConfigureAwait(false);
        var value = enabled ? bool.TrueString : bool.FalseString;
        if (setting is null)
        {
            db.Settings.Add(new AppSetting { Key = AppSetting.AiEnabled, Value = value });
        }
        else
        {
            setting.Value = value;
        }

        Audit(db, access, null, $"KI global {(enabled ? "eingeschaltet" : "ausgeschaltet")}.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string RoleName(DepartmentRole role) => role switch
    {
        DepartmentRole.RuleManager => "Regelverwaltung",
        _ => "Lesen",
    };

    private static void EnsureAdmin(UserAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.IsAdmin)
        {
            throw new UnauthorizedAccessException("Nur für die Administration.");
        }
    }

    private void Audit(MailRouterDbContext db, UserAccess access, int? departmentId, string action) =>
        db.Audit.Add(new AuditEntry
        {
            TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
            User = access.UserName,
            DepartmentId = departmentId,
            Action = action,
        });
}
