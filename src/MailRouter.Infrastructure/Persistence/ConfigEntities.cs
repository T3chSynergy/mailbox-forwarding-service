using MailKit.Security;
using MailRouter.Infrastructure.Configuration;

namespace MailRouter.Infrastructure.Persistence;

/// <summary>Ein Bereich (Organisationseinheit), dem Quellpostfächer gehören.</summary>
public sealed class Department
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public List<DepartmentGroup> Groups { get; } = [];

    public List<MailboxEntity> Mailboxes { get; } = [];
}

/// <summary>AD-Gruppe, die in einem Bereich eine Rolle erhält.</summary>
public sealed class DepartmentGroup
{
    public int Id { get; set; }

    public int DepartmentId { get; set; }

    /// <summary>Gruppenname wie <c>DOMAENE\Gruppe</c> (oder SID).</summary>
    public required string GroupName { get; set; }

    public DepartmentRole Role { get; set; }
}

public enum DepartmentRole
{
    /// <summary>Routing-Protokoll des Bereichs sehen.</summary>
    Reader = 1,

    /// <summary>Zusätzlich Regeln und Schalter der Postfächer des Bereichs verwalten.</summary>
    RuleManager = 2,
}

/// <summary>Ein Quellpostfach mit Zugang, Schaltern und Regelbasis.</summary>
public sealed class MailboxEntity
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public required string Address { get; set; }

    public int DepartmentId { get; set; }

    public Department? Department { get; set; }

    public bool Enabled { get; set; } = true;

    public bool DryRun { get; set; } = true;

    /// <summary>Simulation: in Ordner je Regel verschieben statt umleiten. Der Testmodus hat Vorrang.</summary>
    public bool Simulation { get; set; }

    public bool AiEnabled { get; set; } = true;

    public bool RulesEnabled { get; set; } = true;

    public required string CatchAllAddress { get; set; }

    public string ImapHost { get; set; } = string.Empty;

    public int ImapPort { get; set; } = 993;

    public SecureSocketOptions ImapSecurity { get; set; } = SecureSocketOptions.SslOnConnect;

    public string ImapUsername { get; set; } = string.Empty;

    /// <summary>Per DPAPI verschlüsseltes Passwort.</summary>
    public string? ImapPasswordProtected { get; set; }

    public string ImapFolder { get; set; } = "INBOX";

    public DeleteMode DeleteMode { get; set; } = DeleteMode.MoveToDeletedItems;

    public string DeletedItemsFolder { get; set; } = "Deleted Items";

    public string SimulationFolder { get; set; } = "Simulation";

    /// <summary>Zeitpunkt des letzten Durchlaufs (UTC).</summary>
    public DateTime? LastRunUtc { get; set; }

    /// <summary>Fehlermeldung des letzten Durchlaufs, <c>null</c> bei Erfolg.</summary>
    public string? LastRunError { get; set; }

    public List<RuleEntity> Rules { get; } = [];
}

/// <summary>Eine Regel. Vorfilter, Ziele, KI-Frage und Zuordnungen stehen als JSON in <see cref="DefinitionJson"/>.</summary>
public sealed class RuleEntity
{
    public int Id { get; set; }

    public int MailboxId { get; set; }

    public required string Name { get; set; }

    public int Order { get; set; }

    public bool Enabled { get; set; } = true;

    public required string DefinitionJson { get; set; }

    public DateTime ChangedUtc { get; set; }

    public string ChangedBy { get; set; } = string.Empty;
}

/// <summary>Einstellungen, die in der Oberfläche geändert werden (z. B. globaler KI-Schalter).</summary>
public sealed class AppSetting
{
    public const string AiEnabled = "AiEnabled";

    public required string Key { get; set; }

    public required string Value { get; set; }
}

/// <summary>Änderungsprotokoll: wer hat wann was an Regeln und Postfächern geändert.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }

    public DateTime TimestampUtc { get; set; }

    public required string User { get; set; }

    public int? DepartmentId { get; set; }

    public required string Action { get; set; }
}
