using MailRouter.Infrastructure.Configuration;
using MimeKit;

namespace MailRouter.Infrastructure.Mail;

/// <summary>Öffnet je Durchlauf eine Verbindung zu einem Quellpostfach.</summary>
public interface IMailSourceFactory
{
    Task<IMailSourceSession> OpenAsync(MailboxSettings mailbox, CancellationToken cancellationToken);
}

/// <summary>Verbindung zu einem Quellpostfach für einen Durchlauf.</summary>
public interface IMailSourceSession : IAsyncDisposable
{
    /// <summary>Mails im Eingangsordner, die nicht als gelöscht markiert sind, älteste zuerst.</summary>
    Task<IReadOnlyList<FetchedMessage>> FetchAsync(int maxMessages, CancellationToken cancellationToken);

    /// <summary>Löscht das Original (je nach Einstellung verschieben oder endgültig löschen).</summary>
    Task DeleteAsync(FetchedMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Simulation: verschiebt die Mail im Postfach in den Simulationsordner, darunter in den angegebenen
    /// Unterordner (z. B. Regelname, Ziel). Fehlende Ordner werden angelegt.
    /// </summary>
    Task MoveToSimulationAsync(FetchedMessage message, IReadOnlyList<string> subfolders, CancellationToken cancellationToken);
}

/// <summary>Eine abgeholte Mail. <see cref="Uid"/> ist die IMAP-UID im Ordner.</summary>
public sealed record FetchedMessage(uint Uid, MimeMessage Message);

/// <summary>Leitet eine Mail unverändert an neue Empfänger um.</summary>
public interface IMailRedirector
{
    Task RedirectAsync(MimeMessage message, string sourceAddress, IReadOnlyList<string> targets, CancellationToken cancellationToken);
}
