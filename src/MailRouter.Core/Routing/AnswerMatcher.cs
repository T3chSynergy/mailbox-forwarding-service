using MailRouter.Core.Model;

namespace MailRouter.Core.Routing;

/// <summary>Prüft, ob eine KI-Antwort zu einer <see cref="AnswerMapping"/> passt.</summary>
public static class AnswerMatcher
{
    private static readonly char[] RangeSeparators = ['-', '–', '—'];

    public static AnswerMapping? FindMapping(IEnumerable<AnswerMapping> mappings, string answer)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return mappings.FirstOrDefault(m => Matches(m, answer));
    }

    public static bool Matches(AnswerMapping mapping, string answer)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(answer);

        var normalizedAnswer = AnswerNormalizer.Normalize(answer);
        if (normalizedAnswer.Length == 0)
        {
            return false;
        }

        return mapping.MatchKind switch
        {
            AnswerMatchKind.Equals => normalizedAnswer == AnswerNormalizer.Normalize(mapping.Value),
            AnswerMatchKind.StartsWith => normalizedAnswer.StartsWith(AnswerNormalizer.Normalize(mapping.Value), StringComparison.Ordinal),
            AnswerMatchKind.LetterRange => InLetterRange(mapping.Value, answer),
            _ => false,
        };
    }

    private static bool InLetterRange(string range, string answer)
    {
        var letter = AnswerNormalizer.FirstLetter(answer);
        if (letter is null)
        {
            return false;
        }

        var parts = range.Split(RangeSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2)
        {
            throw new FormatException($"Ungültiger Buchstabenbereich '{range}'. Erwartet z. B. 'A-C' oder 'K'.");
        }

        var from = AnswerNormalizer.FirstLetter(parts[0]);
        var to = parts.Length == 2 ? AnswerNormalizer.FirstLetter(parts[1]) : from;
        if (from is null || to is null)
        {
            throw new FormatException($"Ungültiger Buchstabenbereich '{range}'. Erwartet z. B. 'A-C' oder 'K'.");
        }

        return letter >= from && letter <= to;
    }
}
