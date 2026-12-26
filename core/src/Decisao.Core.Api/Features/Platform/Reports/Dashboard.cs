using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const string PayingSql = "(s.status in ('active', 'past_due') or (s.status = 'trialing' and s.last_paid_at is not null))";
    private const string EffectivePriceSql = """
        p.price * (1 - coalesce(case when s.discount_until is null or s.discount_until > now()
            then s.discount_percent end, 0) / 100)
        """;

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

            {
                var cmd = conn.Sql("""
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
                    """);
                await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: tok);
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

            {
                var cmd = conn.Sql($"""
                    select coalesce(sum({EffectivePriceSql}), 0), count(*)
                    from subscription s
                    join plan p on p.id = s.plan_id
                    where {PayingSql}
                    """);
                await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: tok);
                await r.ReadAsync(tok);
                view["mrr"] = PlatformShared.FormatMoney(r.GetDecimal(0));
                view["payingCompanies"] = r.GetInt64(1);
            }

            {
                var cmd = conn.Sql("""
                    select
                        coalesce((select sum(paid_amount) from invoice where paid_at >= $1 and paid_at < $2), 0),
                        coalesce((select sum(amount) from invoice_refund where created_at >= $1 and created_at < $2), 0),
                        coalesce((select sum(amount) from partner_commission where created_at >= $1 and created_at < $2), 0)
                    """);
                await using var r = await cmd.ExecuteReaderAsync([start, end], cancellationToken: tok);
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

            {
                var cmd = conn.Sql("""
                    select
                        (select count(*) from company where created_at >= $1 and created_at < $2),
                        (select count(*) from subscription where trial_ends_at >= $1 and trial_ends_at < least($2, now())),
                        (select count(*) from subscription s
                         where s.trial_ends_at >= $1 and s.trial_ends_at < least($2, now())
                           and exists (select 1 from invoice i where i.company_id = s.company_id and i.paid_amount > 0)),
                        (select count(*) from company_deletion where deleted_at >= $1 and deleted_at < $2)
                        + (select count(*) from subscription where status = 'canceled' and updated_at >= $1 and updated_at < $2)
                    """);
                await using var r = await cmd.ExecuteReaderAsync([start, end], cancellationToken: tok);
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

            {
                var cmd = conn.Sql("""
                    select count(distinct company_id), coalesce(sum(total), 0)
                    from invoice
                    where status = 'open' and due_at < now()
                    """);
                await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: tok);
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
}
