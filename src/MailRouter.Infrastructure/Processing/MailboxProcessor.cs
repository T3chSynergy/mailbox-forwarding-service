using MailRouter.Core.Model;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MailRouter.Infrastructure.Processing;

/// <summary>Ergebnis eines Durchlaufs für ein Postfach.</summary>
public sealed record MailboxRunResult(int Fetched, int Redirected, int Simulated, int DryRun, int Deferred, int Errors, int Skipped);

/// <summary>
/// Verarbeitet ein Quellpostfach in einem Durchlauf: abholen, Regeln prüfen, umleiten, Original löschen, protokollieren.
/// Im Testmodus wird nur protokolliert, in der Simulation statt der Umleitung im Postfach in Ordner je Regel verschoben.
/// </summary>
public sealed partial class MailboxProcessor(
    IMailSourceFactory sourceFactory,
    IMailRedirector redirector,
    RoutingEngine engine,
    IDbContextFactory<MailRouterDbContext> dbFactory,
    TimeProvider timeProvider,
    ILogger<MailboxProcessor> logger)
{
    public async Task<MailboxRunResult> ProcessAsync(
        MailboxSettings settings,
        MailRouterOptions options,
        bool aiEnabled,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        var mailbox = settings.ToSourceMailbox();
        int redirected = 0, simulated = 0, dryRun = 0, deferred = 0, errors = 0, skipped = 0;

        await using var session = await sourceFactory.OpenAsync(settings, cancellationToken).ConfigureAwait(false);
        var messages = await session.FetchAsync(options.MaxMessagesPerRun, cancellationToken).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var fetched in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await ProcessMessageAsync(db, session, mailbox, fetched, options, aiEnabled, cancellationToken).ConfigureAwait(false);
            switch (outcome)
            {
                case RoutingStatus.Redirected or RoutingStatus.RedirectedCatchAll:
                    redirected++;
                    break;
                case RoutingStatus.Simulated or RoutingStatus.SimulatedCatchAll:
                    simulated++;
                    break;
                case RoutingStatus.DryRun:
                    dryRun++;
                    break;
                case RoutingStatus.Deferred:
                    deferred++;
                    break;
                case RoutingStatus.Error or RoutingStatus.Failed or RoutingStatus.LoopDetected:
                    errors++;
                    break;
                default:
                    skipped++;
                    break;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new MailboxRunResult(messages.Count, redirected, simulated, dryRun, deferred, errors, skipped);
    }

    /// <returns>Der protokollierte Status oder <c>null</c>, wenn die Mail übersprungen wurde.</returns>
    private async Task<RoutingStatus?> ProcessMessageAsync(
        MailRouterDbContext db,
        IMailSourceSession session,
        SourceMailbox mailbox,
        FetchedMessage fetched,
        MailRouterOptions options,
        bool aiEnabled,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var key = MimeMailMapper.GetKey(fetched.Message);
        var state = await db.ProcessedMessages.FindAsync([mailbox.Name, key], cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            state = new ProcessedMessage { Mailbox = mailbox.Name, MessageKey = key, FirstSeen = now };
            db.ProcessedMessages.Add(state);
        }

        var isNew = db.Entry(state).State == EntityState.Added;
        state.LastSeen = now;

        switch (state.Status)
        {
            case ProcessingState.Redirected:
                // Bereits umgeleitet, nur das Löschen hatte nicht geklappt.
                await TryDeleteAsync(session, mailbox, fetched, key, cancellationToken).ConfigureAwait(false);
                return null;
            case ProcessingState.Failed:
                return null;
            case ProcessingState.DryRun when mailbox.DryRun:
                return null;
        }

        var mail = MimeMailMapper.Map(fetched.Message);
        var decision = await engine.DecideAsync(mailbox, mail, aiEnabled, cancellationToken).ConfigureAwait(false);

        if (decision.Outcome == RoutingOutcome.Deferred)
        {
            if (isNew)
            {
                Log(db, mailbox, mail, decision, RoutingStatus.Deferred, now);
            }

            return RoutingStatus.Deferred;
        }

        if (decision.Outcome == RoutingOutcome.LoopDetected)
        {
            state.Status = ProcessingState.Failed;
            Log(db, mailbox, mail, decision, RoutingStatus.LoopDetected, now);
            LogLoop(logger, mailbox.Name, key);
            return RoutingStatus.LoopDetected;
        }

        if (mailbox.DryRun)
        {
            state.Status = ProcessingState.DryRun;
            Log(db, mailbox, mail, decision, RoutingStatus.DryRun, now);
            return RoutingStatus.DryRun;
        }

        var simulation = mailbox.Mode == MailboxMode.Simulation;
        try
        {
            if (simulation)
            {
                await session.MoveToSimulationAsync(fetched, SimulationFolders.PathFor(decision), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await redirector.RedirectAsync(fetched.Message, mailbox.Address, decision.Targets, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.Attempts++;
            var final = state.Attempts >= options.MaxAttempts;
            state.Status = final ? ProcessingState.Failed : ProcessingState.Pending;
            var status = final ? RoutingStatus.Failed : RoutingStatus.Error;
            var what = simulation ? "Verschieben in den Simulationsordner" : "Umleitung";
            Log(db, mailbox, mail, decision, status, now, $"{what} fehlgeschlagen (Versuch {state.Attempts}/{options.MaxAttempts}): {ex.Message}");
            LogRedirectFailed(logger, ex, what, mailbox.Name, key, state.Attempts);
            return status;
        }

        if (simulation)
        {
            // Die Mail liegt jetzt im Simulationsordner; es wurde nichts versendet und es ist nichts zu löschen.
            state.Status = ProcessingState.Simulated;
            state.Attempts = 0;
            var simulatedStatus = decision.Outcome == RoutingOutcome.CatchAll ? RoutingStatus.SimulatedCatchAll : RoutingStatus.Simulated;
            Log(db, mailbox, mail, decision, simulatedStatus, now);
            return simulatedStatus;
        }

        state.Status = ProcessingState.Redirected;
        var redirectedStatus = decision.Outcome == RoutingOutcome.CatchAll ? RoutingStatus.RedirectedCatchAll : RoutingStatus.Redirected;
        Log(db, mailbox, mail, decision, redirectedStatus, now);

        // Stand vor dem Löschen speichern: Bricht der Dienst jetzt ab, wird beim nächsten Mal nur noch gelöscht.
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await TryDeleteAsync(session, mailbox, fetched, key, cancellationToken).ConfigureAwait(false);
        return redirectedStatus;
    }

    private async Task TryDeleteAsync(IMailSourceSession session, SourceMailbox mailbox, FetchedMessage fetched, string key, CancellationToken cancellationToken)
    {
        try
        {
            await session.DeleteAsync(fetched, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogDeleteFailed(logger, ex, mailbox.Name, key);
        }
    }

    private static void Log(
        MailRouterDbContext db,
        SourceMailbox mailbox,
        IncomingMail mail,
        RoutingDecision decision,
        RoutingStatus status,
        DateTime now,
        string? error = null)
    {
        var detail = string.Join(Environment.NewLine, decision.Trace);
        if (error is not null)
        {
            detail = string.IsNullOrEmpty(detail) ? error : detail + Environment.NewLine + error;
        }

        db.RoutingLog.Add(new RoutingLogEntry
        {
            Timestamp = now,
            Mailbox = mailbox.Name,
            DepartmentId = mailbox.DepartmentId,
            MessageId = Truncate(mail.MessageId, 500),
            From = Truncate(mail.From, 320),
            Subject = Truncate(mail.Subject, RoutingLogEntry.MaxSubjectLength),
            Status = status,
            DryRun = mailbox.DryRun,
            RuleName = decision.RuleName,
            AiAnswer = decision.AiAnswer,
            AiConfidence = decision.AiConfidence,
            Targets = Truncate(string.Join(", ", decision.Targets), 2000),
            Detail = Truncate(detail, 4000),
        });
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} fehlgeschlagen für {Mailbox} / {MessageKey}, Versuch {Attempt}")]
    private static partial void LogRedirectFailed(ILogger logger, Exception exception, string action, string mailbox, string messageKey, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Original konnte nicht gelöscht werden: {Mailbox} / {MessageKey}; nächster Versuch beim nächsten Durchlauf")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception, string mailbox, string messageKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Weiterleitungsschleife erkannt: {Mailbox} / {MessageKey}")]
    private static partial void LogLoop(ILogger logger, string mailbox, string messageKey);
}
