using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    public static readonly ResourceSpec OrderSpec = new()
    {
        Entity = "PurchaseOrder",
        Table = "purchase_order",
        Permission = "purchase_orders",
        StoreJsonField = "storeId",
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("supplierId", "supplier_id", ColumnKind.Uuid, Required: true),
            new("storeId", "store_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "draft"),
            new("issueDate", "issue_date", ColumnKind.Date, DefaultToday: true),
            new("expectedDate", "expected_date", ColumnKind.Date),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
            new("subtotal", "subtotal", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("freightAmount", "freight_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherCosts", "other_costs", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("internalNotes", "internal_notes", ColumnKind.Text, MaxLength: 5000),
            new("sentAt", "sent_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
        ],
        Children =
        [
            new("items", "purchase_order_item", "purchase_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("supplierSku", "supplier_sku", ColumnKind.Text, MaxLength: 60),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("receivedQuantity", "received_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            ])
        ],
        SearchJsonFields = ["code", "notes"],
        Hooks = new PurchaseOrderHooks()
    };

    private sealed class PurchaseOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
                GenericCrudEngine.RequireEditableStatus(existing, "draft");
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("purchase_order", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "draft");
            }

            await RequireActiveSupplierAsync(tx, record.GetGuid("supplierId"), ct);
            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                var defCmd = tx.Sql("select id from active_warehouse where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and store_id = $2 and is_default order by id limit 1");
                var def = await defCmd.ExecuteScalarAsync([tx.TenantId, storeId], ct);
                if (def is not Guid g) throw ProblemException.Invalid("warehouseId", "A loja não tem depósito padrão.");
                record.Set("warehouseId", g);
            }
            else
            {
                await StockService.RequireWarehouseAsync(tx, whId, "warehouseId", ct);
            }

            await ComputeTotalsAndNamesAsync(tx, caller, record, OrderSpec.Children[0], "line", ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }
}
