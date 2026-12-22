using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record RefundAllocation(Guid SaleItemId, decimal Quantity, decimal? Before);

internal sealed partial class SalesService
{
    /// <summary>Projects a recorded refund with its originating sale.</summary>
    private static object RefundView(SaleReturn r) => new { r.Id, r.SaleId, r.Reason, r.ActorId, r.CreatedAt,
        r.CashSessionId, amount = Money(r.Amount), items = Parse<RefundItem>(r.Lines) };

    /// <summary>Lists visible sales returns and refund records.</summary>
    internal async Task<IResult> Refunds(Guid id)
    {
        Require("sales.read");
        if (!await Sales().AnyAsync(x => x.Id == id, Ct)) throw Missing();
        var list = await Finance<SaleReturn>().Where(x => x.SaleId == id).OrderBy(x => x.Id).ToListAsync(Ct);
        return Results.Ok(list.Select(RefundView));
    }

    /// <summary>Reconciles returned quantities and compensates the eligible financial amounts once.</summary>
    internal async Task<IResult> Refund(Guid id, RefundInput input)
    {
        Require("sales.cancel");
        await Lock();
        var d = await Sales().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (d.ServiceOrderId != null) throw Conflict("source_document");
        if (!Ids.IsV7(input.Id)) throw Invalid("id");
        var hash = SalesHash(input);
        if (await Finance<SaleReturn>().SingleOrDefaultAsync(x => x.Id == input.Id, Ct) is { } old)
        {
            if (old.SaleId != id || old.ActorId != db.Scope.ActorId || old.Fingerprint != hash) throw Conflict("operation_conflict");
            return Results.Ok(RefundView(old));
        }
        if (input.ExpectedReturnedAmount is decimal previous && previous != d.ReturnedAmount)
            throw Conflict("return_changed");
        if (await HasNationalDispatch(d)) throw Conflict("nfse_dispatch_conflict");
        if (await InvoiceCancellationBlocksRefund(d)) throw Conflict("nfe_cancellation_conflict");
        if (await RetailDispatches(d).AnyAsync(x => x.CancelStatus != null && x.CancelStatus != "rejected",Ct))
            throw Conflict("nfce_cancellation_conflict");
        if (d.Status != "completed" || !await financeService.Obligations().AnyAsync(x => x.SaleId == id && x.Status == "paid", Ct))
            throw Conflict("settlement_required");
        if (input.Items is not { Length: > 0 and <= 500 } || input.Items.Any(x => x == null) ||
            input.Items.DistinctBy(x => x.SaleItemId).Count() != input.Items.Length) throw Invalid("items");
        var shift = await OwnSession(d.StoreId) ?? throw Conflict("cash_session_required");
        var allocations = new List<RefundAllocation>();
        var ret = Book(new SaleReturn { Id = input.Id, SaleId = id, ActorId = db.Scope.ActorId,
            Reason = Text(input.Reason, "reason"), Fingerprint = hash, CashSessionId = shift.Id });
        var site = await inventoryService.SiteFor(d.WarehouseId);
        var lines = Parse<SoldLine>(d.Lines);
        decimal cost = 0;
        foreach (var item in input.Items)
        {
            var index = Array.FindIndex(lines, x => x.Id == item.SaleItemId);
            if (index < 0) throw Invalid("saleItemId");
            var line = lines[index];
            Number(item.Quantity, "quantity", 4);
            if (item.Quantity == 0 || line.Returned + item.Quantity > line.Product.Quantity) throw Conflict("quantity_exceeds_sale");
            allocations.Add(new(item.SaleItemId,item.Quantity,line.Returned));
            var next = line with { Returned = line.Returned + item.Quantity };
            // Subtract cumulative rounded totals. Rounding each partial return independently can lose or create a cent.
            ret.Amount += next.Refunded - line.Refunded;
            if (line.Stock)
            {
                // The sale snapshot identifies the full lot allocation. A partial quantity alone cannot identify which lots came back.
                if (line.Lots.Length > 0 && item.Quantity != line.Product.Quantity) throw Invalid("lots");
                var p = await inventoryService.PositionFor(site, line.Product.ProductId, line.Product.VariantId);
                await inventoryService.Move(p, item.Quantity * line.Product.Factor, line.Cost, "reversal", ret.Id, "sale_return",
                    line.Lots, reversal: item.Quantity == line.Product.Quantity ? line.MovementId : null);
                var unit = line.Product.Factor * line.Cost!.Value;
                cost += Cents(next.Returned * unit) - Cents(line.Returned * unit);
            }
            lines[index] = next;
        }
        if (input.ExpectedAmount is decimal expected && expected != ret.Amount) throw Conflict("return_changed");
        if (ret.Amount <= 0 || ret.Amount > shift.Expected) throw Conflict("insufficient_cash");
        ret.Lines = Serialize(allocations);
        shift.Refunds += ret.Amount;
        d.Lines = Serialize(lines);
        d.ReturnedAmount += ret.Amount;
        Book(new CashEntry { SaleId = d.Id, CashSessionId = shift.Id, AccountId = shift.FinancialAccountId,
            Principal = ret.Amount, Delta = -ret.Amount, ActorId = db.Scope.ActorId, OperationId = ret.Id, Kind = "sale_return",
            Description = ret.Reason, Date = Today, Fingerprint = hash });
        financeService.Pair(ret.Id, d.StoreId, Today, "sale_return", "returns", FinanceService.CashCode(shift.FinancialAccountId), ret.Amount);
        financeService.Pair(ret.Id, d.StoreId, Today, "sale_return", "inventory", "cogs", cost);
        return Results.Json(RefundView(ret), statusCode: 201);
    }

    /// <summary>Calculates commissions against sales and their settlement history.</summary>
    internal async Task<IResult> Commissions()
    {
        Require("reports.sales");
        var (start, end) = financeService.Period();
        var q = Sales().Where(x => x.ServiceOrderId == null && x.Status == "completed" && x.IssueDate >= start && x.IssueDate <= end);
        if (Filter("sellerId") is Guid seller) q = q.Where(x => x.SellerId == seller);
        if (Filter("storeId") is Guid store) q = q.Where(x => x.StoreId == store);
        var docs = await QueryPageAsync(q.OrderByDescending(x => x.Number));
        var ids = docs.Select(x => x.Id).ToArray();
        var paid = await (from t in financeService.Obligations() join i in Finance<Installment>() on t.Id equals i.TitleId
                          where t.SaleId != null && ids.Contains(t.SaleId.Value)
                          group i by t.SaleId into g select new { Id = g.Key, Paid = g.Sum(i => i.Paid) })
            .ToDictionaryAsync(x => x.Id!.Value, x => x.Paid, Ct);
        return Results.Ok(docs.Select(d =>
        {
            var accrued = Parse<SoldLine>(d.Lines).Sum(x => Cents((x.Net - x.Refunded) * x.CommissionPercent / 100));
            return new { saleId = d.Id, d.SellerId, d.StoreId, d.IssueDate, accrued = Money(accrued),
                released = Money(Cents(accrued * paid.GetValueOrDefault(d.Id) / d.Total)) };
        }));
    }
}
