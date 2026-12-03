using System.Net.Mail;
using MailRouter.Core.Routing;

namespace MailRouter.Infrastructure.Configuration;

/// <summary>Prüft ein konfiguriertes Quellpostfach samt Regelbasis, bevor es verarbeitet wird.</summary>
public static class MailboxValidation
{
    public static IReadOnlyList<string> Validate(MailboxSettings settings, RuleValidator ruleValidator)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ruleValidator);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.Name))
        {
            errors.Add("Das Postfach braucht einen Namen.");
        }

        if (!MailAddress.TryCreate(settings.Address, out _))
        {
            errors.Add($"Adresse '{settings.Address}' ist ungültig.");
        }

        if (!MailAddress.TryCreate(settings.CatchAllAddress, out _))
        {
            errors.Add($"Auffangadresse '{settings.CatchAllAddress}' ist ungültig.");
        }
        else if (string.Equals(settings.CatchAllAddress, settings.Address, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Die Auffangadresse darf nicht das Quellpostfach selbst sein.");
        }

        if (string.IsNullOrWhiteSpace(settings.Imap.Host) || string.IsNullOrWhiteSpace(settings.Imap.Username))
        {
            errors.Add("IMAP-Server und Benutzername müssen angegeben sein.");
        }

        var mailbox = settings.ToSourceMailbox();
        foreach (var rule in settings.Rules)
        {
            errors.AddRange(ruleValidator.Validate(rule, mailbox).Select(e => $"Regel '{rule.Name}': {e}"));
        }

        return errors;
    }
}
