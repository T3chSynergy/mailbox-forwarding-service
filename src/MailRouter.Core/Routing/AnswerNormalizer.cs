using System.Globalization;
using System.Text;

namespace MailRouter.Core.Routing;

/// <summary>
/// Vereinheitlicht Antworten und Vergleichswerte: Leerraum entfernen, Großbuchstaben,
/// Umlaute und Akzente auf den Grundbuchstaben (Ä → A, É → E), ß → SS.
/// </summary>
public static class AnswerNormalizer
{
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var decomposed = value.Trim().Replace("ß", "ss", StringComparison.Ordinal).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant();
    }

    /// <summary>Erster Buchstabe des normalisierten Werts oder <c>null</c>.</summary>
    public static char? FirstLetter(string value)
    {
        foreach (var c in Normalize(value))
        {
            if (char.IsLetter(c))
            {
                return c;
            }
        }

        return null;
    }
}
