using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    public static string[] AllowedTransitions(string from) => from switch
    {
        "open" => ["diagnosing", "in_progress", "cancelled"],
        "diagnosing" => ["awaiting_approval", "in_progress", "cancelled"],
        "awaiting_approval" => ["cancelled"],
        "approved" => ["in_progress", "cancelled"],
        "in_progress" => ["awaiting_parts", "cancelled"],
        "awaiting_parts" => ["in_progress", "cancelled"],
        "completed" => ["in_progress", "cancelled"],
        _ => []
    };

    private static async Task<IResult> MoveStatusAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var to = AuthParitySupport.OptionalString(body, "status")?.Trim();
        var notes = AuthParitySupport.OptionalString(body, "notes");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(to) || to is not ("diagnosing" or "awaiting_approval" or "in_progress" or "awaiting_parts" or "cancelled"))
            errors.Add("status", "status inválido");
        if (notes is not null && notes.Length > 1000)
            errors.Add("notes", "deve ter no máximo 1000 caracteres");
        errors.ThrowIfAny();

        if (to == "cancelled")
            return await CancelInternalAsync(ctx, id, string.IsNullOrWhiteSpace(notes) ? "Cancelada" : notes.Trim(), caller, db, ct);

        caller.Require("service_orders.update");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var from = existing.GetString("status") ?? string.Empty;
        if (!AllowedTransitions(from).Contains(to!, StringComparer.Ordinal))
            throw ProblemException.Conflict("invalid_transition", $"A OS não vai de {from} para {to}.");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;

        if (from == "completed")
        {
            caller.Require("service_orders.complete");
            await ReturnAppliedPartsAsync(tx, updated, ct);
            updated.Set("completedAt", null);
            updated.Set("warrantyUntil", null);
        }

        if (to == "in_progress")
        {
            if (updated.GetInstant("startedAt") is null)
                updated.Set("startedAt", tx.Now);
            if (!updated.GetBool("stockReserved"))
            {
                var partLines = ExtractPartLines(updated, onlyNotApplied: true);
                await StockService.ReserveAsync(tx, warehouseId, partLines, ct);
                updated.Set("stockReserved", true);
            }
        }
        else if (to == "awaiting_approval")
        {
            updated.Set("approvalStatus", "pending");
        }

        updated.Set("status", to);
        await RecordStatusHistoryAsync(tx, id, from, to!, notes, ct);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task RecordStatusHistoryAsync(DbWriteTx tx, Guid orderId, string? fromStatus, string toStatus, string? notes, CancellationToken ct)
    {
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        await tx.Sql("""
            insert into service_order_status_history (
                company_uuid, id, created_at, created_by, service_order_id, from_status, to_status, notes, changed_at)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $3)
            """).ExecuteAsync([
            tx.TenantId,
            Guid.CreateVersion7(),
            tx.Now,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            orderId,
            fromStatus,
            toStatus,
            cleanNotes
        ], ct);
    }
}
