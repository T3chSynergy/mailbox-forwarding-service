using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.EventLog;

namespace MailRouter.Service;

internal static class WindowsLogging
{
    /// <summary>
    /// Schreibt ins Windows-Ereignisprotokoll unter der angegebenen Quelle. Die Quelle legt das Installationsskript
    /// an, weil Dienstkonten das ohne Administratorrechte nicht selbst dürfen.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void UseEventLogSource(IServiceCollection services, string sourceName) =>
        services.Configure<EventLogSettings>(s => s.SourceName = sourceName);
}
