using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MailRouter.Infrastructure.Processing;

/// <summary>Löscht alte Protokolleinträge und Verarbeitungsstände (Datenschutz: nur kurz aufbewahren).</summary>
public sealed class RetentionCleaner(IDbContextFactory<MailRouterDbContext> dbFactory, TimeProvider timeProvider)
{
    public async Task<(int LogEntries, int States)> CleanAsync(MailRouterOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var logCutoff = now.AddDays(-options.LogRetentionDays);
        var stateCutoff = now.AddDays(-options.StateRetentionDays);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var logs = await db.RoutingLog.Where(e => e.Timestamp < logCutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var states = await db.ProcessedMessages.Where(p => p.LastSeen < stateCutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return (logs, states);
    }
}
