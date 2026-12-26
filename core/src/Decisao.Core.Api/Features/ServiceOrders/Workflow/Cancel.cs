using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> CancelAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        return await CancelInternalAsync(ctx, id, reason, caller, db, ct);
    }

    private static async Task<IResult> CancelInternalAsync(HttpContext ctx, Guid id, string reason, CallerContext caller, DbSession db, CancellationToken ct)
    {
        caller.Require("service_orders.cancel");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var current = existing.GetString("status") ?? string.Empty;
        if (current is "delivered" or "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus(current, "cancelar");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;

        if (updated.GetBool("stockReserved"))
        {
            await StockService.ReleaseAsync(tx, warehouseId, ExtractPartLines(updated, onlyNotApplied: true), ct);
            updated.Set("stockReserved", false);
        }

        await ReturnAppliedPartsAsync(tx, updated, ct);

        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", reason);
        await RecordStatusHistoryAsync(tx, id, current, "cancelled", reason, ct);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
