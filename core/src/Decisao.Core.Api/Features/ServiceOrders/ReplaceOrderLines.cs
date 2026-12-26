using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public sealed record ServiceOrderEquipmentInput(
    Guid? Id = null,
    [property: Required, StringLength(100)] string? EquipmentType = null,
    [property: StringLength(100)] string? Brand = null,
    [property: StringLength(100)] string? Model = null,
    [property: StringLength(100)] string? SerialNumber = null,
    [property: StringLength(20)] string? Imei = null,
    [property: StringLength(1000)] string? Accessories = null,
    [property: StringLength(1000)] string? Condition = null,
    [property: StringLength(255)] string? PasswordHint = null,
    [property: StringLength(5000)] string? Notes = null);

public sealed record ReplaceServiceOrderEquipmentsRequest(
    ServiceOrderEquipmentInput[]? Equipments);

public sealed record ServiceOrderItemInput(
    Guid? Id = null,
    [property: Required] Guid? ProductId = null,
    [property: StringLength(255)] string? Description = null,
    [property: Required, JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? UnitPrice = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountAmount = null,
    Guid? TechnicianId = null,
    JsonArray? Lots = null);

public sealed record ReplaceServiceOrderItemsRequest(
    ServiceOrderItemInput[]? Items);

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> ReplaceEquipmentsAsync(
        HttpContext ctx,
        Guid id,
        ReplaceServiceOrderEquipmentsRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var equipments = req.Equipments ?? throw ProblemException.Invalid("equipments", "não deve ser nulo");
        if (equipments.Length > 50)
            throw ProblemException.Invalid("equipments", "Máximo de 50 equipamentos.");

        var errors = new ValidationErrors();
        for (var i = 0; i < equipments.Length; i++)
        {
            var e = equipments[i];
            if (string.IsNullOrWhiteSpace(e.EquipmentType))
                errors.Add($"equipments[{i}].equipmentType", "não deve estar em branco");
            else if (e.EquipmentType.Trim().Length > 100)
                errors.Add($"equipments[{i}].equipmentType", "deve ter no máximo 100 caracteres");
            if (e.Brand?.Length > 100) errors.Add($"equipments[{i}].brand", "deve ter no máximo 100 caracteres");
            if (e.Model?.Length > 100) errors.Add($"equipments[{i}].model", "deve ter no máximo 100 caracteres");
            if (e.SerialNumber?.Length > 100) errors.Add($"equipments[{i}].serialNumber", "deve ter no máximo 100 caracteres");
            if (e.Imei?.Length > 20) errors.Add($"equipments[{i}].imei", "deve ter no máximo 20 caracteres");
            if (e.Accessories?.Length > 1000) errors.Add($"equipments[{i}].accessories", "deve ter no máximo 1000 caracteres");
            if (e.Condition?.Length > 1000) errors.Add($"equipments[{i}].condition", "deve ter no máximo 1000 caracteres");
            if (e.PasswordHint?.Length > 255) errors.Add($"equipments[{i}].passwordHint", "deve ter no máximo 255 caracteres");
            if (e.Notes?.Length > 5000) errors.Add($"equipments[{i}].notes", "deve ter no máximo 5000 caracteres");
        }
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);

        var updated = existing.Clone();
        var eqSpec = OrderSpec.Children[0];
        updated.Children[0].Clear();

        foreach (var e in equipments)
        {
            var row = new ChildRow(eqSpec.Fields.Count) { Id = e.Id ?? Guid.CreateVersion7() };
            row.Set(eqSpec, "equipmentType", e.EquipmentType!.Trim());
            row.Set(eqSpec, "brand", NullIfBlank(e.Brand));
            row.Set(eqSpec, "model", NullIfBlank(e.Model));
            row.Set(eqSpec, "serialNumber", NullIfBlank(e.SerialNumber));
            row.Set(eqSpec, "imei", NullIfBlank(e.Imei));
            row.Set(eqSpec, "accessories", NullIfBlank(e.Accessories));
            row.Set(eqSpec, "condition", NullIfBlank(e.Condition));
            row.Set(eqSpec, "passwordHint", NullIfBlank(e.PasswordHint));
            row.Set(eqSpec, "notes", NullIfBlank(e.Notes));
            updated.Children[0].Add(row);
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> ReplaceItemsAsync(
        HttpContext ctx,
        Guid id,
        ReplaceServiceOrderItemsRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var items = req.Items ?? throw ProblemException.Invalid("items", "não deve ser nulo");
        if (items.Length > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var errors = new ValidationErrors();
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            if (it.ProductId is null)
                errors.Add($"items[{i}].productId", "não deve ser nulo");
            if (it.Quantity is null || it.Quantity.Value < 0.0001m)
                errors.Add($"items[{i}].quantity", "deve ser maior que zero");
            if (it.UnitPrice is < 0m)
                errors.Add($"items[{i}].unitPrice", "deve ser maior ou igual a 0");
            if (it.DiscountAmount is < 0m)
                errors.Add($"items[{i}].discountAmount", "deve ser maior ou igual a 0");
            if (it.Description?.Length > 255)
                errors.Add($"items[{i}].description", "deve ter no máximo 255 caracteres");
        }
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);

        var itemSpec = OrderSpec.Children[1];
        var updated = existing.Clone();
        updated.Children[1].Clear();

        foreach (var it in items)
        {
            var row = new ChildRow(itemSpec.Fields.Count) { Id = it.Id ?? Guid.CreateVersion7() };
            row.Set(itemSpec, "productId", it.ProductId!.Value);
            row.Set(itemSpec, "description", NullIfBlank(it.Description));
            row.Set(itemSpec, "quantity", Math.Round(it.Quantity!.Value, 4, MidpointRounding.AwayFromZero));
            row.Set(itemSpec, "unitPrice", it.UnitPrice.HasValue ? FinanceLedgerService.Scale2(it.UnitPrice.Value) : null);
            row.Set(itemSpec, "discountAmount", FinanceLedgerService.Scale2(it.DiscountAmount ?? 0m));
            row.Set(itemSpec, "technicianId", it.TechnicianId);
            row.Set(itemSpec, "stockApplied", false);
            row.Set(itemSpec, "lots", it.Lots?.ToJsonString() ?? "[]");
            updated.Children[1].Add(row);
        }

        // Recompute line numbers, product/service kinds, descriptions, prices, subtotals, total, and rebalance reservations
        await OrderSpec.Hooks.ValidateAsync(tx, caller, updated, existing, ct);

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
