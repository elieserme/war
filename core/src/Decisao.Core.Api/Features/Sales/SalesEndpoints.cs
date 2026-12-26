using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static DateOnly TodayLocal() => BusinessDate.Today;

    public static void MapSalesEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/calculate", CalculateOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Preview sales order totals, item/general discounts, freight, and apportioned discounts without persisting")
            .Produces<JsonObject>();

        routes.MapGet("/v1/sales-orders/{id:guid}/print", PrintOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Get data for printing the sales order / quote receipt")
            .Produces<JsonObject>();

        routes.MapPost("/v1/sales-orders/{id:guid}/review", ReviewOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Mark an offline sales order stock_review flag as resolved")
            .Produces<JsonObject>();

        routes.MapPost("/v1/sales-orders/{id:guid}/quote", ConvertToQuoteAsync)
            .WithTags("SalesOrders")
            .WithSummary("Convert draft sales order to quote");

        routes.MapPost("/v1/sales-orders/{id:guid}/confirm", ConfirmOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Confirm sales order and reserve stock");

        routes.MapPost("/v1/sales-orders/{id:guid}/complete", CompleteOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Complete sales order: move stock out and post payments/receivables");

        routes.MapPost("/v1/sales-orders/{id:guid}/cancel", CancelOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Cancel sales order and reverse stock/financials if applicable");

        routes.MapPost("/v1/sales-orders/{id:guid}/duplicate", DuplicateOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Duplicate an existing sales order as a fresh draft");

        routes.MapGet("/v1/sales-orders/{id:guid}/returns", ReturnsAsync)
            .WithSummary("Read the sale refund history").Produces<JsonArray>();
        routes.MapPost("/v1/sales-orders/{id:guid}/returns", ReturnAsync)
            .WithSummary("Return sold items and refund from the open cash session").Produces<JsonObject>(201).Produces<JsonObject>();
        routes.MapCrudResource("/v1/sales-orders", OrderSpec, "SalesOrders");
    }

    private static async Task<CrudRecord> FindVisibleForUpdateAsync(DbWriteTx tx, CallerContext caller, Guid id, CancellationToken ct)
    {
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();
        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, existing))
            throw ProblemException.NotFound();
        return existing;
    }
}
