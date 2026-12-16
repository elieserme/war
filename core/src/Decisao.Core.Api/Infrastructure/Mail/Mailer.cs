using Decisao.Core.Api.Infrastructure.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Npgsql;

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

public static class EmailOutboxHelper
{
    public static async Task EnqueueAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string? tenantId,
        string recipient,
        string subject,
        string htmlBody,
        string? textBody = null,
        CancellationToken ct = default)
    {
        try
        {
            await using var cmd = new NpgsqlCommand("""
                insert into public.email_outbox (id, tenant_id, recipient, subject, html_body, text_body, status, attempts, created_at)
                values ($1, $2, $3, $4, $5, $6, 'pending', 0, $7)
                """, conn, tx);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue((object?)tenantId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(recipient);
            cmd.Parameters.AddWithValue(subject);
            cmd.Parameters.AddWithValue(htmlBody);
            cmd.Parameters.AddWithValue((object?)textBody ?? DBNull.Value);
            cmd.Parameters.AddWithValue(DateTimeOffset.UtcNow);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            // Outbox table schema variations should never fail transactional business writes
        }
    }
}
