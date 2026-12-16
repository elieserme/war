using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Purchases;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.PurchaseOrders;

/// <summary>Purchase orders (04 §7): changed only while draft; the receipts fill the received quantities</summary>
public sealed class PurchaseOrderResource : CrudResource<PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>
{
    public const string EntityName = "PurchaseOrder";

    public override string Route => "/v1/purchase-orders";
    public override string Entity => EntityName;
    public override string Permission => "purchase_orders";

    /// <summary>A member restricted to some stores sees and writes the orders of those only</summary>
    public override System.Linq.Expressions.Expression<Func<PurchaseOrder, bool>>? Visible(Common.Security.Caller caller) =>
        caller.StoreScope() is { } stores ? o => stores.Contains(o.StoreId) : null;

    public override Action<SqlText>? Scope(Common.Security.Caller caller) =>
        caller.StoreScope() is { } stores ? where => where.And($"t.store_id = any({stores.ToArray()})") : null;
    public override bool SeesSnapshot(Common.Security.Caller caller, System.Text.Json.Nodes.JsonNode data) =>
        caller.StoreScope() is not { } stores || Holds(data, "storeId", stores);
    public override IReadOnlyList<string> Search => ["code", "notes"];

    protected override IEnumerable<ResourceField<PurchaseOrder>> ListFields =>
    [
        ResourceField<PurchaseOrder>.Of("number", e => e.Number),
        ResourceField<PurchaseOrder>.Of("code", e => e.Code),
        ResourceField<PurchaseOrder>.Of("supplierId", e => e.SupplierId),
        ResourceField<PurchaseOrder>.Of("storeId", e => e.StoreId),
        ResourceField<PurchaseOrder>.Of("warehouseId", e => e.WarehouseId),
        ResourceField<PurchaseOrder>.Of("status", e => e.Status),
        ResourceField<PurchaseOrder>.Of("issueDate", e => e.IssueDate),
        ResourceField<PurchaseOrder>.Of("expectedDate", e => e.ExpectedDate),
        ResourceField<PurchaseOrder>.Of("paymentTermId", e => e.PaymentTermId),
        ResourceField<PurchaseOrder>.Of("subtotal", e => e.Subtotal),
        ResourceField<PurchaseOrder>.Of("discountAmount", e => e.DiscountAmount),
        ResourceField<PurchaseOrder>.Of("freightAmount", e => e.FreightAmount),
        ResourceField<PurchaseOrder>.Of("otherCosts", e => e.OtherCosts),
        ResourceField<PurchaseOrder>.Of("total", e => e.Total),
        ResourceField<PurchaseOrder>.Of("notes", e => e.Notes),
        ResourceField<PurchaseOrder>.Of("internalNotes", e => e.InternalNotes),
        ResourceField<PurchaseOrder>.Of("sentAt", e => e.SentAt),
        ResourceField<PurchaseOrder>.Of("cancelledAt", e => e.CancelledAt),
        ResourceField<PurchaseOrder>.Of("cancelReason", e => e.CancelReason),
    ];

    public override IQueryable<PurchaseOrder> Query(AppDbContext db) =>
        db.PurchaseOrders.Include(o => o.Items.OrderBy(i => i.Line).ThenBy(i => i.Id));

    public override async Task Load(Sql sql, IReadOnlyList<PurchaseOrder> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Items, nameof(PurchaseOrderItem.PurchaseOrderId), c => c.PurchaseOrderId, "t.line, t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, PurchaseOrder record, PurchaseOrder? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Items, record.Items, c => c.PurchaseOrderId = record.Id, ct);
    }


    public static PurchaseOrderResponse Snap(PurchaseOrder e) => new(e.Id, e.Number, e.Code, e.SupplierId, e.StoreId, e.WarehouseId,
        e.Status, e.IssueDate, e.ExpectedDate, e.PaymentTermId, e.Subtotal, e.DiscountAmount, e.FreightAmount, e.OtherCosts, e.Total,
        e.Notes, e.InternalNotes, e.SentAt, e.CancelledAt, e.CancelReason,
        e.Items.OrderBy(i => i.Line).ThenBy(i => i.Id).Select(i => new PurchaseOrderItemResponse(i.Id, i.Line, i.ProductId,
            i.Description, i.SupplierSku, i.Quantity, i.ReceivedQuantity, i.UnitCost, i.DiscountAmount, i.Total)).ToList());

    public override PurchaseOrderResponse ToResponse(PurchaseOrder e) => Snap(e);

    public override PurchaseOrderRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<PurchaseOrderRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public override void Apply(PurchaseOrderRequest r, PurchaseOrder e, CrudContext context)
    {
        e.SupplierId = r.SupplierId!.Value;
        e.StoreId = r.StoreId!.Value;
        e.WarehouseId = r.WarehouseId ?? Guid.Empty;
        e.IssueDate = r.IssueDate ?? Clock.Today();
        e.ExpectedDate = r.ExpectedDate;
        e.PaymentTermId = r.PaymentTermId;
        e.FreightAmount = PurchaseRules.Round(r.FreightAmount!.Value);
        e.OtherCosts = PurchaseRules.Round(r.OtherCosts!.Value);
        e.Notes = r.Notes;
        e.InternalNotes = r.InternalNotes;
        Children.Replace(e.Items, r.Items, (row, i) =>
        {
            i.ProductId = row.ProductId!.Value;
            i.Description = row.Description ?? "";
            i.SupplierSku = row.SupplierSku;
            i.Quantity = PurchaseRules.Round(row.Quantity!.Value, 4);
            i.UnitCost = PurchaseRules.Round(row.UnitCost!.Value, 4);
            i.DiscountAmount = PurchaseRules.Round(row.DiscountAmount!.Value);
        });
    }

    public override async Task Validate(CrudContext context, PurchaseOrderRequest request, PurchaseOrder record, PurchaseOrder? existing)
    {
        var db = context.Db;
        context.Caller.RequireStore(record.StoreId);
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, "draft");
        }
        else
        {
            (record.Number, record.Code) = request is { RestoredNumber: { } n, RestoredCode: { } c }
                ? (n, c)
                : await DocumentNumbers.Next(db, "purchase_order");
            record.Status = "draft";
            record.SentAt = record.CancelledAt = null;
            record.CancelReason = null;
        }
        await PurchaseRules.RequireSupplier(db, record.SupplierId);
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
        if (!await db.Warehouses.AnyAsync(w => w.Id == record.WarehouseId && w.StoreId == record.StoreId))
        {
            throw Problem.Invalid("warehouseId", "O depósito deve ser da loja do pedido.").ToException();
        }
        await PurchaseRules.RequireTerm(db, record.PaymentTermId);
        if (record.ExpectedDate is { } expected && expected < record.IssueDate)
        {
            throw Problem.Invalid("expectedDate", "A previsão deve ser depois da emissão.").ToException();
        }
        for (var i = 0; i < record.Items.Count; i++)
        {
            var item = record.Items[i];
            var name = await PurchaseRules.ProductName(db, item.ProductId, i);
            item.Line = (short)(i + 1);
            if (string.IsNullOrWhiteSpace(item.Description))
            {
                item.Description = name;
            }
            item.ReceivedQuantity = 0.0000m;
        }
        (record.Subtotal, record.DiscountAmount, record.Total) =
            PurchaseRules.Totals(record.Items.Select(i => new OrderItem(i)).ToList(), record.FreightAmount, record.OtherCosts);
    }

    public override Task BeforeDelete(CrudContext context, PurchaseOrder record)
    {
        DocumentNumbers.RequireEditable(record.Status, "draft");
        return Task.CompletedTask;
    }

    private sealed class OrderItem(PurchaseOrderItem item) : PurchaseRules.IItem
    {
        public decimal Quantity => item.Quantity;
        public decimal UnitCost => item.UnitCost;
        public decimal DiscountAmount => item.DiscountAmount;
        public decimal Total { set => item.Total = value; }
    }
}
