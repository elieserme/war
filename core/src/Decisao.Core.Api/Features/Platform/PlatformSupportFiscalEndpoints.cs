using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const int MaxBodyLen = 10_000;
    private const int MaxSubjectLen = 200;
    private const int MaxFiles = 5;
    private const int MaxFilesBytes = 10 << 20;
    private const int ReopenDays = 7;
    private const string DefaultReplyMail = "info@decisao.net";
    private const string SaoPauloZone = "America/Sao_Paulo";

    private const string PayingSql = "(s.status in ('active', 'past_due') or (s.status = 'trialing' and s.last_paid_at is not null))";
    private const string EffectivePriceSql = """
        p.price * (1 - coalesce(case when s.discount_until is null or s.discount_until > now()
            then s.discount_percent end, 0) / 100)
        """;

    private static readonly Dictionary<string, string> TicketCategories = new(StringComparer.Ordinal)
    {
        ["question"] = "Dúvida",
        ["problem"] = "Problema",
        ["billing"] = "Cobrança",
        ["suggestion"] = "Sugestão"
    };

    private static readonly HashSet<string> ValidFiscalStatuses = new(StringComparer.Ordinal)
    {
        "pending", "authorized", "rejected", "error", "cancelling", "cancelled"
    };

    [GeneratedRegex("[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeFileNameRegex();

    public static void MapPlatformSupportFiscalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        // Contacts (5 ops)
        group.MapGet("/contacts", ListContactsAsync)
            .WithSummary("List website contact form messages (operator only)");

        group.MapGet("/contacts/{id:guid}", GetContactAsync)
            .WithSummary("Get contact message details and replies (operator only)");

        group.MapPost("/contacts/{id:guid}/close", CloseContactAsync)
            .WithSummary("Close a contact message (operator only)");

        group.MapPost("/contacts/{id:guid}/reopen", ReopenContactAsync)
            .WithSummary("Reopen a closed contact message (operator only)");

        group.MapPost("/contacts/{id:guid}/replies", ReplyContactAsync)
            .WithSummary("Reply to a contact message and email the sender (operator only)");

        // Support Tickets (5 ops)
        group.MapGet("/support/tickets", ListTicketsAsync)
            .WithSummary("List support tickets across all companies (operator only)");

        group.MapPost("/support/tickets", CreateTicketAsync)
            .WithSummary("Open a support ticket on behalf of an operator for a company user (operator only)");

        group.MapGet("/support/tickets/{id:guid}", GetTicketAsync)
            .WithSummary("Get support ticket details, messages, and attachments (operator only)");

        group.MapPost("/support/tickets/{id:guid}/close", CloseTicketAsync)
            .WithSummary("Close a support ticket and notify the user (operator only)");

        group.MapPost("/support/tickets/{id:guid}/messages", ReplyTicketAsync)
            .WithSummary("Reply to a support ticket as an operator (operator only)");

        // Platform Fiscal Settings & Documents (10 ops)
        group.MapGet("/fiscal/settings", GetFiscalSettingsAsync)
            .WithSummary("Get platform fiscal issuer settings for subscription NFS-e (operator only)");

        group.MapPut("/fiscal/settings", PutFiscalSettingsAsync)
            .WithSummary("Update platform fiscal issuer settings (operator only)");

        group.MapPut("/fiscal/certificate", PutFiscalCertificateAsync)
            .WithSummary("Upload and validate platform A1 digital certificate (multipart or JSON) (operator only)");

        group.MapDelete("/fiscal/certificate", DeleteFiscalCertificateAsync)
            .WithSummary("Remove platform A1 digital certificate (operator only)");

        group.MapGet("/fiscal-documents", ListFiscalDocumentsAsync)
            .WithSummary("List platform subscription NFS-e documents (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}", GetFiscalDocumentAsync)
            .WithSummary("Get platform fiscal document details (operator only)");

        group.MapPost("/fiscal-documents/{id:guid}/cancel", CancelFiscalDocumentAsync)
            .WithSummary("Cancel an authorized platform NFS-e document (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}/pdf", GetFiscalDocumentPdfAsync)
            .WithSummary("Get presigned URL for platform fiscal document PDF (operator only)");

        group.MapPost("/fiscal-documents/{id:guid}/refresh", RefreshFiscalDocumentAsync)
            .WithSummary("Refresh platform fiscal document status (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}/xml", GetFiscalDocumentXmlAsync)
            .WithSummary("Get presigned URL for platform fiscal document XML (operator only)");

        // Dashboard, Audit & Reports (3 ops)
        group.MapGet("/dashboard", GetDashboardAsync)
            .WithSummary("Get platform SaaS KPIs, MRR, revenue, trial conversion, and overdue metrics (operator only)");

        group.MapGet("/audit", ListAuditAsync)
            .WithSummary("List platform audit log entries (operator only)");

        group.MapGet("/reports/{name}", GetReportAsync)
            .WithSummary("Generate platform financial/operational report as JSON or CSV (operator only)");
    }

    // ==================== CONTACTS ====================

    private static async Task<IResult> ListContactsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var q = ctx.Request.Query["q"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(status))
            {
                if (status == "active")
                    where.Add("t.status <> 'closed'");
                else
                {
                    args.Add(status);
                    where.Add($"t.status = ${args.Count}");
                }
            }
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var pLike = args.Count;
                args.Add(q);
                var pExact = args.Count;
                where.Add($"(t.name ilike ${pLike} escape '\\' or t.email ilike ${pLike} escape '\\' or coalesce(t.phone, '') ilike ${pLike} escape '\\' or t.subject ilike ${pLike} escape '\\' or t.message ilike ${pLike} escape '\\' or t.number::text = ${pExact})");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from contact_message t {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select t.id, t.number, t.name, t.email, t.phone, t.subject, t.locale, t.status,
                       (select count(*) from contact_reply r where r.contact_id = t.id),
                       t.last_activity_at, t.replied_at, t.closed_at, t.created_at
                from contact_message t
                {whereSql}
                order by t.last_activity_at desc, t.number desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["number"] = r.GetInt64(1),
                    ["name"] = r.GetString(2),
                    ["email"] = r.GetString(3),
                    ["phone"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["subject"] = r.GetString(5),
                    ["locale"] = r.GetString(6),
                    ["status"] = r.GetString(7),
                    ["replyCount"] = r.GetInt64(8),
                    ["lastActivityAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(9)),
                    ["repliedAt"] = r.IsDBNull(10) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(10)),
                    ["closedAt"] = r.IsDBNull(11) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(12))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetContactAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> CloseContactAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select number, email, status from contact_message where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string email, status;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Mensagem de contato não encontrada.");
                number = r.GetInt64(0);
                email = r.GetString(1);
                status = r.GetString(2);
            }

            if (status == "closed")
                throw ProblemException.Conflict("contact_closed", "O contato já está encerrado.");

            await using var upd = new NpgsqlCommand("""
                update contact_message
                set status = 'closed', closed_at = $1, closed_by = $2, updated_at = $1
                where id = $3
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "contact.closed", "contact_message", id.ToString(),
                new JsonObject { ["number"] = number, ["email"] = email }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> ReopenContactAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select number, email, status, replied_at from contact_message where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string email, status;
            bool wasReplied;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Mensagem de contato não encontrada.");
                number = r.GetInt64(0);
                email = r.GetString(1);
                status = r.GetString(2);
                wasReplied = !r.IsDBNull(3);
            }

            if (status != "closed")
                throw ProblemException.Conflict("contact_not_closed", "O contato não está encerrado.");

            await using var upd = new NpgsqlCommand("""
                update contact_message
                set status = $1, closed_at = null, closed_by = null, updated_at = $2
                where id = $3
                """, conn, tx);
            upd.Parameters.AddWithValue(wasReplied ? "replied" : "open");
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "contact.reopened", "contact_message", id.ToString(),
                new JsonObject { ["number"] = number, ["email"] = email }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> ReplyContactAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var req = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var body = PlatformShared.GetString(req, "body");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "body", body, MaxBodyLen);
        errors.ThrowIfAny();

        var trimmed = body!.Trim();
        var replyMail = string.IsNullOrWhiteSpace(settings.SupportEmail) ? DefaultReplyMail : settings.SupportEmail.Trim();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select number, name, email, subject from contact_message where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string senderName, senderEmail, subject;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Mensagem de contato não encontrada.");
                number = r.GetInt64(0);
                senderName = r.GetString(1);
                senderEmail = r.GetString(2);
                subject = r.GetString(3);
            }

            await using var accCmd = new NpgsqlCommand("select name from platform_account where id = $1", conn, tx);
            accCmd.Parameters.AddWithValue(caller.AccountId);
            var authorName = await accCmd.ExecuteScalarAsync(tok) as string ?? caller.Email;

            await using var ins = new NpgsqlCommand("""
                insert into contact_reply (id, contact_id, account_id, author_name, body, created_at)
                values ($1, $2, $3, $4, $5, $6)
                """, conn, tx);
            ins.Parameters.AddWithValue(Guid.CreateVersion7());
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(caller.AccountId);
            ins.Parameters.AddWithValue(authorName);
            ins.Parameters.AddWithValue(trimmed);
            ins.Parameters.AddWithValue(now);
            await ins.ExecuteNonQueryAsync(tok);

            await using var upd = new NpgsqlCommand("""
                update contact_message
                set status = 'replied', replied_at = $1, last_activity_at = $1, closed_at = null, closed_by = null, updated_at = $1
                where id = $2
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.EnqueueMailAsync(conn, tx, null, senderEmail, "contact_reply", new JsonObject
            {
                ["number"] = number.ToString(CultureInfo.InvariantCulture),
                ["name"] = senderName,
                ["subject"] = subject,
                ["author"] = authorName,
                ["reply"] = trimmed,
                ["replyEmail"] = replyMail
            }, now, tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "contact.replied", "contact_message", id.ToString(),
                new JsonObject { ["number"] = number, ["email"] = senderEmail }, now, tok);
            return true;
        }, ct);

        ctx.Response.Headers.Location = "/v1/platform/contacts/" + id;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }

    private static async Task<JsonObject> LoadContactDetailAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        JsonObject? view = null;
        await using (var cmd = new NpgsqlCommand("""
            select id, number, name, email, phone, subject, message, locale, status, ip,
                   last_activity_at, replied_at, closed_at, created_at
            from contact_message
            where id = $1
            """, conn))
        {
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                view = new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["number"] = r.GetInt64(1),
                    ["name"] = r.GetString(2),
                    ["email"] = r.GetString(3),
                    ["phone"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["subject"] = r.GetString(5),
                    ["locale"] = r.GetString(7),
                    ["status"] = r.GetString(8),
                    ["replyCount"] = 0L,
                    ["lastActivityAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(10)),
                    ["repliedAt"] = r.IsDBNull(11) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
                    ["closedAt"] = r.IsDBNull(12) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(12)),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(13)),
                    ["message"] = r.GetString(6),
                    ["ip"] = r.IsDBNull(9) ? null : r.GetString(9)
                };
            }
        }

        if (view is null)
            throw ProblemException.NotFound("Mensagem de contato não encontrada.");

        var replies = new JsonArray();
        await using (var rCmd = new NpgsqlCommand("""
            select id, author_name, body, created_at
            from contact_reply
            where contact_id = $1
            order by created_at asc, id asc
            """, conn))
        {
            rCmd.Parameters.AddWithValue(id);
            await using var r = await rCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                replies.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["authorName"] = r.GetString(1),
                    ["body"] = r.GetString(2),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(3))
                });
            }
        }

        view["replyCount"] = (long)replies.Count;
        view["replies"] = replies;
        return view;
    }

    // ==================== SUPPORT TICKETS ====================

    private static async Task<IResult> ListTicketsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        return await QueryTicketsAsync(ctx, db, null, ct);
    }

    private static async Task<IResult> QueryTicketsAsync(HttpContext ctx, DbSession db, CallerContext? caller, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = caller?.CompanyId ?? ctx.Request.Query["companyId"].ToString().Trim().ToUpperInvariant();
        var category = ctx.Request.Query["category"].ToString().Trim();
        var q = ctx.Request.Query["q"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (caller is not null)
            {
                args.Add(caller.TenantId);
                where.Add($"t.tenant_id = ${args.Count}");
                args.Add(caller.CompanyUuid);
                where.Add($"t.company_uuid = ${args.Count}");
            }
            if (caller is not null && (!caller.Can("support.manage") || ctx.Request.Query["mine"] == "true"))
            {
                args.Add(caller.UserId);
                where.Add($"t.user_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(status))
            {
                if (status == "open")
                    where.Add("t.status <> 'closed'");
                else
                {
                    args.Add(status);
                    where.Add($"t.status = ${args.Count}");
                }
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(companyId);
                where.Add($"t.company_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(category))
            {
                args.Add(category);
                where.Add($"t.category = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var pLike = args.Count;
                args.Add(q.ToUpperInvariant());
                var pUpper = args.Count;
                args.Add(q);
                var pExact = args.Count;
                where.Add($"(t.subject ilike ${pLike} escape '\\' or c.trade_name ilike ${pLike} escape '\\' or c.legal_name ilike ${pLike} escape '\\' or t.company_id = ${pUpper} or t.number::text = ${pExact})");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from support_ticket t join company c on c.id = t.company_id and c.company_uuid = t.company_uuid {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select t.id, t.number, t.company_id, c.trade_name, t.user_id, u.name, u.email,
                       t.subject, t.category, t.status, t.opened_by, t.last_message_at,
                       (select m.author from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1),
                       (select count(*) from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id),
                       t.created_at, t.closed_at
                from support_ticket t
                join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                left join custom_user u on u.id = t.user_id
                {whereSql}
                order by t.last_message_at desc, t.number desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadTicketSummary(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> CreateTicketAsync(
        HttpContext ctx,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var msg = await ReadTicketInputAsync(ctx, opening: true, ct);

        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(msg.CompanyId))
            errors.Add("companyId", "não deve ser nulo");
        if (msg.UserId is null)
            errors.Add("userId", "não deve ser nulo");
        errors.ThrowIfAny();

        var (companyExists, userInCompany, userEmail, userName, companyName) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            string? cName = null;
            await using (var cCmd = new NpgsqlCommand("select trade_name from company where id = $1", conn))
            {
                cCmd.Parameters.AddWithValue(msg.CompanyId);
                cName = await cCmd.ExecuteScalarAsync(tok) as string;
            }
            if (cName is null)
                return (false, false, (string?)null, (string?)null, (string?)null);

            await using var uCmd = new NpgsqlCommand("""
                select u.email, u.name
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where uc.company_id = $1 and uc.user_id = $2
                """, conn);
            uCmd.Parameters.AddWithValue(msg.CompanyId);
            uCmd.Parameters.AddWithValue(msg.UserId!.Value);
            await using var r = await uCmd.ExecuteReaderAsync(tok);
            if (!await r.ReadAsync(tok))
                return (true, false, (string?)null, (string?)null, cName);

            return (true, true, r.GetString(0), r.GetString(1), cName);
        }, ct);

        if (!companyExists)
            throw ProblemException.Invalid("companyId", "empresa não encontrada");
        if (!userInCompany)
            throw ProblemException.Invalid("userId", "não é usuário da empresa");

        var ticketId = Guid.CreateVersion7();
        var storedFiles = await StoreTicketFilesAsync(storage, msg.CompanyId, ticketId, msg.Files, ct);

        try
        {
            await db.WriteGlobalAsync(async (conn, tx, tok) =>
            {
                var now = DateTimeOffset.UtcNow;
                await using var accCmd = new NpgsqlCommand("select name from platform_account where id = $1", conn, tx);
                accCmd.Parameters.AddWithValue(caller.AccountId);
                var authorName = await accCmd.ExecuteScalarAsync(tok) as string ?? caller.Email;

                await using var tCmd = new NpgsqlCommand("""
                    insert into support_ticket (
                        id, company_id, user_id, subject, category, status, opened_by, account_id,
                        last_message_at, created_at, updated_at)
                    values ($1, $2, $3, $4, $5, 'waiting_user', 'operator', $6, $7, $7, $7)
                    returning number
                    """, conn, tx);
                tCmd.Parameters.AddWithValue(ticketId);
                tCmd.Parameters.AddWithValue(msg.CompanyId);
                tCmd.Parameters.AddWithValue(msg.UserId!.Value);
                tCmd.Parameters.AddWithValue(msg.Subject.Trim());
                tCmd.Parameters.AddWithValue(msg.Category);
                tCmd.Parameters.AddWithValue(caller.AccountId);
                tCmd.Parameters.AddWithValue(now);
                var number = (long)(await tCmd.ExecuteScalarAsync(tok) ?? 0L);

                await InsertTicketMessageAsync(conn, tx, ticketId, "operator", null, caller.AccountId, authorName, msg.Body.Trim(), storedFiles, now, tok);

                if (!string.IsNullOrEmpty(userEmail))
                {
                    await PlatformShared.EnqueueMailAsync(conn, tx, msg.CompanyId, userEmail, "support_created",
                        BuildTicketMailPayload(number, companyName!, msg.Subject.Trim(), msg.Category, msg.Body.Trim(), userName ?? "",
                            $"{settings.WebUrl.TrimEnd('/')}/support/{ticketId}"), now, tok);
                }

                await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_opened", "support_ticket", ticketId.ToString(),
                    new JsonObject { ["number"] = number, ["company"] = msg.CompanyId, ["subject"] = msg.Subject.Trim() }, now, tok);
                return true;
            }, ct);
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, storedFiles);
            throw;
        }

        ctx.Response.Headers.Location = "/v1/platform/support/tickets/" + ticketId;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, ticketId, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }

    private static async Task<IResult> ReplyTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var msg = await ReadTicketInputAsync(ctx, opening: false, ct);

        var companyId = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("select company_id from support_ticket where id = $1", conn);
            cmd.Parameters.AddWithValue(id);
            return await cmd.ExecuteScalarAsync(tok) as string;
        }, ct) ?? throw ProblemException.NotFound("Chamado de suporte não encontrado.");

        var storedFiles = await StoreTicketFilesAsync(storage, companyId, id, msg.Files, ct);
        try
        {
            await db.WriteGlobalAsync(async (conn, tx, tok) =>
            {
                var now = DateTimeOffset.UtcNow;
                await using var sel = new NpgsqlCommand("""
                    select t.number, t.company_id, c.trade_name, t.subject, t.category, u.email, u.name
                    from support_ticket t
                    join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                    left join custom_user u on u.id = t.user_id
                    where t.id = $1
                    for update of t
                    """, conn, tx);
                sel.Parameters.AddWithValue(id);

                long number;
                string cId, cName, subject, category;
                string? uEmail, uName;
                await using (var r = await sel.ExecuteReaderAsync(tok))
                {
                    if (!await r.ReadAsync(tok))
                        throw ProblemException.NotFound("Chamado de suporte não encontrado.");
                    number = r.GetInt64(0);
                    cId = r.GetString(1);
                    cName = r.GetString(2);
                    subject = r.GetString(3);
                    category = r.GetString(4);
                    uEmail = r.IsDBNull(5) ? null : r.GetString(5);
                    uName = r.IsDBNull(6) ? null : r.GetString(6);
                }

                await using var accCmd = new NpgsqlCommand("select name from platform_account where id = $1", conn, tx);
                accCmd.Parameters.AddWithValue(caller.AccountId);
                var authorName = await accCmd.ExecuteScalarAsync(tok) as string ?? caller.Email;

                await using var upd = new NpgsqlCommand("""
                    update support_ticket
                    set status = 'waiting_user', closed_at = null, closed_by = null, last_message_at = $1, updated_at = $1
                    where id = $2
                    """, conn, tx);
                upd.Parameters.AddWithValue(now);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(tok);

                await InsertTicketMessageAsync(conn, tx, id, "operator", null, caller.AccountId, authorName, msg.Body.Trim(), storedFiles, now, tok);

                if (!string.IsNullOrEmpty(uEmail))
                {
                    await PlatformShared.EnqueueMailAsync(conn, tx, cId, uEmail, "support_reply",
                        BuildTicketMailPayload(number, cName, subject, category, msg.Body.Trim(), uName ?? "",
                            $"{settings.WebUrl.TrimEnd('/')}/support/{id}"), now, tok);
                }

                await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_replied", "support_ticket", id.ToString(),
                    new JsonObject { ["number"] = number, ["company"] = cId }, now, tok);
                return true;
            }, ct);
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, storedFiles);
            throw;
        }

        ctx.Response.Headers.Location = "/v1/platform/support/tickets/" + id;
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonCreated(detail);
    }

    private static async Task<IResult> CloseTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand("""
                select t.number, t.company_id, c.trade_name, t.subject, t.category, t.status, u.email, u.name
                from support_ticket t
                join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                left join custom_user u on u.id = t.user_id
                where t.id = $1
                for update of t
                """, conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string cId, cName, subject, category, status;
            string? uEmail, uName;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Chamado de suporte não encontrado.");
                number = r.GetInt64(0);
                cId = r.GetString(1);
                cName = r.GetString(2);
                subject = r.GetString(3);
                category = r.GetString(4);
                status = r.GetString(5);
                uEmail = r.IsDBNull(6) ? null : r.GetString(6);
                uName = r.IsDBNull(7) ? null : r.GetString(7);
            }

            if (status == "closed")
                throw ProblemException.Conflict("ticket_closed", "O chamado já está encerrado.");

            await using var upd = new NpgsqlCommand("""
                update support_ticket
                set status = 'closed', closed_at = $1, closed_by = $2, updated_at = $1
                where id = $3
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            if (!string.IsNullOrEmpty(uEmail))
            {
                await PlatformShared.EnqueueMailAsync(conn, tx, cId, uEmail, "support_closed",
                    BuildTicketMailPayload(number, cName, subject, category, "", uName ?? "",
                        $"{settings.WebUrl.TrimEnd('/')}/support/{id}"), now, tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "support.ticket_closed", "support_ticket", id.ToString(),
                new JsonObject { ["number"] = number, ["company"] = cId }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private sealed record SentTicketFile(string Name, byte[] Data);
    private sealed record StoredTicketFile(Guid Id, string Name, string ContentType, string Key, int Size);
    private sealed record TicketInput(string CompanyId, Guid? UserId, string Subject, string Category, string Body, List<SentTicketFile> Files);

    private static async Task<TicketInput> ReadTicketInputAsync(HttpContext ctx, bool opening, CancellationToken ct)
    {
        var companyId = string.Empty;
        Guid? userId = null;
        var subject = string.Empty;
        var category = string.Empty;
        var body = string.Empty;
        var files = new List<SentTicketFile>();

        var contentType = ctx.Request.ContentType ?? string.Empty;
        if (!contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            var json = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);
            if (json.Count == 0) throw ProblemException.Invalid("request", "Informe o chamado.");
            foreach (var field in new[] { "subject", "category", "body", "message" })
                if (json[field] is { } value && value.GetValueKind() != JsonValueKind.String)
                    throw ProblemException.BadRequest("Campo de texto inválido.");
            companyId = (PlatformShared.GetString(json, "companyId") ?? string.Empty).Trim().ToUpperInvariant();
            if (!PlatformShared.TryGetGuid(json, "userId", out userId))
                throw ProblemException.Invalid("userId", "deve ser um UUID");
            subject = PlatformShared.GetString(json, "subject") ?? string.Empty;
            category = (PlatformShared.GetString(json, "category") ?? string.Empty).Trim().ToLowerInvariant();
            body = PlatformShared.GetString(json, "body") ?? PlatformShared.GetString(json, "message") ?? string.Empty;
        }
        else
        {
            if (!MediaTypeHeaderValue.TryParse(contentType, out var media) ||
                HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 } boundary)
            {
                throw ProblemException.UnsupportedMediaType();
            }

            var reader = new MultipartReader(boundary, ctx.Request.Body);
            try
            {
                while (await reader.ReadNextSectionAsync(ct) is { } section)
                {
                    if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disp))
                        continue;

                    using var ms = new MemoryStream();
                    await section.Body.CopyToAsync(ms, ct);
                    var data = ms.ToArray();
                    var fieldName = HeaderUtilities.RemoveQuotes(disp.Name).Value ?? string.Empty;
                    switch (fieldName)
                    {
                        case "files" or "file":
                            var fileName = HeaderUtilities.RemoveQuotes(disp.FileNameStar).Value
                                ?? HeaderUtilities.RemoveQuotes(disp.FileName).Value
                                ?? "file";
                            files.Add(new SentTicketFile(fileName, data));
                            break;
                        case "companyId":
                            companyId = Encoding.UTF8.GetString(data).Trim().ToUpperInvariant();
                            break;
                        case "userId":
                            var rawUid = Encoding.UTF8.GetString(data).Trim();
                            if (rawUid.Length > 0)
                            {
                                if (Guid.TryParse(rawUid, out var parsed))
                                    userId = parsed;
                                else
                                    throw ProblemException.Invalid("userId", "deve ser um UUID");
                            }
                            break;
                        case "subject":
                            subject = Encoding.UTF8.GetString(data);
                            break;
                        case "category":
                            category = Encoding.UTF8.GetString(data).Trim().ToLowerInvariant();
                            break;
                        case "body" or "message":
                            body = Encoding.UTF8.GetString(data);
                            break;
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                throw ProblemException.BadRequest(ex.Message);
            }
        }

        var errors = new ValidationErrors();
        if (opening)
        {
            PlatformShared.CheckText(errors, "subject", subject, MaxSubjectLen);
            if (!TicketCategories.ContainsKey(category))
                errors.Add("category", "deve ser question, problem, billing ou suggestion");
        }
        PlatformShared.CheckText(errors, "body", body, MaxBodyLen);
        if (files.Count > MaxFiles)
            errors.Add("files", $"envie no máximo {MaxFiles} arquivos");
        errors.ThrowIfAny();

        return new TicketInput(companyId, userId, subject, category, body, files);
    }

    private static async Task<List<StoredTicketFile>> StoreTicketFilesAsync(
        IFileStorage storage,
        string companyId,
        Guid ticketId,
        List<SentTicketFile> files,
        CancellationToken ct)
    {
        var stored = new List<StoredTicketFile>();
        if (files.Count == 0)
            return stored;

        var totalBytes = 0;
        foreach (var f in files)
        {
            if (f.Data.Length == 0)
                throw ProblemException.Invalid($"files[{files.IndexOf(f)}]", "Arquivo vazio.");
            totalBytes += f.Data.Length;
            if (totalBytes > MaxFilesBytes)
                throw ProblemException.Invalid("files", "Os arquivos passam do limite de 10 MB.");
            if (DetectAttachmentMime(f.Data) is null)
                throw ProblemException.UnsupportedMediaType();
        }

        try
        {
            foreach (var f in files)
            {
                var fileId = Guid.CreateVersion7();
                var mime = DetectAttachmentMime(f.Data)!;
                var safeName = Path.GetFileName(f.Name.Replace('\\', '/')).Trim();
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "anexo";
                if (safeName.Length > 200) safeName = safeName[^200..];
                var key = $"{companyId}/support/{ticketId}/{fileId}_{UnsafeFileNameRegex().Replace(safeName, "_")}";
                await storage.PutAsync(key, f.Data, mime, "private, max-age=86400", ct);
                stored.Add(new StoredTicketFile(fileId, safeName, mime, key, f.Data.Length));
            }
            return stored;
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, stored);
            throw;
        }
    }

    private static async Task RemoveStoredFilesAsync(IFileStorage storage, List<StoredTicketFile> files)
    {
        foreach (var f in files)
        {
            try { await storage.DeleteAsync(f.Key); } catch { /* ignore cleanup error */ }
        }
    }

    private static string? DetectAttachmentMime(byte[] d)
    {
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A) return "image/png";
        if (d.Length >= 6 && (d.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || d.AsSpan(0, 6).SequenceEqual("GIF89a"u8))) return "image/gif";
        if (d.Length > 12 && d.AsSpan(0, 4).SequenceEqual("RIFF"u8) && d.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        if (d.Length >= 5 && d.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) return "application/pdf";
        return null;
    }

    private static async Task InsertTicketMessageAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid ticketId,
        string author,
        Guid? userId,
        Guid? accountId,
        string authorName,
        string body,
        List<StoredTicketFile> files,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var msgId = Guid.CreateVersion7();
        await using (var cmd = new NpgsqlCommand("""
            insert into support_message (id, ticket_id, author, user_id, account_id, author_name, body, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(msgId);
            cmd.Parameters.AddWithValue(ticketId);
            cmd.Parameters.AddWithValue(author);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)userId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)accountId ?? DBNull.Value });
            cmd.Parameters.AddWithValue(authorName);
            cmd.Parameters.AddWithValue(body);
            cmd.Parameters.AddWithValue(now);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var position = 0;
        foreach (var f in files)
        {
            await using var aCmd = new NpgsqlCommand("""
                insert into support_attachment (id, message_id, file_name, content_type, size_bytes, storage_key, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """, conn, tx);
            aCmd.Parameters.AddWithValue(f.Id);
            aCmd.Parameters.AddWithValue(msgId);
            aCmd.Parameters.AddWithValue(f.Name);
            aCmd.Parameters.AddWithValue(f.ContentType);
            aCmd.Parameters.AddWithValue(f.Size);
            aCmd.Parameters.AddWithValue(f.Key);
            aCmd.Parameters.AddWithValue(now.AddTicks(10 * position++));
            await aCmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static JsonObject BuildTicketMailPayload(
        long number,
        string companyName,
        string subject,
        string category,
        string body,
        string userName,
        string link)
    {
        var trimmed = body.Trim();
        var runes = trimmed.EnumerateRunes().ToList();
        var excerpt = runes.Count > 600 ? string.Concat(runes.Take(600).Select(r => r.ToString())) + "…" : trimmed;
        return new JsonObject
        {
            ["number"] = number.ToString(CultureInfo.InvariantCulture),
            ["company"] = companyName,
            ["subject"] = subject,
            ["category"] = TicketCategories.GetValueOrDefault(category, category),
            ["excerpt"] = excerpt,
            ["link"] = link,
            ["name"] = userName
        };
    }

    private static JsonObject ReadTicketSummary(NpgsqlDataReader r)
    {
        var closedAt = r.IsDBNull(15) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(15);
        JsonObject? userObj = r.IsDBNull(4) ? null : new JsonObject
        {
            ["id"] = r.GetGuid(4).ToString(),
            ["name"] = r.IsDBNull(5) ? null : r.GetString(5),
            ["email"] = r.IsDBNull(6) ? null : r.GetString(6)
        };

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["number"] = r.GetInt64(1),
            ["companyId"] = r.GetString(2),
            ["companyName"] = r.GetString(3),
            ["user"] = userObj,
            ["subject"] = r.GetString(7),
            ["category"] = r.GetString(8),
            ["status"] = r.GetString(9),
            ["openedBy"] = r.GetString(10),
            ["lastMessageAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
            ["lastAuthor"] = r.IsDBNull(12) ? null : r.GetString(12),
            ["messageCount"] = r.GetInt64(13),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(14)),
            ["closedAt"] = PlatformShared.FormatInstant(closedAt),
            ["reopenUntil"] = closedAt.HasValue ? PlatformShared.FormatInstant(closedAt.Value.AddDays(ReopenDays)) : null
        };
    }

    private static async Task<JsonObject> LoadTicketDetailAsync(
        NpgsqlConnection conn,
        IFileStorage storage,
        AppSettings settings,
        Guid id,
        CancellationToken ct, CallerContext? caller = null)
    {
        JsonObject? view = null;
        await using (var cmd = new NpgsqlCommand("""
            select t.id, t.number, t.company_id, c.trade_name, t.user_id, u.name, u.email,
                   t.subject, t.category, t.status, t.opened_by, t.last_message_at,
                   (select m.author from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1),
                   (select count(*) from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id),
                   t.created_at, t.closed_at
            from support_ticket t
            join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
            left join custom_user u on u.id = t.user_id
            where t.id = $1 and ($2::text is null or (t.company_id = $2 and t.tenant_id = public.core_tenant($2) and t.company_uuid = public.core_company($2)))
                and ($3::uuid is null or t.user_id = $3)
            """, conn))
        {
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)caller?.CompanyId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, caller is null || caller.Can("support.manage") ? DBNull.Value : (object)caller.UserId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                view = ReadTicketSummary(r);
        }

        if (view is null)
            throw ProblemException.NotFound("Chamado de suporte não encontrado.");

        var msgList = new List<(Guid MsgId, JsonObject Obj)>();
        await using (var mCmd = new NpgsqlCommand("""
            select id, author, author_name, body, created_at
            from support_message
            where ticket_id = $1 and ($2::uuid is null or (tenant_id = $3 and company_uuid = $2))
            order by created_at asc, id asc
            """, conn))
        {
            mCmd.Parameters.AddWithValue(id);
            mCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.CompanyUuid ?? DBNull.Value);
            mCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.TenantId ?? DBNull.Value);
            await using var r = await mCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var mid = r.GetGuid(0);
                msgList.Add((mid, new JsonObject
                {
                    ["id"] = mid.ToString(),
                    ["author"] = r.GetString(1),
                    ["authorName"] = r.GetString(2),
                    ["body"] = r.GetString(3),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(4)),
                    ["attachments"] = new JsonArray()
                }));
            }
        }

        if (msgList.Count > 0)
        {
            var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
            var msgMap = msgList.ToDictionary(x => x.MsgId, x => (JsonArray)x.Obj["attachments"]!);
            await using var aCmd = new NpgsqlCommand("""
                select id, message_id, file_name, content_type, size_bytes, storage_key
                from support_attachment
                where message_id = any($1) and ($2::uuid is null or (tenant_id = $3 and company_uuid = $2))
                order by created_at asc, id asc
                """, conn);
            aCmd.Parameters.AddWithValue(msgMap.Keys.ToArray());
            aCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.CompanyUuid ?? DBNull.Value);
            aCmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.TenantId ?? DBNull.Value);
            await using var r = await aCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var mid = r.GetGuid(1);
                if (msgMap.TryGetValue(mid, out var arr))
                {
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["fileName"] = r.GetString(2),
                        ["contentType"] = r.GetString(3),
                        ["size"] = r.GetInt32(4),
                        ["url"] = storage.GetUrl(r.GetString(5), ttl)
                    });
                }
            }
        }

        var messagesArr = new JsonArray();
        foreach (var item in msgList) messagesArr.Add((JsonNode)item.Obj);
        view["messages"] = messagesArr;
        return view;
    }

    // ==================== PLATFORM FISCAL ====================

    private static async Task<IResult> GetFiscalSettingsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync(PlatformFiscalLogic.LoadSettingsViewAsync, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> PutFiscalSettingsAsync(
        HttpContext ctx,
        DbSession db,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var view = await PlatformFiscalLogic.UpdateSettingsAsync(db, nfse, caller, body, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> PutFiscalCertificateAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        byte[] pfxBytes;
        string? password;

        var contentType = ctx.Request.ContentType ?? string.Empty;
        if (contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            if (!MediaTypeHeaderValue.TryParse(contentType, out var media) ||
                HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 } boundary)
            {
                throw ProblemException.UnsupportedMediaType();
            }

            byte[]? fileData = null;
            password = null;
            var reader = new MultipartReader(boundary, ctx.Request.Body);
            try
            {
                while (await reader.ReadNextSectionAsync(ct) is { } section)
                {
                    if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disp))
                        continue;
                    using var ms = new MemoryStream();
                    await section.Body.CopyToAsync(ms, ct);
                    var data = ms.ToArray();
                    var name = HeaderUtilities.RemoveQuotes(disp.Name).Value ?? string.Empty;
                    if (name == "file")
                        fileData = data;
                    else if (name == "password")
                        password = Encoding.UTF8.GetString(data);
                }
            }
            catch (InvalidDataException ex)
            {
                throw ProblemException.BadRequest(ex.Message);
            }

            if (fileData is null || fileData.Length == 0)
                throw ProblemException.Invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.");
            pfxBytes = fileData;
        }
        else
        {
            var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
            var b64 = PlatformShared.GetString(body, "pfxBase64");
            password = PlatformShared.GetString(body, "password");
            if (string.IsNullOrWhiteSpace(b64))
                throw ProblemException.Invalid("pfxBase64", "Certificado em base64 obrigatório.");
            try
            {
                pfxBytes = Convert.FromBase64String(b64.Trim());
            }
            catch
            {
                throw ProblemException.Invalid("pfxBase64", "Certificado em base64 inválido.");
            }
        }

        if (string.IsNullOrWhiteSpace(password))
            throw ProblemException.Invalid("password", "Informe a senha do certificado.");

        var summary = LocalNfseService.InspectCertificate(pfxBytes, password);

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var current = await PlatformFiscalLogic.LockSettingsAsync(conn, tx, tok);
            if (!string.IsNullOrEmpty(current.Cnpj) && !string.IsNullOrEmpty(summary.Cnpj) &&
                !string.Equals(current.Cnpj, summary.Cnpj, StringComparison.Ordinal))
            {
                throw ProblemException.Invalid("file", "O CNPJ do certificado não confere com o CNPJ configurado.");
            }

            var vaultJson = JsonSerializer.Serialize(
                new SealedCertificatePayload(Convert.ToBase64String(pfxBytes), password),
                AppJsonContext.Default.SealedCertificatePayload);
            await storage.PutAsync(
                PlatformFiscalLogic.CertificateStorageKey,
                Encoding.UTF8.GetBytes(sealer.SealString(vaultJson)),
                "application/octet-stream",
                "no-store",
                tok);

            var validFrom = DateTimeOffset.Parse(summary.ValidFrom!, CultureInfo.InvariantCulture);
            var validUntil = DateTimeOffset.Parse(summary.ValidUntil!, CultureInfo.InvariantCulture);

            await using var upd = new NpgsqlCommand("""
                update platform_fiscal_settings
                set certificate_subject = $1,
                    certificate_cnpj = $2,
                    certificate_issuer = $3,
                    certificate_serial = $4,
                    certificate_thumbprint = $5,
                    certificate_valid_from = $6,
                    certificate_valid_until = $7,
                    certificate_uploaded_at = $8,
                    certificate_uploaded_by = $9,
                    updated_at = $8,
                    updated_by = $9
                where id = 1
                """, conn, tx);
            upd.Parameters.AddWithValue((object?)summary.Subject ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)summary.Cnpj ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)summary.Issuer ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)summary.Serial ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)summary.Thumbprint ?? DBNull.Value);
            upd.Parameters.AddWithValue(validFrom);
            upd.Parameters.AddWithValue(validUntil);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.certificate_uploaded", "platform_fiscal_settings", "1",
                new JsonObject
                {
                    ["validUntil"] = PlatformShared.FormatInstant(validUntil),
                    ["serialNumber"] = summary.Serial
                }, now, tok);
            return true;
        }, ct);

        var view = await db.ReadGlobalAsync(PlatformFiscalLogic.LoadSettingsViewAsync, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> DeleteFiscalCertificateAsync(
        HttpContext ctx,
        DbSession db,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await PlatformFiscalLogic.LockSettingsAsync(conn, tx, tok);

            await using var upd = new NpgsqlCommand("""
                update platform_fiscal_settings
                set certificate_subject = null,
                    certificate_cnpj = null,
                    certificate_issuer = null,
                    certificate_serial = null,
                    certificate_thumbprint = null,
                    certificate_valid_from = null,
                    certificate_valid_until = null,
                    certificate_uploaded_at = null,
                    certificate_uploaded_by = null,
                    updated_at = $1,
                    updated_by = $2
                where id = 1
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.certificate_removed", "platform_fiscal_settings", "1", null, now, tok);
            return true;
        }, ct);

        await storage.DeleteAsync(PlatformFiscalLogic.CertificateStorageKey, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListFiscalDocumentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = ctx.Request.Query["companyId"].ToString().Trim();
        var invoiceIdRaw = ctx.Request.Query["invoiceId"].ToString().Trim();

        if (!string.IsNullOrEmpty(status) && !ValidFiscalStatuses.Contains(status))
            throw ProblemException.Invalid("status", "Valor inválido.");

        Guid? invoiceId = null;
        if (!string.IsNullOrEmpty(invoiceIdRaw))
        {
            if (!Guid.TryParse(invoiceIdRaw, out var parsed))
                throw ProblemException.Invalid("invoiceId", "UUID inválido.");
            invoiceId = parsed;
        }

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(DocumentValidator.NormalizeCnpj(companyId));
                where.Add($"company_id = ${args.Count}");
            }
            if (invoiceId.HasValue)
            {
                args.Add(invoiceId.Value);
                where.Add($"invoice_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from platform_fiscal_document {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select id, company_id, invoice_id, invoice_number, kind, environment, status, series, number,
                       access_key, verification_code, link_url, customer_name, amount, messages::text,
                       issued_at, authorized_at, cancel_reason, cancelled_at, created_at
                from platform_fiscal_document
                {whereSql}
                order by created_at desc, id desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)PlatformFiscalLogic.ReadDocumentView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetFiscalDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync((conn, tok) => PlatformFiscalLogic.LoadDocumentViewAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> CancelFiscalDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = (PlatformShared.GetString(body, "reason") ?? string.Empty).Trim();
        var code = (PlatformShared.GetString(body, "code") ?? string.Empty).Trim();

        var errors = new ValidationErrors();
        var reasonLen = reason.EnumerateRunes().Count();
        if (reasonLen is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");
        if (code.EnumerateRunes().Count() > 10)
            errors.Add("code", "Até 10 caracteres.");
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select status, invoice_id from platform_fiscal_document where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            string status;
            Guid invoiceId;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Documento fiscal não encontrado.");
                status = r.GetString(0);
                invoiceId = r.GetGuid(1);
            }

            if (status != "authorized")
                throw ProblemException.Conflict("invalid_status", "Somente uma nota autorizada pode ser cancelada.");

            await using var upd = new NpgsqlCommand("""
                update platform_fiscal_document
                set status = 'cancelled',
                    cancel_reason = $1,
                    cancel_requested_at = $2,
                    cancelled_at = $2,
                    next_check_at = null,
                    updated_at = $2,
                    updated_by = $3
                where id = $4
                """, conn, tx);
            upd.Parameters.AddWithValue(reason);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.invoice_nfse_cancelled", "invoice", invoiceId.ToString(),
                new JsonObject { ["document"] = id.ToString(), ["reason"] = reason }, now, tok);
            return true;
        }, ct);

        var view = await db.ReadGlobalAsync((conn, tok) => PlatformFiscalLogic.LoadDocumentViewAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> RefreshFiscalDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await PlatformFiscalLogic.RefreshDocumentAsync(db, sealer, storage, nfse, caller, id, ct);
        return PlatformShared.JsonOk(view);
    }

    private static Task<IResult> GetFiscalDocumentPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetFiscalDocumentFileCoreAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetFiscalDocumentXmlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetFiscalDocumentFileCoreAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetFiscalDocumentFileCoreAsync(
        HttpContext ctx,
        Guid id,
        string kind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);

        var doc = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select d.id, d.kind, d.status, d.number, d.invoice_number, d.customer_name, d.amount,
                       d.xml_path, d.pdf_path, s.legal_name, s.cnpj
                from platform_fiscal_document d
                left join platform_fiscal_settings s on s.id = 1
                where d.id = $1
                """, conn);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.NotFound("Documento fiscal não encontrado.");

            return (
                Id: r.GetGuid(0),
                DocKind: r.GetString(1),
                Status: r.GetString(2),
                Number: r.IsDBNull(3) ? null : r.GetString(3),
                InvoiceNumber: r.GetInt64(4),
                CustomerName: r.IsDBNull(5) ? "Tomador" : r.GetString(5),
                Amount: r.GetDecimal(6),
                XmlPath: r.IsDBNull(7) ? null : r.GetString(7),
                PdfPath: r.IsDBNull(8) ? null : r.GetString(8),
                ProviderName: r.IsDBNull(9) ? "decisao.net" : r.GetString(9),
                ProviderCnpj: r.IsDBNull(10) ? "00000000000000" : r.GetString(10));
        }, ct);

        if (doc.Status is not ("authorized" or "cancelling" or "cancelled"))
            throw ProblemException.Conflict("invalid_status", "Somente documentos autorizados ou cancelados possuem arquivo para download.");

        var path = kind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (kind == "pdf")
            {
                var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                    Number: doc.Number ?? doc.InvoiceNumber.ToString(CultureInfo.InvariantCulture),
                    ProviderName: doc.ProviderName,
                    ProviderCnpj: doc.ProviderCnpj,
                    CustomerName: doc.CustomerName,
                    ServiceDescription: $"Fatura {doc.InvoiceNumber} — {PlatformFiscalLogic.DefaultDescription}",
                    Amount: doc.Amount), ct);

                path = $"platform/fiscal/{doc.DocKind}/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);
                await db.WriteGlobalAsync(async (conn, tx, tok) =>
                {
                    await using var upd = new NpgsqlCommand("update platform_fiscal_document set pdf_path = $1 where id = $2", conn, tx);
                    upd.Parameters.AddWithValue(path);
                    upd.Parameters.AddWithValue(doc.Id);
                    await upd.ExecuteNonQueryAsync(tok);
                    return true;
                }, ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do documento fiscal não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var label = doc.Number ?? $"Fatura-{doc.InvoiceNumber}";
        return PlatformShared.JsonOk(new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{doc.DocKind}-{label}.{kind}"
        });
    }

    // ==================== DASHBOARD, AUDIT & REPORTS ====================

    private static async Task<IResult> GetDashboardAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var start = PlatformShared.SaoPauloThisMonth();
        var monthParam = ctx.Request.Query["month"].ToString().Trim();
        if (monthParam.Length > 0 && !PlatformShared.TryParseMonth(monthParam, out start))
            throw ProblemException.Invalid("month", "Use AAAA-MM.");

        var end = PlatformShared.AddSaoPauloMonths(start, 1);

        var result = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var view = new JsonObject { ["month"] = PlatformShared.MonthText(start) };

            await using (var cmd = new NpgsqlCommand("""
                select count(*),
                       count(*) filter (where c.status = 'suspended'),
                       count(*) filter (where s.company_id is null),
                       count(*) filter (where s.status = 'trialing'),
                       count(*) filter (where s.status = 'active'),
                       count(*) filter (where s.status = 'past_due'),
                       count(*) filter (where s.status = 'read_only'),
                       count(*) filter (where s.status = 'canceled')
                from company c
                left join subscription s on s.tenant_id = c.tenant_id
                """, conn))
            {
                await using var r = await cmd.ExecuteReaderAsync(tok);
                await r.ReadAsync(tok);
                view["companies"] = new JsonObject
                {
                    ["total"] = r.GetInt64(0),
                    ["blocked"] = r.GetInt64(1),
                    ["withoutSubscription"] = r.GetInt64(2),
                    ["trialing"] = r.GetInt64(3),
                    ["active"] = r.GetInt64(4),
                    ["pastDue"] = r.GetInt64(5),
                    ["readOnly"] = r.GetInt64(6),
                    ["canceled"] = r.GetInt64(7)
                };
            }

            await using (var cmd = new NpgsqlCommand($"""
                select coalesce(sum({EffectivePriceSql}), 0), count(*)
                from subscription s
                join plan p on p.id = s.plan_id
                where {PayingSql}
                """, conn))
            {
                await using var r = await cmd.ExecuteReaderAsync(tok);
                await r.ReadAsync(tok);
                view["mrr"] = PlatformShared.FormatMoney(r.GetDecimal(0));
                view["payingCompanies"] = r.GetInt64(1);
            }

            await using (var cmd = new NpgsqlCommand("""
                select
                    coalesce((select sum(paid_amount) from invoice where paid_at >= $1 and paid_at < $2), 0),
                    coalesce((select sum(amount) from invoice_refund where created_at >= $1 and created_at < $2), 0),
                    coalesce((select sum(amount) from partner_commission where created_at >= $1 and created_at < $2), 0)
                """, conn))
            {
                cmd.Parameters.AddWithValue(start);
                cmd.Parameters.AddWithValue(end);
                await using var r = await cmd.ExecuteReaderAsync(tok);
                await r.ReadAsync(tok);
                var received = r.GetDecimal(0);
                var refunded = r.GetDecimal(1);
                var commissions = r.GetDecimal(2);
                view["revenue"] = new JsonObject
                {
                    ["received"] = PlatformShared.FormatMoney(received),
                    ["refunded"] = PlatformShared.FormatMoney(refunded),
                    ["net"] = PlatformShared.FormatMoney(received - refunded),
                    ["commissions"] = PlatformShared.FormatMoney(commissions)
                };
            }

            await using (var cmd = new NpgsqlCommand("""
                select
                    (select count(*) from company where created_at >= $1 and created_at < $2),
                    (select count(*) from subscription where trial_ends_at >= $1 and trial_ends_at < least($2, now())),
                    (select count(*) from subscription s
                     where s.trial_ends_at >= $1 and s.trial_ends_at < least($2, now())
                       and exists (select 1 from invoice i where i.company_id = s.company_id and i.paid_amount > 0)),
                    (select count(*) from company_deletion where deleted_at >= $1 and deleted_at < $2)
                    + (select count(*) from subscription where status = 'canceled' and updated_at >= $1 and updated_at < $2)
                """, conn))
            {
                cmd.Parameters.AddWithValue(start);
                cmd.Parameters.AddWithValue(end);
                await using var r = await cmd.ExecuteReaderAsync(tok);
                await r.ReadAsync(tok);
                var signups = r.GetInt64(0);
                var ended = r.GetInt64(1);
                var converted = r.GetInt64(2);
                var cancellations = r.GetInt64(3);
                view["signups"] = signups;
                view["trialConversion"] = new JsonObject
                {
                    ["ended"] = ended,
                    ["converted"] = converted,
                    ["rate"] = ended > 0 ? PlatformShared.FormatMoney(converted * 100m / ended) : null
                };
                view["cancellations"] = cancellations;
            }

            await using (var cmd = new NpgsqlCommand("""
                select count(distinct company_id), coalesce(sum(total), 0)
                from invoice
                where status = 'open' and due_at < now()
                """, conn))
            {
                await using var r = await cmd.ExecuteReaderAsync(tok);
                await r.ReadAsync(tok);
                view["overdue"] = new JsonObject
                {
                    ["companies"] = r.GetInt64(0),
                    ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(1))
                };
            }

            return view;
        }, ct);

        return PlatformShared.JsonOk(result);
    }

    private static async Task<IResult> ListAuditAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var accountRaw = ctx.Request.Query["accountId"].ToString().Trim();
        var targetType = ctx.Request.Query["targetType"].ToString().Trim();
        var targetId = ctx.Request.Query["targetId"].ToString().Trim();

        Guid? accountId = null;
        if (!string.IsNullOrEmpty(accountRaw))
        {
            if (!Guid.TryParse(accountRaw, out var parsed))
                throw ProblemException.Invalid("accountId", "UUID inválido.");
            accountId = parsed;
        }

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (accountId.HasValue)
            {
                args.Add(accountId.Value);
                where.Add($"l.account_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(targetType))
            {
                args.Add(targetType);
                where.Add($"l.target_type = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(targetId))
            {
                args.Add(targetId);
                where.Add($"l.target_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from platform_audit l {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select l.id, l.account_id, a.name, a.email, l.action, l.target_type, l.target_id, l.data::text, l.ip, l.created_at
                from platform_audit l
                left join platform_account a on a.id = l.account_id
                {whereSql}
                order by l.created_at desc, l.id desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
            {
                JsonNode? dataNode = null;
                if (!r.IsDBNull(7))
                {
                    try { dataNode = JsonNode.Parse(r.GetString(7)); } catch { dataNode = new JsonObject(); }
                }

                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["accountId"] = r.IsDBNull(1) ? null : r.GetGuid(1).ToString(),
                    ["accountName"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["accountEmail"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["action"] = r.GetString(4),
                    ["targetType"] = r.IsDBNull(5) ? null : r.GetString(5),
                    ["targetId"] = r.IsDBNull(6) ? null : r.GetString(6),
                    ["data"] = dataNode ?? new JsonObject(),
                    ["ip"] = r.IsDBNull(8) ? null : r.GetString(8),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(9))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private sealed record PlatformReportCol(string Key, string Label, string Kind);
    private sealed record PlatformReportDef(string Title, bool Ranged, bool Totals, PlatformReportCol[] Columns, string Sql);

    private const string MonthsSeriesSql = $"""
        select generate_series(($1::timestamptz at time zone '{SaoPauloZone}'),
            ($2::timestamptz at time zone '{SaoPauloZone}') - interval '1 month', interval '1 month') as m
        """;

    private static readonly Dictionary<string, PlatformReportDef> ReportDefs = new(StringComparer.Ordinal)
    {
        ["revenue"] = new("Receita por mês", true, true,
        [
            new("month", "Mês", "month"), new("invoiced", "Faturado", "money"), new("received", "Recebido", "money"),
            new("refunded", "Reembolsado", "money"), new("net", "Líquido", "money"), new("commissions", "Comissões", "money"),
            new("payingCompanies", "Empresas pagantes", "integer")
        ], $"""
            with months as ({MonthsSeriesSql})
            select to_char(m, 'YYYY-MM'),
                   coalesce((select sum(total) from invoice i where i.status <> 'void'
                       and date_trunc('month', i.period_start at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m), 0)
                       - coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(amount) from partner_commission c where date_trunc('month', c.created_at at time zone '{SaoPauloZone}') = m), 0),
                   (select count(distinct company_id) from invoice i where i.paid_amount > 0
                       and date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m)
            from months order by m
            """),
        ["mrr"] = new("MRR por mês", true, false,
        [
            new("month", "Mês", "month"), new("mrr", "MRR", "money"), new("companies", "Empresas", "integer"),
            new("averageTicket", "Tíquete médio", "money")
        ], $"""
            with months as ({MonthsSeriesSql}),
            paid as (select date_trunc('month', i.period_start at time zone '{SaoPauloZone}') as m, i.company_id,
                i.amount - i.discount as value from invoice i where i.status = 'paid')
            select to_char(months.m, 'YYYY-MM'), coalesce(sum(paid.value), 0), count(distinct paid.company_id),
                   coalesce(round(sum(paid.value) / nullif(count(distinct paid.company_id), 0), 2), 0)
            from months left join paid on paid.m = months.m group by months.m order by months.m
            """),
        ["plans"] = new("Por plano", true, true,
        [
            new("plan", "Plano", "text"), new("price", "Preço", "money"), new("trialing", "Em teste", "integer"),
            new("paying", "Pagantes", "integer"), new("readOnly", "Só leitura", "integer"), new("mrr", "MRR", "money"),
            new("received", "Recebido no período", "money")
        ], $"""
            select p.name, p.price,
                   count(s.company_id) filter (where s.status = 'trialing' and s.last_paid_at is null),
                   count(s.company_id) filter (where {PayingSql}),
                   count(s.company_id) filter (where s.status = 'read_only'),
                   coalesce(sum({EffectivePriceSql}) filter (where {PayingSql}), 0),
                   coalesce((select sum(i.paid_amount) from invoice i where i.plan_id = p.id and i.paid_at >= $1 and i.paid_at < $2), 0)
            from plan p left join subscription s on s.plan_id = p.id
            group by p.id order by p.active desc, p.sort_order, p.price, p.name
            """),
        ["partners"] = new("Por parceiro", true, true,
        [
            new("partner", "Parceiro", "text"), new("referralCode", "Código", "text"), new("companies", "Empresas", "integer"),
            new("revenue", "Receita líquida das empresas", "money"), new("commissions", "Comissões", "money"),
            new("paidOut", "Repassado", "money"), new("balance", "A pagar (hoje)", "money")
        ], $"""
            select pp.name, pp.referral_code, (select count(*) from subscription s where s.partner_id = pp.id),
                   coalesce((select sum(base) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                   coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                   coalesce((select sum(amount) from partner_payout o where o.partner_id = pp.id
                       and o.paid_at >= ($1::timestamptz at time zone '{SaoPauloZone}')::date
                       and o.paid_at < ($2::timestamptz at time zone '{SaoPauloZone}')::date), 0),
                   coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.payout_id is null), 0)
            from platform_partner pp order by 5 desc, pp.name
            """),
        ["overdue"] = new("Inadimplência", false, true,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("invoice", "Fatura", "integer"),
            new("dueAt", "Vencimento", "instant"), new("days", "Dias em atraso", "integer"), new("total", "Valor", "money"),
            new("subscriptionStatus", "Assinatura", "text")
        ], $"""
            select i.company_name, i.company_id, i.number, i.due_at,
                   (now() at time zone '{SaoPauloZone}')::date - (i.due_at at time zone '{SaoPauloZone}')::date,
                   i.total, coalesce(s.status, '')
            from invoice i left join subscription s on s.company_id = i.company_id
            where i.status = 'open' and i.due_at < now() order by i.due_at, i.number
            """),
        ["cancellations"] = new("Cancelamentos", true, false,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("at", "Quando", "instant"),
            new("kind", "Como", "text"), new("lastPaidAt", "Último pagamento", "instant")
        ], """
            select trade_name, company_id, deleted_at, 'Excluída por inatividade',
                   (select max(paid_at) from invoice i where i.company_id = d.company_id)
            from company_deletion d where deleted_at >= $1 and deleted_at < $2
            union all
            select c.trade_name, s.company_id, s.updated_at, 'Assinatura cancelada', s.last_paid_at
            from subscription s join company c on c.id = s.company_id
            where s.status = 'canceled' and s.updated_at >= $1 and s.updated_at < $2
            order by 3 desc
            """)
    };

    private static async Task<IResult> GetReportAsync(HttpContext ctx, string name, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        if (!ReportDefs.TryGetValue(name, out var report))
            throw ProblemException.NotFound("Relatório não encontrado.");

        var to = PlatformShared.SaoPauloThisMonth();
        var toParam = ctx.Request.Query["to"].ToString().Trim();
        if (toParam.Length > 0 && !PlatformShared.TryParseMonth(toParam, out to))
            throw ProblemException.Invalid("to", "Use AAAA-MM.");

        var from = PlatformShared.AddSaoPauloMonths(to, -11);
        var fromParam = ctx.Request.Query["from"].ToString().Trim();
        if (fromParam.Length > 0 && !PlatformShared.TryParseMonth(fromParam, out from))
            throw ProblemException.Invalid("from", "Use AAAA-MM.");

        if (from > to)
            throw ProblemException.Invalid("from", "O início vem antes do fim.");
        if (to - from > TimeSpan.FromDays(36 * 31))
            throw ProblemException.Invalid("from", "No máximo 36 meses.");

        var cols = report.Columns;
        var sums = new decimal[cols.Length];
        var rows = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand(report.Sql, conn);
            if (report.Ranged)
            {
                cmd.Parameters.AddWithValue(from);
                cmd.Parameters.AddWithValue(PlatformShared.AddSaoPauloMonths(to, 1));
            }

            var list = new List<JsonObject>();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
            {
                var rowObj = new JsonObject();
                for (var i = 0; i < cols.Length; i++)
                {
                    if (await r.IsDBNullAsync(i, tok))
                    {
                        rowObj[cols[i].Key] = null;
                        continue;
                    }

                    switch (cols[i].Kind)
                    {
                        case "money" or "percent":
                            var dec = Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);
                            sums[i] += dec;
                            rowObj[cols[i].Key] = PlatformShared.FormatMoney(dec);
                            break;
                        case "integer":
                            var num = Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
                            sums[i] += num;
                            rowObj[cols[i].Key] = num;
                            break;
                        case "instant":
                            var val = r.GetValue(i);
                            DateTimeOffset dto = val is DateTimeOffset d1
                                ? d1
                                : new DateTimeOffset(DateTime.SpecifyKind((DateTime)val, DateTimeKind.Utc));
                            rowObj[cols[i].Key] = PlatformShared.FormatInstant(dto);
                            break;
                        default:
                            rowObj[cols[i].Key] = Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
                            break;
                    }
                }
                list.Add(rowObj);
            }
            return list;
        }, ct);

        JsonObject? totals = null;
        if (report.Totals)
        {
            totals = new JsonObject();
            for (var i = 0; i < cols.Length; i++)
            {
                totals[cols[i].Key] = cols[i] switch
                {
                    { Kind: "money", Key: not "price" } => PlatformShared.FormatMoney(sums[i]),
                    { Kind: "integer", Key: not ("invoice" or "days") } => (long)sums[i],
                    _ => null
                };
            }
        }

        var isCsv = string.Equals(ctx.Request.Query["format"].ToString(), "csv", StringComparison.OrdinalIgnoreCase) ||
                    ctx.Request.Headers.Accept.ToString().Contains("text/csv", StringComparison.OrdinalIgnoreCase);

        if (isCsv)
        {
            var sb = new StringBuilder("\uFEFF");
            AppendCsvLine(sb, cols.Select(c => c.Label));
            foreach (var row in rows)
                AppendCsvLine(sb, cols.Select(c => FormatCsvCell(c.Kind, row[c.Key])));
            if (totals is not null)
            {
                totals[cols[0].Key] = "Total";
                AppendCsvLine(sb, cols.Select(c => FormatCsvCell(c.Kind, totals[c.Key])));
            }

            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"plataforma-{name}-{PlatformShared.SaoPauloToday():yyyy-MM-dd}.csv\"";
            return Results.Text(sb.ToString(), "text/csv; charset=utf-8");
        }

        var colsArr = new JsonArray();
        foreach (var c in cols)
        {
            colsArr.Add((JsonNode)new JsonObject
            {
                ["key"] = c.Key,
                ["label"] = c.Label,
                ["type"] = c.Kind
            });
        }

        var rowsArr = new JsonArray();
        foreach (var row in rows) rowsArr.Add((JsonNode)row);

        var response = new JsonObject
        {
            ["name"] = name,
            ["title"] = report.Title,
            ["columns"] = colsArr,
            ["rows"] = rowsArr,
            ["totals"] = totals,
            ["from"] = report.Ranged ? PlatformShared.MonthText(from) : null,
            ["to"] = report.Ranged ? PlatformShared.MonthText(to) : null
        };
        return PlatformShared.JsonOk(response);
    }

    private static string FormatCsvCell(string kind, JsonNode? value)
    {
        if (value is null) return string.Empty;
        if (value.GetValueKind() != JsonValueKind.String) return value.ToJsonString();
        var text = value.GetValue<string>();
        return kind switch
        {
            "money" or "percent" => text.Replace('.', ','),
            "month" when text.Length == 7 => text[5..] + "/" + text[..4],
            "instant" when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) =>
                PlatformShared.SaoPauloLocal(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => text
        };
    }

    private static void AppendCsvLine(StringBuilder sb, IEnumerable<string> values)
    {
        var first = true;
        foreach (var raw in values)
        {
            var v = NeutralizeCsvFormula(raw);
            if (v.IndexOfAny([';', '"', '\n', '\r']) >= 0)
                v = "\"" + v.Replace("\"", "\"\"") + "\"";
            if (!first) sb.Append(';');
            sb.Append(v);
            first = false;
        }
        sb.Append("\r\n");
    }

    private static string NeutralizeCsvFormula(string v)
    {
        if (v.Length == 0) return v;
        return v[0] switch
        {
            '=' or '@' or '\t' or '\r' => "'" + v,
            '+' or '-' when !IsPlainSignedNumber(v) => "'" + v,
            _ => v
        };
    }

    private static bool IsPlainSignedNumber(string s)
    {
        if (s.Length < 2) return false;
        var hasDigits = false;
        for (var i = 1; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsAsciiDigit(c)) hasDigits = true;
            else if (!(c is ',' or '.' || (c == '%' && i == s.Length - 1))) return false;
        }
        return hasDigits;
    }
}

internal static partial class PlatformFiscalLogic
{
    public const string DefaultDescription = "Licença de uso do software decisao.net (SaaS)";
    public const string CertificateStorageKey = "platform/fiscal/certificate.sealed";

    private static readonly HashSet<string> ValidTaxRegimes = new(StringComparer.Ordinal)
    {
        "mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"
    };

    private static readonly Dictionary<string, string> MissingLabels = new(StringComparer.Ordinal)
    {
        ["cnpj"] = "o CNPJ",
        ["legalName"] = "a razão social",
        ["email"] = "o e-mail",
        ["address"] = "o endereço completo",
        ["municipalRegistration"] = "a inscrição municipal",
        ["nationalCode"] = "o código de tributação nacional do serviço",
        ["city"] = "uma cidade atendida pela emissão",
        ["prefectureCredentials"] = "uma cidade que não peça as credenciais da prefeitura",
        ["certificate"] = "o certificado digital",
        ["certificateExpired"] = "um certificado digital dentro da validade"
    };

    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex NationalCodeRegex();

    [GeneratedRegex(@"^\d{7}$")]
    private static partial Regex IbgeCodeRegex();

    internal sealed class SettingsRow
    {
        public string? Cnpj { get; set; }
        public string? LegalName { get; set; }
        public string? TradeName { get; set; }
        public string? MunicipalRegistration { get; set; }
        public string TaxRegime { get; set; } = "simples_nacional";
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? ZipCode { get; set; }
        public string? Street { get; set; }
        public string? Number { get; set; }
        public string? Complement { get; set; }
        public string? District { get; set; }
        public string? City { get; set; }
        public string? CityIbgeCode { get; set; }
        public string? State { get; set; }
        public bool NfseEnabled { get; set; }
        public string NfseEnvironment { get; set; } = "homologacao";
        public string? NfseProvider { get; set; }
        public string[] NfseCityEnvironments { get; set; } = [];
        public string[] NfseCityCredentials { get; set; } = [];
        public string? NfseNationalCode { get; set; }
        public string? NfseMunicipalCode { get; set; }
        public decimal? NfseIssRate { get; set; }
        public short NfseSpecialRegime { get; set; }
        public string? NfseDescription { get; set; }
        public string? CertificateSubject { get; set; }
        public string? CertificateCnpj { get; set; }
        public string? CertificateIssuer { get; set; }
        public string? CertificateSerial { get; set; }
        public string? CertificateThumbprint { get; set; }
        public DateTimeOffset? CertificateValidFrom { get; set; }
        public DateTimeOffset? CertificateValidUntil { get; set; }
        public DateTimeOffset? CertificateUploadedAt { get; set; }
        public DateTimeOffset? AcbrSyncedAt { get; set; }
    }

    public static async Task<SettingsRow> LoadSettingsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select cnpj, legal_name, trade_name, municipal_registration, tax_regime, email, phone,
                   zip_code, street, number, complement, district, city, city_ibge_code, state,
                   nfse_enabled, nfse_environment, nfse_provider, nfse_city_environments, nfse_city_credentials,
                   nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime, nfse_description,
                   certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial, certificate_thumbprint,
                   certificate_valid_from, certificate_valid_until, certificate_uploaded_at, acbr_synced_at
            from platform_fiscal_settings
            where id = 1
            """, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return new SettingsRow();

        return new SettingsRow
        {
            Cnpj = r.IsDBNull(0) ? null : r.GetString(0),
            LegalName = r.IsDBNull(1) ? null : r.GetString(1),
            TradeName = r.IsDBNull(2) ? null : r.GetString(2),
            MunicipalRegistration = r.IsDBNull(3) ? null : r.GetString(3),
            TaxRegime = r.GetString(4),
            Email = r.IsDBNull(5) ? null : r.GetString(5),
            Phone = r.IsDBNull(6) ? null : r.GetString(6),
            ZipCode = r.IsDBNull(7) ? null : r.GetString(7),
            Street = r.IsDBNull(8) ? null : r.GetString(8),
            Number = r.IsDBNull(9) ? null : r.GetString(9),
            Complement = r.IsDBNull(10) ? null : r.GetString(10),
            District = r.IsDBNull(11) ? null : r.GetString(11),
            City = r.IsDBNull(12) ? null : r.GetString(12),
            CityIbgeCode = r.IsDBNull(13) ? null : r.GetString(13),
            State = r.IsDBNull(14) ? null : r.GetString(14),
            NfseEnabled = r.GetBoolean(15),
            NfseEnvironment = r.GetString(16),
            NfseProvider = r.IsDBNull(17) ? null : r.GetString(17),
            NfseCityEnvironments = r.IsDBNull(18) ? [] : r.GetFieldValue<string[]>(18),
            NfseCityCredentials = r.IsDBNull(19) ? [] : r.GetFieldValue<string[]>(19),
            NfseNationalCode = r.IsDBNull(20) ? null : r.GetString(20),
            NfseMunicipalCode = r.IsDBNull(21) ? null : r.GetString(21),
            NfseIssRate = r.IsDBNull(22) ? null : r.GetDecimal(22),
            NfseSpecialRegime = r.GetInt16(23),
            NfseDescription = r.IsDBNull(24) ? null : r.GetString(24),
            CertificateSubject = r.IsDBNull(25) ? null : r.GetString(25),
            CertificateCnpj = r.IsDBNull(26) ? null : r.GetString(26),
            CertificateIssuer = r.IsDBNull(27) ? null : r.GetString(27),
            CertificateSerial = r.IsDBNull(28) ? null : r.GetString(28),
            CertificateThumbprint = r.IsDBNull(29) ? null : r.GetString(29),
            CertificateValidFrom = r.IsDBNull(30) ? null : r.GetFieldValue<DateTimeOffset>(30),
            CertificateValidUntil = r.IsDBNull(31) ? null : r.GetFieldValue<DateTimeOffset>(31),
            CertificateUploadedAt = r.IsDBNull(32) ? null : r.GetFieldValue<DateTimeOffset>(32),
            AcbrSyncedAt = r.IsDBNull(33) ? null : r.GetFieldValue<DateTimeOffset>(33)
        };
    }

    public static async Task<SettingsRow> LockSettingsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using (var ins = new NpgsqlCommand("insert into platform_fiscal_settings (id) values (1) on conflict (id) do nothing", conn, tx))
            await ins.ExecuteNonQueryAsync(ct);
        await using (var lck = new NpgsqlCommand("select 1 from platform_fiscal_settings where id = 1 for update", conn, tx))
            await lck.ExecuteScalarAsync(ct);
        return await LoadSettingsAsync(conn, tx, ct);
    }

    public static List<string> ComputeMissing(SettingsRow p, DateTimeOffset now)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(p.Cnpj)) list.Add("cnpj");
        if (string.IsNullOrEmpty(p.LegalName)) list.Add("legalName");
        if (string.IsNullOrEmpty(p.Email)) list.Add("email");
        if (new[] { p.Street, p.Number, p.District, p.ZipCode, p.CityIbgeCode, p.State }.Any(string.IsNullOrEmpty))
            list.Add("address");
        if (string.IsNullOrEmpty(p.MunicipalRegistration)) list.Add("municipalRegistration");
        if (string.IsNullOrEmpty(p.NfseNationalCode)) list.Add("nationalCode");
        if (p.AcbrSyncedAt.HasValue && string.IsNullOrEmpty(p.NfseProvider)) list.Add("city");
        if (p.NfseCityCredentials.Length > 0) list.Add("prefectureCredentials");
        if (!p.CertificateValidUntil.HasValue) list.Add("certificate");
        else if (now >= p.CertificateValidUntil.Value) list.Add("certificateExpired");
        return list;
    }

    public static async Task<JsonObject> LoadSettingsViewAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var p = await LoadSettingsAsync(conn, null, ct);
        return BuildSettingsView(p, DateTimeOffset.UtcNow);
    }

    public static JsonObject BuildSettingsView(SettingsRow p, DateTimeOffset now)
    {
        JsonObject? certObj = null;
        if (p.CertificateValidUntil is { } until)
        {
            certObj = new JsonObject
            {
                ["subject"] = p.CertificateSubject,
                ["cnpj"] = p.CertificateCnpj,
                ["issuer"] = p.CertificateIssuer,
                ["serialNumber"] = p.CertificateSerial,
                ["thumbprint"] = p.CertificateThumbprint,
                ["validFrom"] = PlatformShared.FormatInstant(p.CertificateValidFrom),
                ["validUntil"] = PlatformShared.FormatInstant(until),
                ["daysLeft"] = (int)Math.Ceiling((until - now).TotalHours / 24.0),
                ["expired"] = now >= until,
                ["uploadedAt"] = PlatformShared.FormatInstant(p.CertificateUploadedAt)
            };
        }

        var cityEnvs = new JsonArray();
        foreach (var e in p.NfseCityEnvironments) cityEnvs.Add((JsonNode)e);
        var cityCreds = new JsonArray();
        foreach (var c in p.NfseCityCredentials) cityCreds.Add((JsonNode)c);
        var missingArr = new JsonArray();
        foreach (var m in ComputeMissing(p, now)) missingArr.Add((JsonNode)m);

        return new JsonObject
        {
            ["available"] = true,
            ["cnpj"] = p.Cnpj,
            ["legalName"] = p.LegalName,
            ["tradeName"] = p.TradeName,
            ["municipalRegistration"] = p.MunicipalRegistration,
            ["taxRegime"] = p.TaxRegime,
            ["email"] = p.Email,
            ["phone"] = p.Phone,
            ["address"] = new JsonObject
            {
                ["zipCode"] = p.ZipCode,
                ["street"] = p.Street,
                ["number"] = p.Number,
                ["complement"] = p.Complement,
                ["district"] = p.District,
                ["city"] = p.City,
                ["cityIbgeCode"] = p.CityIbgeCode,
                ["state"] = p.State
            },
            ["nfse"] = new JsonObject
            {
                ["enabled"] = p.NfseEnabled,
                ["environment"] = p.NfseEnvironment,
                ["nationalCode"] = p.NfseNationalCode,
                ["municipalCode"] = p.NfseMunicipalCode,
                ["issRate"] = PlatformShared.FormatMoney(p.NfseIssRate),
                ["specialRegime"] = p.NfseSpecialRegime,
                ["description"] = string.IsNullOrEmpty(p.NfseDescription) ? DefaultDescription : p.NfseDescription,
                ["provider"] = p.NfseProvider,
                ["cityEnvironments"] = cityEnvs,
                ["cityCredentials"] = cityCreds
            },
            ["certificate"] = certObj,
            ["syncedAt"] = PlatformShared.FormatInstant(p.AcbrSyncedAt),
            ["missing"] = missingArr
        };
    }

    public static async Task<JsonObject> UpdateSettingsAsync(
        DbSession db,
        LocalNfseService nfse,
        PlatformCaller caller,
        JsonObject body,
        CancellationToken ct)
    {
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var p = await LockSettingsAsync(conn, tx, tok);
            var prevEnv = p.NfseEnvironment;
            var errors = new ValidationErrors();

            string? ApplyText(JsonObject src, string key, string fieldPath, int max, string? current)
            {
                if (!src.ContainsKey(key)) return current;
                var val = PlatformShared.BlankNull(PlatformShared.GetString(src, key));
                if (val is not null && val.EnumerateRunes().Count() > max)
                    errors.Add(fieldPath, $"Até {max} caracteres.");
                return val;
            }

            if (body.ContainsKey("cnpj"))
            {
                var rawCnpj = PlatformShared.GetString(body, "cnpj");
                if (rawCnpj is not null)
                {
                    var normalized = DocumentValidator.NormalizeCnpj(rawCnpj);
                    if (!DocumentValidator.IsValidCnpj(normalized))
                        errors.Add("cnpj", "CNPJ inválido.");
                    else if (p.CertificateValidUntil.HasValue && !string.Equals(p.Cnpj, normalized, StringComparison.Ordinal))
                        errors.Add("cnpj", "Remova o certificado digital antes de trocar o CNPJ.");
                    else
                        p.Cnpj = normalized;
                }
            }

            p.LegalName = ApplyText(body, "legalName", "legalName", 255, p.LegalName);
            p.TradeName = ApplyText(body, "tradeName", "tradeName", 255, p.TradeName);
            p.MunicipalRegistration = ApplyText(body, "municipalRegistration", "municipalRegistration", 50, p.MunicipalRegistration);

            if (body.ContainsKey("taxRegime"))
            {
                var tr = PlatformShared.GetString(body, "taxRegime");
                if (tr is not null)
                {
                    if (!ValidTaxRegimes.Contains(tr))
                        errors.Add("taxRegime", "Use " + string.Join(", ", ValidTaxRegimes) + ".");
                    else
                        p.TaxRegime = tr;
                }
            }

            if (body.ContainsKey("email"))
            {
                p.Email = ApplyText(body, "email", "email", 255, p.Email);
                if (p.Email is not null && !p.Email.Contains('@'))
                    errors.Add("email", "E-mail inválido.");
            }
            p.Phone = ApplyText(body, "phone", "phone", 30, p.Phone);

            if (body.TryGetPropertyValue("address", out var addrNode) && addrNode is JsonObject addr)
            {
                if (addr.ContainsKey("zipCode"))
                {
                    var z = PlatformShared.BlankNull(PlatformShared.GetString(addr, "zipCode"));
                    p.ZipCode = z is null ? null : DocumentValidator.DigitsOnly(z);
                    if (p.ZipCode is not null && p.ZipCode.Length != 8)
                        errors.Add("address.zipCode", "O CEP tem 8 dígitos.");
                }
                p.Street = ApplyText(addr, "street", "address.street", 255, p.Street);
                p.Number = ApplyText(addr, "number", "address.number", 255, p.Number);
                p.Complement = ApplyText(addr, "complement", "address.complement", 255, p.Complement);
                p.District = ApplyText(addr, "district", "address.district", 255, p.District);
                p.City = ApplyText(addr, "city", "address.city", 255, p.City);
                if (addr.ContainsKey("cityIbgeCode"))
                {
                    p.CityIbgeCode = PlatformShared.BlankNull(PlatformShared.GetString(addr, "cityIbgeCode"));
                    if (p.CityIbgeCode is not null && !IbgeCodeRegex().IsMatch(p.CityIbgeCode))
                        errors.Add("address.cityIbgeCode", "O código IBGE da cidade tem 7 dígitos.");
                }
                if (addr.ContainsKey("state"))
                {
                    p.State = PlatformShared.BlankNull(PlatformShared.GetString(addr, "state"))?.ToUpperInvariant();
                    if (p.State is not null && !PlatformShared.ValidStates.Contains(p.State))
                        errors.Add("address.state", "UF inválida.");
                }
            }

            if (body.TryGetPropertyValue("nfse", out var nfseNode) && nfseNode is JsonObject n)
            {
                if (n.ContainsKey("enabled"))
                {
                    if (!PlatformShared.TryGetBool(n, "enabled", out var en))
                        errors.Add("nfse.enabled", "Valor inválido.");
                    else if (en.HasValue)
                        p.NfseEnabled = en.Value;
                }
                if (n.ContainsKey("environment"))
                {
                    var env = PlatformShared.GetString(n, "environment");
                    if (env is not null)
                    {
                        if (env is not ("homologacao" or "producao"))
                            errors.Add("nfse.environment", "Use homologacao ou producao.");
                        else
                            p.NfseEnvironment = env;
                    }
                }
                if (n.ContainsKey("nationalCode"))
                {
                    var nc = PlatformShared.BlankNull(PlatformShared.GetString(n, "nationalCode"));
                    if (nc is not null && !NationalCodeRegex().IsMatch(nc))
                        errors.Add("nfse.nationalCode", "O código de tributação nacional tem 6 dígitos.");
                    else
                        p.NfseNationalCode = nc;
                }
                p.NfseMunicipalCode = ApplyText(n, "municipalCode", "nfse.municipalCode", 20, p.NfseMunicipalCode);
                if (n.ContainsKey("issRate"))
                {
                    if (!PlatformShared.TryGetDecimal(n, "issRate", out var rate))
                        errors.Add("nfse.issRate", "Valor inválido.");
                    else if (rate.HasValue && (rate.Value < 0m || rate.Value > 5m || rate.Value != Math.Round(rate.Value, 2)))
                        errors.Add("nfse.issRate", "A alíquota do ISS vai de 0 a 5%, com até 2 casas.");
                    else
                        p.NfseIssRate = rate;
                }
                if (n.ContainsKey("specialRegime"))
                {
                    if (!PlatformShared.TryGetInt(n, "specialRegime", out var sr))
                        errors.Add("nfse.specialRegime", "Valor inválido.");
                    else if (sr is < 0 or > 6)
                        errors.Add("nfse.specialRegime", "deve estar entre 0 e 6");
                    else if (sr.HasValue)
                        p.NfseSpecialRegime = (short)sr.Value;
                }
                p.NfseDescription = ApplyText(n, "description", "nfse.description", 500, p.NfseDescription);
            }

            errors.ThrowIfAny();

            var confirmProd = PlatformShared.TryGetBool(body, "confirmProduction", out var cp) && cp == true;
            if (p.NfseEnvironment == "producao" && prevEnv != "producao" && !confirmProd)
                throw ProblemException.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.");

            // Resolve local NFS-e provider via OpenAC.Net.NFSe when city IBGE is configured
            if (!string.IsNullOrEmpty(p.CityIbgeCode))
            {
                try
                {
                    var cap = await nfse.LookupCityAsync(p.CityIbgeCode, ct);
                    p.NfseProvider = cap.Provider;
                    p.NfseCityEnvironments = ["homologacao", "producao"];
                    p.NfseCityCredentials = [];
                    p.AcbrSyncedAt = now;
                }
                catch
                {
                    // keep existing provider metadata
                }
            }

            await using var upd = new NpgsqlCommand("""
                update platform_fiscal_settings
                set cnpj = $1, legal_name = $2, trade_name = $3, municipal_registration = $4, tax_regime = $5,
                    email = $6, phone = $7, zip_code = $8, street = $9, number = $10, complement = $11,
                    district = $12, city = $13, city_ibge_code = $14, state = $15,
                    nfse_enabled = $16, nfse_environment = $17, nfse_provider = $18,
                    nfse_city_environments = $19, nfse_city_credentials = $20,
                    nfse_national_code = $21, nfse_municipal_code = $22, nfse_iss_rate = $23,
                    nfse_special_regime = $24, nfse_description = $25, acbr_synced_at = $26,
                    updated_at = $27, updated_by = $28
                where id = 1
                """, conn, tx);
            upd.Parameters.AddWithValue((object?)p.Cnpj ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.LegalName ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.TradeName ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.MunicipalRegistration ?? DBNull.Value);
            upd.Parameters.AddWithValue(p.TaxRegime);
            upd.Parameters.AddWithValue((object?)p.Email ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.Phone ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.ZipCode ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.Street ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.Number ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.Complement ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.District ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.City ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.CityIbgeCode ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.State ?? DBNull.Value);
            upd.Parameters.AddWithValue(p.NfseEnabled);
            upd.Parameters.AddWithValue(p.NfseEnvironment);
            upd.Parameters.AddWithValue((object?)p.NfseProvider ?? DBNull.Value);
            upd.Parameters.AddWithValue(p.NfseCityEnvironments);
            upd.Parameters.AddWithValue(p.NfseCityCredentials);
            upd.Parameters.AddWithValue((object?)p.NfseNationalCode ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.NfseMunicipalCode ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.NfseIssRate ?? DBNull.Value);
            upd.Parameters.AddWithValue(p.NfseSpecialRegime);
            upd.Parameters.AddWithValue((object?)p.NfseDescription ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)p.AcbrSyncedAt ?? DBNull.Value);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.settings_updated", "platform_fiscal_settings", "1",
                new JsonObject { ["nfseEnabled"] = p.NfseEnabled, ["environment"] = p.NfseEnvironment }, now, tok);
            return true;
        }, ct);

        return await db.ReadGlobalAsync(LoadSettingsViewAsync, ct);
    }

    public static async Task<JsonObject> IssueInvoiceNfseAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        PlatformCaller caller,
        Guid invoiceId,
        CancellationToken ct)
    {
        var docId = Guid.CreateVersion7();

        var emissionData = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var invCmd = new NpgsqlCommand("""
                select i.id, i.number, i.company_id, i.company_name, i.status, i.total, i.paid_amount,
                       i.period_start, i.period_end, i.paid_at, coalesce(p.name, ''),
                       c.legal_name, c.email, c.phone, c.municipal_registration,
                       c.city_ibge_code, c.zip_code, c.street, c.number, c.complement, c.district
                from invoice i
                left join plan p on p.id = i.plan_id
                left join company c on c.id = i.company_id
                where i.id = $1
                for update of i
                """, conn, tx);
            invCmd.Parameters.AddWithValue(invoiceId);

            long invNumber;
            string companyId, companyName, status, planName;
            decimal paid;
            DateTimeOffset periodStart, periodEnd;
            string? legalName;

            await using (var r = await invCmd.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                invNumber = r.GetInt64(1);
                companyId = r.GetString(2);
                companyName = r.GetString(3);
                status = r.GetString(4);
                var total = r.GetDecimal(5);
                paid = r.IsDBNull(6) ? total : r.GetDecimal(6);
                periodStart = r.GetFieldValue<DateTimeOffset>(7);
                periodEnd = r.GetFieldValue<DateTimeOffset>(8);
                planName = r.GetString(10);
                legalName = r.IsDBNull(11) ? null : r.GetString(11);
            }

            if (status != "paid")
                throw ProblemException.Conflict("invoice_not_paid", $"A fatura {invNumber} não está paga.");
            if (paid <= 0m)
                throw new ProblemException(422, "fiscal_no_services", "Fatura sem valor", "A fatura foi paga com os créditos: não há valor para a NFS-e.");

            var settings = await LockSettingsAsync(conn, tx, tok);
            if (!settings.NfseEnabled)
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta", "A emissão da NFS-e da plataforma não está ligada em Admin › Fiscal.");

            var missing = ComputeMissing(settings, now);
            if (missing.Count > 0)
            {
                var labels = missing.Select(m => MissingLabels.GetValueOrDefault(m, m));
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta",
                    $"Para emitir a NFS-e da plataforma, falta {string.Join(", ", labels)}. Complete em Admin › Fiscal.");
            }

            await using (var existsCmd = new NpgsqlCommand("""
                select exists (
                    select 1 from platform_fiscal_document
                    where invoice_id = $1 and status in ('pending', 'authorized', 'cancelling')
                )
                """, conn, tx))
            {
                existsCmd.Parameters.AddWithValue(invoiceId);
                if ((bool)(await existsCmd.ExecuteScalarAsync(tok) ?? false))
                    throw ProblemException.Conflict("fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento.");
            }

            var customerName = string.IsNullOrEmpty(legalName) ? companyName : legalName;
            if (customerName.Length > 300) customerName = customerName[..300];
            var descBase = string.IsNullOrEmpty(settings.NfseDescription) ? DefaultDescription : settings.NfseDescription;
            var dayStart = PlatformShared.SaoPauloLocal(periodStart).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var dayEnd = PlatformShared.SaoPauloLocal(periodEnd.AddSeconds(-1)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var serviceDescription = $"{descBase}\nAssinatura decisao.net, plano {planName}, período de {dayStart} a {dayEnd}\nFatura {invNumber}";

            var dpsRequest = new JsonObject
            {
                ["referencia"] = docId.ToString(),
                ["ambiente"] = settings.NfseEnvironment,
                ["prestador"] = new JsonObject
                {
                    ["cnpj"] = settings.Cnpj,
                    ["inscricaoMunicipal"] = settings.MunicipalRegistration,
                    ["codigoMunicipio"] = settings.CityIbgeCode
                },
                ["tomador"] = new JsonObject
                {
                    ["cnpj"] = companyId,
                    ["razaoSocial"] = customerName
                },
                ["servico"] = new JsonObject
                {
                    ["codigoNacional"] = settings.NfseNationalCode,
                    ["descricao"] = serviceDescription,
                    ["valor"] = PlatformShared.FormatMoney(paid),
                    ["aliquotaIss"] = PlatformShared.FormatMoney(settings.NfseIssRate ?? 0m)
                }
            };

            await using (var ins = new NpgsqlCommand("""
                insert into platform_fiscal_document (
                    id, company_id, invoice_id, invoice_number, kind, environment, status,
                    customer_name, amount, request, messages, next_check_at,
                    created_at, created_by, updated_at, updated_by)
                values ($1, $2, $3, $4, 'nfse', $5, 'pending', $6, $7, $8, '[]'::jsonb, $9, $9, $10, $9, $10)
                """, conn, tx))
            {
                ins.Parameters.AddWithValue(docId);
                ins.Parameters.AddWithValue(companyId);
                ins.Parameters.AddWithValue(invoiceId);
                ins.Parameters.AddWithValue(invNumber);
                ins.Parameters.AddWithValue(settings.NfseEnvironment);
                ins.Parameters.AddWithValue(customerName);
                ins.Parameters.AddWithValue(paid);
                ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = dpsRequest.ToJsonString() });
                ins.Parameters.AddWithValue(now);
                ins.Parameters.AddWithValue(caller.AccountId);
                await ins.ExecuteNonQueryAsync(tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.invoice_nfse_issued", "invoice", invoiceId.ToString(),
                new JsonObject { ["document"] = docId.ToString(), ["number"] = invNumber }, now, tok);

            return (
                Settings: settings,
                InvoiceNumber: invNumber,
                CompanyId: companyId,
                CustomerName: customerName,
                ServiceDescription: serviceDescription,
                Paid: paid);
        }, ct);

        await ProcessMunicipalNfseAsync(
            db, sealer, storage, nfse, docId, caller.AccountId,
            emissionData.Settings, emissionData.InvoiceNumber, emissionData.CompanyId,
            emissionData.CustomerName, emissionData.ServiceDescription, emissionData.Paid, ct);

        return await db.ReadGlobalAsync((conn, tok) => LoadDocumentViewAsync(conn, docId, tok), ct);
    }

    public static async Task<JsonObject> RefreshDocumentAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        PlatformCaller caller,
        Guid docId,
        CancellationToken ct)
    {
        var doc = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select status, company_id, invoice_number, customer_name, amount
                from platform_fiscal_document
                where id = $1
                """, conn);
            cmd.Parameters.AddWithValue(docId);
            await using var r = await cmd.ExecuteReaderAsync(tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.NotFound("Documento fiscal não encontrado.");
            return (
                Status: r.GetString(0),
                CompanyId: r.GetString(1),
                InvoiceNumber: r.GetInt64(2),
                CustomerName: r.IsDBNull(3) ? "Tomador" : r.GetString(3),
                Amount: r.GetDecimal(4));
        }, ct);

        if (doc.Status == "pending")
        {
            var settings = await db.ReadGlobalAsync((conn, tok) => LoadSettingsAsync(conn, null, tok), ct);
            await ProcessMunicipalNfseAsync(
                db, sealer, storage, nfse, docId, caller.AccountId,
                settings, doc.InvoiceNumber, doc.CompanyId, doc.CustomerName,
                $"Fatura {doc.InvoiceNumber} — {DefaultDescription}", doc.Amount, ct, queryOnly: true);
        }

        return await db.ReadGlobalAsync((conn, tok) => LoadDocumentViewAsync(conn, docId, tok), ct);
    }

    private static async Task ProcessMunicipalNfseAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        Guid docId,
        Guid actorId,
        SettingsRow settings,
        long invoiceNumber,
        string customerCnpj,
        string customerName,
        string serviceDescription,
        decimal amount,
        CancellationToken ct, bool queryOnly = false)
    {
        var rawSealed = await storage.ReadAsync(CertificateStorageKey, ct);
        if (rawSealed is null || string.IsNullOrEmpty(settings.CityIbgeCode) || !int.TryParse(settings.CityIbgeCode, out var ibge))
            return;

        SealedCertificatePayload? certPayload;
        try
        {
            var unsealed = sealer.UnsealString(Encoding.UTF8.GetString(rawSealed));
            certPayload = JsonSerializer.Deserialize(unsealed, AppJsonContext.Default.SealedCertificatePayload);
        }
        catch
        {
            return;
        }
        if (certPayload is null)
            return;

        byte[] pfxBytes;
        try { pfxBytes = Convert.FromBase64String(certPayload.PfxBase64); } catch { return; }

        var result = queryOnly
            ? await nfse.ExecuteAsync(new("query", ibge, settings.NfseEnvironment == "producao",
                pfxBytes, certPayload.Password, (int)(invoiceNumber % int.MaxValue), "1"), ct)
            : await nfse.EmitMunicipalNfseAsync(
            ibgeCode: ibge,
            production: settings.NfseEnvironment == "producao",
            pfxBytes: pfxBytes,
            pfxPassword: certPayload.Password,
            rpsNumber: (int)(invoiceNumber % int.MaxValue),
            rpsSeries: "1",
            providerCnpj: settings.Cnpj ?? string.Empty,
            providerIm: settings.MunicipalRegistration ?? string.Empty,
            customerDocument: customerCnpj,
            customerName: customerName,
            serviceCode: settings.NfseNationalCode ?? "01.05",
            serviceDescription: serviceDescription,
            amount: amount,
            issRate: settings.NfseIssRate ?? 0m,
            ct: ct);

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(result.Xml))
        {
            xmlPath = $"platform/fiscal/nfse/{docId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(result.Xml), "application/xml", "private, max-age=86400", ct);
        }

        var msgsArr = new JsonArray();
        foreach (var m in result.Messages)
        {
            msgsArr.Add((JsonNode)new JsonObject
            {
                ["code"] = m.Code,
                ["description"] = m.Message,
                ["correction"] = null
            });
        }

        var now = DateTimeOffset.UtcNow;
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            await using var upd = new NpgsqlCommand("""
                update platform_fiscal_document
                set status = $1,
                    number = coalesce($2, number),
                    verification_code = coalesce($3, verification_code),
                    xml_path = coalesce($4, xml_path),
                    messages = $5,
                    issued_at = case when $1 = 'authorized' then coalesce(issued_at, $6) else issued_at end,
                    authorized_at = case when $1 = 'authorized' then $6 else authorized_at end,
                    next_check_at = case when $1 = 'pending' then $6 + interval '5 minutes' else null end,
                    updated_at = $6,
                    updated_by = $7
                where id = $8 and status = 'pending'
                """, conn, tx);
            upd.Parameters.AddWithValue(result.Authorized ? "authorized" : queryOnly || result.Pending ? "pending" : "error");
            upd.Parameters.AddWithValue((object?)result.Number ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)result.VerificationCode ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)xmlPath ?? DBNull.Value);
            upd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = msgsArr.ToJsonString() });
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(actorId);
            upd.Parameters.AddWithValue(docId);
            await upd.ExecuteNonQueryAsync(tok);
            return true;
        }, ct);
    }

    public static async Task<JsonObject> LoadDocumentViewAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, company_id, invoice_id, invoice_number, kind, environment, status, series, number,
                   access_key, verification_code, link_url, customer_name, amount, messages::text,
                   issued_at, authorized_at, cancel_reason, cancelled_at, created_at
            from platform_fiscal_document
            where id = $1
            """, conn);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound("Documento fiscal não encontrado.");
        return ReadDocumentView(r);
    }

    public static JsonObject ReadDocumentView(NpgsqlDataReader r)
    {
        JsonArray messages;
        try
        {
            messages = r.IsDBNull(14) ? new JsonArray() : (JsonNode.Parse(r.GetString(14)) as JsonArray ?? new JsonArray());
        }
        catch
        {
            messages = new JsonArray();
        }

        var invoiceNumber = r.GetInt64(3);
        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["kind"] = r.GetString(4),
            ["environment"] = r.GetString(5),
            ["sourceType"] = "invoice",
            ["sourceId"] = r.GetGuid(2).ToString(),
            ["sourceCode"] = $"Fatura {invoiceNumber}",
            ["status"] = r.GetString(6),
            ["series"] = r.IsDBNull(7) ? null : r.GetString(7),
            ["number"] = r.IsDBNull(8) ? null : r.GetString(8),
            ["accessKey"] = r.IsDBNull(9) ? null : r.GetString(9),
            ["verificationCode"] = r.IsDBNull(10) ? null : r.GetString(10),
            ["linkUrl"] = r.IsDBNull(11) ? null : r.GetString(11),
            ["qrCode"] = null,
            ["consultUrl"] = null,
            ["contingency"] = false,
            ["customerName"] = r.IsDBNull(12) ? null : r.GetString(12),
            ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(13)),
            ["messages"] = messages,
            ["issuedAt"] = r.IsDBNull(15) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(15)),
            ["authorizedAt"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16)),
            ["cancelReason"] = r.IsDBNull(17) ? null : r.GetString(17),
            ["cancelledAt"] = r.IsDBNull(18) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(18)),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(19)),
            ["companyId"] = r.GetString(1)
        };
    }
}
