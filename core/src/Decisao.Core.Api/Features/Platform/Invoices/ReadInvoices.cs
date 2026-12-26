using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> ListInvoicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var q = ctx.Request.Query["q"].ToString().Trim();
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = ctx.Request.Query["companyId"].ToString().Trim();
        var now = DateTimeOffset.UtcNow;

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var pLike = args.Count;
                args.Add(q.ToUpperInvariant());
                var pUpper = args.Count;
                args.Add(q);
                var pExact = args.Count;
                where.Add($"(i.company_name ilike ${pLike} escape '\\' or i.company_id = ${pUpper} or i.number::text = ${pExact})");
            }
            if (!string.IsNullOrEmpty(status))
            {
                if (status == "overdue")
                {
                    args.Add(now);
                    where.Add($"(i.status = 'open' and i.due_at < ${args.Count})");
                }
                else
                {
                    args.Add(status);
                    where.Add($"i.status = ${args.Count}");
                }
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(companyId);
                where.Add($"i.company_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from invoice i {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                       i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                       i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                       i.mp_payment_id, i.note, i.created_at
                from invoice i
                left join plan p on p.id = i.plan_id
                {whereSql}
                order by i.created_at desc, i.number desc
                limit ${lim} offset ${off}
                """);

            var list = new List<(Guid Id, JsonObject View)>();
            await using (var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok))
            {
                while (await r.ReadAsync(tok))
                {
                    var invId = r.GetGuid(0);
                    list.Add((invId, PlatformBillingLogic.ReadInvoiceView(r)));
                }
            }

            await PlatformBillingLogic.AttachNfseSummariesAsync(conn, list, tok);
            var arr = new JsonArray();
            foreach (var entry in list) arr.Add((JsonNode)entry.View);
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetInvoiceAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }
}
