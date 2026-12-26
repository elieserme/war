using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public sealed record CalculateSalesOrderItemRequest(
    [property: Required] Guid? ProductId,
    [property: StringLength(255)] string? Description = null,
    [property: Required, JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? UnitPrice = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountPercent = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? CommissionPercent = null,
    [property: StringLength(5000)] string? Notes = null);

public sealed record CalculateSalesOrderRequest(
    Guid? Id = null,
    Guid? StoreId = null,
    Guid? CustomerId = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountPercent = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? GeneralDiscountAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? FreightAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? OtherAmount = null,
    CalculateSalesOrderItemRequest[]? Items = null);

public static partial class SalesEndpoints
{
    private static async Task<IResult> CalculateOrderAsync(
        HttpContext ctx,
        CalculateSalesOrderRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.create", ct);
        if (req.StoreId.HasValue)
            caller.RequireStoreAccess(req.StoreId.Value);

        var items = req.Items ?? [];
        if (items.Length == 0)
            throw ProblemException.Invalid("items", "não deve estar vazio");
        if (items.Length > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var errors = new ValidationErrors();
        var genPct = req.DiscountPercent ?? 0m;
        var genAmtInput = req.GeneralDiscountAmount ?? 0m;
        var freight = FinanceLedgerService.Scale2(req.FreightAmount ?? 0m);
        var other = FinanceLedgerService.Scale2(req.OtherAmount ?? 0m);

        if (genPct < 0m || genPct > 100m)
            errors.Add("discountPercent", "deve estar entre 0 e 100");
        if (genAmtInput < 0m)
            errors.Add("generalDiscountAmount", "deve ser maior ou igual a 0");
        if (freight < 0m)
            errors.Add("freightAmount", "deve ser maior ou igual a 0");
        if (other < 0m)
            errors.Add("otherAmount", "deve ser maior ou igual a 0");

        var productIds = new HashSet<Guid>();
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            if (it.ProductId is null)
                errors.Add($"items[{i}].productId", "não deve ser nulo");
            else
                productIds.Add(it.ProductId.Value);

            if (it.Quantity is null || it.Quantity.Value < 0.0001m)
                errors.Add($"items[{i}].quantity", "deve ser maior que zero");
            if (it.UnitPrice is < 0m)
                errors.Add($"items[{i}].unitPrice", "deve ser maior ou igual a 0");
            if (it.DiscountPercent is < 0m or > 100m)
                errors.Add($"items[{i}].discountPercent", "deve estar entre 0 e 100");
            if (it.DiscountAmount is < 0m)
                errors.Add($"items[{i}].discountAmount", "deve ser maior ou igual a 0");
            if (it.CommissionPercent is < 0m or > 100m)
                errors.Add($"items[{i}].commissionPercent", "deve estar entre 0 e 100");
        }
        errors.ThrowIfAny();

        var products = await LoadPreviewProductsAsync(db, caller, productIds, ct);
        var draft = PreviewOrder(req, items, products, caller, DateTimeOffset.UtcNow);
        return Results.Text(draft.ToJsonString(), "application/json");
    }
}
