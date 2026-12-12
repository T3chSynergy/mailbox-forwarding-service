using System.Text;
using MailRouter.Core.Routing;

namespace MailRouter.Infrastructure.Mail;

/// <summary>Ordnernamen für die Simulation: je Regel ein Ordner, darunter je Ziel einer.</summary>
public static class SimulationFolders
{
    public const int MaxNameLength = 100;

    /// <summary>Unterordner für eine Entscheidung: Regelname (bzw. „Auffangregel“), darunter die Ziele.</summary>
    public static IReadOnlyList<string> PathFor(RoutingDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var rule = decision.Outcome == RoutingOutcome.CatchAll || string.IsNullOrWhiteSpace(decision.RuleName)
            ? "Auffangregel"
            : decision.RuleName;
        return decision.Targets.Count == 0 ? [rule] : [rule, string.Join(", ", decision.Targets)];
    }

    /// <summary>
    /// Macht aus einem Regelnamen oder einer Adresse einen Ordnernamen: Das Trennzeichen des Servers, IMAP-Platzhalter
    /// und Steuerzeichen werden ersetzt, die Länge begrenzt.
    /// </summary>
    public static string Sanitize(string name, char directorySeparator)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Trim())
        {
            builder.Append(c == directorySeparator || c is '/' or '\\' or '%' or '*' or '"' || char.IsControl(c) ? '_' : c);
        }

        var result = builder.Length > MaxNameLength ? builder.ToString(0, MaxNameLength) : builder.ToString();
        result = result.Trim();
        return result.Length == 0 ? "Ohne Namen" : result;
    }
}
