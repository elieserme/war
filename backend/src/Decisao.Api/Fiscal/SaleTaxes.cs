using System.Text.Json;
using Decisao.Api.Commercial;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record SaleTaxInput(string Operation, string Destination, string Recipient, string? Municipality = null);

internal sealed partial class FiscalService
{
    // Round cumulative targets so the last line absorbs the remainder exactly as in the document.
    /// <summary>Distributes sale amounts across the fiscal lines.</summary>
    private static IEnumerable<(SoldLine Line, ItemAmounts Amounts)> Allocate(SoldLine[] selected, decimal freight, decimal other)
    {
        var subtotal = selected.Sum(x => x.Net);
        decimal accumulated = 0, allocated = 0, otherAllocated = 0;
        foreach (var line in selected)
        {
            accumulated += line.Net;
            var target = freight == 0 ? 0 : decimal.Round(freight * (accumulated / subtotal),2,MidpointRounding.AwayFromZero);
            var otherTarget = other == 0 ? 0 : decimal.Round(other * (accumulated / subtotal),2,MidpointRounding.AwayFromZero);
            var amounts = new ItemAmounts(line.Product.Quantity,line.Price,line.Discount + line.Share,target - allocated,otherTarget - otherAllocated);
            otherAllocated = otherTarget;
            allocated = target;
            yield return (line, amounts);
        }
    }

    /// <summary>Selects eligible source lines and reports missing fiscal data.</summary>
    private async Task<(SoldLine[] Lines, SoldLine[] Selected, IResult? Error)> SelectLines(Sale sale, bool service)
    {
        var lines = JsonSerializer.Deserialize<SoldLine[]>(sale.Lines)!;
        var ids = lines.Select(x => x.Product.ProductId).Distinct().ToArray();
        var kinds = await db.Set<Product>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,x => x.Kind,Ct);
        if (kinds.Count != ids.Length || lines.Any(x => x.Returned != 0) ||
            lines.Sum(x => x.Net) + sale.FreightAmount + sale.OtherAmount != sale.Total) return (lines,[],Error(409,"source_mismatch"));
        var selected = lines.Where(x => (kinds[x.Product.ProductId] == "service") == service).ToArray();
        if (selected.Length == 0 || sale.FreightAmount != 0 && kinds.Values.All(k => k == "service"))
            return (lines,[],Error(422,"unsupported_items"));
        return (lines,selected,null);
    }

    /// <summary>Limits the fiscal source query to authorized sales.</summary>
    private IQueryable<Sale> VisibleSales(Guid store)
    {
        var all = can("sales.view_all");
        return Sources(store).Where(s => all || s.SellerId == db.Scope.ActorId);
    }

    /// <summary>Retrieves the assessments recorded for a sale.</summary>
    internal async Task<IResult> SaleHistory(Guid store, Guid saleId)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!can("sales.read")) return Error(403,"forbidden");
        if (!await VisibleSales(store).AnyAsync(s => s.Id == saleId,Ct)) return Missing();
        var docs = await Rows<LocalDocument>(store).Where(d => d.SaleId == saleId)
            .OrderByDescending(d => d.CreatedAt).Select(d => new { d.Id,d.Model,d.Status,d.CreatedAt }).ToArrayAsync(Ct);
        return Results.Ok(docs);
    }

    /// <summary>Previews sale taxes before creating the document.</summary>
    internal async Task<IResult> PreviewSale(Guid store, Guid saleId, SaleTaxInput input)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!can("sales.read")) return Error(403,"forbidden");
        if (!ValidContext(input.Operation,input.Destination,input.Recipient,input.Municipality))
            return Error(422,"invalid_document_context");
        await CommercialLock();
        var sale = await VisibleSales(store).SingleOrDefaultAsync(s => s.Id == saleId,Ct);
        if (sale == null) return Missing();
        if (sale.Status != "completed" || sale.ReturnedAmount != 0) return Error(409,"unsupported_sale");
        var service = input.Operation == "service";
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null) return Error(422,"issuer_missing");
        if (service && issuer.ServiceProvider != "national") return Error(422,"provider_missing");
        if (service && sale.OtherAmount != 0) return Error(409,"unsupported_sale");
        var (lines,selected,sourceError) = await SelectLines(sale,service);
        if (sourceError != null) return sourceError;
        var freight = service ? 0 : sale.FreightAmount;
        if ((freight != 0 || sale.OtherAmount != 0) && selected.Sum(l => l.Net) <= 0)
            return Error(422,"unsupported_freight");
        var items = new List<object>();
        foreach (var (line,amounts) in Allocate(selected,freight,sale.OtherAmount))
        {
            var assessment = new Assessment(Ids.New(),sale.IssueDate,input.Operation,input.Destination,input.Recipient,
                line.Product.ProductId,amounts,line.Product.VariantId,input.Municipality);
            var (snapshot,failure) = await Compute(store,assessment,save:false);
            var problem = failure == null ? null : (failure as IValueHttpResult)?.Value ?? new { code = "item_unavailable" };
            items.Add(new { line.Id, line.Product, line.Net, problem,
                tax = snapshot == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(snapshot) });
        }
        return Results.Ok(new { saleId,sale.IssueDate,items,excluded = lines.Length-selected.Length });
    }
}
