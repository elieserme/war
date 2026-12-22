using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed record SoldLine(Guid Id, LineSnapshot Product, decimal Price, decimal DiscountPercent,
    decimal Discount, decimal CommissionPercent, bool Stock, Batch[] Lots, string? Notes,
    decimal Share = 0, decimal? Cost = null, Guid? MovementId = null, decimal Returned = 0)
{
    public decimal Net => decimal.Round(Price * Product.Quantity, 2, MidpointRounding.AwayFromZero) - Discount - Share;
    public decimal Refunded => decimal.Round(Net * Returned / Product.Quantity, 2, MidpointRounding.AwayFromZero);
}

internal sealed record StoredDue(Guid PaymentTermId, string Name, DateOnly DueDate, decimal Amount, decimal? Percent = null)
{
    /// <summary>Carries the reviewed term identity and date into a specific installment amount.</summary>
    public ScheduledDue Due(decimal amount) => new(PaymentTermId, Name, DueDate, amount);
}

internal sealed record PaidLine(Guid Id, Tender Payment, string Name, string Kind);

internal sealed partial class CatalogService
{
    /// <summary>Identifies repeated sale requests and detects changes to their payload.</summary>
    private static string SalesHash<T>(T input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));
    /// <summary>Builds the sale's display reference.</summary>
    private static string SaleCode(Sale d) => $"PV-{d.Number:D6}";
    /// <summary>Queries sales within the current commercial scope.</summary>
    private IQueryable<Sale> Sales()
    {
        var all = can("sales.view_all");
        return Finance<Sale>().Where(x => stores.Any(s => s.Id == x.StoreId) && (all || x.SellerId == db.Scope.ActorId));
    }

    /// <summary>Reconstructs the sale response and distinguishes proposed from applied installments.</summary>
    private object SaleView(Sale d)
    {
        var lines = Parse<SoldLine>(d.Lines);
        var payments = Parse<PaidLine>(d.Payments);
        var proposal = Parse<StoredDue>(d.PaymentSchedule ?? "[]");
        var applied = payments.Select(p => p.Payment.Schedule).FirstOrDefault(x => x != null);
        return new
        {
            d.Id, d.Number, code = SaleCode(d), d.Channel, d.Status, d.StoreId, d.WarehouseId, d.SellerId,
            d.ServiceOrderId, d.CustomerId, d.CustomerName, d.CustomerDocument, d.CashSessionId, d.IssueDate, d.ValidUntil, d.OfflineAt,
            conditions = new SaleConditions(d.PaymentTermId, d.DeliveryDate),
            scheduleWeights = applied == null && proposal.All(p => p.Percent > 0)
                ? proposal.Select(p => Qty(p.Percent!.Value)).ToArray() : null,
            schedule = (applied ?? proposal.Select(p => p.Due(p.Amount)).ToArray()).Select(p => new {
                p.PaymentTermId, p.Name, p.DueDate, amount = Money(p.Amount) }),
            scheduleApplied = applied != null,
            d.Notes, d.InternalNotes, d.ConfirmedAt, d.CompletedAt, d.CancelledAt, d.CancelReason, d.ApprovedDiscountBy,
            subtotal = Money(d.Subtotal), discountAmount = Money(d.DiscountAmount), discountPercent = Qty(d.DiscountPercent),
            generalDiscountAmount = Money(d.GeneralDiscountAmount), freightAmount = Money(d.FreightAmount),
            otherAmount = Money(d.OtherAmount), total = Money(d.Total), returnedAmount = Money(d.ReturnedAmount),
            totalCost = Costs && d.CompletedAt != null ? Money(lines.Sum(x => (x.Cost ?? 0) * x.Product.BaseQuantity)) : null,
            paidAmount = Money(payments.Sum(x => x.Payment.Amount)), changeAmount = Money(d.ChangeAmount),
            stockReview = false, lateEntry = false,
            items = lines.Select((x,i) => new
            {
                x.Id, line = i + 1, x.Product.ProductId, x.Product.VariantId, x.Product.PackageId, x.Product.Sku,
                description = x.Product.Name, unitCode = x.Product.Unit, factor = Qty(x.Product.Factor), x.Product.Barcode,
                quantity = Qty(x.Product.Quantity), baseQuantity = Qty(x.Product.BaseQuantity), returnedQuantity = Qty(x.Returned),
                unitPrice = Money(x.Price), discountPercent = Qty(x.DiscountPercent), discountAmount = Money(x.Discount),
                apportionedDiscount = Money(x.Share), total = Money(x.Net), unitCost = Costs ? Qty(x.Cost) : null,
                commissionPercent = Qty(x.CommissionPercent), x.Notes, lots = x.Lots.Select(BatchView)
            }),
            payments = payments.Select(x => new { x.Id, x.Payment.PaymentMethodId, method = x.Name, x.Kind,
                amount = Money(x.Payment.Amount), x.Payment.Installments, x.Payment.FirstDueDate,
                receivedAmount = x.Payment.ReceivedAmount is decimal n ? Money(n) : null,
                x.Payment.AuthorizationCode, x.Payment.CardBrand, x.Payment.PixTxid, x.Payment.Notes })
        };
    }

    /// <summary>Lists visible sales using the requested filters.</summary>
    internal async Task<IResult> SaleList(Guid? id = null, bool print = false)
    {
        Require("sales.read");
        var q = Sales();
        if (id.HasValue)
        {
            var d = await q.SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
            if (!print) return Results.Ok(SaleView(d));
            var company = await db.Companies.SingleAsync(Ct);
            var store = await stores.SingleAsync(x => x.Id == d.StoreId, Ct);
            return Results.Ok(new { order = SaleView(d), totalInWords = InWords.Of(d.Total), company = new { name = company.LegalName, company.Document },
                store = new { store.Name }, customer = d.CustomerName == null ? null : new { name = d.CustomerName, document = d.CustomerDocument },
                payments = Parse<PaidLine>(d.Payments).Select(x => new { method = x.Name, amount = Money(x.Payment.Amount),
                    x.Payment.Installments, receivedAmount = x.Kind is "store_credit" or "bank_slip" ? null : Money(x.Payment.ReceivedAmount ?? x.Payment.Amount) }) });
        }
        if (Query("code") is string code)
        {
            code = code.Trim().ToUpperInvariant();
            if (code.StartsWith("PV-", StringComparison.Ordinal))
            {
                if (!long.TryParse(code.AsSpan(3), out var number) || number <= 0 || code != $"PV-{number:D6}")
                    return Results.Ok(Array.Empty<object>());
                q = q.Where(x => x.Number == number);
            }
            else q = q.Where(x => x.ProvisionalCode == code);
        }
        if (Filter("storeId") is Guid storeId) q = q.Where(x => x.StoreId == storeId);
        if (Filter("customerId") is Guid customerId) q = q.Where(x => x.CustomerId == customerId);
        if (Filter("sellerId") is Guid sellerId) q = q.Where(x => x.SellerId == sellerId);
        if (Query("status") is string status) q = q.Where(x => x.Status == status);
        if (FinanceDate("dateFrom") is DateOnly start) q = q.Where(x => x.IssueDate >= start);
        if (FinanceDate("dateTo") is DateOnly end) q = q.Where(x => x.IssueDate <= end);
        return Results.Ok((await QueryPageAsync(q.OrderByDescending(x => x.Number))).Select(SaleView));
    }

    /// <summary>Checks and calculates the discount applied to the sale.</summary>
    private static decimal SaleDiscount(decimal amount, decimal percent, decimal fixedAmount)
    {
        Number(percent, "discountPercent", 4);
        Number(fixedAmount, "discountAmount");
        if (percent > 100 || percent > 0 && fixedAmount > 0 || fixedAmount > amount) throw Invalid("discount");
        return percent == 0 ? fixedAmount : Cents(amount * percent / 100);
    }

    /// <summary>Prices the lines and derives the proposed schedule from the current total.</summary>
    private async Task PriceSale(Sale d, SaleInput input, bool calculate)
    {
        if (input.Items is not { Length: > 0 and <= 500 } || input.Items.Any(x => x == null)) throw Invalid("items");
        if (input.Channel is not ("mobile" or "desktop" or "counter" or "web" or "pos" or "phone" or "online" or "field")) throw Invalid("channel");
        var prior = (d.PaymentTermId, d.IssueDate, d.Total);
        d.Channel = input.Channel;
        d.CustomerId = input.CustomerId;
        var customer = input.CustomerId is Guid id ? await Find<Partner>(id) : null;
        if (customer != null && (!customer.Active || !customer.IsCustomer)) throw Invalid("customerId");
        d.CustomerName = customer?.Name ?? input.CustomerName;
        d.CustomerDocument = customer?.Document ?? input.CustomerDocument;
        d.Notes = input.Notes;
        d.InternalNotes = input.InternalNotes;
        d.ValidUntil = input.ValidUntil;
        d.ProvisionalCode = input.ProvisionalCode;
        d.OfflineAt = input.OfflineAt?.UtcDateTime;
        d.IssueDate = d.OfflineAt is DateTime whenSold ? DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeBySystemTimeZoneId(whenSold, "America/Sao_Paulo")) : input.IssueDate ?? Today;
        if (input.Conditions is { } conditions)
        {
            if (conditions.PaymentTermId is Guid term && term != d.PaymentTermId && !(await Find<PaymentTerm>(term)).Active)
                throw Invalid("paymentTermId");
            d.PaymentTermId = conditions.PaymentTermId;
            d.DeliveryDate = conditions.DeliveryDate;
        }
        if (d.DeliveryDate < d.IssueDate) throw Invalid("deliveryDate");
        Number(d.FreightAmount = input.FreightAmount, "freightAmount");
        Number(d.OtherAmount = input.OtherAmount, "otherAmount");
        var lines = new List<SoldLine>();
        bool overrideNeeded = false;
        foreach (var item in input.Items)
        {
            var variant = item.VariantId;
            var pack = item.PackageId ?? await (from v in Rows<Variant>() join p in Rows<Package>() on v.Id equals p.VariantId
                where v.ProductId == item.ProductId && (variant == null ? v.IsDefault : v.Id == variant) && p.IsBase
                select (Guid?)p.Id).SingleOrDefaultAsync(Ct) ?? throw Invalid("productId");
            var snapshot = await SaleSnapshot(new QuoteInput(d.StoreId, pack, item.Quantity, input.PriceListId, null));
            if (snapshot.ProductId != item.ProductId || variant != null && snapshot.VariantId != variant) throw Invalid("packageId");
            var product = await Find<Product>(item.ProductId);
            var price = item.UnitPrice ?? snapshot.UnitPrice;
            Number(price, "unitPrice");
            Number(item.CommissionPercent, "commissionPercent", 4);
            if (item.CommissionPercent > 100 || item.CommissionPercent > 0 && !can("sales.view_all")) throw Invalid("commissionPercent");
            var gross = Cents(price * item.Quantity);
            Number(gross, "total");
            var discount = SaleDiscount(gross, item.DiscountPercent, item.DiscountAmount);
            if (price < snapshot.UnitPrice || discount > gross / 10) overrideNeeded = true;
            if (item.Lots is { Length: > 1000 } || item.Lots?.Any(l => l == null) == true) throw Invalid("lots");
            lines.Add(new(Child(item.Id ?? Guid.Empty), snapshot, price, item.DiscountPercent, discount,
                item.CommissionPercent, product.ControlsStock && product.Kind == "product", item.Lots ?? [], item.Notes));
        }
        if (lines.DistinctBy(x => x.Id).Count() != lines.Count) throw Invalid("id");
        d.Subtotal = lines.Sum(x => x.Net + x.Discount);
        Number(d.Subtotal, "subtotal");
        d.DiscountPercent = input.DiscountPercent;
        d.GeneralDiscountAmount = SaleDiscount(lines.Sum(x => x.Net), input.DiscountPercent, input.GeneralDiscountAmount);
        d.DiscountAmount = lines.Sum(x => x.Discount) + d.GeneralDiscountAmount;
        var shares = Shares(d.GeneralDiscountAmount, lines.Select(x => x.Net).ToArray());
        overrideNeeded |= lines.Where((x,i) => x.Discount + shares[i] > (x.Net + x.Discount) / 10).Any();
        overrideNeeded |= d.DiscountAmount > d.Subtotal / 10;
        if (!calculate && overrideNeeded && !can("sales.discount_override")) throw Problem(403, "discount_requires_approval");
        d.ApprovedDiscountBy = overrideNeeded ? db.Scope.ActorId : null;
        d.Lines = Serialize(lines.Select((x,i) => x with { Share = shares[i] }));
        d.Total = d.Subtotal - d.DiscountAmount + d.FreightAmount + d.OtherAmount;
        Number(d.Total, "total");
        if (d.PaymentTermId == null) d.PaymentSchedule = null;
        else if (d.PaymentSchedule == null || prior != (d.PaymentTermId, d.IssueDate, d.Total))
        {
            var term = await Find<PaymentTerm>(d.PaymentTermId.Value);
            if (term.Installments.Any(p => p.Days > DateOnly.MaxValue.DayNumber - d.IssueDate.DayNumber))
                throw Invalid("issueDate");
            var amounts = Shares(d.Total, term.Installments.Select(p => p.Percent).ToArray());
            d.PaymentSchedule = Serialize(term.Installments.Select((p, i) =>
                new StoredDue(term.Id, term.Name, d.IssueDate.AddDays(p.Days), amounts[i], p.Percent)));
        }
        if (!calculate && d.Total <= 0 && d.ServiceOrderId == null) throw Invalid("total");
    }

    /// <summary>Persists a sale or recognizes a replay before applying its effects.</summary>
    internal async Task<IResult> SaveSale(SaleInput input, Guid? id = null, bool calculate = false)
    {
        Require(id == null ? "sales.create" : "sales.update");
        if (!calculate) await Lock();
        if (input.Id == Guid.Empty) throw Invalid("id");
        if (input.ProvisionalCode is string provisional)
        {
            var pattern = input.Channel switch
            {
                "mobile" => @"\AM[0-9]{3,10}-[0-9]{6,19}\z",
                "desktop" => @"\AD[0-9]{2,10}-[0-9]{6,19}\z",
                _ => null
            };
            if (input.OfflineAt == null || pattern == null ||
                !System.Text.RegularExpressions.Regex.IsMatch(provisional, pattern))
                throw Invalid("provisionalCode");
        }
        if (input.OfflineAt != null)
        {
            Require("sales.offline");
            if (!input.Complete || input.Id == null || input.OfflineAt > DateTimeOffset.UtcNow.AddMinutes(5)) throw Invalid("offlineAt");
        }
        if (input.SellerId != null && input.SellerId != db.Scope.ActorId) throw Invalid("sellerId");
        if (input.Status is not ("draft" or "quote" or "confirmed" or "completed")) throw Invalid("status");
        if (input.Status == "completed" && !input.Complete) throw Invalid("complete");
        // Resolve a lost response before checking current warehouse or pricing data. A replay returns the original sale.
        var hash = SalesHash(input);
        if (id == null && !calculate && input.Id.HasValue &&
            await Sales().SingleOrDefaultAsync(x => x.Id == input.Id, Ct) is { } prior)
        {
            if (prior.SellerId != db.Scope.ActorId || prior.Fingerprint != hash) throw Conflict("operation_conflict");
            return Results.Ok(SaleView(prior));
        }
        var warehouse = input.WarehouseId is Guid site ? await SiteFor(site) : await PurchaseWarehouse(input.StoreId);
        if (warehouse.StoreId != input.StoreId || !warehouse.AllowSale) throw Invalid("warehouseId");
        var d = new Sale { Id = Child(input.Id ?? Guid.Empty), StoreId = input.StoreId, WarehouseId = warehouse.Id,
            SellerId = db.Scope.ActorId, Fingerprint = hash };
        if (id.HasValue)
        {
            d = await Sales().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
            if (d.Status is not ("draft" or "quote" or "confirmed") || d.WarehouseId != warehouse.Id ||
                input.Id != null && input.Id != id || input.Complete) throw Conflict();
            if (d.Status == "confirmed") await SaleStock(d, "release");
        }
        await PriceSale(d, input, calculate);
        if (calculate) return Results.Ok(SaleView(d));
        if (!id.HasValue)
        {
            d.Number = 1 + (await Finance<Sale>().MaxAsync(x => (long?)x.Number, Ct) ?? 0);
            Book(d);
            d.Status = input.Status == "quote" ? "quote" : "draft";
        }
        if (input.Complete) await FinishSale(d, input.Payments);
        else
        {
            if (input.Payments is { Length: > 0 }) throw Invalid("payments");
            if (d.Status == "confirmed" || input.Status == "confirmed") await ConfirmSale(d);
        }
        return id.HasValue ? Results.NoContent() : Results.Json(SaleView(d), statusCode: 201);
    }

    /// <summary>Confirms the sale and reserves the required stock.</summary>
    private async Task ConfirmSale(Sale d)
    {
        if (d.ValidUntil < Today) throw Conflict("quote_expired");
        await SaleStock(d, "hold");
        d.ConfirmedAt = DateTime.UtcNow;
        d.Status = "confirmed";
    }

    /// <summary>Checks whether a national fiscal submission already exists.</summary>
    private Task<bool> HasNationalDispatch(Sale sale) => db.Set<LocalDocument>().AnyAsync(d =>
        d.TenantId == Tenant && d.CompanyId == Company && d.StoreId == sale.StoreId && d.SaleId == sale.Id &&
        d.Model == "nfse" && d.Status.StartsWith("nfse_") &&
        (d.Status!="nfse_cancelled" || !db.Set<DocumentEvent>().Any(e=>e.TenantId==Tenant && e.CompanyId==Company &&
            e.StoreId==sale.StoreId && e.DocumentId==d.Id && e.Revision==d.Revision && e.Action=="nfse_cancel_archive" &&
            e.Status=="nfse_cancelled" && e.Protocol==d.Protocol)),Ct);

    /// <summary>Locates fiscal documents linked to the original sale.</summary>
    private IQueryable<LocalDocument> InvoiceDocuments(Sale sale) => db.Set<LocalDocument>().Where(d =>
        d.TenantId == Tenant && d.CompanyId == Company && d.StoreId == sale.StoreId && d.Model == "55" && d.SaleId == sale.Id);

    /// <summary>Prevents reimbursement while invoice cancellation remains unresolved.</summary>
    private Task<bool> InvoiceCancellationBlocksRefund(Sale sale) => InvoiceDocuments(sale).AnyAsync(d =>
        db.Set<DocumentEvent>().Any(e => e.TenantId == Tenant && e.CompanyId == Company && e.StoreId == sale.StoreId &&
            e.DocumentId == d.Id && e.Revision == d.Revision && e.Action == "nfe_cancel" && e.Status != "rejected"),Ct);

    /// <summary>Locates retail fiscal submissions linked to the sale.</summary>
    private IQueryable<FiscalDispatch> RetailDispatches(Sale sale) =>
        from job in db.Set<FiscalDispatch>()
        join doc in db.Set<LocalDocument>() on new { job.TenantId,job.CompanyId,job.StoreId,job.DocumentId }
            equals new { doc.TenantId,doc.CompanyId,doc.StoreId,DocumentId = doc.Id }
        where job.TenantId == Tenant && job.CompanyId == Company && job.StoreId == sale.StoreId &&
            job.Authorizer == "SP65" && doc.SaleId == sale.Id
        select job;

    /// <summary>Validates the current sale state before executing a transition.</summary>
    internal async Task<IResult> SaleStep(Guid id, string action, SaleAction? body)
    {
        Require(action switch { "complete" => "sales.complete", "cancel" => "sales.cancel", _ => "sales.update" });
        await Lock();
        var d = await Sales().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (d.ServiceOrderId != null) throw Conflict("source_document");
        switch (action, d.Status)
        {
            case ("quote", "draft"): d.Status = "quote"; break;
            case ("confirm", "draft" or "quote"): await ConfirmSale(d); break;
            case ("complete", "draft" or "quote" or "confirmed"): await FinishSale(d, body?.Payments); break;
            case ("cancel", "draft" or "quote" or "confirmed" or "completed"):
                if (await RetailDispatches(d).AnyAsync(x => x.Status != "rejected" && x.CancelStatus != "cancelled",Ct))
                    throw Conflict("nfce_cancellation_required");
                if (await HasNationalDispatch(d)) throw Conflict("nfse_dispatch_conflict");
                if (await InvoiceDocuments(d).AnyAsync(doc => doc.Status != "cancelled" &&
                    db.Set<FiscalDispatch>().Any(j => j.TenantId == Tenant && j.CompanyId == Company && j.StoreId == d.StoreId &&
                        j.DocumentId == doc.Id && j.Status != "rejected"),Ct)) throw Conflict("nfe_cancellation_required");
                d.CancelReason = Text(body?.Reason, "reason");
                if (d.Status == "confirmed") await SaleStock(d, "release");
                if (d.Status == "completed") await VoidSale(d);
                d.Status = "cancelled";
                d.CancelledAt = DateTime.UtcNow;
                break;
            default: throw Conflict();
        }
        return Results.Ok(SaleView(d));
    }
}
