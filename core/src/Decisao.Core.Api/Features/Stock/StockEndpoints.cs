namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    public static void MapStockEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/stock").WithTags("Stock");

        group.MapGet("/balances", ListBalancesAsync).WithSummary("List stock balances by product and warehouse");
        group.MapGet("/movements", ListMovementsAsync).WithSummary("List stock kardex movements");
        group.MapPost("/adjustments", CreateAdjustmentAsync).WithSummary("Create a manual stock entry or exit adjustment");
        group.MapPost("/movements/{id:guid}/reverse", ReverseMovementAsync).WithSummary("Reverse a manual stock movement");
        group.MapGet("/lots", ListLotsAsync).WithSummary("List tracked stock lots and serials");
        group.MapGet("/lots/{id:guid}", GetLotAsync).WithSummary("Get stock lot details");
        group.MapGet("/lots/{id:guid}/trace", TraceLotAsync).WithSummary("Trace movements of a stock lot");

        routes.MapGet("/v1/products/{id:guid}/stock", GetProductStockAsync)
            .WithTags("Stock")
            .WithSummary("Get stock balances of a specific product across warehouses");

        routes.MapGet("/v1/products/{id:guid}/movements", GetProductMovementsAsync)
            .WithTags("Stock")
            .WithSummary("Get stock movement history of a specific product");
    }
}
