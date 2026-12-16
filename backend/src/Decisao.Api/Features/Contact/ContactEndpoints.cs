using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Platform;
using Decisao.Api.Features.Support;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Contact;

// The contact form of the website and its handling by the operators in the admin.
//
//   open ──(an operator replies by e-mail)──▶ replied ──(an operator closes)──▶ closed
//   closed ──(an operator replies or reopens)──▶ replied / open
//
// A new entry notifies SUPPORT_EMAIL when there is one; each reply of an operator is e-mailed to
// the sender and recorded in platform_audit.

[BodyName("request")]
public sealed class ContactRequest
{
    public string? Name { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string? Subject { get; init; }
    public string? Message { get; init; }
    public string? Locale { get; init; }

    /// <summary>The honeypot: hidden on the form; a bot that fills it gets a 201 and nothing is stored</summary>
    public string? Website { get; init; }
}

[BodyName("request")]
public sealed class ContactReplyRequest
{
    public string? Body { get; init; }
}

public sealed record ContactReceipt(Guid Id, long Number);

public sealed record ContactReplyView(Guid Id, string AuthorName, string Body, DateTime CreatedAt);

public class ContactSummary
{
    public Guid Id { get; init; }
    public long Number { get; init; }
    public string Name { get; init; } = "";
    public string Email { get; init; } = "";
    public string? Phone { get; init; }
    public string Subject { get; init; } = "";
    public string Locale { get; init; } = "";
    public string Status { get; init; } = "";
    public long ReplyCount { get; init; }
    public DateTime LastActivityAt { get; init; }
    public DateTime? RepliedAt { get; init; }
    public DateTime? ClosedAt { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class ContactDetail : ContactSummary
{
    public string Message { get; init; } = "";
    public string? Ip { get; init; }
    public List<ContactReplyView> Replies { get; init; } = [];
}

public static class Contacts
{
    public const int MaxBody = 10_000;
    private const int ExcerptSize = 600;
    private const string DefaultReplyMail = "info@decisao.net";
    public const string Location = "/v1/platform/contacts/";

    public static string Excerpt(string body)
    {
        var runes = body.Trim().EnumerateRunes().ToList();
        return runes.Count > ExcerptSize ? string.Concat(runes.Take(ExcerptSize).Select(r => r.ToString())) + "…" : body.Trim();
    }

    public static void Text(Dictionary<string, List<string>> errors, string field, string? value, int max, bool required = true)
    {
        if (required && string.IsNullOrWhiteSpace(value))
        {
            errors[field] = [value is null ? "não deve ser nulo" : "não deve estar em branco"];
        }
        else if (value is not null && value.EnumerateRunes().Count() > max)
        {
            errors[field] = [$"tamanho deve ser entre 0 e {max}"];
        }
    }

    public static string ReplyMail(AppSettings settings) =>
        settings.SupportEmail.Trim() is { Length: > 0 } address ? address : DefaultReplyMail;

    public static async Task<ContactDetail> Detail(AppDbContext db, Guid id, CancellationToken ct)
    {
        var m = await db.Sql.Find<ContactMessage>(id, ct) ?? throw Problem.NotFound().ToException();
        var replies = (await db.Sql.List<ContactReply>($"t.contact_id = {id}", "t.created_at, t.id", ct))
            .Select(r => new ContactReplyView(r.Id, r.AuthorName, r.Body, r.CreatedAt)).ToList();
        return new ContactDetail
        {
            Id = m.Id, Number = m.Number, Name = m.Name, Email = m.Email, Phone = m.Phone, Subject = m.Subject, Locale = m.Locale,
            Status = m.Status, ReplyCount = replies.Count, LastActivityAt = m.LastActivityAt, RepliedAt = m.RepliedAt, ClosedAt = m.ClosedAt,
            CreatedAt = m.CreatedAt, Message = m.Message, Ip = m.Ip, Replies = replies,
        };
    }

    /// <summary>Runs change on the entry of the path, locked, audits the action and answers the entry</summary>
    public static async Task<ContactDetail> Change(IEndpoint endpoint, PlatformCaller caller, string action,
        Func<ContactMessage, DateTime, Task> change, CancellationToken ct)
    {
        var services = endpoint.HttpContext.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var id = Ids.FromPath((string?)endpoint.HttpContext.Request.RouteValues["id"]);
        await using var write = await services.GetRequiredService<Writes>().BeginGlobal(caller.AccountId, ct);
        var m = (await db.Sql.List<ContactMessage>(db.Sql.From<ContactMessage>($"t.id = {id}").Push(" for update"), ct)).FirstOrDefault()
            ?? throw Problem.NotFound().ToException();
        await change(m, Clock.Now());
        await db.Sql.Update(m, ct);
        await PlatformAuditLog.Add(db, caller, action, "contact_message", id.ToString(),
            new Dictionary<string, object?> { ["number"] = m.Number, ["email"] = m.Email });
        await write.Commit(ct);
        return await Detail(db, id, ct);
    }
}

/// <summary>POST /v1/contact (public): stores an entry of the form of the website and notifies SUPPORT_EMAIL</summary>
public sealed class SubmitContact(AppDbContext db, Writes writes, AppSettings settings) : Endpoint<ContactRequest, ContactReceipt>
{
    private static readonly HashSet<string> Locales = ["pt-br", "en", "es"];

    public override void Configure()
    {
        Post("/v1/contact");
    }

    public override async Task HandleAsync(ContactRequest r, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(r.Website))
        {
            await Send.ResultAsync(Common.Json.JsonConventions.Result(new ContactReceipt(Ids.New(), 0), StatusCodes.Status201Created));
            return;
        }
        var errors = new Dictionary<string, List<string>>();
        Contacts.Text(errors, "name", r.Name, 255);
        Contacts.Text(errors, "email", r.Email, 255);
        if (!errors.ContainsKey("email") && !RuleExtensions.IsEmail(r.Email!.Trim()))
        {
            errors["email"] = ["deve ser um endereço de e-mail bem formado"];
        }
        Contacts.Text(errors, "phone", r.Phone, 40, required: false);
        Contacts.Text(errors, "subject", r.Subject, 200);
        Contacts.Text(errors, "message", r.Message, Contacts.MaxBody);
        var locale = string.IsNullOrWhiteSpace(r.Locale) ? "pt-br" : r.Locale.Trim().ToLowerInvariant();
        if (!Locales.Contains(locale))
        {
            errors["locale"] = ["deve ser pt-br, en ou es"];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
        var now = Clock.Now();
        var entry = new ContactMessage
        {
            Id = Ids.New(), Name = r.Name!.Trim(), Email = RuleExtensions.NormalizeEmail(r.Email!),
            Phone = string.IsNullOrWhiteSpace(r.Phone) ? null : r.Phone.Trim(), Subject = r.Subject!.Trim(), Message = r.Message!.Trim(),
            Locale = locale, Status = "open", Ip = ClientIp.Of(HttpContext) is { Length: > 0 } ip ? ip : null, LastActivityAt = now,
            CreatedAt = now,
        };
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            await db.Sql.Insert(entry, ct);
            if (settings.SupportEmail.Length > 0)
            {
                await MailOutbox.Enqueue(db, null, settings.SupportEmail, "contact_received", new Dictionary<string, string>
                {
                    ["number"] = entry.Number.ToString(CultureInfo.InvariantCulture), ["sender"] = entry.Name, ["email"] = entry.Email,
                    ["phone"] = entry.Phone ?? "", ["subject"] = entry.Subject, ["excerpt"] = Contacts.Excerpt(entry.Message),
                    ["link"] = settings.AdminUrl.TrimEnd('/') + "/contacts/" + entry.Id,
                });
            }
            await write.Commit(ct);
        }
        await Send.ResultAsync(Common.Json.JsonConventions.Result(new ContactReceipt(entry.Id, entry.Number), StatusCodes.Status201Created));
    }
}

/// <summary>
/// GET /v1/platform/contacts?status=&amp;q=: status is open, replied, closed, active (not closed) or
/// empty (all); q is the name, the e-mail, the phone, the subject, the message or the number
/// </summary>
public sealed class ListContacts(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<ContactSummary>>
{
    public override void Configure()
    {
        Get("/v1/platform/contacts");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var status = (parameters.Get("status") ?? "").Trim();
        var q = (parameters.Get("q") ?? "").Trim();
        var pattern = Tickets.Like(q);
        var where = new SqlText("true");
        if (status.Length > 0)
        {
            where.Append($" and (t.status = {status} or ({status} = 'active' and t.status <> 'closed'))");
        }
        if (q.Length > 0)
        {
            var p = where.Param(pattern);
            where.Push(" and (" + string.Join(" or ", new[] { "t.name", "t.email", "coalesce(t.phone, '')", "t.subject", "t.message" }
                .Select(c => c + " ilike " + p + @" escape '\'")) + " or t.number::text = ").Value(q).Push(")");
        }
        var sql = db.Sql;
        var total = await sql.Scalar<long>(new SqlText("select count(*) from contact_message t where ").Also(x => Crud.Append(x, where)), ct);
        var map = Table<ContactMessage>.Map;
        var items = await sql.Rows(new SqlText("select (select count(*) from contact_reply r where r.contact_id = t.id), " + map.Select("t")
                + " from contact_message t where ").Also(x => Crud.Append(x, where))
                .Push(" order by t.last_activity_at desc, t.number desc limit ").Value(size).Push(" offset ").Value(page * size),
            r =>
            {
                var c = map.Read(r, 1);
                return new ContactSummary
                {
                    Id = c.Id, Number = c.Number, Name = c.Name, Email = c.Email, Phone = c.Phone, Subject = c.Subject, Locale = c.Locale,
                    Status = c.Status, ReplyCount = r.GetInt64(0), LastActivityAt = c.LastActivityAt,
                    RepliedAt = c.RepliedAt, ClosedAt = c.ClosedAt, CreatedAt = c.CreatedAt,
                };
            }, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

/// <summary>GET /v1/platform/contacts/{id}</summary>
public sealed class GetContact(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<ContactDetail>
{
    public override void Configure()
    {
        Get("/v1/platform/contacts/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(await Contacts.Detail(db, Ids.FromPath(Route<string>("id", isRequired: false)), ct), ct);
    }
}

/// <summary>
/// POST /v1/platform/contacts/{id}/replies: records the answer of the operator, e-mails it to the
/// sender and marks the entry as replied (reopened if it was closed)
/// </summary>
public sealed class ReplyContact(AppDbContext db, AppSettings settings, PlatformAuthenticator authenticator)
    : Endpoint<ContactReplyRequest, ContactDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/contacts/{id}/replies");
    }

    public override async Task HandleAsync(ContactReplyRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var errors = new Dictionary<string, List<string>>();
        Contacts.Text(errors, "body", r.Body, Contacts.MaxBody);
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
        var body = r.Body!.Trim();
        var view = await Contacts.Change(this, caller, "contact.replied", async (m, now) =>
        {
            var name = (await db.Sql.FirstAll<PlatformAccount>($"t.id = {caller.AccountId}", ct: ct))!.Name;
            await db.Sql.Insert(new ContactReply
            {
                Id = Ids.New(), ContactId = m.Id, AccountId = caller.AccountId, AuthorName = name, Body = body, CreatedAt = now,
            });
            (m.Status, m.RepliedAt, m.LastActivityAt, m.ClosedAt, m.ClosedBy, m.UpdatedAt) = ("replied", now, now, null, null, now);
            await MailOutbox.Enqueue(db, null, m.Email, "contact_reply", new Dictionary<string, string>
            {
                ["number"] = m.Number.ToString(CultureInfo.InvariantCulture), ["name"] = m.Name, ["subject"] = m.Subject, ["author"] = name,
                ["reply"] = body, ["replyEmail"] = Contacts.ReplyMail(settings),
            });
        }, ct);
        HttpContext.Response.Headers.Location = Contacts.Location + view.Id;
        await Send.ResultAsync(Common.Json.JsonConventions.Result(view, StatusCodes.Status201Created));
    }
}

/// <summary>POST /v1/platform/contacts/{id}/close: 409 contact_closed when it is already</summary>
public sealed class CloseContact(PlatformAuthenticator authenticator) : EndpointWithoutRequest<ContactDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/contacts/{id}/close");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await Contacts.Change(this, caller, "contact.closed", (m, now) =>
        {
            if (m.Status == "closed")
            {
                throw Problem.Conflict("contact_closed", "O contato já está encerrado.").ToException();
            }
            (m.Status, m.ClosedAt, m.ClosedBy, m.UpdatedAt) = ("closed", now, caller.AccountId, now);
            return Task.CompletedTask;
        }, ct), ct);
    }
}

/// <summary>POST /v1/platform/contacts/{id}/reopen: 409 contact_not_closed when it is not closed</summary>
public sealed class ReopenContact(PlatformAuthenticator authenticator) : EndpointWithoutRequest<ContactDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/contacts/{id}/reopen");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await Contacts.Change(this, caller, "contact.reopened", (m, now) =>
        {
            if (m.Status != "closed")
            {
                throw Problem.Conflict("contact_not_closed", "O contato não está encerrado.").ToException();
            }
            (m.Status, m.ClosedAt, m.ClosedBy, m.UpdatedAt) = (m.RepliedAt is null ? "open" : "replied", null, null, now);
            return Task.CompletedTask;
        }, ct), ct);
    }
}
