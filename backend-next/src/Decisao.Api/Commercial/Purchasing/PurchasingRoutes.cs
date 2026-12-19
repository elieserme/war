using System.Text.Json.Serialization;
using Decisao.Api.Auth;

namespace Decisao.Api.Commercial;

internal sealed record PurchaseInput(Guid SupplierId, PurchaseItem[] Items, Guid? Id = null,
    Guid? WarehouseId = null, Guid? StoreId = null, Guid? PurchaseOrderId = null,
    DateOnly? IssueDate = null, DateOnly? ExpectedDate = null, Guid? PaymentTermId = null,
    decimal FreightAmount = 0, decimal InsuranceAmount = 0, decimal OtherCosts = 0,
    string? InvoiceNumber = null, string? InvoiceSeries = null, string? InvoiceKey = null,
    DateOnly? InvoiceDate = null, bool GeneratePayable = true, string? Notes = null,
    string? InternalNotes = null, Guid? FinancialCategoryId = null);

internal sealed record OrderShare(Guid OrderId, Guid OrderLineId, decimal BaseQuantity);

internal sealed record PurchaseItem(Guid ProductId, decimal Quantity, decimal UnitCost, Guid? Id = null,
    Guid? VariantId = null, Guid? PackageId = null, string? Description = null, string? SupplierSku = null,
    decimal DiscountAmount = 0, Guid? PurchaseOrderItemId = null, Batch[]? Lots = null,
    bool UpdateSalePrice = false, decimal? NewSalePrice = null, OrderShare[]? Allocations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? WeightKg = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? VolumeLiters = null);

internal sealed record PurchaseLine(Guid Id, Guid ProductId, Guid VariantId, Guid PackageId, string Description,
    string Sku, string? SupplierSku, decimal Factor, decimal Quantity, decimal UnitCost, decimal DiscountAmount,
    decimal Total, Guid? PurchaseOrderItemId, Batch[] Lots, decimal? NewSalePrice, decimal ApportionedCosts = 0,
    decimal ReceivedQuantity = 0, Guid? MovementId = null, OrderShare[]? Allocations = null, string? Unit = null,
    decimal? WeightKg = null, decimal? VolumeLiters = null, decimal ReturnedQuantity = 0, Guid? ReceiptLineId = null)
{
    public decimal BaseQuantity => Quantity * Factor;
    public decimal LandedCost => decimal.Round((Total + ApportionedCosts) / BaseQuantity, 4, MidpointRounding.AwayFromZero);
}

internal sealed record ReceiptPortion(Guid LineId, decimal Quantity, decimal? ExpectedReturned, string Reason);

internal sealed record PurchaseAction(string? Reason = null, Guid? PriceListId = null);

internal static class PurchasingRoutes
{
    internal static void MapPurchasing(this RouteGroupBuilder api)
    {
        foreach (var kind in new[] { "request", "order", "receipt" })
        {
            var group = api.MapGroup("/purchase-" + kind + "s");
            group.MapGet("", (AuthFlow f) => f.Commercial.ReadPurchases(kind));
            group.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.ReadPurchases(kind, id));
            group.MapPost("", (AuthFlow f, PurchaseInput body) => f.Commercial.SavePurchase(kind, body));
            group.MapPut("/{id:guid}", (AuthFlow f, Guid id, PurchaseInput body) => f.Commercial.SavePurchase(kind, body, id));
            group.MapPost("/{id:guid}/cancel", (AuthFlow f, Guid id, PurchaseAction? body) =>
                f.Commercial.PurchaseActionFor(kind, id, "cancel", body));
        }
        api.MapPost("/purchase-requests/{id:guid}/approve", (AuthFlow f, Guid id) =>
            f.Commercial.PurchaseActionFor("request", id, "approve"));
        api.MapPost("/purchase-orders/{id:guid}/send", (AuthFlow f, Guid id) =>
            f.Commercial.PurchaseActionFor("order", id, "send"));
        api.MapPost("/purchase-orders/{id:guid}/receive", (AuthFlow f, Guid id) =>
            f.Commercial.PurchaseActionFor("order", id, "receive"));
        foreach (var action in new[] { "confirm", "return", "approve-prices" })
            api.MapPost("/purchase-receipts/{id:guid}/" + action, (AuthFlow f, Guid id, PurchaseAction? body) =>
                f.Commercial.PurchaseActionFor("receipt", id, action, body));
        api.MapGet("/purchase-receipts/cost-measures", () => Results.Ok(new { enabled = true }));
        api.MapPost("/purchase-receipts/{id:guid}/return-item", (AuthFlow f, Guid id, ReceiptPortion body) =>
            f.Commercial.ReturnReceiptItem(id, body));
        api.MapGet("/purchase-returns", (AuthFlow f) => f.Commercial.ReadPurchases("return"));
        api.MapGet("/purchase-returns/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.ReadPurchases("return", id));
        api.MapPost("/purchase-receipts/parse-nfe-xml", (AuthFlow f, InvoiceInput body) => f.Commercial.Invoice(body, false));
        api.MapPost("/purchase-receipts/import-nfe", (AuthFlow f, InvoiceInput body) => f.Commercial.Invoice(body, true));
    }
}
