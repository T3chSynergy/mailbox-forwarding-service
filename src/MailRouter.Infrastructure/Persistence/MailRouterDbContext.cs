using Microsoft.EntityFrameworkCore;

namespace MailRouter.Infrastructure.Persistence;

/// <summary>Datenbank des Dienstes (SQLite): Routing-Protokoll und Verarbeitungsstand.</summary>
public sealed class MailRouterDbContext(DbContextOptions<MailRouterDbContext> options) : DbContext(options)
{
    public DbSet<RoutingLogEntry> RoutingLog => Set<RoutingLogEntry>();

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    public DbSet<Department> Departments => Set<Department>();

    public DbSet<DepartmentGroup> DepartmentGroups => Set<DepartmentGroup>();

    public DbSet<MailboxEntity> Mailboxes => Set<MailboxEntity>();

    public DbSet<RuleEntity> Rules => Set<RuleEntity>();

    public DbSet<AppSetting> Settings => Set<AppSetting>();

    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<RoutingLogEntry>(e =>
        {
            e.ToTable("RoutingLog");
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => new { x.Mailbox, x.Timestamp });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Mailbox).HasMaxLength(200);
            e.Property(x => x.MessageId).HasMaxLength(500);
            e.Property(x => x.From).HasMaxLength(320);
            e.Property(x => x.Subject).HasMaxLength(RoutingLogEntry.MaxSubjectLength);
            e.Property(x => x.RuleName).HasMaxLength(200);
            e.Property(x => x.AiAnswer).HasMaxLength(100);
            e.Property(x => x.Targets).HasMaxLength(2000);
            e.Property(x => x.Detail).HasMaxLength(4000);
        });

        modelBuilder.Entity<ProcessedMessage>(e =>
        {
            e.ToTable("ProcessedMessages");
            e.HasKey(x => new { x.Mailbox, x.MessageKey });
            e.HasIndex(x => x.LastSeen);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Mailbox).HasMaxLength(200);
            e.Property(x => x.MessageKey).HasMaxLength(500);
        });

        modelBuilder.Entity<Department>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Groups).WithOne().HasForeignKey(g => g.DepartmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Mailboxes).WithOne(m => m.Department).HasForeignKey(m => m.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DepartmentGroup>(e =>
        {
            e.Property(x => x.GroupName).HasMaxLength(256);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(x => new { x.DepartmentId, x.GroupName }).IsUnique();
        });

        modelBuilder.Entity<MailboxEntity>(e =>
        {
            e.ToTable("Mailboxes");
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Address).HasMaxLength(320);
            e.Property(x => x.CatchAllAddress).HasMaxLength(320);
            e.Property(x => x.ImapHost).HasMaxLength(256);
            e.Property(x => x.ImapUsername).HasMaxLength(256);
            e.Property(x => x.ImapFolder).HasMaxLength(256);
            e.Property(x => x.DeletedItemsFolder).HasMaxLength(256);
            e.Property(x => x.SimulationFolder).HasMaxLength(256);
            e.Property(x => x.ImapSecurity).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.DeleteMode).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.LastRunError).HasMaxLength(2000);
            e.HasMany(x => x.Rules).WithOne().HasForeignKey(r => r.MailboxId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RuleEntity>(e =>
        {
            e.ToTable("Rules");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.ChangedBy).HasMaxLength(256);
        });

        modelBuilder.Entity<AppSetting>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).HasMaxLength(1000);
        });

        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("Audit");
            e.HasIndex(x => x.TimestampUtc);
            e.Property(x => x.User).HasMaxLength(256);
            e.Property(x => x.Action).HasMaxLength(2000);
        });
    }
}
