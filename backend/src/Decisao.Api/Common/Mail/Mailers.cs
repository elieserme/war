using System.Collections.Concurrent;
using Decisao.Api.Common.Settings;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Decisao.Api.Common.Mail;

public interface IMailer
{
    Task Send(MailMessage message, CancellationToken ct);
}

/// <summary>Keeps the e-mails in memory (MAIL_MOCK=true: tests and development)</summary>
public sealed class MockMailer(ILogger<MockMailer> log) : IMailer
{
    public ConcurrentQueue<MailMessage> Sent { get; } = new();

    public Task Send(MailMessage message, CancellationToken ct)
    {
        log.LogInformation("E-mail (mock) to {To}: {Subject}", message.To, message.Subject);
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}

/// <summary>Sends by SMTP (MailKit), with STARTTLS when SMTP_TLS=true and a login when SMTP_USERNAME is set</summary>
public sealed class SmtpMailer : IMailer
{
    private readonly AppSettings settings;
    private readonly MailboxAddress from;

    public SmtpMailer(AppSettings settings)
    {
        this.settings = settings;
        from = MailboxAddress.TryParse(settings.MailFrom, out var address)
            ? address
            : throw new InvalidOperationException($"MAIL_FROM: '{settings.MailFrom}' is not an address");
    }

    public async Task Send(MailMessage message, CancellationToken ct)
    {
        var mime = new MimeMessage();
        mime.From.Add(from);
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();
        using var client = new SmtpClient { Timeout = 30_000 };
        await client.ConnectAsync(settings.SmtpHost, settings.SmtpPort,
            settings.SmtpTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, ct);
        if (settings.SmtpUsername.Length > 0)
        {
            await client.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword, ct);
        }
        await client.SendAsync(new MailKit.SendRequest(mime), ct);
        await client.DisconnectAsync(true, ct);
    }
}
