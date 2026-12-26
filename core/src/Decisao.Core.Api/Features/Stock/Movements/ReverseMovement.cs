using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> ReverseMovementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            Guid productId, warehouseId;
            string direction, reason;
            decimal quantity, unitCost;
            string? sourceType;
            Guid? sourceId;

            {
                var sel = tx.Sql("""
                    select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
                    from stock_movement
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and id = $3
                    for update
                    """);
                await using var r = await sel.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();

                productId = r.GetGuid(0);
                warehouseId = r.GetGuid(1);
                direction = r.GetString(2);
                reason = r.GetString(3);
                quantity = r.GetDecimal(4);
                unitCost = r.GetDecimal(5);
                sourceType = r.IsDBNull(6) ? null : r.GetString(6);
                sourceId = r.IsDBNull(7) ? null : r.GetGuid(7);
            }

            if (sourceType != "manual" || reason == "reversal")
                throw ProblemException.Conflict("not_reversible", "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.");

            // Check after locking the original so a waiting retry sees the committed reversal.
            {
                var check = tx.Sql("select exists (select 1 from stock_movement where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and reversal_of = $3)");
                if ((bool)(await check.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct))!)
                    throw ProblemException.Conflict("already_reversed", "Este movimento já foi estornado.");
            }

            var opposite = direction == StockService.DirectionIn ? StockService.DirectionOut : StockService.DirectionIn;
            var movLots = await StockService.LoadMovementLotsAsync(tx, [id], ct);
            var moved = await StockService.MoveLinesAsync(
                tx,
                warehouseId,
                opposite,
                new StockMoveSource("reversal", "manual", sourceId, id, LotsOptional: true),
                [new StockLine(productId, quantity, unitCost, "Estorno", movLots.TryGetValue(id, out var ml) ? ml : null)],
                allowNegative: false,
                ct);

            reversalId = moved[0]!.MovementId;
            await tx.CommitAsync(ct);
        }

        var (items, _) = await QueryMovementsAsync(
            db, caller, null, null, null, string.Empty, string.Empty, string.Empty, null, null, [reversalId], null, caller.Can(ProductsEndpoints.ViewCostPermission), ct);

        return Results.Ok(items[0]);
    }
}
