using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Features.Platform;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Support;

// The routes of the company (/v1/support): any active member opens a ticket and sees its own;
// support.manage sees and answers every ticket of the company. They write even when the company
// is read only (Authenticator): an unpaid company may still ask for help.

public static class TicketCallers
{
    /// <summary>The caller with an active membership, and its company</summary>
    public static async Task<(Caller Caller, string Company)> Member(Authenticator authenticator)
    {
        var caller = await authenticator.Caller();
        var company = caller.Company();
        return caller.Access.Active ? (caller, company) : throw AuthProblems.Inactive();
    }

    /// <summary>Whether the caller sees the ticket: its own, or any with support.manage</summary>
    public static bool Sees(Caller caller, Guid? owner) => caller.Can(Tickets.Manage) || owner == caller.UserId;

    public static Task Created(this IEndpoint endpoint, TicketView view, string location, CancellationToken ct)
    {
        var http = endpoint.HttpContext;
        http.Response.Headers.Location = location + view.Id;
        http.Response.StatusCode = StatusCodes.Status201Created;
        return http.Response.WriteAsJsonAsync(view, Common.Json.JsonConventions.Info<TicketView>(), cancellationToken: ct);
    }
}

/// <summary>
/// GET /v1/support/tickets?status=&amp;q=&amp;mine=true: status is one, or open (any but closed); q is
/// the subject or the number; mine keeps the caller's own for support.manage
/// </summary>
public sealed class ListTickets(Tickets tickets, Authenticator authenticator) : EndpointWithoutRequest<List<TicketView>>
{
    public override void Configure()
    {
        Get("/v1/support/tickets");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, company) = await TicketCallers.Member(authenticator);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var all = caller.Can(Tickets.Manage) && !parameters.Flag("mine");
        var (items, total) = await tickets.OfCompany(company, all ? null : caller.UserId, parameters.Get("status") ?? "",
            (parameters.Get("q") ?? "").Trim(), page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

/// <summary>GET /v1/support/tickets/{id}: with its messages; 404 for one the caller does not see</summary>
public sealed class GetTicket(Tickets tickets, Authenticator authenticator) : EndpointWithoutRequest<TicketView>
{
    public override void Configure()
    {
        Get("/v1/support/tickets/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, company) = await TicketCallers.Member(authenticator);
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var found = await tickets.Find(id, company, ct);
        if (found is null || !TicketCallers.Sees(caller, found.User?.Id))
        {
            throw Problem.NotFound().ToException();
        }
        await Send.OkAsync(await tickets.Detail(id, ct), ct);
    }
}

/// <summary>
/// POST /v1/support/tickets: subject, category, body and files; waits for the support, who hears
/// of it by e-mail
/// </summary>
public sealed class OpenTicket(AppDbContext db, Writes writes, Tickets tickets, Authenticator authenticator)
    : EndpointWithoutRequest<TicketView>
{
    public const string Location = "/v1/support/tickets/";

    public override void Configure()
    {
        Post("/v1/support/tickets");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, company) = await TicketCallers.Member(authenticator);
        var m = await TicketMessage.Read(HttpContext.Request, ct);
        m.Check(opening: true);
        var id = Ids.New();
        var files = await tickets.Store(company, id, m.Files, ct);
        try
        {
            await using var write = await writes.BeginGlobal(caller.UserId, ct);
            var name = (await db.Sql.Scalar<string>($"select name from custom_user where id = {caller.UserId}", ct))!;
            var now = Clock.Now();
            await db.Sql.Insert(new SupportTicket
            {
                Id = id, CompanyId = company, UserId = caller.UserId, Subject = m.Subject.Trim(), Category = m.Category,
                Status = "waiting_support", OpenedBy = "user", LastMessageAt = now, CreatedAt = now,
            });
            await tickets.AddMessage(id, "user", caller.UserId, null, name, m.Body, files);
            await tickets.ToTeam((await tickets.Find(id, company, ct))!, "support_opened", name, m.Body);
            await write.Commit(ct);
        }
        catch
        {
            await tickets.Remove(files);
            throw;
        }
        await this.Created(await tickets.Detail(id, ct), Location, ct);
    }
}

/// <summary>
/// POST /v1/support/tickets/{id}/messages: body and files. The ticket waits for the support
/// again; a closed one reopens within 7 days of its close, and after that is 409 ticket_closed
/// (a new ticket)
/// </summary>
public sealed class ReplyTicket(AppDbContext db, Writes writes, Tickets tickets, Authenticator authenticator)
    : EndpointWithoutRequest<TicketView>
{
    public override void Configure()
    {
        Post("/v1/support/tickets/{id}/messages");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, company) = await TicketCallers.Member(authenticator);
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var m = await TicketMessage.Read(HttpContext.Request, ct);
        m.Check(opening: false);
        var files = await tickets.Store(company, id, m.Files, ct);
        try
        {
            await using var write = await writes.BeginGlobal(caller.UserId, ct);
            var ticket = await tickets.Lock(id, company, ct);
            if (!TicketCallers.Sees(caller, ticket.UserId))
            {
                throw Problem.NotFound().ToException();
            }
            var now = Clock.Now();
            if (ticket is { Status: "closed", ClosedAt: { } closed } && now > closed.AddDays(Tickets.ReopenDays))
            {
                throw Problem.Conflict("ticket_closed", "O chamado foi encerrado há mais de 7 dias. Abra um novo chamado.").ToException();
            }
            var before = (await tickets.Find(id, company, ct))!;
            var name = (await db.Sql.Scalar<string>($"select name from custom_user where id = {caller.UserId}", ct))!;
            (ticket.Status, ticket.ClosedAt, ticket.ClosedBy, ticket.LastMessageAt, ticket.UpdatedAt) = ("waiting_support", null, null, now, now);
            await db.Sql.Update(ticket, ct);
            await tickets.AddMessage(id, "user", caller.UserId, null, name, m.Body, files);
            await tickets.ToTeam(before, "support_user_reply", name, m.Body);
            await write.Commit(ct);
        }
        catch
        {
            await tickets.Remove(files);
            throw;
        }
        await this.Created(await tickets.Detail(id, ct), OpenTicket.Location, ct);
    }
}

// The routes of the operators (/v1/platform/support): the tickets of every company; an operator
// opens one for a user of a company, answers and closes them. Each change is audited
// (platform_audit) and the user hears of it by e-mail.

/// <summary>
/// GET /v1/platform/support/tickets?status=&amp;companyId=&amp;category=&amp;q=: q is the subject, the
/// name or the CNPJ of the company, or the number
/// </summary>
public sealed class ListPlatformTickets(Tickets tickets, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<TicketView>>
{
    public override void Configure()
    {
        Get("/v1/platform/support/tickets");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (items, total) = await tickets.OfPlatform(parameters.Get("status") ?? "", (parameters.Get("companyId") ?? "").Trim(),
            parameters.Get("category") ?? "", (parameters.Get("q") ?? "").Trim(), page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

/// <summary>GET /v1/platform/support/tickets/{id}</summary>
public sealed class GetPlatformTicket(Tickets tickets, PlatformAuthenticator authenticator) : EndpointWithoutRequest<TicketView>
{
    public override void Configure()
    {
        Get("/v1/platform/support/tickets/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(await tickets.Detail(Ids.FromPath(Route<string>("id", isRequired: false)), ct), ct);
    }
}

/// <summary>
/// POST /v1/platform/support/tickets: companyId, userId (a user of the company), subject,
/// category, body and files; waits for the user, who hears of it by e-mail
/// </summary>
public sealed class OpenPlatformTicket(AppDbContext db, Writes writes, Tickets tickets, PlatformAuthenticator authenticator)
    : EndpointWithoutRequest<TicketView>
{
    public const string Location = "/v1/platform/support/tickets/";

    public override void Configure()
    {
        Post("/v1/platform/support/tickets");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var m = await TicketMessage.Read(HttpContext.Request, ct);
        m.Check(opening: true);
        var errors = new Dictionary<string, List<string>>();
        if (m.CompanyId.Length == 0)
        {
            errors["companyId"] = ["não deve ser nulo"];
        }
        if (m.UserId is null)
        {
            errors["userId"] = ["não deve ser nulo"];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
        if (await db.Sql.FirstAll<Company>($"t.id = {m.CompanyId}", ct: ct) is null)
        {
            throw Problem.Invalid("companyId", "empresa não encontrada").ToException();
        }
        if (!await db.Sql.Scalar<bool>($"select exists (select 1 from user_company where company_id = {m.CompanyId} and user_id = {m.UserId})", ct))
        {
            throw Problem.Invalid("userId", "não é usuário da empresa").ToException();
        }
        var id = Ids.New();
        var files = await tickets.Store(m.CompanyId, id, m.Files, ct);
        try
        {
            await using var write = await writes.BeginGlobal(caller.AccountId, ct);
            var name = (await db.Sql.FirstAll<PlatformAccount>($"t.id = {caller.AccountId}", ct: ct))!.Name;
            var now = Clock.Now();
            await db.Sql.Insert(new SupportTicket
            {
                Id = id, CompanyId = m.CompanyId, UserId = m.UserId, Subject = m.Subject.Trim(), Category = m.Category,
                Status = "waiting_user", OpenedBy = "operator", AccountId = caller.AccountId, LastMessageAt = now, CreatedAt = now,
            });
            await tickets.AddMessage(id, "operator", null, caller.AccountId, name, m.Body, files);
            var t = (await tickets.Find(id, "", ct))!;
            await tickets.ToUser(t, "support_created", m.Body);
            await PlatformAuditLog.Add(db, caller, "support.ticket_opened", "support_ticket", id.ToString(),
                new Dictionary<string, object?> { ["number"] = t.Number, ["company"] = t.CompanyId, ["subject"] = t.Subject });
            await write.Commit(ct);
        }
        catch
        {
            await tickets.Remove(files);
            throw;
        }
        await this.Created(await tickets.Detail(id, ct), Location, ct);
    }
}

public static class PlatformTicketChanges
{
    /// <summary>Runs change on the ticket of the path, locked, audits the action and answers the ticket</summary>
    public static async Task<TicketView> Change(this IEndpoint endpoint, PlatformCaller caller, string action, IReadOnlyList<SentFile> sent,
        Func<SupportTicket, TicketView, IReadOnlyList<StoredFile>, DateTime, Task> change, CancellationToken ct)
    {
        var services = endpoint.HttpContext.RequestServices;
        var (db, tickets) = (services.GetRequiredService<AppDbContext>(), services.GetRequiredService<Tickets>());
        var id = Ids.FromPath((string?)endpoint.HttpContext.Request.RouteValues["id"]);
        var found = await tickets.Find(id, "", ct) ?? throw Problem.NotFound().ToException();
        var files = await tickets.Store(found.CompanyId, id, sent, ct);
        try
        {
            await using var write = await services.GetRequiredService<Writes>().BeginGlobal(caller.AccountId, ct);
            var ticket = await tickets.Lock(id, "", ct);
            await change(ticket, (await tickets.Find(id, "", ct))!, files, Clock.Now());
            await db.Sql.Update(ticket, ct);
            await PlatformAuditLog.Add(db, caller, action, "support_ticket", id.ToString(),
                new Dictionary<string, object?> { ["number"] = ticket.Number, ["company"] = ticket.CompanyId });
            await write.Commit(ct);
        }
        catch
        {
            await tickets.Remove(files);
            throw;
        }
        return await tickets.Detail(id, ct);
    }
}

/// <summary>
/// POST /v1/platform/support/tickets/{id}/messages: body and files. The ticket waits for the
/// user, reopened if it was closed, and the user hears of it by e-mail
/// </summary>
public sealed class ReplyPlatformTicket(AppDbContext db, Tickets tickets, PlatformAuthenticator authenticator)
    : EndpointWithoutRequest<TicketView>
{
    public override void Configure()
    {
        Post("/v1/platform/support/tickets/{id}/messages");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var m = await TicketMessage.Read(HttpContext.Request, ct);
        m.Check(opening: false);
        var view = await this.Change(caller, "support.ticket_replied", m.Files, async (ticket, before, files, now) =>
        {
            var name = (await db.Sql.FirstAll<PlatformAccount>($"t.id = {caller.AccountId}", ct: ct))!.Name;
            (ticket.Status, ticket.ClosedAt, ticket.ClosedBy, ticket.LastMessageAt, ticket.UpdatedAt) = ("waiting_user", null, null, now, now);
            await tickets.AddMessage(ticket.Id, "operator", null, caller.AccountId, name, m.Body, files);
            await tickets.ToUser(before, "support_reply", m.Body);
        }, ct);
        await this.Created(view, OpenPlatformTicket.Location, ct);
    }
}

/// <summary>
/// POST /v1/platform/support/tickets/{id}/close: 409 ticket_closed when it is already; the user
/// hears of it by e-mail and may reopen it within 7 days by replying
/// </summary>
public sealed class ClosePlatformTicket(Tickets tickets, PlatformAuthenticator authenticator) : EndpointWithoutRequest<TicketView>
{
    public override void Configure()
    {
        Post("/v1/platform/support/tickets/{id}/close");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await this.Change(caller, "support.ticket_closed", [], async (ticket, before, _, now) =>
        {
            if (ticket.Status == "closed")
            {
                throw Problem.Conflict("ticket_closed", "O chamado já está encerrado.").ToException();
            }
            (ticket.Status, ticket.ClosedAt, ticket.ClosedBy, ticket.UpdatedAt) = ("closed", now, caller.AccountId, now);
            await tickets.ToUser(before, "support_closed", "");
        }, ct), ct);
    }
}
