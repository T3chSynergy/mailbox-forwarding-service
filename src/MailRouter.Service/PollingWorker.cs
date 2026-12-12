using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Application;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Processing;
using Microsoft.Extensions.Options;

namespace MailRouter.Service;

/// <summary>
/// Fragt alle aktiven Quellpostfächer im eingestellten Intervall ab. Postfächer, Regeln und Schalter kommen aus der
/// Datenbank (gepflegt in der Weboberfläche); Änderungen wirken ab dem nächsten Durchlauf.
/// </summary>
internal sealed partial class PollingWorker(
    IServiceProvider services,
    IOptionsMonitor<MailRouterOptions> optionsMonitor,
    TimeProvider timeProvider,
    ILogger<PollingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            try
            {
                await RunOnceAsync(options, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRunFailed(logger, ex);
            }

            try
            {
                await Task.Delay(options.PollInterval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task RunOnceAsync(MailRouterOptions options, CancellationToken stoppingToken)
    {
        await using var scope = services.CreateAsyncScope();

        try
        {
            var (logs, states) = await scope.ServiceProvider.GetRequiredService<RetentionCleaner>()
                .CleanAsync(options, stoppingToken).ConfigureAwait(false);
            if (logs + states > 0)
            {
                LogCleanup(logger, logs, states);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCleanupFailed(logger, ex);
        }

        var store = scope.ServiceProvider.GetRequiredService<MailboxStore>();
        var aiEnabled = await store.GetAiEnabledAsync(options.Ai.Enabled, stoppingToken).ConfigureAwait(false);
        var validator = new RuleValidator(options.AllowedTargetDomains);
        var processor = scope.ServiceProvider.GetRequiredService<MailboxProcessor>();

        foreach (var (id, mailbox) in await store.LoadActiveAsync(stoppingToken).ConfigureAwait(false))
        {
            var errors = MailboxValidation.Validate(mailbox, validator, options.Smtp.IsConfigured);
            if (errors.Count > 0)
            {
                var message = string.Join(" | ", errors);
                LogInvalidMailbox(logger, mailbox.Name, message);
                await store.RecordRunAsync(id, "Konfiguration ungültig: " + message, stoppingToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                var result = await processor.ProcessAsync(mailbox, options, aiEnabled, stoppingToken).ConfigureAwait(false);
                if (result.Fetched > 0)
                {
                    LogResult(logger, mailbox.Name, result.Fetched, result.Redirected, result.Simulated, result.DryRun, result.Deferred, result.Errors);
                }

                await store.RecordRunAsync(id, null, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogMailboxFailed(logger, ex, mailbox.Name);
                await store.RecordRunAsync(id, ex.GetBaseException().Message, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Mailbox}: {Fetched} Mails, {Redirected} umgeleitet, {Simulated} simuliert, {DryRun} Testmodus, {Deferred} zurückgestellt, {Errors} Fehler")]
    private static partial void LogResult(ILogger logger, string mailbox, int fetched, int redirected, int simulated, int dryRun, int deferred, int errors);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Mailbox}: Postfach konnte nicht verarbeitet werden")]
    private static partial void LogMailboxFailed(ILogger logger, Exception exception, string mailbox);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Mailbox}: Konfiguration ungültig, Postfach wird übersprungen: {Errors}")]
    private static partial void LogInvalidMailbox(ILogger logger, string mailbox, string errors);

    [LoggerMessage(Level = LogLevel.Information, Message = "Aufbewahrung: {LogEntries} Protokolleinträge und {States} Verarbeitungsstände gelöscht")]
    private static partial void LogCleanup(ILogger logger, int logEntries, int states);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bereinigung des Protokolls fehlgeschlagen")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Durchlauf fehlgeschlagen")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
