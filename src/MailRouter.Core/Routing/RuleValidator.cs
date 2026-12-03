using System.Net.Mail;
using System.Text.RegularExpressions;
using MailRouter.Core.Model;

namespace MailRouter.Core.Routing;

/// <summary>
/// Prüft eine Regel, bevor sie gespeichert wird. Die Fehlertexte werden in der Weboberfläche angezeigt.
/// </summary>
/// <param name="allowedTargetDomains">
/// Domains, an die umgeleitet werden darf (z. B. die eigene Firmendomain). Leer = keine Einschränkung.
/// </param>
public sealed class RuleValidator(IEnumerable<string> allowedTargetDomains)
{
    private readonly HashSet<string> _allowedDomains = new(allowedTargetDomains, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Validate(RoutingRule rule, SourceMailbox mailbox)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(mailbox);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(rule.Name))
        {
            errors.Add("Die Regel braucht einen Namen.");
        }

        foreach (var condition in rule.Conditions)
        {
            if (string.IsNullOrWhiteSpace(condition.Value))
            {
                errors.Add("Eine Bedingung hat keinen Vergleichswert.");
            }

            if (condition.Field == ConditionField.Header && string.IsNullOrWhiteSpace(condition.HeaderName))
            {
                errors.Add("Bei einer Kopfzeilen-Bedingung fehlt der Name der Kopfzeile.");
            }

            if (condition.Operator == ConditionOperator.Regex && !IsValidRegex(condition.Value))
            {
                errors.Add($"'{condition.Value}' ist kein gültiger regulärer Ausdruck.");
            }
        }

        if (rule.AiQuestion is null)
        {
            if (rule.Targets.Count == 0)
            {
                errors.Add("Die Regel braucht mindestens ein Ziel.");
            }

            ValidateTargets(rule.Targets, mailbox, errors);
        }
        else
        {
            ValidateAiRule(rule, mailbox, errors);
        }

        return errors;
    }

    private void ValidateAiRule(RoutingRule rule, SourceMailbox mailbox, List<string> errors)
    {
        var question = rule.AiQuestion!;
        if (string.IsNullOrWhiteSpace(question.Prompt))
        {
            errors.Add("Die KI-Frage ist leer.");
        }

        if (question.AnswerType == AiAnswerType.Choice && question.Options.Count < 2)
        {
            errors.Add("Bei einer Auswahl müssen mindestens zwei Antwortmöglichkeiten angegeben werden.");
        }

        if (rule.MinConfidence is < 0 or > 100)
        {
            errors.Add("Die Mindest-Konfidenz muss zwischen 0 und 100 liegen.");
        }

        if (rule.Targets.Count > 0)
        {
            errors.Add("Eine KI-Regel leitet über Zuordnungen um, feste Ziele sind hier nicht erlaubt.");
        }

        if (rule.Mappings.Count == 0)
        {
            errors.Add("Die KI-Regel braucht mindestens eine Zuordnung von Antwort zu Ziel.");
        }

        foreach (var mapping in rule.Mappings)
        {
            if (mapping.Targets.Count == 0)
            {
                errors.Add($"Zuordnung '{mapping.Value}' hat kein Ziel.");
            }

            try
            {
                if (question.AllowedAnswers.Count > 0 && !question.AllowedAnswers.Any(a => AnswerMatcher.Matches(mapping, a)))
                {
                    errors.Add($"Zuordnung '{mapping.Value}' kann nie greifen, weil die KI nur {string.Join(", ", question.AllowedAnswers)} antworten darf.");
                }
            }
            catch (FormatException ex)
            {
                errors.Add(ex.Message);
            }

            ValidateTargets(mapping.Targets, mailbox, errors);
        }
    }

    private void ValidateTargets(IEnumerable<string> targets, SourceMailbox mailbox, List<string> errors)
    {
        foreach (var target in targets)
        {
            if (!MailAddress.TryCreate(target, out var address))
            {
                errors.Add($"'{target}' ist keine gültige E-Mail-Adresse.");
                continue;
            }

            if (string.Equals(address.Address, mailbox.Address, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"'{target}' ist das Quellpostfach selbst, das würde eine Schleife erzeugen.");
            }

            if (_allowedDomains.Count > 0 && !_allowedDomains.Contains(address.Host))
            {
                errors.Add($"Umleitungen an die Domain '{address.Host}' sind nicht erlaubt.");
            }
        }
    }

    private static bool IsValidRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
