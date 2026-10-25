using System.Collections.Concurrent;
using Decisao.Api.Core;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Npgsql;

namespace Decisao.Api.Mail;

/// <summary>
/// An e-mail to send (03 §11). It is written in the business transaction, so it is sent
/// only if that commits, and MailWorker sends it with retries even if SMTP is down.
/// </summary>
public sealed class EmailOutbox
{
    public Guid Id { get; set; } = Ids.New();
    public string? CompanyId { get; set; }
    public required string ToEmail { get; set; }

    // welcome, invite or reset_password (MailTemplates)
    public required string Template { get; set; }

    [Jsonb]
    public Dictionary<string, string> Payload { get; set; } = [];
    public string Status { get; set; } = "pending";
    public short Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset SendAfter { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Set by seed-demo for its process: the e-mails it causes wait a century, so no worker
    /// (of this process or of the API running beside it) sends them before the seed deletes them
    /// </summary>
    public static bool Held { get; set; }

    public static void Enqueue(AppDb db, string? companyId, string toEmail, string template, Dictionary<string, string> payload)
    {
        var now = Clock.Now();
        db.Add(new EmailOutbox
        {
            CompanyId = companyId,
            ToEmail = toEmail,
            Template = template,
            Payload = payload,
            CreatedAt = now,
            SendAfter = Held ? now.AddYears(100) : now,
        });
    }

    public static void Configure(ModelBuilder model) => model.Entity<EmailOutbox>(e =>
    {
        e.ToTable("email_outbox");
        e.Property(m => m.CompanyId).HasMaxLength(14);
        e.Property(m => m.Template).HasMaxLength(50);
        e.Property(m => m.Status).HasMaxLength(20);
        e.Property(m => m.ToEmail).HasMaxLength(255);
        e.Property(m => m.LastError).HasColumnType("text");
        e.HasIndex(m => m.SendAfter).HasFilter("status = 'pending'");
    });
}

public sealed record MailMessage(string To, string Subject, string Text, string Html);

// The e-mails of email_outbox.template, in Portuguese, as text and HTML
public static class MailTemplates
{
    public static MailMessage Render(string template, string to, IReadOnlyDictionary<string, string> payload)
    {
        var name = payload.GetValueOrDefault("name", "");
        var greeting = string.IsNullOrWhiteSpace(name) ? "Olá," : $"Olá, {name},";
        var link = payload.GetValueOrDefault("link", "");
        string? Get(string key) => payload.GetValueOrDefault(key);
        return template switch
        {
            "welcome" => Mail(to, "Bem-vindo à " + Get("company"), greeting,
                $"A empresa {Get("company")} foi criada e você já pode usar o sistema.", "Acessar", link),
            "invite" => Mail(to, "Convite para " + Get("company"), greeting,
                $"Você foi convidado para fazer parte de {Get("company")}. O convite vale por {Get("hours")} horas.",
                "Aceitar o convite", link),
            "reset_password" => Mail(to, "Redefinição de senha", greeting,
                $"Recebemos um pedido para redefinir a sua senha. O link vale por {Get("minutes")} minutos. Se não foi você, ignore este e-mail.",
                "Redefinir a senha", link),
            _ => throw new ArgumentException("Unknown e-mail template " + template),
        };
    }

    private static MailMessage Mail(string to, string subject, string greeting, string text, string action, string link)
    {
        var html = $"<p>{Escape(greeting)}</p><p>{Escape(text)}</p><p><a href=\"{Escape(link)}\">{Escape(action)}</a></p>";
        return new MailMessage(to, subject, $"{greeting}\n\n{text}\n\n{action}: {link}\n", html);
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}

public interface IMailer
{
    Task Send(MailMessage message);
}

// MAIL_MOCK=true: e-mails are kept in memory (tests and development)
public sealed class MockMailer : IMailer
{
    public ConcurrentQueue<MailMessage> Sent { get; } = new();

    public Func<MailMessage, Task>? Failure { get; set; }

    public async Task Send(MailMessage message)
    {
        if (Failure is not null)
        {
            await Failure(message);
        }
        Sent.Enqueue(message);
    }

    public List<MailMessage> To(string address) => Sent.Where(m => m.To == address).ToList();
}

public sealed class SmtpMailer(Settings settings) : IMailer
{
    public async Task Send(MailMessage message)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(settings.MailFrom));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();
        using var client = new SmtpClient();
        await client.ConnectAsync(settings.SmtpHost, settings.SmtpPort,
            settings.SmtpTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None);
        if (settings.SmtpUsername is { } user)
        {
            await client.AuthenticateAsync(user, settings.SmtpPassword ?? "");
        }
        await client.SendAsync(mime);
        await client.DisconnectAsync(true);
    }
}

/// <summary>
/// Sends email_outbox (02 §12) and cleans the expired tokens. Each run takes a
/// transaction-scoped advisory lock of its job and skips the run when another replica
/// holds it; rows are also claimed with FOR UPDATE SKIP LOCKED. A failure is retried with a
/// growing delay (1 min, 2 min, ...), up to MaxAttempts.
/// </summary>
public sealed class MailWorker(NpgsqlDataSource data, IMailer mailer, ILogger<MailWorker> log)
{
    // Advisory lock keys of the jobs (pg_try_advisory_xact_lock)
    public const long SendLock = 1_001;
    public const long CleanupLock = 1_002;
    private const int MaxAttempts = 5;
    private const int Batch = 20;

    public async Task Send()
    {
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (!await Lock(connection, transaction, SendLock))
        {
            await transaction.RollbackAsync();
            return;
        }
        var rows = new List<(Guid Id, string To, string Template, string Payload, short Attempts)>();
        await using (var select = new NpgsqlCommand("""
            select id, to_email, template, payload::text, attempts from email_outbox
            where status = 'pending' and send_after <= now()
            order by send_after limit $1 for update skip locked
            """, connection, transaction))
        {
            select.Parameters.AddWithValue(Batch);
            await using var reader = await select.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt16(4)));
            }
        }
        foreach (var row in rows)
        {
            await Deliver(connection, transaction, row.Id, row.To, row.Template, row.Payload, row.Attempts);
        }
        await transaction.CommitAsync();
    }

    // Tokens and invitations expired for more than 7 days
    public async Task Cleanup()
    {
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (await Lock(connection, transaction, CleanupLock))
        {
            foreach (var sql in new[]
            {
                "delete from refresh_token where expires_at < now() - interval '7 days'",
                "delete from password_reset_token where expires_at < now() - interval '7 days'",
                "update invitation set status = 'expired' where status = 'pending' and expires_at < now()",
                // Accepted and revoked invitations stay, as the record of who joined or was turned away
                "delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'",
            })
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                await command.ExecuteNonQueryAsync();
            }
        }
        await transaction.CommitAsync();
    }

    // False when another replica runs the job; released at the end of the transaction
    public static async Task<bool> Lock(NpgsqlConnection connection, NpgsqlTransaction transaction, long key)
    {
        await using var command = new NpgsqlCommand("select pg_try_advisory_xact_lock($1)", connection, transaction);
        command.Parameters.AddWithValue(key);
        return await command.ExecuteScalarAsync() is true;
    }

    private async Task Deliver(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id, string to, string template,
        string payload, short attempts)
    {
        try
        {
            var values = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(payload)!;
            await mailer.Send(MailTemplates.Render(template, to, values));
            await using var sent = new NpgsqlCommand("update email_outbox set status = 'sent', sent_at = now(), attempts = $1 where id = $2",
                connection, transaction);
            sent.Parameters.AddWithValue((short)(attempts + 1));
            sent.Parameters.AddWithValue(id);
            await sent.ExecuteNonQueryAsync();
        }
        catch (Exception e)
        {
            var attempt = attempts + 1;
            log.LogWarning(e, "E-mail {Id} ({Template}) failed, attempt {Attempt}", id, template, attempt);
            await using var failed = new NpgsqlCommand("""
                update email_outbox set status = $1, attempts = $2, last_error = $3, send_after = $4 where id = $5
                """, connection, transaction);
            failed.Parameters.AddWithValue(attempt >= MaxAttempts ? "failed" : "pending");
            failed.Parameters.AddWithValue((short)attempt);
            failed.Parameters.AddWithValue(e.Message);
            failed.Parameters.AddWithValue(DateTimeOffset.UtcNow.AddMinutes(attempt));
            failed.Parameters.AddWithValue(id);
            await failed.ExecuteNonQueryAsync();
        }
    }
}
