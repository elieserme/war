using System.ComponentModel.DataAnnotations;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record ReasonRequest(
    [property: Required, StringLength(1000)] string Reason);

public static partial class PurchasesEndpoints
{
    private static async Task<IResult> SendOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.approve", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "enviar");

        var updated = existing.Clone();
        updated.Set("status", "sent");
        updated.Set("sentAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.approve", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "sent"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", reason);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }
}
