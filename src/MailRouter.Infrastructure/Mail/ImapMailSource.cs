using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailRouter.Infrastructure.Configuration;

namespace MailRouter.Infrastructure.Mail;

/// <summary>Abholung per IMAP (Exchange On-Premises oder jeder andere IMAP-Server).</summary>
public sealed class ImapMailSourceFactory(ISecretProtector secretProtector) : IMailSourceFactory
{
    public async Task<IMailSourceSession> OpenAsync(MailboxSettings mailbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        var settings = mailbox.Imap;

        var client = new ImapClient();
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, settings.Security, cancellationToken).ConfigureAwait(false);
            var password = SecretResolver.Resolve(settings.Password, settings.PasswordProtected, secretProtector) ?? string.Empty;
            await client.AuthenticateAsync(settings.Username, password, cancellationToken).ConfigureAwait(false);

            var folder = await client.GetFolderAsync(settings.Folder, cancellationToken).ConfigureAwait(false);
            await folder.OpenAsync(FolderAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
            return new ImapMailSourceSession(client, folder, settings);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

internal sealed class ImapMailSourceSession(ImapClient client, IMailFolder folder, ImapSettings settings) : IMailSourceSession
{
    private IMailFolder? _deletedItems;

    public async Task<IReadOnlyList<FetchedMessage>> FetchAsync(int maxMessages, CancellationToken cancellationToken)
    {
        var uids = await folder.SearchAsync(SearchQuery.NotDeleted, cancellationToken).ConfigureAwait(false);
        var result = new List<FetchedMessage>();
        foreach (var uid in uids.OrderBy(u => u.Id).Take(maxMessages))
        {
            var message = await folder.GetMessageAsync(uid, cancellationToken).ConfigureAwait(false);
            result.Add(new FetchedMessage(uid.Id, message));
        }

        return result;
    }

    public async Task DeleteAsync(FetchedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var uid = new UniqueId(folder.UidValidity, message.Uid);

        if (settings.DeleteMode == DeleteMode.MoveToDeletedItems)
        {
            var target = await GetDeletedItemsFolderAsync(cancellationToken).ConfigureAwait(false);
            await folder.MoveToAsync(uid, target, cancellationToken).ConfigureAwait(false);
            return;
        }

        await folder.AddFlagsAsync(uid, MessageFlags.Deleted, silent: true, cancellationToken).ConfigureAwait(false);
        if (client.Capabilities.HasFlag(ImapCapabilities.UidPlus))
        {
            await folder.ExpungeAsync([uid], cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await folder.ExpungeAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IMailFolder> GetDeletedItemsFolderAsync(CancellationToken cancellationToken)
    {
        if (_deletedItems is not null)
        {
            return _deletedItems;
        }

        if (client.Capabilities.HasFlag(ImapCapabilities.SpecialUse))
        {
            _deletedItems = client.GetFolder(SpecialFolder.Trash);
        }

        _deletedItems ??= await client.GetFolderAsync(settings.DeletedItemsFolder, cancellationToken).ConfigureAwait(false);
        return _deletedItems;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ImapProtocolException or ImapCommandException)
        {
            // Verbindung war ohnehin gestört; nichts weiter zu tun.
        }
        finally
        {
            client.Dispose();
        }
    }
}
