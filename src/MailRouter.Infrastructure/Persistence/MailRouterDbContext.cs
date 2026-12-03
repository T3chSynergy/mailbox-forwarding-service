using Microsoft.EntityFrameworkCore;

namespace MailRouter.Infrastructure.Persistence;

/// <summary>Datenbank des Dienstes (SQLite): Routing-Protokoll und Verarbeitungsstand.</summary>
public sealed class MailRouterDbContext(DbContextOptions<MailRouterDbContext> options) : DbContext(options)
{
    public DbSet<RoutingLogEntry> RoutingLog => Set<RoutingLogEntry>();

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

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
    }
}
