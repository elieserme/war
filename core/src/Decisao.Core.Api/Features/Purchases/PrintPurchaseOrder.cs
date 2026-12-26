using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    private static async Task<IResult> PrintPurchaseOrderPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.read", ct);

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, PurchasesEndpoints.OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            caller.RequireStoreAccess(order.GetGuid("storeId"));

            var company = await ContractsEndpoints.LoadCompanyAsync(conn, caller, token);
            var store = await ContractsEndpoints.LoadStoreAsync(conn, caller, order.GetGuid("storeId"), token);
            var supplier = await ContractsEndpoints.LoadPartnerAsync(conn, caller, order.GetGuid("supplierId"), token, supplier: true);

            string? paymentTermName = null;
            var termId = order.GetGuid("paymentTermId");
            if (termId.HasValue)
            {
                var cmd = conn.Sql("select name from active_payment_term where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
                paymentTermName = await cmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, termId.Value], token) as string;
            }

            return new JsonObject
            {
                ["company"] = company?.ToJson(),
                ["store"] = store?.ToJson(),
                ["supplier"] = supplier?.ToJson(supplier.Phone),
                ["order"] = GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices),
                ["paymentTerm"] = paymentTermName,
                ["totalInWords"] = InWords.Of(order.GetDecimal("total"))
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }
}
