namespace MailRouter.Infrastructure.Persistence;

/// <summary>
/// Ein Eintrag im Routing-Protokoll. Enthält nur Metadaten, keine Mailinhalte, und wird nach wenigen Tagen gelöscht.
/// </summary>
public sealed class RoutingLogEntry
{
    public const int MaxSubjectLength = 300;

    public long Id { get; set; }

    /// <summary>Zeitpunkt in UTC.</summary>
    public DateTime Timestamp { get; set; }

    public required string Mailbox { get; set; }

    public int DepartmentId { get; set; }

    public required string MessageId { get; set; }

    public string From { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public RoutingStatus Status { get; set; }

    public bool DryRun { get; set; }

    public string? RuleName { get; set; }

    public string? AiAnswer { get; set; }

    public int? AiConfidence { get; set; }

    /// <summary>Ziele, mit Komma getrennt.</summary>
    public string Targets { get; set; } = string.Empty;

    /// <summary>Welche Regeln geprüft wurden und warum (nicht) gegriffen haben, bzw. die Fehlermeldung.</summary>
    public string Detail { get; set; } = string.Empty;
}

public enum RoutingStatus
{
    /// <summary>Durch eine Regel umgeleitet.</summary>
    Redirected,

    /// <summary>Über die Auffangregel umgeleitet.</summary>
    RedirectedCatchAll,

    /// <summary>Testmodus: nur ausgewertet, nicht umgeleitet.</summary>
    DryRun,

    /// <summary>KI nicht erreichbar, wird später erneut geprüft.</summary>
    Deferred,

    /// <summary>Umleitung fehlgeschlagen, wird erneut versucht.</summary>
    Error,

    /// <summary>Umleitung endgültig fehlgeschlagen, Mail bleibt im Postfach.</summary>
    Failed,

    /// <summary>Weiterleitungsschleife erkannt, Mail bleibt im Postfach.</summary>
    LoopDetected,

    /// <summary>Simulation: durch eine Regel zugeordnet und in den Simulationsordner verschoben.</summary>
    Simulated,

    /// <summary>Simulation: über die Auffangregel zugeordnet und in den Simulationsordner verschoben.</summary>
    SimulatedCatchAll,
}

/// <summary>
/// Verarbeitungsstand einer Mail je Quellpostfach. Verhindert doppelte Umleitungen und zählt Fehlversuche.
/// </summary>
public sealed class ProcessedMessage
{
    public required string Mailbox { get; set; }

    /// <summary>Message-ID bzw. Ersatzschlüssel.</summary>
    public required string MessageKey { get; set; }

    public ProcessingState Status { get; set; }

    public int Attempts { get; set; }

    public DateTime FirstSeen { get; set; }

    public DateTime LastSeen { get; set; }
}

public enum ProcessingState
{
    /// <summary>Noch nicht abgeschlossen (z. B. KI nicht erreichbar oder Fehlversuch).</summary>
    Pending,

    /// <summary>Umgeleitet; das Original muss (noch) gelöscht werden.</summary>
    Redirected,

    /// <summary>Im Testmodus ausgewertet. Wird erneut verarbeitet, sobald der Testmodus aus ist.</summary>
    DryRun,

    /// <summary>Endgültig fehlgeschlagen oder Schleife; Mail wird nicht mehr angefasst.</summary>
    Failed,

    /// <summary>
    /// In den Simulationsordner verschoben. Liegt die Mail später wieder im Eingangsordner, wird sie neu verarbeitet.
    /// </summary>
    Simulated,
}
