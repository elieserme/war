using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    // Draft checks do not reserve the order. Revalidate the complete set under the company lock.
    private async Task ApplyOrder(Purchase receipt, int direction)
    {
        var links = new List<ReceiptAllocation>();
        foreach (var incoming in Parse<PurchaseLine>(receipt.Lines))
        {
            var split = incoming.Allocations ?? [];
            if (receipt.OriginId is Guid origin && incoming.PurchaseOrderItemId is Guid item)
                split = [new OrderShare(origin, item, incoming.BaseQuantity)];
            if (split.Length == 0) continue;
            if (split.Length > 100 || split.Any(x => x == null || x.BaseQuantity is <= 0 or >= 100000000000000m ||
                decimal.Round(x.BaseQuantity, 4) != x.BaseQuantity) || split.Sum(x => x.BaseQuantity) != incoming.BaseQuantity ||
                split.DistinctBy(x => (x.OrderId, x.OrderLineId)).Count() != split.Length) throw Invalid("allocations");
            foreach (var share in split)
                links.Add(new ReceiptAllocation { ReceiptId = receipt.Id, ReceiptLineId = incoming.Id,
                    OrderId = share.OrderId, OrderLineId = share.OrderLineId, BaseQuantity = share.BaseQuantity });
        }
        if (links.Count > 1000) throw Invalid("allocations");
        var incomingLines = Parse<PurchaseLine>(receipt.Lines).ToDictionary(x => x.Id);
        foreach (var group in links.GroupBy(x => x.OrderId))
        {
            var order = await PurchaseById("order", group.Key);
            if (order.SupplierId != receipt.SupplierId || order.WarehouseId != receipt.WarehouseId ||
                order.Status is not ("sent" or "partially_received") && !(direction < 0 && order.Status == "received"))
                throw Conflict("order_unavailable");
            var lines = Parse<PurchaseLine>(order.Lines);
            foreach (var link in group)
            {
                var incoming = incomingLines[link.ReceiptLineId];
                var i = Array.FindIndex(lines, x => x.Id == link.OrderLineId);
                if (i < 0 || lines[i].VariantId != incoming.VariantId) throw Invalid("purchaseOrderItemId");
                var delta = link.BaseQuantity / lines[i].Factor;
                if (decimal.Round(delta, 4) != delta) throw Invalid("allocations");
                var qty = lines[i].ReceivedQuantity + (direction < 0 ? -delta : delta);
                if (qty < 0 || qty > lines[i].Quantity) throw Conflict("quantity_exceeds_order");
                lines[i] = lines[i] with { ReceivedQuantity = qty };
                if (direction > 0) RegisterPurchase(link);
            }
            if (direction == 0) continue;
            order.Lines = Serialize(lines);
            order.Status = lines.All(x => x.ReceivedQuantity == x.Quantity) ? "received" :
                lines.Any(x => x.ReceivedQuantity > 0) ? "partially_received" : "sent";
        }
        if (direction < 0)
            foreach (var link in await Purchases<ReceiptAllocation>().Where(x => x.ReceiptId == receipt.Id).ToListAsync(Ct))
                link.Reversed = true;
    }

    private async Task<IResult> CopyPending(Purchase d)
    {
        var fromOrder = d.Kind == "order";
        var items = Parse<PurchaseLine>(d.Lines).Where(x => x.Quantity > x.ReceivedQuantity).Select(x =>
            new PurchaseItem(x.ProductId, x.Quantity - x.ReceivedQuantity, x.UnitCost, VariantId: x.VariantId,
                PackageId: x.PackageId, Description: x.Description, SupplierSku: x.SupplierSku,
                DiscountAmount: Cents(x.DiscountAmount * (x.Quantity - x.ReceivedQuantity) / x.Quantity),
                PurchaseOrderItemId: fromOrder ? x.Id : null)).ToArray();
        var first = d.Status != "partially_received";
        var input = new PurchaseInput(d.SupplierId, items, WarehouseId: d.WarehouseId,
            PurchaseOrderId: fromOrder ? d.Id : null, PaymentTermId: d.PaymentTermId,
            FreightAmount: first ? d.FreightAmount : 0, InsuranceAmount: first ? d.InsuranceAmount : 0,
            OtherCosts: first ? d.OtherCosts : 0, GeneratePayable: d.GeneratePayable, Notes: d.Notes, FinancialCategoryId: d.FinancialCategoryId);
        if (!fromOrder) d.Status = "approved";
        return await SavePurchase(fromOrder ? "receipt" : "order", input, requestId: fromOrder ? null : d.Id);
    }

    internal async Task<IResult> PurchaseActionFor(string kind, Guid id, string action, PurchaseAction? input = null)
    {
        PermitPurchase(kind, action == "receive" ? "read" : kind == "receipt" ? "confirm" : "approve");
        await Lock();
        var d = await PurchaseById(kind, id);
        switch (action, d.Status)
        {
            case ("approve", "draft"): return await CopyPending(d);
            case ("send", "draft"):
                d.Status = "sent";
                d.SentAt = DateTime.UtcNow;
                break;
            case ("receive", "sent" or "partially_received"): return await CopyPending(d);
            case ("confirm", "draft"): await PostReceipt(d); break;
            case ("approve-prices", "confirmed"):
                Require("products.update");
                await ApprovePrices(d, input?.PriceListId ?? throw Invalid("priceListId"));
                break;
            case ("return" or "cancel", "confirmed"):
            case ("cancel", "sent"):
            case ("cancel", "draft"):
                if (action == "return" || kind == "order" && d.Status == "sent") Text(input?.Reason, "reason");
                d.CancelReason = input?.Reason;
                if (d.Status == "confirmed") await UndoReceipt(d, action == "return");
                d.Status = action == "return" ? "returned" : "cancelled";
                d.CancelledAt = DateTime.UtcNow;
                break;
            default: throw Conflict();
        }
        return Results.Ok(PurchaseView(d));
    }

    private async Task PostReceipt(Purchase d)
    {
        var warehouse = await SiteFor(d.WarehouseId);
        var supplier = await Find<Partner>(d.SupplierId);
        if (!supplier.Active || !supplier.IsSupplier ||
            d.InvoiceKey != null && supplier.Document != d.InvoiceKey.Substring(6, 14)) throw Invalid("supplierId");
        await ApplyOrder(d, 1);
        await Expire(warehouse);
        var lines = Parse<PurchaseLine>(d.Lines);
        for (var i = 0; i < lines.Length; ++i)
        {
            var x = lines[i];
            var pack = await Find<Package>(x.PackageId);
            var p = await PositionFor(warehouse, x.ProductId, x.VariantId);
            if (!p.Variant.Active || !p.Product.Active || !pack.Purchase || pack.VariantId != x.VariantId ||
                pack.Factor != x.Factor) throw Conflict("catalog_changed");
            if (x.SupplierSku is string code)
            {
                var match = db.Set<SupplierCode>().Local.SingleOrDefault(y => y.SupplierId == d.SupplierId && y.Code == code)
                    ?? await Purchases<SupplierCode>().SingleOrDefaultAsync(y => y.SupplierId == d.SupplierId && y.Code == code, Ct);
                if (match == null) RegisterPurchase(new SupplierCode { SupplierId = d.SupplierId, Code = code, PackageId = pack.Id });
                else if (match.PackageId != pack.Id) throw Conflict("supplier_code_conflict");
            }
            var move = await Move(p, x.BaseQuantity, x.LandedCost, "purchase", d.Id, "purchase", x.Lots);
            var suggested = x.NewSalePrice;
            if (suggested == null && p.Product.MarkupPercent is decimal markup && pack.Sale)
            {
                var price = Cents((x.Total + x.ApportionedCosts) / x.Quantity * (1 + markup / 100));
                if (price is > 0 and < 100000000000000m) suggested = price;
            }
            lines[i] = x with { MovementId = move.Id, Lots = Parse<Batch>(move.Lots), NewSalePrice = suggested };
        }
        d.Lines = Serialize(lines);
        d.Status = "confirmed";
        d.ReceivedAt = DateTime.UtcNow;
        if (!d.GeneratePayable || d.Total == 0) return;
        var term = d.PaymentTermId is Guid termId ? await Find<PaymentTerm>(termId) : null;
        if (term is { Active: false }) throw Invalid("paymentTermId");
        var parts = term?.Installments ?? [new TermPart(0, 100)];
        var amounts = Shares(d.Total, parts.Select(x => x.Percent).ToArray());
        var date = d.InvoiceDate ?? Today;
        await PurchaseTitle(d, date);
        for (int i = 0; i < parts.Length; i++)
        {
            if (amounts[i] <= 0 || date.DayNumber > DateOnly.MaxValue.DayNumber - parts[i].Days) throw Invalid("installments");
            Book(new Installment { TitleId = d.Id, Number = i + 1, DueDate = date.AddDays(parts[i].Days), Amount = amounts[i] });
        }
    }

    private static bool SupportsReceiptPortions(Purchase d) =>
        d.InvoiceSnapshot == null && d.InvoiceKey == null &&
        d.InvoiceNumber == null && d.InsuranceAmount == 0 && (d.FreightAmount == 0 || d.OtherCosts == 0) &&
        Parse<PurchaseLine>(d.Lines).All(x => x.Lots.Length == 0);

    internal async Task<IResult> ReturnReceiptItem(Guid id, ReceiptPortion input)
    {
        PermitPurchase("receipt", "confirm");
        await Lock();
        var d = await PurchaseById("receipt", id);
        if (d.Status is not ("confirmed" or "partially_returned") || !SupportsReceiptPortions(d))
            throw Conflict("receipt_not_eligible");
        var reason = Text(input.Reason, "reason");
        var lines = Parse<PurchaseLine>(d.Lines);
        var index = Array.FindIndex(lines, line => line.Id == input.LineId);
        if (index < 0) throw Invalid("lineId");
        var x = lines[index];
        var prior = x.ReturnedQuantity;
        if (input.ExpectedReturned != prior) throw Conflict("return_quantity_changed");
        if (input.Quantity <= 0 || input.Quantity > x.Quantity - prior || decimal.Round(input.Quantity, 4) != input.Quantity)
            throw Invalid("quantity");
        var units = input.Quantity * x.Factor;
        if (decimal.Round(units, 4) != units) throw Invalid("quantity");
        var pack = await Find<Package>(x.PackageId);
        if (decimal.Round(input.Quantity, (await Find<Unit>(pack.UnitId)).Decimals) != input.Quantity)
            throw Invalid("quantity");

        var next = prior + input.Quantity;
        decimal Portion(decimal amount)
        {
            decimal At(decimal q) => q == x.Quantity ? amount : Cents(amount * q / x.Quantity);
            return At(next) - At(prior);
        }
        var net = Portion(x.Total);
        var discount = Portion(x.DiscountAmount);
        var costs = Portion(x.ApportionedCosts);
        var warehouse = await SiteFor(d.WarehouseId);
        await Expire(warehouse);
        var source = RegisterPurchase(new Purchase
        {
            Kind = "return", Status = "confirmed", OriginId = d.Id, ActorId = db.Scope.ActorId, IssueDate = Today,
            Number = 1 + (await Purchases<Purchase>().Where(row => row.Kind == "return").MaxAsync(row => (long?)row.Number, Ct) ?? 0),
            Fingerprint = d.Fingerprint, WarehouseId = d.WarehouseId, StoreId = d.StoreId, SupplierId = d.SupplierId,
            SupplierName = d.SupplierName, Notes = reason, Subtotal = net + discount, DiscountAmount = discount,
            FreightAmount = d.FreightAmount > 0 ? costs : 0, OtherCosts = d.OtherCosts > 0 ? costs : 0, Total = net + costs
        });
        var pos = await PositionFor(warehouse, x.ProductId, x.VariantId);
        var movement = await Move(pos, -units, x.LandedCost, "purchase_return", source.Id, "purchase", []);
        source.Lines = Serialize(new[] { x with
        {
            Id = Ids.New(), ReceiptLineId = x.Id, MovementId = movement.Id, Quantity = input.Quantity,
            Total = net, DiscountAmount = discount, ApportionedCosts = costs, ReturnedQuantity = 0,
            WeightKg = null, VolumeLiters = null, Allocations = null, NewSalePrice = null
        } });
        await ApplyPurchaseCredit(d, source);
        lines[index] = x with { ReturnedQuantity = next };
        d.Lines = Serialize(lines);
        d.Status = lines.All(line => line.ReturnedQuantity == line.Quantity) ? "returned" : "partially_returned";
        return Results.Ok(PurchaseView(d));
    }

    private async Task UndoReceipt(Purchase d, bool returned)
    {
        if (!returned && d.GeneratePayable && d.Total > 0)
        {
            var title = await Obligations().SingleOrDefaultAsync(x => x.ReceiptId == d.Id, Ct) ?? throw Missing();
            await ReleaseTitle(title, false, d.CancelReason);
        }
        if (!returned) await ApplyOrder(d, -1);
        var warehouse = await SiteFor(d.WarehouseId);
        await Expire(warehouse);
        var source = d;
        if (returned)
        {
            source = RegisterPurchase(new Purchase
            {
                Kind = "return", Status = "confirmed", OriginId = d.Id, ActorId = db.Scope.ActorId, IssueDate = Today,
                Number = 1 + (await Purchases<Purchase>().Where(x => x.Kind == "return").MaxAsync(x => (long?)x.Number, Ct) ?? 0),
                Fingerprint = d.Fingerprint, WarehouseId = d.WarehouseId, StoreId = d.StoreId, SupplierId = d.SupplierId,
                SupplierName = d.SupplierName, Notes = d.CancelReason, Subtotal = d.Subtotal, DiscountAmount = d.DiscountAmount,
                FreightAmount = d.FreightAmount, InsuranceAmount = d.InsuranceAmount, OtherCosts = d.OtherCosts, Total = d.Total
            });
        }
        if (returned) await ApplyPurchaseCredit(d, source);
        var reversed = new List<PurchaseLine>();
        foreach (var x in Parse<PurchaseLine>(d.Lines).Reverse())
        {
            var pos = await PositionFor(warehouse, x.ProductId, x.VariantId);
            var movement = await Move(pos, -x.BaseQuantity, x.LandedCost, returned ? "purchase_return" : "reversal",
                source.Id, "purchase", x.Lots, reversal: x.MovementId);
            reversed.Add(x with { Id = Ids.New(), MovementId = movement.Id, NewSalePrice = null });
        }
        if (returned) source.Lines = Serialize(reversed.AsEnumerable().Reverse());
    }

    private async Task ApprovePrices(Purchase d, Guid list)
    {
        if (d.ApprovedPriceListId != null) throw Conflict();
        if (!(await Find<PriceList>(list)).Active) throw Invalid("priceListId");
        var lines = Parse<PurchaseLine>(d.Lines).Where(x => x.NewSalePrice > 0).ToArray();
        if (lines.Length == 0 || lines.DistinctBy(x => x.PackageId).Count() != lines.Length) throw Invalid("prices");
        foreach (var x in lines)
        {
            if (!(await Find<Package>(x.PackageId)).Sale) throw Invalid("packageId");
            var old = await VisiblePrices().SingleOrDefaultAsync(p => p.PriceListId == list && p.StoreId == d.StoreId &&
                p.PackageId == x.PackageId && p.MinQuantity == 1 && p.StartsAt == null && p.EndsAt == null, Ct);
            var price = old ?? Add(new Price { PriceListId = list, StoreId = d.StoreId, PackageId = x.PackageId });
            price.Amount = x.NewSalePrice;
            price.DiscountPercent = null;
            await PriceRules(price, old);
        }
        d.ApprovedPriceListId = list;
    }

}
