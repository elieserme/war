using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static async Task<JsonArray> LoadCompanyInvoicesAsync(NpgsqlConnection conn, string companyId, int limit, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                   i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                   i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                   i.mp_payment_id, i.note, i.created_at
            from invoice i
            left join plan p on p.id = i.plan_id
            where i.company_id = $1 and i.status <> 'void'
            order by i.period_start desc, i.number desc
            limit $2
            """);

        var list = new List<(Guid Id, JsonObject View)>();
        await using (var r = await cmd.ExecuteReaderAsync([companyId, limit], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
                list.Add((r.GetGuid(0), ReadInvoiceView(r)));
        }
        await AttachNfseSummariesAsync(conn, list, ct);

        var arr = new JsonArray();
        foreach (var item in list) arr.Add((JsonNode)item.View);
        return arr;
    }

    public static async Task<JsonObject> LoadInvoiceDetailAsync(NpgsqlConnection conn, Guid invoiceId, CancellationToken ct)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                       i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                       i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                       i.mp_payment_id, i.note, i.created_at
                from invoice i
                left join plan p on p.id = i.plan_id
                where i.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([invoiceId], cancellationToken: ct);
            if (await r.ReadAsync(ct))
                view = ReadInvoiceView(r);
        }

        if (view is null)
            throw ProblemException.NotFound("Fatura não encontrada.");

        await AttachNfseSummariesAsync(conn, [(invoiceId, view)], ct);

        var refunds = new JsonArray();
        {
            var refCmd = conn.Sql("""
                select r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at
                from invoice_refund r
                left join platform_account a on a.id = r.account_id
                where r.invoice_id = $1
                order by r.created_at, r.id
                """);
            await using var r = await refCmd.ExecuteReaderAsync([invoiceId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                refunds.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(1)),
                    ["reason"] = r.GetString(2),
                    ["mercadoPagoRefundId"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["by"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5))
                });
            }
        }

        view["refunds"] = refunds;
        return view;
    }
    public static async Task<string> LockSubscriptionForInvoiceAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        CancellationToken ct)
    {
        var findCompany = conn.Sql("select company_id from invoice where id = $1", tx);
        var companyId = await findCompany.ExecuteScalarAsync([invoiceId], ct) as string;
        if (companyId is null)
            throw ProblemException.NotFound("Fatura não encontrada.");

        // Lock subscription before invoice to keep consistent lock ordering
        var lockSub = conn.Sql("select 1 from subscription where company_id = $1 for update", tx);
        await lockSub.ExecuteScalarAsync([companyId], ct);
        return companyId;
    }
}
