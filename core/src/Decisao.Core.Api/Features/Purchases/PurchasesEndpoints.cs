using System.ComponentModel.DataAnnotations;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record ReasonRequest(
    [property: Required, StringLength(1000)] string Reason);

/// <summary>
/// Port of api/internal/purchases/purchases.go: PurchaseOrder (/v1/purchase-orders)
/// and PurchaseReceipt (/v1/purchase-receipts) with apportioned freight/costs, stock entries,
/// product cost updates, and automatic payable generation.
/// </summary>
public static class PurchasesEndpoints
{
    private static string? DigitsOrNull(string s)
    {
        var d = DocumentValidator.DigitsOnly(s);
        return d.Length == 0 ? null : d;
    }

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

    public static readonly ResourceSpec ReceiptSpec = new()
    {
        Entity = "PurchaseReceipt",
        Table = "purchase_receipt",
        Permission = "purchase_receipts",
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("purchaseOrderId", "purchase_order_id", ColumnKind.Uuid),
            new("supplierId", "supplier_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid, Required: true),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "draft"),
            new("invoiceNumber", "invoice_number", ColumnKind.Text, MaxLength: 20),
            new("invoiceSeries", "invoice_series", ColumnKind.Text, MaxLength: 5),
            new("invoiceKey", "invoice_key", ColumnKind.Text, Pattern: "[0-9]{44}", PatternMessage: "A chave de acesso tem 44 dígitos.", Transform: DigitsOrNull),
            new("invoiceDate", "invoice_date", ColumnKind.Date),
            new("receivedAt", "received_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("subtotal", "subtotal", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("freightAmount", "freight_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherCosts", "other_costs", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("generatePayable", "generate_payable", ColumnKind.Bool, DefaultValue: true),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
            new("financialCategoryId", "financial_category_id", ColumnKind.Uuid),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
        ],
        Children =
        [
            new("items", "purchase_receipt_item", "receipt_id", "position, id",
            [
                new("position", "position", ColumnKind.SmallInt, Mode: FieldMode.Hidden, DefaultValue: (short)0),
                new("purchaseOrderItemId", "purchase_order_item_id", ColumnKind.Uuid),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("weightKg", "weight_kg", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0.0001m),
                new("volumeLiters", "volume_liters", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0.0001m),
                new("returnedQuantity", "returned_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("apportionedCosts", "apportioned_costs", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("updateSalePrice", "update_sale_price", ColumnKind.Bool, DefaultValue: false),
                new("newSalePrice", "new_sale_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ])
        ],
        SearchJsonFields = ["code", "invoiceNumber", "invoiceKey"],
        Hooks = new PurchaseReceiptHooks()
    };

    /// <summary>
    /// Apportions an amount (e.g. freight + other costs or general discount) proportionally across items,
    /// assigning any rounding remainder cents to the last item (exact port of purchases.Apportion).
    /// </summary>
    public static decimal[] Apportion(decimal amount, decimal[] totals, decimal[] quantities)
    {
        var shares = new decimal[totals.Length];
        if (totals.Length == 0 || amount == 0m) return shares;

        var totalWeight = totals.Sum();
        var weights = totalWeight > 0m ? totals : quantities;
        totalWeight = weights.Sum();
        if (totalWeight <= 0m) return shares;

        var allocated = 0m;
        for (var i = 0; i < weights.Length; i++)
        {
            if (i == weights.Length - 1)
                shares[i] = FinanceLedgerService.Scale2(amount - allocated);
            else
            {
                shares[i] = FinanceLedgerService.Scale2(amount * (weights[i] / totalWeight));
                allocated += shares[i];
            }
        }
        return shares;
    }

    public static void MapPurchasesEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/purchase-orders/{id:guid}/send", SendOrderAsync)
            .WithTags("PurchaseOrders")
            .WithSummary("Mark draft purchase order as sent");

        routes.MapPost("/v1/purchase-orders/{id:guid}/cancel", CancelOrderAsync)
            .WithTags("PurchaseOrders")
            .WithSummary("Cancel a draft or sent purchase order");

        routes.MapPost("/v1/purchase-orders/{id:guid}/receive", CreateReceiptFromOrderAsync)
            .WithTags("PurchaseOrders")
            .WithSummary("Create a draft purchase receipt from remaining items of an order");

        routes.MapCrudResource("/v1/purchase-orders", OrderSpec, "PurchaseOrders");

        routes.MapPost("/v1/purchase-receipts/{id:guid}/return-item", ReceiptReturns.PostAsync)
            .WithTags("PurchaseReceipts").Produces(StatusCodes.Status200OK)
            .WithSummary("Return part of a manual purchase receipt and credit the supplier balance");
        routes.MapPost("/v1/purchase-receipts/{id:guid}/confirm", ConfirmReceiptAsync)
            .WithTags("PurchaseReceipts")
            .WithSummary("Confirm receipt: move stock in, update costs, update order, and generate payable");

        routes.MapPost("/v1/purchase-receipts/{id:guid}/cancel", CancelReceiptAsync)
            .WithTags("PurchaseReceipts")
            .WithSummary("Cancel receipt and reverse stock & unpaid payable if confirmed");

        routes.MapCrudResource("/v1/purchase-receipts", ReceiptSpec, "PurchaseReceipts");
    }

    private static async Task<IResult> SendOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.approve", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "enviar");

        var updated = existing.Clone();
        updated.Set("status", "sent");
        updated.Set("sentAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.approve", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "sent"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", reason);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CreateReceiptFromOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var order = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(order.GetGuid("storeId"));
        var status = order.GetString("status") ?? string.Empty;
        if (status is not ("sent" or "partially_received"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "receber");

        bool hasConfirmed;
        await using (var chk = tx.CreateCommand("select exists (select 1 from active_purchase_receipt where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and purchase_order_id = $2 and status = 'confirmed')"))
        {
            chk.Parameters.AddWithValue(caller.CompanyId);
            chk.Parameters.AddWithValue(id);
            hasConfirmed = (bool)(await chk.ExecuteScalarAsync(ct))!;
        }

        var orderItemSpec = OrderSpec.Children[0];
        var receiptItemSpec = ReceiptSpec.Children[0];
        var receipt = new CrudRecord(ReceiptSpec);
        receipt.Set("purchaseOrderId", id);
        receipt.Set("supplierId", order.GetGuid("supplierId"));
        receipt.Set("warehouseId", order.GetGuid("warehouseId"));
        receipt.Set("paymentTermId", order.GetGuid("paymentTermId"));
        receipt.Set("freightAmount", hasConfirmed ? 0m : order.GetDecimal("freightAmount"));
        receipt.Set("otherCosts", hasConfirmed ? 0m : order.GetDecimal("otherCosts"));
        receipt.Set("generatePayable", true);

        foreach (var item in order.Children[0])
        {
            var qty = (decimal)item.Get(orderItemSpec, "quantity")!;
            var rec = (decimal)item.Get(orderItemSpec, "receivedQuantity")!;
            var remaining = StockService.Scale(qty - rec, 4);
            if (remaining <= 0m) continue;

            var itemDisc = (decimal)(item.Get(orderItemSpec, "discountAmount") ?? 0m);
            var propDisc = qty > 0m ? FinanceLedgerService.Scale2(itemDisc * remaining / qty) : 0m;

            var row = new ChildRow(receiptItemSpec.Fields.Count);
            row.Set(receiptItemSpec, "purchaseOrderItemId", item.Id);
            row.Set(receiptItemSpec, "productId", item.Get(orderItemSpec, "productId"));
            row.Set(receiptItemSpec, "description", item.Get(orderItemSpec, "description"));
            row.Set(receiptItemSpec, "quantity", remaining);
            row.Set(receiptItemSpec, "unitCost", item.Get(orderItemSpec, "unitCost"));
            row.Set(receiptItemSpec, "discountAmount", propDisc);
            row.Set(receiptItemSpec, "apportionedCosts", 0m);
            row.Set(receiptItemSpec, "updateSalePrice", false);
            row.Set(receiptItemSpec, "lots", "[]");
            receipt.Children[0].Add(row);
        }

        if (receipt.Children[0].Count == 0)
            throw ProblemException.Conflict("nothing_to_receive", "Todos os itens do pedido já foram recebidos.");

        await ReceiptSpec.Hooks.ValidateAsync(tx, caller, receipt, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, receipt, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/purchase-receipts/{receipt.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, receipt, ctx.RequestServices, StatusCodes.Status201Created);
    }

    private static async Task<IResult> ConfirmReceiptAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.confirm", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ReceiptSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "confirmar");

        var receipt = existing.Clone();
        var warehouseId = receipt.GetGuid("warehouseId")!.Value;
        await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);
        await StockService.CheckItemLotsAsync(tx, receipt, 0, required: true, ct);

        var itemSpec = ReceiptSpec.Children[0];
        var extraCosts = receipt.GetDecimal("freightAmount") + receipt.GetDecimal("otherCosts");
        var itemTotals = receipt.Children[0].Select(r => (decimal)r.Get(itemSpec, "total")!).ToArray();
        var itemQtys = receipt.Children[0].Select(r => (decimal)r.Get(itemSpec, "quantity")!).ToArray();
        var apportioned = ReceiptReturns.Allocate(receipt, extraCosts, itemTotals, itemQtys);

        var lines = new List<StockLine>(receipt.Children[0].Count);
        var costUpdates = new List<(Guid ProductId, decimal UnitCost, decimal? NewSalePrice)>();

        for (var i = 0; i < receipt.Children[0].Count; i++)
        {
            var row = receipt.Children[0][i];
            row.Set(itemSpec, "apportionedCosts", apportioned[i]);
            var pid = (Guid)row.Get(itemSpec, "productId")!;
            var qty = (decimal)row.Get(itemSpec, "quantity")!;
            var totalWithCosts = itemTotals[i] + apportioned[i];
            var effectiveUnitCost = StockService.Scale(totalWithCosts / qty, 4);

            lines.Add(new StockLine(pid, qty, effectiveUnitCost, $"Recebimento {receipt.GetString("code")}", StockService.ItemLots(itemSpec, row)));
            var updateSale = row.Get(itemSpec, "updateSalePrice") is true;
            var newSale = row.Get(itemSpec, "newSalePrice") as decimal?;
            costUpdates.Add((pid, effectiveUnitCost, updateSale && newSale.HasValue ? newSale.Value : null));
        }

        await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionIn,
            new StockMoveSource("purchase", "purchase_receipt", id), lines, allowNegative: false, ct);

        // Update product cost_price (and optional sale_price)
        foreach (var (pid, unitCost, newSalePrice) in costUpdates)
        {
            var sql = newSalePrice.HasValue
                ? "update active_product set cost_price = $1, sale_price = $2, updated_at = $3, updated_by = $4 where tenant_id = public.core_tenant($5) and company_uuid = public.core_company($5) and id = $6"
                : "update active_product set cost_price = $1, updated_at = $2, updated_by = $3 where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5";
            await using var cmd = tx.CreateCommand(sql);
            cmd.Parameters.AddWithValue(unitCost);
            if (newSalePrice.HasValue) cmd.Parameters.AddWithValue(newSalePrice.Value);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(caller.UserId);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(pid);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Update parent purchase order received quantities and status
        var orderId = receipt.GetGuid("purchaseOrderId");
        if (orderId.HasValue)
            await UpdateOrderReceivedQuantitiesAsync(tx, orderId.Value, receipt, +1, ct);

        // Generate payable financial title if requested and total > 0
        var total = receipt.GetDecimal("total");
        if (receipt.GetBool("generatePayable") && total > 0m)
        {
            var categoryId = receipt.GetGuid("financialCategoryId")
                ?? await FinanceLedgerService.FindSystemCategoryAsync(tx, "2.01", ct);
            if (categoryId.HasValue)
            {
                var baseDate = receipt.Get("invoiceDate") as DateOnly? ?? DateOnly.FromDateTime(DateTime.UtcNow);
                var installments = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, receipt.GetGuid("paymentTermId"), baseDate, total, ct);
                var invNum = receipt.GetString("invoiceNumber");
                var titleDesc = string.IsNullOrWhiteSpace(invNum)
                    ? $"Compra {receipt.GetString("code")}"
                    : $"Compra {receipt.GetString("code")} (NF {invNum.Trim()})";
                await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                    Kind: "payable",
                    PartnerId: receipt.GetGuid("supplierId"),
                    Description: titleDesc,
                    CategoryId: categoryId.Value,
                    StoreId: null,
                    IssueDate: baseDate,
                    TotalAmount: total,
                    SourceType: "purchase_receipt",
                    SourceId: id,
                    DocumentNumber: invNum,
                    Installments: installments), ct);
            }
        }

        receipt.Set("status", "confirmed");
        receipt.Set("receivedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, receipt, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelReceiptAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.confirm", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ReceiptSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var receipt = existing.Clone();
        var status = receipt.GetString("status") ?? string.Empty;
        if (status == "confirmed")
        {
            var orderId = receipt.GetGuid("purchaseOrderId");
            if (orderId.HasValue)
                await UpdateOrderReceivedQuantitiesAsync(tx, orderId.Value, receipt, -1, ct);

            var itemSpec = ReceiptSpec.Children[0];
            var notes = $"Cancelamento de {receipt.GetString("code")}";
            var lines = receipt.Children[0]
                .Select(r => new StockLine(
                    (Guid)r.Get(itemSpec, "productId")!,
                    (decimal)r.Get(itemSpec, "quantity")!,
                    Notes: notes,
                    Lots: StockService.ItemLots(itemSpec, r)))
                .ToArray();

            await StockService.MoveLinesAsync(
                tx, receipt.GetGuid("warehouseId")!.Value, StockService.DirectionOut,
                new StockMoveSource("reversal", "purchase_receipt", id), lines, allowNegative: false, ct);

            await FinanceLedgerService.CancelTitlesBySourceAsync(tx, "purchase_receipt", id, notes, ct);
        }
        else if (status != "draft")
        {
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");
        }

        receipt.Set("status", "cancelled");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, receipt, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task UpdateOrderReceivedQuantitiesAsync(DbWriteTx tx, Guid orderId, CrudRecord receipt, int sign, CancellationToken ct)
    {
        var existingOrder = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, OrderSpec, orderId, true, ct);
        if (existingOrder is null) return;

        var order = existingOrder.Clone();
        if (sign > 0)
        {
            var orderStatus = order.GetString("status") ?? string.Empty;
            if (orderStatus is not ("sent" or "partially_received"))
                throw ProblemException.Conflict("invalid_status", $"O pedido {order.GetString("code")} está em {orderStatus} e não pode ser recebido.");
        }
        var orderItemSpec = OrderSpec.Children[0];
        var receiptItemSpec = ReceiptSpec.Children[0];

        for (var i = 0; i < receipt.Children[0].Count; i++)
        {
            var rItem = receipt.Children[0][i];
            var orderItemId = rItem.Get(receiptItemSpec, "purchaseOrderItemId") as Guid?;
            if (orderItemId is null) continue;
            var target = order.Children[0].FirstOrDefault(o => o.Id == orderItemId.Value);
            if (target is null) continue;

            var ordered = (decimal)target.Get(orderItemSpec, "quantity")!;
            var current = (decimal)target.Get(orderItemSpec, "receivedQuantity")!;
            var delta = (decimal)rItem.Get(receiptItemSpec, "quantity")! * sign;
            var next = current + delta;
            if (sign > 0 && next > ordered)
                throw ProblemException.Invalid($"items[{i}].quantity", $"Recebimento maior que o saldo do pedido ({StockService.Scale(ordered - current, 4)}).");
            target.Set(orderItemSpec, "receivedQuantity", Math.Max(StockService.Scale(next, 4), 0m));
        }

        var allReceived = order.Children[0].All(o => (decimal)o.Get(orderItemSpec, "receivedQuantity")! >= (decimal)o.Get(orderItemSpec, "quantity")!);
        var anyReceived = order.Children[0].Any(o => (decimal)o.Get(orderItemSpec, "receivedQuantity")! > 0m);
        order.Set("status", allReceived ? "received" : anyReceived ? "partially_received" : "sent");

        await GenericCrudEngine.UpdateRecordAsync(tx, existingOrder, order, ct);
    }

    private static async Task RequireActiveSupplierAsync(DbWriteTx tx, Guid? supplierId, CancellationToken ct)
    {
        if (supplierId is null) throw ProblemException.Invalid("supplierId", "Fornecedor não encontrado.");
        var partner = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, PartnersEndpoints.PartnerSpec, supplierId.Value, false, ct);
        if (partner is null) throw ProblemException.Invalid("supplierId", "Fornecedor não encontrado.");
        if (!partner.GetBool("isSupplier") || !partner.GetBool("active"))
            throw ProblemException.Invalid("supplierId", "O parceiro não é um fornecedor ativo.");
    }

    private static async Task ComputeTotalsAndNamesAsync(DbWriteTx tx, CrudRecord record, ChildSpec itemSpec, string orderField, CancellationToken ct)
    {
        if (record.Children[0].Count == 0)
            throw ProblemException.Invalid("items", "não deve estar vazio");
        if (record.Children[0].Count > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var subtotal = 0m;
        var discount = 0m;

        for (var i = 0; i < record.Children[0].Count; i++)
        {
            var row = record.Children[0][i];
            row.Set(itemSpec, orderField, (short)(i + 1));

            var pid = (Guid)row.Get(itemSpec, "productId")!;
            await using (var pCmd = tx.CreateCommand("select name from active_product where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2"))
            {
                pCmd.Parameters.AddWithValue(tx.TenantId);
                pCmd.Parameters.AddWithValue(pid);
                var name = await pCmd.ExecuteScalarAsync(ct) as string;
                if (name is null) throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", name);
            }

            var qty = (decimal)row.Get(itemSpec, "quantity")!;
            var cost = (decimal)row.Get(itemSpec, "unitCost")!;
            var itemDisc = (decimal)(row.Get(itemSpec, "discountAmount") ?? 0m);
            var gross = FinanceLedgerService.Scale2(qty * cost);
            if (itemDisc > gross)
                throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

            row.Set(itemSpec, "total", FinanceLedgerService.Scale2(gross - itemDisc));
            subtotal += gross;
            discount += itemDisc;
        }

        var freight = record.GetDecimal("freightAmount");
        var other = record.GetDecimal("otherCosts");
        record.Set("subtotal", FinanceLedgerService.Scale2(subtotal));
        record.Set("discountAmount", FinanceLedgerService.Scale2(discount));
        record.Set("total", FinanceLedgerService.Scale2(subtotal - discount + freight + other));
    }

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
                await using var defCmd = tx.CreateCommand("select id from active_warehouse where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and store_id = $2 and is_default order by id limit 1");
                defCmd.Parameters.AddWithValue(tx.TenantId);
                defCmd.Parameters.AddWithValue(storeId);
                var def = await defCmd.ExecuteScalarAsync(ct);
                if (def is not Guid g) throw ProblemException.Invalid("warehouseId", "A loja não tem depósito padrão.");
                record.Set("warehouseId", g);
            }
            else
            {
                await StockService.RequireWarehouseAsync(tx, whId, "warehouseId", ct);
            }

            await ComputeTotalsAndNamesAsync(tx, record, OrderSpec.Children[0], "line", ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }

    private sealed class PurchaseReceiptHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
                GenericCrudEngine.RequireEditableStatus(existing, "draft");
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("purchase_receipt", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "draft");
            }

            await RequireActiveSupplierAsync(tx, record.GetGuid("supplierId"), ct);
            await StockService.RequireWarehouseAsync(tx, record.GetGuid("warehouseId"), "warehouseId", ct);
            await ComputeTotalsAndNamesAsync(tx, record, ReceiptSpec.Children[0], "position", ct);

            var itemSpec = ReceiptSpec.Children[0];
            var extraCosts = record.GetDecimal("freightAmount") + record.GetDecimal("otherCosts");
            var itemTotals = record.Children[0].Select(r => (decimal)r.Get(itemSpec, "total")!).ToArray();
            var itemQtys = record.Children[0].Select(r => (decimal)r.Get(itemSpec, "quantity")!).ToArray();
            foreach (var row in record.Children[0]) row.Set(itemSpec, "returnedQuantity", 0m);
            var apportioned = ReceiptReturns.Allocate(record, extraCosts, itemTotals, itemQtys);
            for (var i = 0; i < record.Children[0].Count; i++)
                record.Children[0][i].Set(itemSpec, "apportionedCosts", apportioned[i]);

            await StockService.CheckItemLotsAsync(tx, record, 0, required: false, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }
}
