using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Support;

public sealed record CreateSupportTicketRequest(
    [property: Required, StringLength(200, MinimumLength = 3)] string Subject,
    [property: Required] string Category,
    [property: Required, StringLength(10000, MinimumLength = 3)] string Message);

public sealed record ReplySupportTicketRequest(
    [property: Required, StringLength(10000, MinimumLength = 1)] string Body);

public sealed record SupportMessageResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public sealed record SupportTicketResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("number")] long Number,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("openedBy")] string OpenedBy,
    [property: JsonPropertyName("lastMessageAt")] string LastMessageAt,
    [property: JsonPropertyName("closedAt")] string? ClosedAt,
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("messages")] SupportMessageResponse[]? Messages = null);

public sealed record CreateContactMessageRequest(
    [property: Required, StringLength(255, MinimumLength = 2)] string Name,
    [property: Required, EmailAddress, StringLength(255)] string Email,
    [property: StringLength(40)] string? Phone,
    [property: Required, StringLength(200, MinimumLength = 3)] string Subject,
    [property: Required, StringLength(10000, MinimumLength = 5)] string Message,
    string? Locale = "pt-br");

public sealed record ContactMessageCreatedResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("number")] long Number,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public static class SupportAndContactEndpoints
{
    public static void MapSupportAndContactEndpoints(this IEndpointRouteBuilder routes)
    {
        var support = routes.MapGroup("/v1/support").WithTags("Support");

        support.MapGet("/tickets", ListTicketsAsync)
            .WithSummary("List support tickets for the current company");

        support.MapPost("/tickets", CreateTicketAsync)
            .WithSummary("Open a new support ticket with an initial message");

        support.MapGet("/tickets/{id:guid}", GetTicketAsync)
            .WithSummary("Get support ticket details and message history");

        support.MapPost("/tickets/{id:guid}/messages", ReplyTicketAsync)
            .WithSummary("Reply to an open support ticket");

        support.MapPost("/tickets/{id:guid}/close", CloseTicketAsync)
            .WithSummary("Close a support ticket");

        routes.MapPost("/v1/contact", SubmitContactAsync)
            .WithTags("Contact")
            .WithSummary("Public marketing website contact form submission");
    }

    private static async Task<IResult> ListTicketsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var where = new List<string> { "company_id = $1" };
            var args = new List<object> { caller.CompanyId };
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }

            var whereSql = string.Join(" and ", where);
            await using var countCmd = new NpgsqlCommand($"select count(*) from support_ticket where {whereSql}", conn);
            foreach (var a in args) countCmd.Parameters.AddWithValue(a);
            var totalCount = (long)(await countCmd.ExecuteScalarAsync(token) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select id, number, subject, category, status, opened_by, last_message_at, closed_at, created_at
                from support_ticket
                where {whereSql}
                order by last_message_at desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var list = new List<SupportTicketResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(ReadTicket(r));
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.SupportTicketResponseArray);
    }

    private static async Task<IResult> CreateTicketAsync(
        HttpContext ctx,
        CreateSupportTicketRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var category = req.Category.Trim().ToLowerInvariant();
        if (category is not ("question" or "problem" or "billing" or "suggestion"))
            throw ProblemException.Invalid("category", "Categoria deve ser 'question', 'problem', 'billing' ou 'suggestion'.");

        var ticketId = Guid.CreateVersion7();
        var msgId = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            var authorName = await ResolveUserNameAsync(conn, tx, caller.UserId, caller.Email, token);

            await using var tCmd = new NpgsqlCommand("""
                insert into support_ticket (
                    id, company_id, user_id, subject, category, status, opened_by, last_message_at, created_at, updated_at)
                values ($1, $2, $3, $4, $5, 'waiting_support', 'user', $6, $6, $6)
                returning number
                """, conn, tx);
            tCmd.Parameters.AddWithValue(ticketId);
            tCmd.Parameters.AddWithValue(caller.CompanyId);
            tCmd.Parameters.AddWithValue(caller.UserId);
            tCmd.Parameters.AddWithValue(req.Subject.Trim());
            tCmd.Parameters.AddWithValue(category);
            tCmd.Parameters.AddWithValue(now);
            var number = (long)(await tCmd.ExecuteScalarAsync(token) ?? 0L);

            await using var mCmd = new NpgsqlCommand("""
                insert into support_message (id, ticket_id, author, user_id, author_name, body, created_at)
                values ($1, $2, 'user', $3, $4, $5, $6)
                """, conn, tx);
            mCmd.Parameters.AddWithValue(msgId);
            mCmd.Parameters.AddWithValue(ticketId);
            mCmd.Parameters.AddWithValue(caller.UserId);
            mCmd.Parameters.AddWithValue(authorName);
            mCmd.Parameters.AddWithValue(req.Message.Trim());
            mCmd.Parameters.AddWithValue(now);
            await mCmd.ExecuteNonQueryAsync(token);

            var nowStr = FormatInstant(now);
            return new SupportTicketResponse(
                ticketId.ToString(),
                number,
                req.Subject.Trim(),
                category,
                "waiting_support",
                "user",
                nowStr,
                null,
                nowStr,
                [new SupportMessageResponse(msgId.ToString(), "user", authorName, req.Message.Trim(), nowStr)]);
        }, ct);

        return Results.Json(created, AppJsonContext.Default.SupportTicketResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> GetTicketAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var ticket = await db.ReadGlobalAsync(async (conn, token) =>
        {
            SupportTicketResponse? head = null;
            await using (var cmd = new NpgsqlCommand("""
                select id, number, subject, category, status, opened_by, last_message_at, closed_at, created_at
                from support_ticket
                where id = $1 and company_id = $2
                """, conn))
            {
                cmd.Parameters.AddWithValue(id);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                    head = ReadTicket(r);
            }

            if (head is null)
                throw ProblemException.NotFound("Chamado de suporte");

            var msgs = new List<SupportMessageResponse>();
            await using (var mCmd = new NpgsqlCommand("""
                select id, author, author_name, body, created_at
                from support_message
                where ticket_id = $1
                order by created_at asc
                """, conn))
            {
                mCmd.Parameters.AddWithValue(id);
                await using var r = await mCmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                {
                    msgs.Add(new SupportMessageResponse(
                        r.GetGuid(0).ToString(),
                        r.GetString(1),
                        r.GetString(2),
                        r.GetString(3),
                        FormatInstant(r.GetFieldValue<DateTimeOffset>(4))));
                }
            }

            return head with { Messages = msgs.ToArray() };
        }, ct);

        return Results.Json(ticket, AppJsonContext.Default.SupportTicketResponse);
    }

    private static async Task<IResult> ReplyTicketAsync(
        HttpContext ctx,
        Guid id,
        ReplySupportTicketRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var msg = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await using var chk = new NpgsqlCommand(
                "select status from support_ticket where id = $1 and company_id = $2 for update",
                conn, tx);
            chk.Parameters.AddWithValue(id);
            chk.Parameters.AddWithValue(caller.CompanyId);
            var statusObj = await chk.ExecuteScalarAsync(token);
            if (statusObj is null)
                throw ProblemException.NotFound("Chamado de suporte");
            if (string.Equals(statusObj.ToString(), "closed", StringComparison.Ordinal))
                throw ProblemException.Conflict("ticket_closed", "Não é possível responder a um chamado já fechado.");

            var now = DateTimeOffset.UtcNow;
            var msgId = Guid.CreateVersion7();
            var authorName = await ResolveUserNameAsync(conn, tx, caller.UserId, caller.Email, token);

            await using var ins = new NpgsqlCommand("""
                insert into support_message (id, ticket_id, author, user_id, author_name, body, created_at)
                values ($1, $2, 'user', $3, $4, $5, $6)
                """, conn, tx);
            ins.Parameters.AddWithValue(msgId);
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(caller.UserId);
            ins.Parameters.AddWithValue(authorName);
            ins.Parameters.AddWithValue(req.Body.Trim());
            ins.Parameters.AddWithValue(now);
            await ins.ExecuteNonQueryAsync(token);

            await using var upd = new NpgsqlCommand("""
                update support_ticket
                set status = 'waiting_support', last_message_at = $1, updated_at = $1
                where id = $2
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(token);

            return new SupportMessageResponse(msgId.ToString(), "user", authorName, req.Body.Trim(), FormatInstant(now));
        }, ct);

        return Results.Json(msg, AppJsonContext.Default.SupportMessageResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> CloseTicketAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                update support_ticket
                set status = 'closed', closed_at = $1, closed_by = $2, updated_at = $1
                where id = $3 and company_id = $4
                """, conn, tx);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(caller.UserId);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            var rows = await cmd.ExecuteNonQueryAsync(token);
            if (rows == 0)
                throw ProblemException.NotFound("Chamado de suporte");
            return true;
        }, ct);

        return Results.NoContent();
    }

    private static async Task<IResult> SubmitContactAsync(
        HttpContext ctx,
        CreateContactMessageRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var locale = (req.Locale ?? "pt-br").Trim().ToLowerInvariant();
        if (locale is not ("pt-br" or "en" or "es"))
            locale = "pt-br";

        var ip = ctx.Connection.RemoteIpAddress?.ToString();
        var id = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                insert into contact_message (
                    id, name, email, phone, subject, message, locale, status, ip, last_activity_at, created_at, updated_at)
                values ($1, $2, $3, $4, $5, $6, $7, 'open', $8, $9, $9, $9)
                returning number
                """, conn, tx);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(req.Name.Trim());
            cmd.Parameters.AddWithValue(req.Email.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue((object?)req.Phone?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue(req.Subject.Trim());
            cmd.Parameters.AddWithValue(req.Message.Trim());
            cmd.Parameters.AddWithValue(locale);
            cmd.Parameters.AddWithValue((object?)ip ?? DBNull.Value);
            cmd.Parameters.AddWithValue(now);
            var number = (long)(await cmd.ExecuteScalarAsync(token) ?? 0L);

            return new ContactMessageCreatedResponse(id.ToString(), number, "open", FormatInstant(now));
        }, ct);

        return Results.Json(created, AppJsonContext.Default.ContactMessageCreatedResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<string> ResolveUserNameAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string fallbackEmail, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select name from custom_user where id = $1", conn, tx);
        cmd.Parameters.AddWithValue(userId);
        var val = await cmd.ExecuteScalarAsync(ct) as string;
        return string.IsNullOrWhiteSpace(val) ? fallbackEmail : val;
    }

    private static SupportTicketResponse ReadTicket(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0).ToString(),
        Number: r.GetInt64(1),
        Subject: r.GetString(2),
        Category: r.GetString(3),
        Status: r.GetString(4),
        OpenedBy: r.GetString(5),
        LastMessageAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
        ClosedAt: r.IsDBNull(7) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
        CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(8)));

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
