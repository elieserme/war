using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Billing;

internal static partial class AnnualSeats
{
    private static async Task<IResult> HistoryAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await AuthorizeAsync(tx, caller, ct);
        Guid cursor = default;
        if (ctx.Request.Query.ContainsKey("after") && !Guid.TryParse(ctx.Request.Query["after"], out cursor))
            throw ProblemException.Invalid("after", "Cursor inválido.");
        var cmd = tx.Sql("""
            select r.body,i.status,i.paid_at,i.refunded,
                (select max(f.created_at) from invoice_refund f where f.tenant_id=$1 and f.company_uuid=$2 and f.invoice_id=i.id),
                (select max(n.cumulative_amount) from refund_notice n where n.tenant_id=$1 and n.company_uuid=$2
                    and n.invoice_id=i.id and n.dismissed_at is null and n.deleted_at is null
                    and n.payment_id is distinct from i.mp_payment_id),a.id
            from seat_addon a join operation_receipt r
              on (r.tenant_id,r.company_uuid,r.id)=(a.tenant_id,a.company_uuid,a.id)
            left join invoice i on (i.tenant_id,i.company_uuid,i.id)=(a.tenant_id,a.company_uuid,a.invoice_id)
            where a.tenant_id=$1 and a.company_uuid=$2 and a.deleted_at is null and r.deleted_at is null
              and ($3::uuid is null or (a.created_at,a.id) < (select b.created_at,b.id from seat_addon b
                where b.tenant_id=$1 and b.company_uuid=$2 and b.id=$3 and b.deleted_at is null))
            order by a.created_at desc,a.id desc limit 21
            """);
        var items = new JsonArray();
        string? next = null;
        await using var reader = await cmd.ExecuteReaderAsync([
            caller.TenantId, caller.CompanyUuid,
            PgSql.Typed(NpgsqlTypes.NpgsqlDbType.Uuid, cursor == Guid.Empty ? DBNull.Value : cursor)
        ], cancellationToken: ct);
        while (await reader.ReadAsync(ct))
        {
            if (items.Count == 20)
            {
                next = items[19]!["operationId"]!.ToString();
                break;
            }
            var item = JsonNode.Parse(reader.GetString(0))!.AsObject();
            var refunded = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);
            var status = reader.IsDBNull(1) ? "no_charge" : reader.GetString(1);
            item["status"] = refunded > 0 && status == "paid" ? "partially_refunded" : status;
            item["paidAt"] = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2);
            item["refundedAt"] = status != "refunded" || reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4);
            item["refundedAmount"] = Money(refunded);
            item["pendingRefundAmount"] = reader.IsDBNull(5) ? null : Money(reader.GetDecimal(5));
            items.Add((JsonNode)item);
        }
        var view = new JsonObject { ["items"] = items, ["next"] = next };
        return Results.Text(view.ToJsonString(), "application/json");
    }
}
