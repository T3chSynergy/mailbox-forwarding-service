using System.Text.RegularExpressions;
using MailRouter.Core.Model;

namespace MailRouter.Core.Routing;

/// <summary>Prüft einfache Bedingungen (ohne KI) gegen eine Mail.</summary>
public static class ConditionEvaluator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public static bool Matches(RoutingRule rule, IncomingMail mail)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Conditions.Count == 0)
        {
            return true;
        }

        return rule.ConditionMatchMode == ConditionMatchMode.All
            ? rule.Conditions.TrueForAll(c => Matches(c, mail))
            : rule.Conditions.Exists(c => Matches(c, mail));
    }

    public static bool Matches(RuleCondition condition, IncomingMail mail)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(mail);

        IEnumerable<string> candidates = condition.Field switch
        {
            ConditionField.From => [mail.From],
            ConditionField.To => mail.To,
            ConditionField.Cc => mail.Cc,
            ConditionField.Subject => [mail.Subject],
            ConditionField.Body => [mail.BodyText],
            ConditionField.AttachmentName => mail.AttachmentNames,
            ConditionField.Header => mail.GetHeader(condition.HeaderName ?? string.Empty) is { } h ? [h] : [],
            _ => [],
        };

        return candidates.Any(c => Compare(condition.Operator, c, condition.Value));
    }

    private static bool Compare(ConditionOperator op, string actual, string expected)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        return op switch
        {
            ConditionOperator.Contains => actual.Contains(expected, cmp),
            ConditionOperator.Equals => string.Equals(actual.Trim(), expected.Trim(), cmp),
            ConditionOperator.StartsWith => actual.TrimStart().StartsWith(expected, cmp),
            ConditionOperator.EndsWith => actual.TrimEnd().EndsWith(expected, cmp),
            ConditionOperator.Regex => SafeRegex(actual, expected),
            _ => false,
        };
    }

    private static bool SafeRegex(string input, string pattern)
    {
        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
