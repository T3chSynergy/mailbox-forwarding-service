using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Mail;
using MimeKit;

namespace MailRouter.Infrastructure.Tests;

public sealed class SmtpRedirectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PrepareForRedirect_KeepsOriginalSender_AndAddsResentHeaders()
    {
        var message = Message();

        SmtpRedirector.PrepareForRedirect(message, "antraege@example.org", ["sb-k@example.org", "vertretung@example.org"], Now);

        Assert.Equal("karl@example.com", message.From.Mailboxes.Single().Address);
        Assert.Equal("antraege@example.org", message.ResentFrom.Mailboxes.Single().Address);
        Assert.Equal(["sb-k@example.org", "vertretung@example.org"], message.ResentTo.Mailboxes.Select(m => m.Address));
        Assert.Equal(Now, message.ResentDate);
        Assert.EndsWith("@example.org", message.ResentMessageId, StringComparison.Ordinal);
        Assert.Equal("1", message.Headers[LoopGuard.HopHeader]);
        Assert.Equal("Antrag", message.Subject);
    }

    [Fact]
    public void PrepareForRedirect_IncrementsHopCounter_AndReplacesOldResentBlock()
    {
        var message = Message();
        SmtpRedirector.PrepareForRedirect(message, "zentral@example.org", ["antraege@example.org"], Now);

        SmtpRedirector.PrepareForRedirect(message, "antraege@example.org", ["sb-k@example.org"], Now.AddMinutes(5));

        Assert.Equal("2", message.Headers[LoopGuard.HopHeader]);
        Assert.Equal("antraege@example.org", message.ResentFrom.Mailboxes.Single().Address);
        Assert.Equal("sb-k@example.org", message.ResentTo.Mailboxes.Single().Address);
    }

    private static MimeMessage Message()
    {
        var message = new MimeMessage { Subject = "Antrag", Body = new TextPart("plain") { Text = "Hallo" } };
        message.From.Add(MailboxAddress.Parse("karl@example.com"));
        message.To.Add(MailboxAddress.Parse("antraege@example.org"));
        return message;
    }
}
