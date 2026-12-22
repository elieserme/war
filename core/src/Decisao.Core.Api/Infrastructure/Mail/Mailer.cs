using Decisao.Core.Api.Infrastructure.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Decisao.Core.Api.Infrastructure.Mail;

public interface IMailer
{
    Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default);
}

public sealed class MockMailer(ILogger<MockMailer> logger) : IMailer
{
    public Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default)
    {
        logger.LogInformation("MockMail to={To} subject={Subject}", to, subject);
        return Task.CompletedTask;
    }
}

public sealed class SmtpMailer(AppSettings settings) : IMailer
{
    public async Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.SmtpHost))
            return;

        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse(settings.MailFrom));
        msg.To.Add(MailboxAddress.Parse(to));
        msg.Subject = subject;
        var builder = new BodyBuilder
        {
            HtmlBody = htmlBody,
            TextBody = textBody ?? htmlBody
        };
        msg.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        var sec = settings.SmtpTls ? SecureSocketOptions.StartTlsWhenAvailable : SecureSocketOptions.None;
        await client.ConnectAsync(settings.SmtpHost, settings.SmtpPort, sec, ct);
        if (!string.IsNullOrEmpty(settings.SmtpUsername))
            await client.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword, ct);
        await client.SendAsync(new MailKit.SendRequest(msg), ct);
        await client.DisconnectAsync(true, ct);
    }
}
