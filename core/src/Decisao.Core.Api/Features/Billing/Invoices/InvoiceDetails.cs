using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<IResult> GetInvoiceDetailAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var detail = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var inv = await FindInvoiceAsync(conn, id, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            return await BuildInvoiceDetailAsync(conn, inv, token);
        }, ct);

        return Results.Json(detail, AppJsonContext.Default.JsonObject);
    }

    private static async Task<JsonObject> BuildInvoiceDetailAsync(NpgsqlConnection conn, InvoiceRow inv, CancellationToken ct)
    {
        var planName = await GetPlanNameAsync(conn, inv.PlanId, ct);
        var obj = BuildInvoiceView(inv, planName);

        {
            var nfseCmd = conn.Sql("""
                select id, status, number, environment
                from platform_fiscal_document
                where invoice_id = $1
                order by created_at desc
                limit 1
                """);
            await using var r = await nfseCmd.ExecuteReaderAsync([inv.Id], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                obj["nfse"] = new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["status"] = r.GetString(1),
                    ["number"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["environment"] = r.GetString(3)
                };
            }
            else
            {
                obj["nfse"] = null;
            }
        }

        var refunds = new JsonArray();
        {
            var refCmd = conn.Sql("""
                select r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at
                from invoice_refund r
                left join platform_account a on a.id = r.account_id
                where r.invoice_id = $1
                order by r.created_at asc, r.id asc
                """);
            await using var r = await refCmd.ExecuteReaderAsync([inv.Id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                refunds.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["amount"] = FormatMoney2(r.GetDecimal(1)),
                    ["reason"] = r.GetString(2),
                    ["mercadoPagoRefundId"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["by"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = FormatInstant(r.GetFieldValue<DateTimeOffset>(5))
                });
            }
        }

        obj["refunds"] = refunds;
        return obj;
    }

    private static JsonObject BuildInvoiceView(InvoiceRow inv, string planName) => new()
    {
        ["id"] = inv.Id.ToString(),
        ["number"] = inv.Number,
        ["companyId"] = inv.CompanyId,
        ["companyName"] = inv.CompanyName,
        ["plan"] = new JsonObject
        {
            ["id"] = inv.PlanId.ToString(),
            ["name"] = planName
        },
        ["periodStart"] = FormatInstant(inv.PeriodStart),
        ["periodEnd"] = FormatInstant(inv.PeriodEnd),
        ["amount"] = FormatMoney2(inv.Amount),
        ["discount"] = FormatMoney2(inv.Discount),
        ["creditApplied"] = FormatMoney2(inv.CreditApplied),
        ["total"] = FormatMoney2(inv.Total),
        ["refunded"] = FormatMoney2(inv.Refunded),
        ["refundable"] = FormatMoney2(RefundableAmount(inv)),
        ["paidAmount"] = inv.PaidAmount.HasValue ? FormatMoney2(inv.PaidAmount.Value) : null,
        ["status"] = inv.Status,
        ["dueAt"] = FormatInstant(inv.DueAt),
        ["paidAt"] = FormatInstantNullable(inv.PaidAt),
        ["paymentMethod"] = inv.PaymentMethod,
        ["paymentId"] = inv.MpPaymentId,
        ["note"] = inv.Note,
        ["createdAt"] = FormatInstant(inv.CreatedAt)
    };
}
