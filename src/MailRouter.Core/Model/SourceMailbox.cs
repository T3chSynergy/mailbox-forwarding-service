namespace MailRouter.Core.Model;

/// <summary>
/// Ein Funktionspostfach, das abgeholt wird. Gehört genau einem Bereich.
/// </summary>
public sealed class SourceMailbox
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>E-Mail-Adresse des Postfachs (für den Schleifenschutz).</summary>
    public required string Address { get; set; }

    public int DepartmentId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Testmodus: Regeln werden ausgewertet und protokolliert, aber nichts umgeleitet oder gelöscht.
    /// </summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Ziel der Auffangregel: alle Mails, die keine Regel zuordnen kann.
    /// </summary>
    public required string CatchAllAddress { get; set; }

    /// <summary>Regelbasis, wird in <see cref="RoutingRule.Order"/>-Reihenfolge geprüft.</summary>
    public List<RoutingRule> Rules { get; } = [];
}
