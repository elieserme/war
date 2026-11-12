using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>
/// The sending of the outbox (02 §12): rows are claimed with FOR UPDATE SKIP LOCKED under an
/// advisory lock; a failure is retried with a growing delay (1 min, 2 min, ...), up to 5
/// attempts, then the e-mail is failed
/// </summary>
public static class MailSender
{
    public const long SendLock = 1_001;
    private const int MaxAttempts = 5;
    private const int Batch = 20;

    /// <summary>Sends a batch; answers how many were tried (0 when none is due, or another replica holds the lock)</summary>
    public static async Task<int> SendPending(AppDbContext db, IMailer mailer, ILogger log, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_xact_lock({SendLock}) as \"Value\"").SingleAsync(ct))
        {
            return 0;
        }
        var list = await db.EmailOutboxs.FromSql($"""
            select * from email_outbox where status = 'pending' and send_after <= now()
            order by send_after limit {Batch} for update skip locked
            """).ToListAsync(ct);
        foreach (var mail in list)
        {
            var attempt = (short)(mail.Attempts + 1);
            mail.Attempts = attempt;
            try
            {
                await mailer.Send(MailTemplates.Render(mail.Template, mail.ToEmail, Payload(mail.Payload)), ct);
                mail.Status = "sent";
                mail.SentAt = Clock.Now();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("E-mail {Id} ({Template}) failed, attempt {Attempt}: {Error}", mail.Id, mail.Template, attempt, e.Message);
                mail.Status = attempt >= MaxAttempts ? "failed" : "pending";
                mail.LastError = e.Message;
                mail.SendAfter = Clock.Now().AddMinutes(attempt);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return list.Count;
    }

    private static Dictionary<string, string> Payload(string json)
    {
        var payload = new Dictionary<string, string>();
        try
        {
            if (JsonNode.Parse(json) is JsonObject o)
            {
                foreach (var (key, value) in o)
                {
                    if (value is JsonValue v && v.TryGetValue<string>(out var text))
                    {
                        payload[key] = text;
                    }
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        return payload;
    }
}
