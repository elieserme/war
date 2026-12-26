using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> CompleteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        var diagnosis = AuthParitySupport.OptionalString(body, "diagnosis");
        var solution = AuthParitySupport.OptionalString(body, "solution");
        int? warrantyDays = null;
        if (body.TryGetPropertyValue("warrantyDays", out var wdNode) && wdNode is not null)
        {
            if (wdNode is not JsonValue wdv || !wdv.TryGetValue<int>(out var wdVal))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'warrantyDays' deve ser um número inteiro.");
            warrantyDays = wdVal;
        }

        var errors = new ValidationErrors();
        if (diagnosis is not null && diagnosis.Length > 5000)
            errors.Add("diagnosis", "deve ter no máximo 5000 caracteres");
        if (solution is not null && solution.Length > 5000)
            errors.Add("solution", "deve ter no máximo 5000 caracteres");
        if (warrantyDays is < 0 or > 3650)
            errors.Add("warrantyDays", "deve estar entre 0 e 3650");
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var current = existing.GetString("status") ?? string.Empty;
        var approval = existing.GetString("approvalStatus") ?? string.Empty;
        if (current != "in_progress" && !(current == "awaiting_approval" && approval == "rejected"))
            throw GenericCrudEngine.InvalidDocumentStatus(current, "concluir");

        var updated = existing.Clone();
        if (diagnosis is not null) updated.Set("diagnosis", diagnosis);
        if (solution is not null) updated.Set("solution", solution);
        if (warrantyDays.HasValue) updated.Set("warrantyDays", warrantyDays.Value);

        if (string.IsNullOrWhiteSpace(updated.GetString("diagnosis")) && string.IsNullOrWhiteSpace(updated.GetString("solution")))
            throw ProblemException.Invalid("solution", "Informe o diagnóstico ou a solução.");

        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];

        await StockService.CheckItemLotsAsync(tx, updated, 1, required: true, ct);

        var unappliedParts = new List<(ChildRow Row, StockLine Line)>();
        foreach (var row in updated.Children[1])
        {
            if (row.Get(itemSpec, "kind") as string == "product" && row.Get(itemSpec, "stockApplied") is not true)
            {
                unappliedParts.Add((row, new StockLine(
                    (Guid)row.Get(itemSpec, "productId")!,
                    (decimal)row.Get(itemSpec, "quantity")!,
                    Lots: StockService.ItemLots(itemSpec, row))));
            }
        }

        if (updated.GetBool("stockReserved"))
        {
            await StockService.ReleaseAsync(tx, warehouseId, unappliedParts.Select(x => x.Line).ToArray(), ct);
            updated.Set("stockReserved", false);
        }

        if (unappliedParts.Count > 0)
        {
            var moved = await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionOut,
                new StockMoveSource("service_order", "service_order", id),
                unappliedParts.Select(x => x.Line).ToArray(),
                allowNegative: false,
                ct);

            for (var i = 0; i < unappliedParts.Count; i++)
            {
                decimal unitCost;
                if (moved[i] is not null)
                {
                    unitCost = moved[i]!.UnitCost;
                }
                else
                {
                    var cCmd = tx.Sql("select average_cost from active_product where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
                    unitCost = await cCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, unappliedParts[i].Line.ProductId], ct) is decimal d ? d : 0m;
                }
                unappliedParts[i].Row.Set(itemSpec, "unitCost", StockService.Scale(unitCost, 4));
                unappliedParts[i].Row.Set(itemSpec, "stockApplied", true);
            }
        }

        var wd = Math.Max((int)(updated.Get("warrantyDays") ?? 90), 0);
        updated.Set("status", "completed");
        updated.Set("completedAt", tx.Now);
        updated.Set("warrantyUntil", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(wd));
        await RecordStatusHistoryAsync(tx, id, current, "completed", null, ct);

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
