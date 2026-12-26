using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task<IResult> ConfirmOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "confirmar");

        if (status == "quote" && existing.Get("validUntil") is DateOnly vu && vu < TodayLocal())
            throw ProblemException.Conflict("quote_expired", "O orçamento venceu.");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        await StockService.ReserveAsync(tx, warehouseId, ExtractStockLines(updated), ct);

        updated.Set("status", "confirmed");
        updated.Set("confirmedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> DuplicateOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.create", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var source = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, false, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(source.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, source))
            throw ProblemException.NotFound();

        var clone = source.Clone();
        clone.Id = Guid.CreateVersion7();
        clone.Services = ctx.RequestServices;
        clone.Set("number", null);
        clone.Set("code", null);
        clone.Set("status", "draft");
        clone.Set("issueDate", TodayLocal());
        clone.Set("validUntil", null);
        clone.Set("cashSessionId", null);
        clone.Set("serviceOrderId", null);
        clone.Set("approvedDiscountBy", null);
        clone.Set("confirmedAt", null);
        clone.Set("completedAt", null);
        clone.Set("cancelledAt", null);
        clone.Set("cancelReason", null);
        clone.Set("returnedAmount", 0m);
        clone.Set("paidAmount", 0m);
        clone.Set("changeAmount", 0m);
        clone.Set("offlineAt", null);
        clone.Set("stockReview", false);
        clone.Set("lateEntry", false);
        clone.Children[1].Clear();
        var itemSpec = OrderSpec.Children[0];
        foreach (var item in clone.Children[0])
        {
            item.Id = null;
            item.Set(itemSpec, "unitPrice", null);
            item.Set(itemSpec, "unitCost", 0m);
            item.Set(itemSpec, "returnedQuantity", 0m);
            item.Set(itemSpec, "description", null);
            if (item.Get(itemSpec, "discountPercent") is decimal dp && dp > 0m)
                item.Set(itemSpec, "discountAmount", 0m);
        }

        await OrderSpec.Hooks.ValidateAsync(tx, caller, clone, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, clone, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/sales-orders/{clone.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, clone, ctx.RequestServices, StatusCodes.Status201Created);
    }
}
