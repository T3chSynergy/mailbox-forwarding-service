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
    /// Simulation: Mails werden nicht umgeleitet, sondern im Postfach in einen Ordner je Regel und Ziel verschoben.
    /// Braucht keinen SMTP-Server. Ist zugleich <see cref="DryRun"/> gesetzt, gilt der Testmodus.
    /// </summary>
    public bool Simulation { get; set; }

    /// <summary>Betriebsart, die sich aus <see cref="DryRun"/> und <see cref="Simulation"/> ergibt.</summary>
    public MailboxMode Mode => MailboxModes.From(DryRun, Simulation);

    /// <summary>
    /// Regelbasis aktiv. Ist sie deaktiviert, gehen alle Mails direkt an die Auffangregel (auch ohne KI).
    /// </summary>
    public bool RulesEnabled { get; set; } = true;

    /// <summary>
    /// KI-Regeln für dieses Postfach aktiv. Ist die KI aus, werden KI-Regeln übersprungen und die Mails landen
    /// in der Auffangregel.
    /// </summary>
    public bool AiEnabled { get; set; } = true;

    /// <summary>
    /// Ziel der Auffangregel: alle Mails, die keine Regel zuordnen kann.
    /// </summary>
    public required string CatchAllAddress { get; set; }

    /// <summary>Regelbasis, wird in <see cref="RoutingRule.Order"/>-Reihenfolge geprüft.</summary>
    public List<RoutingRule> Rules { get; } = [];
}
