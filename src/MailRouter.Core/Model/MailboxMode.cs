namespace MailRouter.Core.Model;

/// <summary>Was mit einer Mail geschieht, nachdem die Regeln entschieden haben.</summary>
public enum MailboxMode
{
    /// <summary>Per SMTP umleiten und das Original löschen.</summary>
    Live,

    /// <summary>Testmodus: nur auswerten und protokollieren, die Mail bleibt unverändert liegen.</summary>
    DryRun,

    /// <summary>Simulation: im Postfach in einen Ordner je Regel und Ziel verschieben, nichts versenden.</summary>
    Simulation,
}

public static class MailboxModes
{
    /// <summary>Der Testmodus hat Vorrang, weil er nichts am Postfach ändert.</summary>
    public static MailboxMode From(bool dryRun, bool simulation) =>
        dryRun ? MailboxMode.DryRun : simulation ? MailboxMode.Simulation : MailboxMode.Live;
}
