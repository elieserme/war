using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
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
            var cnt = conn.Sql($"select count(*) from contact_message t {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select t.id, t.number, t.name, t.email, t.phone, t.subject, t.locale, t.status,
                       (select count(*) from contact_reply r where r.contact_id = t.id),
                       t.last_activity_at, t.replied_at, t.closed_at, t.created_at
                from contact_message t
                {whereSql}
                order by t.last_activity_at desc, t.number desc
                limit ${lim} offset ${off}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok);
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
            var sel = conn.Sql("select number, email, status from contact_message where id = $1 for update", tx);

            long number;
            string email, status;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Mensagem de contato não encontrada.");
                number = r.GetInt64(0);
                email = r.GetString(1);
                status = r.GetString(2);
            }

            if (status == "closed")
                throw ProblemException.Conflict("contact_closed", "O contato já está encerrado.");

            var upd = conn.Sql("""
                update contact_message
                set status = 'closed', closed_at = $1, closed_by = $2, updated_at = $1
                where id = $3
                """, tx);
            await upd.ExecuteAsync([now, caller.AccountId, id], tok);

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
            var sel = conn.Sql("select number, email, status, replied_at from contact_message where id = $1 for update", tx);

            long number;
            string email, status;
            bool wasReplied;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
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

            var upd = conn.Sql("""
                update contact_message
                set status = $1, closed_at = null, closed_by = null, updated_at = $2
                where id = $3
                """, tx);
            await upd.ExecuteAsync([wasReplied ? "replied" : "open", now, id], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "contact.reopened", "contact_message", id.ToString(),
                new JsonObject { ["number"] = number, ["email"] = email }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadContactDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }
}
