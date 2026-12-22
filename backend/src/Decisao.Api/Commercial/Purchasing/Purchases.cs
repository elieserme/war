using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Queries purchasing records in the current scope.</summary>
    private IQueryable<T> Purchases<T>() where T : PurchaseRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Tracks a new purchasing row in this unit of work.</summary>
    private T RegisterPurchase<T>(T row) where T : PurchaseRow
    {
        row.TenantId = Tenant;
        row.CompanyId = Company;
        db.Add(row);
        return row;
    }

    /// <summary>Resolves documents related to a purchase.</summary>
    private IQueryable<Purchase> DocumentsOf(string kind) =>
        Purchases<Purchase>().Where(x => x.Kind == kind && stores.Any(s => s.Id == x.StoreId));

    /// <summary>Loads a purchase by its scoped identifier.</summary>
    private async Task<Purchase> PurchaseById(string kind, Guid id) =>
        await DocumentsOf(kind).SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();

    /// <summary>Checks the caller's authority for the requested purchase operation.</summary>
    private void PermitPurchase(string kind, string action)
    {
        Require("products.view_cost");
        Require((kind is "receipt" or "return" ? "purchase_receipts." : "purchase_orders.") + action);
    }

    /// <summary>Builds the business reference for the purchase.</summary>
    private static string PurchaseCode(Purchase d) =>
        (d.Kind switch { "request" => "SC", "order" => "PC", "return" => "DEV", _ => "REC" }) + $"-{d.Number:D6}";

    /// <summary>Projects purchase lines and their current fulfillment state.</summary>
    private static object PurchaseView(Purchase d) => new
    {
        d.Id, d.Number, code = PurchaseCode(d), d.Status, d.StoreId, d.WarehouseId, d.SupplierId, d.SupplierName,
        purchaseOrderId = d.Kind == "receipt" ? d.OriginId : null, requestId = d.Kind == "order" ? d.OriginId : null,
        receiptId = d.Kind == "return" ? d.OriginId : null,
        d.IssueDate, d.ExpectedDate, d.InvoiceDate, d.InvoiceKey, d.InvoiceNumber, d.InvoiceSeries,
        d.PaymentTermId, d.FinancialCategoryId, d.GeneratePayable, d.Notes, d.InternalNotes, d.SentAt, d.ReceivedAt, d.CancelledAt, d.CancelReason,
        d.ApprovedPriceListId, subtotal = Money(d.Subtotal), discountAmount = Money(d.DiscountAmount),
        freightAmount = Money(d.FreightAmount), insuranceAmount = Money(d.InsuranceAmount),
        otherCosts = Money(d.OtherCosts), total = Money(d.Total),
        items = Parse<PurchaseLine>(d.Lines).Select((x,i) => new
        {
            x.Id, line = i + 1, x.ProductId, x.VariantId, x.PackageId, x.Description, x.Sku, x.SupplierSku, x.Unit,
            quantity = Qty(x.Quantity), receivedQuantity = Qty(x.ReceivedQuantity), baseQuantity = Qty(x.BaseQuantity),
            factor = Qty(x.Factor), unitCost = Qty(x.UnitCost), landedCost = Qty(x.LandedCost),
            discountAmount = Money(x.DiscountAmount), total = Money(x.Total), apportionedCosts = Money(x.ApportionedCosts),
            x.PurchaseOrderItemId, x.Allocations, x.MovementId, lots = x.Lots.Select(BatchView),
            updateSalePrice = x.NewSalePrice != null, newSalePrice = x.NewSalePrice is decimal price ? Money(price) : null
        })
    };

    /// <summary>Lists purchases after permission and request filters.</summary>
    internal async Task<IResult> ReadPurchases(string kind, Guid? id = null)
    {
        PermitPurchase(kind, "read");
        if (id.HasValue) return Results.Ok(PurchaseView(await PurchaseById(kind, id.Value)));
        var q = DocumentsOf(kind).AsNoTracking();
        if (Filter("storeId") is Guid store) q = q.Where(x => x.StoreId == store);
        if (Filter("supplierId") is Guid supplier) q = q.Where(x => x.SupplierId == supplier);
        if (Filter("purchaseOrderId") is Guid order)
        {
            var links = Purchases<ReceiptAllocation>();
            q = q.Where(x => x.OriginId == order || links.Any(y => y.ReceiptId == x.Id && y.OrderId == order));
        }
        if (Query("status") is string status) q = q.Where(x => x.Status == status);
        return Results.Ok((await QueryPageAsync(q.OrderByDescending(x => x.Number))).Select(PurchaseView));
    }

    /// <summary>Rounds a purchase amount to monetary precision.</summary>
    private static decimal Cents(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    // Round cumulative shares so even a large number of small items conserves the exact total.
    /// <summary>Distributes an amount across lines while preserving the total in cents.</summary>
    private static decimal[] Shares(decimal amount, decimal[] weights)
    {
        var sum = weights.Sum();
        if (sum == 0 && amount > 0) throw Invalid("total");
        decimal prior = 0, cumulative = 0;
        return weights.Select(weight =>
        {
            cumulative += weight;
            var target = cumulative == sum ? amount : Cents(amount * cumulative / sum);
            var share = target - prior;
            prior = target;
            return share;
        }).ToArray();
    }

    /// <summary>Resolves the receiving warehouse within the permitted store.</summary>
    private async Task<Warehouse> PurchaseWarehouse(Guid? store)
    {
        var sites = await Sites().Where(x => x.IsDefault && x.Active && (store == null || x.StoreId == store))
            .Take(2).ToArrayAsync(Ct);
        return sites.Length == 1 ? sites[0] : throw Invalid("warehouseId");
    }

    /// <summary>Builds a purchase line with package conversion and pricing data.</summary>
    private async Task<PurchaseLine> BuildLine(PurchaseItem x)
    {
        var product = await Find<Product>(x.ProductId);
        if (!product.Active || !product.ControlsStock || product.Kind != "product") throw Invalid("productId");
        var pack = x.PackageId is Guid pid ? await Find<Package>(pid) : null;
        var variantId = x.VariantId ?? pack?.VariantId;
        var v = await Rows<Variant>().SingleOrDefaultAsync(y => y.ProductId == product.Id && y.Active &&
            (variantId == null ? y.IsDefault : y.Id == variantId), Ct) ?? throw Invalid("variantId");
        pack ??= await Rows<Package>().SingleOrDefaultAsync(y => y.VariantId == v.Id && y.IsBase, Ct);
        if (pack == null || !pack.Purchase || pack.VariantId != v.Id) throw Invalid("packageId");
        Number(x.Quantity, "quantity", 4);
        Number(x.UnitCost, "unitCost", 4);
        Number(x.DiscountAmount, "discountAmount");
        Number(x.NewSalePrice, "newSalePrice");
        var units = x.Quantity * pack.Factor;
        Number(units, "baseQuantity", 4);
        if (units <= 0 || decimal.Round(x.Quantity, (await Find<Unit>(pack.UnitId)).Decimals) != x.Quantity ||
            decimal.Round(units, product.AllowFraction ? (await Find<Unit>(product.UnitId)).Decimals : 0) != units)
            throw Invalid("quantity");
        var net = Cents(x.Quantity * x.UnitCost) - x.DiscountAmount;
        Number(net, "total");
        if (x.UpdateSalePrice && x.NewSalePrice is null or <= 0) throw Invalid("newSalePrice");
        if (x.Lots is { Length: > 1000 } || x.Lots?.Any(l => l == null || string.IsNullOrWhiteSpace(l.Code)) == true) throw Invalid("lots");
        return new(Child(x.Id ?? Guid.Empty), product.Id, v.Id, pack.Id, Text(x.Description ?? product.Name),
            v.Sku, string.IsNullOrWhiteSpace(x.SupplierSku) ? null : Text(x.SupplierSku, "supplierSku", 100),
            pack.Factor, x.Quantity, x.UnitCost, x.DiscountAmount, net, x.PurchaseOrderItemId, x.Lots ?? [],
            x.UpdateSalePrice ? x.NewSalePrice : null, Allocations: x.Allocations, Unit: (await Find<Unit>(pack.UnitId)).Code);
    }

    /// <summary>Identifies a changed payload on a retried purchase operation.</summary>
    private static string PurchaseFingerprint<T>(T input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));

    /// <summary>Validates and persists a purchase together with its line snapshots.</summary>
    internal async Task<IResult> SavePurchase(string kind, PurchaseInput input, Guid? id = null, Guid? requestId = null,
        string? invoiceSnapshot = null, string? invoiceFingerprint = null)
    {
        PermitPurchase(kind, id == null ? "create" : "update");
        await Lock();
        if (input.Id is Guid key && (!Ids.IsV7(key) || id != null && key != id)) throw Invalid("id");
        var hash = invoiceFingerprint ?? PurchaseFingerprint(input);
        if (id == null && input.Id != null && await DocumentsOf(kind).SingleOrDefaultAsync(x => x.Id == input.Id, Ct) is { } replay)
        {
            if (replay.ActorId != db.Scope.ActorId || replay.Fingerprint != hash) throw Conflict("operation_conflict");
            return Results.Ok(PurchaseView(replay));
        }
        var doc = id.HasValue ? await PurchaseById(kind, id.Value) : RegisterPurchase(new Purchase
        {
            Id = input.Id ?? Ids.New(), ActorId = db.Scope.ActorId, Kind = kind, Fingerprint = hash, OriginId = requestId,
            Number = 1 + (await Purchases<Purchase>().Where(x => x.Kind == kind).MaxAsync(x => (long?)x.Number, Ct) ?? 0)
        });
        if (doc.Status != "draft") throw Conflict();
        if (input.Items is not { Length: > 0 and <= 500 } || input.Items.Any(x => x == null)) throw Invalid("items");
        await Dimensions("expense", input.FinancialCategoryId, null);
        doc.FinancialCategoryId = input.FinancialCategoryId;
        var supplier = await Find<Partner>(input.SupplierId);
        if (!supplier.Active || !supplier.IsSupplier) throw Invalid("supplierId");
        var site = input.WarehouseId is Guid warehouse ? await SiteFor(warehouse) :
            await PurchaseWarehouse(input.StoreId);
        if (input.StoreId.HasValue && site.StoreId != input.StoreId) throw Invalid("storeId");
        doc.WarehouseId = site.Id;
        doc.StoreId = site.StoreId;
        doc.SupplierId = supplier.Id;
        doc.SupplierName = supplier.Name;
        doc.IssueDate = input.IssueDate ?? Today;
        doc.ExpectedDate = input.ExpectedDate;
        doc.PaymentTermId = input.PaymentTermId ?? supplier.DefaultPaymentTermId;
        if (doc.PaymentTermId is Guid term && !(await Find<PaymentTerm>(term)).Active) throw Invalid("paymentTermId");
        doc.GeneratePayable = input.GeneratePayable;
        doc.Notes = input.Notes;
        doc.InternalNotes = input.InternalNotes;
        if (kind == "receipt")
        {
            doc.OriginId = input.PurchaseOrderId;
            doc.InvoiceSnapshot = invoiceSnapshot;
            doc.InvoiceKey = string.IsNullOrWhiteSpace(input.InvoiceKey) ? null :
                new string(input.InvoiceKey.Where(char.IsAsciiDigit).ToArray());
            if (doc.InvoiceKey != null && (!ValidKey(doc.InvoiceKey) || supplier.Document != doc.InvoiceKey.Substring(6, 14))) throw Invalid("invoiceKey");
            doc.InvoiceDate = input.InvoiceDate;
            doc.InvoiceNumber = input.InvoiceNumber;
            doc.InvoiceSeries = input.InvoiceSeries;
        }
        else if (input.PurchaseOrderId != null) throw Invalid("purchaseOrderId");
        var lines = new List<PurchaseLine>();
        foreach (var item in input.Items) lines.Add(await BuildLine(item));
        if (lines.DistinctBy(x => x.Id).Count() != lines.Count ||
            lines.Any(x => (kind == "receipt" && doc.OriginId != null) != x.PurchaseOrderItemId.HasValue)) throw Invalid("items");
        if (lines.Any(x => x.Allocations is { Length: > 0 }) && (kind != "receipt" || doc.OriginId != null))
            throw Invalid("allocations");
        doc.Subtotal = lines.Sum(x => x.Total + x.DiscountAmount);
        doc.DiscountAmount = lines.Sum(x => x.DiscountAmount);
        Number(doc.Subtotal, "subtotal");
        Number(doc.FreightAmount = input.FreightAmount, "freightAmount");
        Number(doc.InsuranceAmount = input.InsuranceAmount, "insuranceAmount");
        Number(doc.OtherCosts = input.OtherCosts, "otherCosts");
        var costs = doc.FreightAmount + doc.InsuranceAmount + doc.OtherCosts;
        doc.Total = doc.Subtotal - doc.DiscountAmount + costs;
        Number(doc.Total, "total");
        var shares = Shares(costs, lines.Select(x => x.Total).ToArray());
        doc.Lines = Serialize(lines.Select((x,i) => x with { ApportionedCosts = shares[i] }));
        if (kind == "receipt") await ApplyOrder(doc, 0);
        if (id == null) http.Response.Headers.Location = $"/v1/purchase-{kind}s/{doc.Id}";
        return Results.Json(PurchaseView(doc), statusCode: id == null ? 201 : 200);
    }
}
