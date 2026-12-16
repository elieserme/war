using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>
/// The sales (04 §8, §11.1, §11.3). Items and payments change while draft, quote or confirmed
/// (the reservation follows); POST with "complete": true creates and completes it at once.
/// Without sales.view_all a seller only sees their own sales.
/// </summary>
public sealed class SalesOrderResource : CrudResource<SalesOrder, SalesOrderRequest, SalesOrderResponse>
{
    public const string EntityName = "SalesOrder";
    public const string ViewAll = "sales.view_all";
    public const string ViewCost = "products.view_cost";

    /// <summary>Who sells without connection (the desktop, the mobile): sends offlineAt</summary>
    public const string Offline = "sales.offline";
    public static readonly string[] Editable = ["draft", "quote", "confirmed"];

    public override string Route => "/v1/sales-orders";
    public override string Entity => EntityName;
    public override string Permission => "sales";
    public override IReadOnlyList<string> Search => ["code", "customerName", "customerDocument"];
    public override IReadOnlyCollection<string> Extra => ["dateFrom", "dateTo"];
    public override bool ClientIds => true;

    protected override IEnumerable<ResourceField<SalesOrder>> ListFields =>
    [
        ResourceField<SalesOrder>.Of("number", e => e.Number),
        ResourceField<SalesOrder>.Of("code", e => e.Code),
        ResourceField<SalesOrder>.Of("channel", e => e.Channel),
        ResourceField<SalesOrder>.Of("status", e => e.Status),
        ResourceField<SalesOrder>.Of("customerId", e => e.CustomerId),
        ResourceField<SalesOrder>.Of("customerName", e => e.CustomerName),
        ResourceField<SalesOrder>.Of("customerDocument", e => e.CustomerDocument),
        ResourceField<SalesOrder>.Of("storeId", e => e.StoreId),
        ResourceField<SalesOrder>.Of("warehouseId", e => e.WarehouseId),
        ResourceField<SalesOrder>.Of("sellerId", e => e.SellerId),
        ResourceField<SalesOrder>.Of("cashSessionId", e => e.CashSessionId),
        ResourceField<SalesOrder>.Of("serviceOrderId", e => e.ServiceOrderId),
        ResourceField<SalesOrder>.Of("issueDate", e => e.IssueDate),
        ResourceField<SalesOrder>.Of("validUntil", e => e.ValidUntil),
        ResourceField<SalesOrder>.Of("deliveryDate", e => e.DeliveryDate),
        ResourceField<SalesOrder>.Of("paymentTermId", e => e.PaymentTermId),
        ResourceField<SalesOrder>.Of("subtotal", e => e.Subtotal),
        ResourceField<SalesOrder>.Of("discountPercent", e => e.DiscountPercent),
        ResourceField<SalesOrder>.Of("generalDiscountAmount", e => e.GeneralDiscountAmount),
        ResourceField<SalesOrder>.Of("discountAmount", e => e.DiscountAmount),
        ResourceField<SalesOrder>.Of("freightAmount", e => e.FreightAmount),
        ResourceField<SalesOrder>.Of("otherAmount", e => e.OtherAmount),
        ResourceField<SalesOrder>.Of("total", e => e.Total),
        ResourceField<SalesOrder>.Of("totalCost", e => e.TotalCost),
        ResourceField<SalesOrder>.Of("paidAmount", e => e.PaidAmount),
        ResourceField<SalesOrder>.Of("changeAmount", e => e.ChangeAmount),
        ResourceField<SalesOrder>.Of("notes", e => e.Notes),
        ResourceField<SalesOrder>.Of("internalNotes", e => e.InternalNotes),
        ResourceField<SalesOrder>.Of("approvedDiscountBy", e => e.ApprovedDiscountBy),
        ResourceField<SalesOrder>.Of("confirmedAt", e => e.ConfirmedAt),
        ResourceField<SalesOrder>.Of("completedAt", e => e.CompletedAt),
        ResourceField<SalesOrder>.Of("cancelledAt", e => e.CancelledAt),
        ResourceField<SalesOrder>.Of("cancelReason", e => e.CancelReason),
        ResourceField<SalesOrder>.Of("offlineAt", e => e.OfflineAt),
        ResourceField<SalesOrder>.Of("stockReview", e => e.StockReview),
        ResourceField<SalesOrder>.Of("lateEntry", e => e.LateEntry),
    ];

    public override IQueryable<SalesOrder> Query(AppDbContext db) => db.SalesOrders
        .Include(o => o.Items.OrderBy(i => i.Line).ThenBy(i => i.Id)).Include(o => o.Payments.OrderBy(p => p.Id));

    public override async Task Load(Sql sql, IReadOnlyList<SalesOrder> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Items, nameof(SalesOrderItem.SalesOrderId), c => c.SalesOrderId, "t.line, t.id", ct);
        await sql.Children(records, e => e.Payments, nameof(SalesOrderPayment.SalesOrderId), c => c.SalesOrderId, "t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, SalesOrder record, SalesOrder? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Items, record.Items, c => c.SalesOrderId = record.Id, ct);
        await sql.SaveChildren(stored?.Payments, record.Payments, c => c.SalesOrderId = record.Id, ct);
    }


    public override Expression<Func<SalesOrder, bool>>? Visible(Caller caller)
    {
        var user = caller.UserId;
        var all = caller.Can(ViewAll);
        if (caller.StoreScope() is not { } stores)
        {
            return all ? null : o => o.SellerId == user;
        }
        return all ? o => stores.Contains(o.StoreId) : o => o.SellerId == user && stores.Contains(o.StoreId);
    }

    public override Action<SqlText>? Scope(Caller caller)
    {
        var user = caller.UserId;
        var all = caller.Can(ViewAll);
        if (caller.StoreScope() is not { } stores)
        {
            return all ? null : where => where.And($"t.seller_id = {user}");
        }
        var ids = stores.ToArray();
        return all ? where => where.And($"t.store_id = any({ids})") : where => where.And($"t.seller_id = {user} and t.store_id = any({ids})");
    }

    public override bool SeesSnapshot(Caller caller, System.Text.Json.Nodes.JsonNode data) =>
        (caller.Can(ViewAll) || Holds(data, "sellerId", caller.UserId))
        && (caller.StoreScope() is not { } stores || Holds(data, "storeId", stores));

    public override Task FilterList(Sql sql, SqlText where, QueryParams parameters, Caller caller)
    {
        if (parameters.Date("dateFrom") is { } from)
        {
            where.And($"t.issue_date >= {from}");
        }
        if (parameters.Date("dateTo") is { } to)
        {
            where.And($"t.issue_date <= {to}");
        }
        return Task.CompletedTask;
    }

    public static SalesOrderResponse Snap(SalesOrder e) => new(e.Id, e.Number, e.Code, e.Channel, e.Status, e.CustomerId, e.CustomerName,
        e.CustomerDocument, e.StoreId, e.WarehouseId, e.SellerId, e.CashSessionId, e.ServiceOrderId, e.IssueDate, e.ValidUntil,
        e.DeliveryDate, e.PaymentTermId, e.Subtotal, e.DiscountPercent, e.GeneralDiscountAmount, e.DiscountAmount, e.FreightAmount,
        e.OtherAmount, e.Total, e.TotalCost, e.PaidAmount, e.ChangeAmount,
        e.ShippingAddress is null ? null : JsonNode.Parse(e.ShippingAddress), e.Notes, e.InternalNotes, e.ApprovedDiscountBy,
        e.ConfirmedAt, e.CompletedAt, e.CancelledAt, e.CancelReason, e.OfflineAt, e.StockReview, e.LateEntry,
        e.Items.OrderBy(i => i.Line).ThenBy(i => i.Id).Select(i => new SalesOrderItemResponse(i.Id, i.Line, i.ProductId, i.Description,
            i.UnitCode, i.Quantity, i.UnitPrice, i.DiscountPercent, i.DiscountAmount, i.ApportionedDiscount, i.Total, i.UnitCost,
            i.CommissionPercent, i.Notes, Stock.Lots.Views(i.Lots))).ToList(),
        e.Payments.OrderBy(p => p.Id).Select(p => new SalesOrderPaymentResponse(p.Id, p.PaymentMethodId, p.Amount, p.Installments,
            p.ReceivedAmount, p.AuthorizationCode, p.CardBrand, p.PixTxid, p.FirstDueDate, p.Notes)).ToList());

    public override SalesOrderResponse ToResponse(SalesOrder e) => Snap(e);

    /// <summary>Costs need products.view_cost</summary>
    public static SalesOrderResponse Hide(SalesOrderResponse view, Caller caller) => caller.Can(ViewCost) ? view
        : view with { TotalCost = null, Items = view.Items.Select(i => i with { UnitCost = null }).ToList() };

    public override SalesOrderResponse Present(SalesOrder entity, Caller caller) => Hide(Snap(entity), caller);

    public override object PresentHistory(JsonNode data, Caller caller) => Hide((SalesOrderResponse)FromHistory(data), caller);

    public override SalesOrderRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<SalesOrderRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public static void ApplyPayment(SalesOrderPaymentRequest row, SalesOrderPayment p)
    {
        p.PaymentMethodId = row.PaymentMethodId!.Value;
        p.Amount = SaleFlows.Round(row.Amount!.Value);
        p.Installments = (short)row.Installments!.Value;
        p.ReceivedAmount = row.ReceivedAmount is { } r ? SaleFlows.Round(r) : null;
        p.AuthorizationCode = row.AuthorizationCode;
        p.CardBrand = row.CardBrand;
        p.PixTxid = row.PixTxid;
        p.FirstDueDate = row.FirstDueDate;
        p.Notes = row.Notes;
    }

    public override void Apply(SalesOrderRequest r, SalesOrder e, CrudContext context)
    {
        e.Channel = r.Channel!;
        e.Status = r.Status ?? "draft";
        e.CustomerId = r.CustomerId;
        e.CustomerName = r.CustomerName;
        e.CustomerDocument = r.CustomerDocument;
        e.StoreId = r.StoreId!.Value;
        e.WarehouseId = r.WarehouseId ?? Guid.Empty;
        e.SellerId = r.SellerId;
        e.IssueDate = r.IssueDate ?? Clock.Today();
        e.OfflineAt = r.OfflineAt?.ToUniversalTime();
        e.ValidUntil = r.ValidUntil;
        e.DeliveryDate = r.DeliveryDate;
        e.PaymentTermId = r.PaymentTermId;
        e.DiscountPercent = SaleFlows.Round(r.DiscountPercent ?? 0, 4);
        e.GeneralDiscountAmount = r.GeneralDiscountAmount ?? 0;
        e.FreightAmount = SaleFlows.Round(r.FreightAmount!.Value);
        e.OtherAmount = SaleFlows.Round(r.OtherAmount!.Value);
        e.ShippingAddress = r.ShippingAddress?.ToJsonString();
        e.Notes = r.Notes;
        e.InternalNotes = r.InternalNotes;
        Children.Replace(e.Items, r.Items, (row, i) =>
        {
            i.ProductId = row.ProductId!.Value;
            i.Description = row.Description ?? "";
            i.Quantity = SaleFlows.Round(row.Quantity!.Value, 4);
            i.DiscountPercent = SaleFlows.Round(row.DiscountPercent ?? 0, 4);
            i.DiscountAmount = row.DiscountAmount ?? 0;
            i.CommissionPercent = SaleFlows.Round(row.CommissionPercent ?? 0, 4);
            i.Notes = row.Notes;
            i.Lots = Stock.Lots.Raw(row.Lots);
        });
        Children.Replace(e.Payments, r.Payments, ApplyPayment);
    }

    public override async Task Validate(CrudContext context, SalesOrderRequest request, SalesOrder record, SalesOrder? existing)
    {
        var db = context.Db;
        var caller = context.Caller;
        var flows = context.Services.GetRequiredService<SaleFlows>();
        var viewAll = caller.Can(ViewAll);
        // The number is taken last, right before the stock and the money: its sequence stays
        // locked until the commit, so the other sales of the company wait for this one
        var numbering = existing is null && request.RestoredNumber is null;
        caller.RequireStore(record.StoreId);
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, Editable);
            record.Status = existing.Status;
            record.OfflineAt = existing.OfflineAt;
            record.StockReview = existing.StockReview;
            record.LateEntry = existing.LateEntry;
            if (!viewAll || request.SellerId is null)
            {
                record.SellerId = existing.SellerId;
            }
        }
        else if (numbering)
        {
            if (record.OfflineAt is { } at)
            {
                // Sold without connection: who may (13 §1)
                caller.Require(Offline);
                // A clock ahead of the server's is taken as now
                var now = Clock.Now();
                record.OfflineAt = at = at > now ? now : at;
                record.IssueDate = DateOnly.FromDateTime(Clock.Local(at));
            }
            if (record.Status != "quote")
            {
                record.Status = "draft";
            }
            // Only who sees every sale sells in another's name
            if (request.SellerId is null || !viewAll)
            {
                record.SellerId = caller.UserId;
            }
            record.CashSessionId = record.ServiceOrderId = record.ApprovedDiscountBy = null;
            record.ConfirmedAt = null;
        }
        else
        {
            (record.Number, record.Code) = (request.RestoredNumber!.Value, request.RestoredCode!);
        }
        if (existing is null)
        {
            record.StockReview = record.LateEntry = false;
        }
        record.CompletedAt = record.CancelledAt = null;
        record.CancelReason = null;
        record.PaidAmount = record.ChangeAmount = record.TotalCost = 0.00m;
        foreach (var item in record.Items)
        {
            item.UnitCost = 0.0000m;
        }
        if (!await db.Stores.AnyAsync(s => s.Id == record.StoreId))
        {
            throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
        }
        if (record.WarehouseId == Guid.Empty)
        {
            record.WarehouseId = await db.Warehouses.Where(w => w.StoreId == record.StoreId && w.IsDefault).OrderBy(w => w.Id)
                .Select(w => (Guid?)w.Id).FirstOrDefaultAsync()
                ?? throw Problem.Invalid("warehouseId", "A loja não tem depósito padrão.").ToException();
        }
        await context.Services.GetRequiredService<StockService>().RequireWarehouse(record.WarehouseId, "warehouseId");
        var warehouse = await db.Warehouses.Where(w => w.Id == record.WarehouseId).Select(w => new { w.StoreId, w.AllowSale }).FirstAsync();
        if (warehouse.StoreId != record.StoreId)
        {
            throw Problem.Invalid("warehouseId", "O depósito deve ser da loja da venda.").ToException();
        }
        if (!warehouse.AllowSale)
        {
            throw Problem.Invalid("warehouseId", "O depósito não permite venda.").ToException();
        }
        // The lots may still be missing until the sale is completed
        await context.Services.GetRequiredService<StockService>().CheckItemLots(record.Items, i => i.ProductId, i => i.Quantity,
            i => i.Lots, (i, lots) => i.Lots = lots, false);
        if (record.CustomerId is { } customer)
        {
            var partner = await db.Partners.Where(p => p.Id == customer)
                .Select(p => new { p.Name, p.Document, p.IsCustomer, p.Active }).FirstOrDefaultAsync();
            if (partner is not { IsCustomer: true, Active: true })
            {
                throw Problem.Invalid("customerId", "O parceiro não é um cliente ativo.").ToException();
            }
            if (string.IsNullOrWhiteSpace(record.CustomerName))
            {
                record.CustomerName = partner.Name;
            }
            record.CustomerDocument ??= partner.Document;
        }
        if (record.PaymentTermId is { } term && !await db.PaymentTerms.AnyAsync(t => t.Id == term))
        {
            throw Problem.Invalid("paymentTermId", "Condição de pagamento não encontrada.").ToException();
        }
        var settings = await Companies.CompanySettings.Load(db);
        if (record is { Status: "quote", ValidUntil: null })
        {
            record.ValidUntil = record.IssueDate.AddDays(settings.QuoteValidityDays);
        }
        // The lowest unit price of each product in the sale before the edit
        var previous = existing is null ? null : (await db.SalesOrderItems.AsNoTracking().Where(i => i.SalesOrderId == record.Id)
            .GroupBy(i => i.ProductId).Select(g => new { g.Key, Price = g.Min(i => i.UnitPrice) }).ToListAsync())
            .ToDictionary(p => p.Key, p => p.Price);
        // Sold offline: the lowest price each product had since then (the device sold at the price it knew)
        if (record.OfflineAt is { } soldAt)
        {
            var lowest = await flows.LowestSince(soldAt, record.Items.Select(i => i.ProductId).Distinct().ToList());
            previous = previous is null ? lowest : previous.Concat(lowest).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Min(p => p.Value));
        }
        var markdown = await flows.Compute(record, request.Items?.Select(i => i.UnitPrice).ToList() ?? [], previous);
        await SaleFlows.ApproveDiscount(context.Services.GetRequiredService<Common.Security.JwtTokens>(), caller, record, markdown,
            settings.MaxDiscountPercentWithoutApproval, request.ApprovalToken);
        // A confirmed sale moves its reservation to the new items
        if (existing is { Status: "confirmed" })
        {
            var stored = await db.SalesOrderItems.AsNoTracking().Where(i => i.SalesOrderId == record.Id).ToListAsync();
            await flows.Release(new SalesOrder { WarehouseId = existing.WarehouseId, Items = stored });
            await flows.Reserve(record);
        }
        if (numbering)
        {
            (record.Number, record.Code) = await DocumentNumbers.Next(db, "sales_order");
        }
        // POST with "complete": true (POS, mobile)
        if (existing is null && request.Complete == true && record.Status != "completed")
        {
            caller.Require("sales.complete");
            await flows.Complete(record, false);
        }
    }

    public override async Task BeforeDelete(CrudContext context, SalesOrder record)
    {
        DocumentNumbers.RequireEditable(record.Status, Editable);
        if (record.Status == "confirmed")
        {
            await context.Services.GetRequiredService<SaleFlows>().Release(record);
        }
    }
}
