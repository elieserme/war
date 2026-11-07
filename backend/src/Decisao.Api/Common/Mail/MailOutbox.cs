using System.Text.Json;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Mail;

/// <summary>
/// The e-mails go through the outbox (docs/02-api.md §10): a row of email_outbox written in the
/// transaction of the change that sends it, delivered by the worker of the jobs
/// </summary>
public static class MailOutbox
{
    /// <summary>While set (by seed-demo), the e-mails wait a century, so a worker does not send them</summary>
    public static volatile bool Held;

    public static void Enqueue(AppDbContext db, string? company, string to, string template, IReadOnlyDictionary<string, string> payload)
    {
        var now = Clock.Now();
        db.EmailOutboxs.Add(new EmailOutbox
        {
            Id = Ids.New(),
            CompanyId = string.IsNullOrEmpty(company) ? null : company,
            ToEmail = to,
            Template = template,
            Payload = JsonSerializer.Serialize(payload, JsonConventions.Options),
            Status = "pending",
            Attempts = 0,
            SendAfter = Held ? now.AddYears(100) : now,
            CreatedAt = now,
        });
    }
}
