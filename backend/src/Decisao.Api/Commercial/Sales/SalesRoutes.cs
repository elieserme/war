using Decisao.Api.Auth;

namespace Decisao.Api.Commercial;

internal sealed record SaleInput(Guid StoreId, SaleItem[] Items, Guid? Id = null, string Channel = "counter",
    string Status = "draft", Guid? CustomerId = null, string? CustomerName = null, string? CustomerDocument = null,
    Guid? WarehouseId = null, Guid? SellerId = null, DateOnly? IssueDate = null, DateOnly? ValidUntil = null,
    DateTimeOffset? OfflineAt = null, decimal DiscountPercent = 0, decimal GeneralDiscountAmount = 0,
    decimal FreightAmount = 0, decimal OtherAmount = 0, string? Notes = null, string? InternalNotes = null,
    Tender[]? Payments = null, bool Complete = false, Guid? PriceListId = null,
    // Preserve the serialized fingerprint of pending operations from earlier clients.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ProvisionalCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    SaleConditions? Conditions = null);
internal sealed record SaleConditions(Guid? PaymentTermId = null, DateOnly? DeliveryDate = null);
internal sealed record SaleItem(Guid ProductId, decimal Quantity, Guid? Id = null, Guid? VariantId = null,
    Guid? PackageId = null, decimal? UnitPrice = null, decimal DiscountPercent = 0, decimal DiscountAmount = 0,
    decimal CommissionPercent = 0, Batch[]? Lots = null, string? Notes = null);
internal sealed record Tender(Guid PaymentMethodId, decimal Amount, int Installments = 1, decimal? ReceivedAmount = null,
    Guid? Id = null, DateOnly? FirstDueDate = null, string? AuthorizationCode = null, string? CardBrand = null,
    string? PixTxid = null, string? Notes = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ScheduledDue[]? Schedule = null);
internal sealed record ScheduledDue(Guid PaymentTermId, string Name, DateOnly DueDate, decimal Amount);
internal sealed record SaleAction(Tender[]? Payments = null, string? Reason = null);
internal sealed record RefundItem(Guid SaleItemId, decimal Quantity);
internal sealed record RefundInput(Guid Id, string Reason, RefundItem[] Items,
    // Keep fingerprints of existing operations unchanged when these preconditions are absent.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? ExpectedReturnedAmount = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? ExpectedAmount = null);
internal sealed record OpenShift(Guid StoreId, Guid FinancialAccountId, decimal OpeningAmount = 0, Guid? FromAccountId = null);
internal sealed record ShiftAction(decimal? Amount = null, decimal? ClosingAmountDeclared = null, string? Description = null, string? Notes = null, Guid? Id = null);

internal static class SalesRoutes
{
    /// <summary>Maps sale, register and reporting operations to the commercial service.</summary>
    public static void MapSales(this RouteGroupBuilder api)
    {
        var sales = api.MapGroup("/sales-orders");
        sales.MapGet("", (AuthFlow f) => f.Commercial.SaleList());
        sales.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.SaleList(id));
        sales.MapGet("/{id:guid}/print", (AuthFlow f, Guid id) => f.Commercial.SaleList(id, true));
        sales.MapGet("/{id:guid}/returns", (AuthFlow f, Guid id) => f.Commercial.Refunds(id));
        sales.MapPost("/{id:guid}/returns", (AuthFlow f, Guid id, RefundInput body) => f.Commercial.Refund(id, body));
        sales.MapPost("/calculate", (AuthFlow f, SaleInput body) => f.Commercial.SaveSale(body, calculate: true));
        sales.MapPost("", (AuthFlow f, SaleInput body) => f.Commercial.SaveSale(body));
        sales.MapPut("/{id:guid}", (AuthFlow f, Guid id, SaleInput body) => f.Commercial.SaveSale(body, id));
        foreach (var action in new[] { "quote", "confirm", "complete", "cancel" })
            sales.MapPost("/{id:guid}/" + action, (AuthFlow f, Guid id, SaleAction? body) => f.Commercial.SaleStep(id, action, body));
        api.MapGet("/reports", (AuthFlow f) => f.Commercial.ReportCatalog());
        api.MapGet("/reports/sales-item-totals/shares", (AuthFlow f) => f.Commercial.SharedReports());
        api.MapPost("/reports/sales-item-totals/shares", (ShareInput input, AuthFlow f) => f.Commercial.PublishReport(input));
        api.MapDelete("/reports/sales-item-totals/shares/{id:guid}", (Guid id, AuthFlow f) => f.Commercial.RevokeReport(id));
        api.MapGet("/reports/sales-item-totals/versions", (AuthFlow f) => f.Commercial.SalesVersions());
        api.MapPost("/reports/sales-item-totals/versions", (SalesVersionInput input, AuthFlow f) =>
            f.Commercial.SaveSalesVersion(input));
        api.MapGet("/reports/sales-item-totals", (AuthFlow f) => f.Commercial.SalesItemTotals());
        api.MapGet("/reports/product-ranking", (AuthFlow f) => f.Commercial.ProductRanking());
        api.MapGet("/reports/commissions", (AuthFlow f) => f.Commercial.Commissions());
        var cash = api.MapGroup("/cash-sessions");
        cash.MapGet("", (AuthFlow f) => f.Commercial.Shifts());
        cash.MapGet("/current", (AuthFlow f, Guid storeId) => f.Commercial.CurrentShift(storeId));
        cash.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Shifts(id));
        cash.MapGet("/{id:guid}/summary", (AuthFlow f, Guid id) => f.Commercial.Shifts(id));
        cash.MapPost("/open", (AuthFlow f, OpenShift body) => f.Commercial.OpenRegister(body));
        foreach (var action in new[] { "supply", "withdrawal", "close" })
            cash.MapPost("/{id:guid}/" + action, (AuthFlow f, Guid id, ShiftAction body) => f.Commercial.MoveRegister(id, action, body));
    }
}
