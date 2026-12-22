using System.Globalization;
using static Decisao.Infrastructure.StockWire;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Selects sales eligible for the report under the reader's permissions.</summary>
    private IQueryable<Decisao.Domain.Commercial.Sale> ReportSales()
    {
        Require("reports.sales");
        var (start, end) = Period();

        var sales = Sales().Where(x => x.ServiceOrderId == null && x.Status == "completed" &&
            x.IssueDate >= start && x.IssueDate <= end);
        if (Filter("storeId") is Guid store) sales = sales.Where(x => x.StoreId == store);
        if (Filter("sellerId") is Guid seller) sales = sales.Where(x => x.SellerId == seller);

        return sales;
    }

    /// <summary>Ranks sold products using historical package data and accounting for returns.</summary>
    internal async Task<IResult> ProductRanking()
    {
        var sales = ReportSales();
        var (skip, size) = Paging();
        // Aggregate all eligible lines before paging. Display the most recent sold name.
        var totals = new Dictionary<Guid, (string Name, decimal Units, decimal Amount)>();
        await foreach (var json in sales.OrderBy(x => x.Number).Select(x => x.Lines)
            .AsAsyncEnumerable().WithCancellation(Ct))
        {
            foreach (var line in Parse<SoldLine>(json))
            {
                var product = line.Product;
                if (line.Returned >= product.Quantity) continue;
                var current = totals.GetValueOrDefault(product.ProductId);
                totals[product.ProductId] = (product.Name,
                    current.Units + product.BaseQuantity - line.Returned * product.Factor,
                    current.Amount + line.Net - line.Refunded);
            }
        }

        http.Response.Headers["X-Total-Count"] = totals.Count.ToString(CultureInfo.InvariantCulture);
        return Results.Ok(totals.OrderByDescending(x => x.Value.Units).ThenBy(x => x.Key)
            .Skip(skip).Take(size).Select(x => new
            {
                productId = x.Key, x.Value.Name, baseQuantity = Qty(x.Value.Units), total = Money(x.Value.Amount)
            }));
    }
}
