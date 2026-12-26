using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> AssignAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.assign", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var techRaw = AuthParitySupport.OptionalString(body, "technicianId");
        if (string.IsNullOrWhiteSpace(techRaw) || !Guid.TryParse(techRaw, out var technicianId))
            throw ProblemException.Invalid("technicianId", "não deve ser nulo");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is "delivered" or "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "atribuir");

        await RequireActiveMemberAsync(tx, technicianId, "technicianId", ct);

        var updated = existing.Clone();
        updated.Set("technicianId", technicianId);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
