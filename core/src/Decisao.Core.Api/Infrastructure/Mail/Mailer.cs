using Decisao.Core.Api.Infrastructure.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Decisao.Core.Api.Infrastructure.Mail;

public interface IMailer
{
    Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default, Guid? messageId = null);
}

public sealed class MockMailer(ILogger<MockMailer> logger) : IMailer
{
    public Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default, Guid? messageId = null)
    {
        logger.LogInformation("MockMail {Id}", messageId);
        return Task.CompletedTask;
    }
}

public sealed class SmtpMailer(AppSettings settings) : IMailer
{
    public async Task SendAsync(string to, string subject, string htmlBody, string? textBody = null, CancellationToken ct = default, Guid? messageId = null)
    {
        if (string.IsNullOrWhiteSpace(settings.SmtpHost))
            throw new InvalidOperationException("SMTP_HOST is required.");

        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse(settings.MailFrom));
        if (messageId is { } id)
            msg.MessageId = $"{id:N}@decisao.net";
        msg.To.Add(MailboxAddress.Parse(to));
        msg.Subject = subject;
        var builder = new BodyBuilder
        {
            HtmlBody = htmlBody,
            TextBody = textBody ?? htmlBody
        };
        msg.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        var sec = settings.SmtpTls ? settings.SmtpPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls : SecureSocketOptions.None;
        await client.ConnectAsync(settings.SmtpHost, settings.SmtpPort, sec, ct);
        if (!string.IsNullOrEmpty(settings.SmtpUsername))
            await client.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword, ct);
        await client.SendAsync(new MailKit.SendRequest(msg), ct);
        // Uma falha no QUIT após o aceite do SMTP não deve reenviar a mensagem.
        await client.DisconnectAsync(false, CancellationToken.None);
    }
}
