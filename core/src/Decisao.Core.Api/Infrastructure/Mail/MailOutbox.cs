using System.Net;
using System.Text.Json;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Mail;

public sealed class MailOutbox(NpgsqlDataSource source, IMailer mailer, ILogger<MailOutbox> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                for (var i = 0; i < 50 && await DispatchNextAsync(ct); i++) { }
            }
            catch (NpgsqlException ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Mail queue unavailable ({Kind})", ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    public async Task<bool> DispatchNextAsync(CancellationToken ct)
    {
        await using var conn = await source.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var take = new NpgsqlCommand("""
            select id, to_email, template, payload, attempts from email_outbox
            where status = 'pending' and send_after <= now()
            order by send_after, created_at, id limit 1 for update skip locked
            """, conn, tx);
        Guid id;
        string to, template, payload;
        int attempt;
        await using (var r = await take.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return false;
            id = r.GetGuid(0);
            to = r.GetString(1);
            template = r.GetString(2);
            payload = r.GetString(3);
            attempt = r.GetInt16(4) + 1;
        }

        string? failure = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var (subject, text) = Render(template, payload);
            var html = $"<div style=\"white-space:pre-wrap\">{WebUtility.HtmlEncode(text)}</div>";
            await mailer.SendAsync(to, subject, html, text, timeout.Token, id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or InvalidDataException
            or MailKit.CommandException or MailKit.ProtocolException or MailKit.ServiceNotAuthenticatedException
            or MailKit.ServiceNotConnectedException or System.Net.Sockets.SocketException
            or System.Security.Authentication.AuthenticationException or MailKit.Security.AuthenticationException
            or FormatException or MimeKit.ParseException or JsonException or OperationCanceledException)
        {
            // O SMTP pode incluir destinatário e tokens nos detalhes da exceção.
            failure = ex.GetType().Name;
            logger.LogWarning("Mail {Id} attempt {Attempt} failed ({Kind})", id, attempt, failure);
        }

        await using var finish = new NpgsqlCommand("""
            update email_outbox set status = $2, attempts = attempts + 1, last_error = $3,
                sent_at = case when $2 = 'sent' then now() end,
                send_after = case when $2 = 'pending' then now() + $4 else send_after end
            where id = $1 and status = 'pending'
            """, conn, tx);
        finish.Parameters.AddWithValue(id);
        finish.Parameters.AddWithValue(failure is null ? "sent" : attempt >= 5 ? "failed" : "pending");
        finish.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)failure ?? DBNull.Value);
        finish.Parameters.AddWithValue(TimeSpan.FromMinutes(1 << Math.Min(attempt - 1, 4)));
        await finish.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static (string Subject, string Text) Render(string template, string payload)
    {
        using var json = JsonDocument.Parse(payload);
        string Field(string key) => json.RootElement.TryGetProperty(key, out var value) ? value.ToString().Trim() : "";
        var company = Field("company");
        var subject = template switch
        {
            "fiscal_document" => Field("subject"),
            "welcome" => $"Boas-vindas à {company}",
            "invite" => $"Convite para acessar {company}",
            "reset_password" => "Redefinição de senha",
            "mfa_enabled" => "Autenticação em dois fatores ativada",
            "mfa_disabled" => "Autenticação em dois fatores desativada",
            "mfa_recovery_used" => "Um código de recuperação foi usado",
            "social_login_enabled" => "Login social ativado",
            "social_login_disabled" => "Login social desativado",
            "social_login_linked" => "Login social vinculado",
            "support_opened" or "support_created" => "Novo chamado de suporte",
            "support_user_reply" or "support_reply" => "Nova resposta no chamado",
            "support_closed" => "Chamado encerrado",
            "contact_reply" => "Resposta ao seu contato",
            "invoice_created" => "Nova fatura",
            "invoice_due_soon" => "Sua fatura vence em breve",
            "invoice_overdue" => "Fatura em atraso",
            "invoice_paid" => "Pagamento confirmado",
            "subscription_read_only" => "Assinatura em modo somente leitura",
            _ => throw new InvalidDataException()
        };
        subject = subject.Replace('\r', ' ').Replace('\n', ' ');
        string[] lines = [subject, company, Field("subject"), Field("excerpt"), Field("reply"), Field("text"),
            Field("number") is { Length: > 0 } number ? $"Número {number}" : "",
            Field("total"), Field("period"), Field("dueOn") is { Length: > 0 } due ? $"Vencimento em {due}" : "",
            Field("by"), Field("link")];
        return (subject, string.Join("\n\n", lines.Where(s => s.Length > 0)));
    }
}
