using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

/// <summary>
/// Port of api/internal/sales/sales.go: SalesOrder (/v1/sales-orders), quotes, stock reservations,
/// POS completion with financial postings & receivables, cancellation, and duplication.
/// </summary>
public static class SalesEndpoints
{
    public const int CancelWindowDays = 7;

    public static readonly ResourceSpec OrderSpec = new()
    {
        Entity = "SalesOrder",
        Table = "sales_order",
        Permission = "sales",
        StoreJsonField = "storeId",
        ClientIds = true,
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("channel", "channel", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "counter|pos|mobile|phone|online|field|desktop", DefaultValue: "counter"),
            new("status", "status", ColumnKind.Text, ExactFilter: true,
                Pattern: "draft|quote|confirmed|completed|cancelled|expired", DefaultValue: "draft"),
            new("customerId", "customer_id", ColumnKind.Uuid),
            new("customerName", "customer_name", ColumnKind.Text, MaxLength: 255),
            new("customerDocument", "customer_document", ColumnKind.Text, Pattern: "[0-9]{11}|[0-9]{14}",
                PatternMessage: "Informe o CPF ou o CNPJ com 11 ou 14 dígitos."),
            new("storeId", "store_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid),
            new("sellerId", "seller_id", ColumnKind.Uuid),
            new("cashSessionId", "cash_session_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("serviceOrderId", "service_order_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("issueDate", "issue_date", ColumnKind.Date, DefaultToday: true),
            new("validUntil", "valid_until", ColumnKind.Date),
            new("deliveryDate", "delivery_date", ColumnKind.Date),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
            new("subtotal", "subtotal", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountPercent", "discount_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
            new("generalDiscountAmount", "general_discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("freightAmount", "freight_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherAmount", "other_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("totalCost", "total_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m, ReadPermission: ProductsEndpoints.ViewCostPermission),
            new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("changeAmount", "change_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("shippingAddress", "shipping_address", ColumnKind.Json),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("internalNotes", "internal_notes", ColumnKind.Text, MaxLength: 5000),
            new("approvedDiscountBy", "approved_discount_by", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("confirmedAt", "confirmed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("completedAt", "completed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("offlineAt", "offline_at", ColumnKind.Instant),
            new("stockReview", "stock_review", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("lateEntry", "late_entry", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
        ],
        Children =
        [
            new("items", "sales_order_item", "sales_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("unitCode", "unit_code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("unitPrice", "unit_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("discountPercent", "discount_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("apportionedDiscount", "apportioned_discount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("commissionPercent", "commission_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
                new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ]),
            new("payments", "sales_order_payment", "sales_order_id", "id",
            [
                new("paymentMethodId", "payment_method_id", ColumnKind.Uuid, Required: true),
                new("amount", "amount", ColumnKind.Decimal, Required: true, DecimalScale: 2, MinValue: 0.01m),
                new("installments", "installments", ColumnKind.SmallInt, Required: true, MinValue: 1, MaxValue: 48, DefaultValue: (short)1),
                new("receivedAmount", "received_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("authorizationCode", "authorization_code", ColumnKind.Text, MaxLength: 60),
                new("cardBrand", "card_brand", ColumnKind.Text, MaxLength: 30),
                new("pixTxid", "pix_txid", ColumnKind.Text, MaxLength: 100),
                new("firstDueDate", "first_due_date", ColumnKind.Date),
                new("notes", "notes", ColumnKind.Text, MaxLength: 1000),
            ])
        ],
        SearchJsonFields = ["code", "customerName", "customerDocument"],
        ExtraFilterParams = new HashSet<string>(StringComparer.Ordinal) { "dateFrom", "dateTo" },
        Hooks = new SalesOrderHooks()
    };

    public static void MapSalesEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/{id:guid}/quote", ConvertToQuoteAsync)
            .WithTags("SalesOrders")
            .WithSummary("Convert draft sales order to quote");

        routes.MapPost("/v1/sales-orders/{id:guid}/confirm", ConfirmOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Confirm sales order and reserve stock");

        routes.MapPost("/v1/sales-orders/{id:guid}/complete", CompleteOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Complete sales order: move stock out and post payments/receivables");

        routes.MapPost("/v1/sales-orders/{id:guid}/cancel", CancelOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Cancel sales order and reverse stock/financials if applicable");

        routes.MapPost("/v1/sales-orders/{id:guid}/duplicate", DuplicateOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Duplicate an existing sales order as a fresh draft");

        routes.MapCrudResource("/v1/sales-orders", OrderSpec, "SalesOrders");
    }

    private static async Task<IResult> ConvertToQuoteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "transformar em orçamento");

        var updated = existing.Clone();
        updated.Set("status", "quote");
        if (updated.Get("validUntil") is null)
            updated.Set("validUntil", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(15));

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> ConfirmOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "confirmar");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        await StockService.ReserveAsync(tx, warehouseId, ExtractStockLines(updated), ct);

        updated.Set("status", "confirmed");
        updated.Set("confirmedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CompleteOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.complete", ct);
        // The body may give the payments, which then replace the order's (Go's completeOrder)
        JsonNode? payments = null;
        var paymentsGiven = false;
        if (ctx.Request.ContentLength is > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            var body = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
            paymentsGiven = body.TryGetPropertyValue("payments", out payments);
        }

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote" or "confirmed"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        var order = existing.Clone();
        if (paymentsGiven)
        {
            var rows = GenericCrudEngine.ParseChildRows(OrderSpec.Children[1], payments);
            order.Children[1].Clear();
            order.Children[1].AddRange(rows);
        }

        await CompleteAsync(tx, order, wasConfirmed: status == "confirmed", ct);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices).ToJsonString(), "application/json");
    }

    /// <summary>
    /// Completes the sale with its payments (Go's sales.Complete): the stock goes out at the average
    /// cost, and each payment becomes a receivable of the sale, settled at once when paid at once.
    /// </summary>
    internal static async Task CompleteAsync(DbWriteTx tx, CrudRecord order, bool wasConfirmed, CancellationToken ct)
    {
        if (order.GetString("status") == "quote" && order.Get("validUntil") is DateOnly valid && valid < LocalDates.Today())
            throw ProblemException.Conflict("quote_expired",
                $"O orçamento venceu em {valid.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");

        var id = order.Id!.Value;
        var offlineAt = order.GetInstant("offlineAt");
        var charge = new SaleCharges.Charge(
            SourceType: "sales_order",
            SourceId: id,
            Label: "Venda " + order.GetString("code"),
            Customer: order.GetGuid("customerId"),
            Store: order.GetGuid("storeId")!.Value,
            IssueDate: order.Get("issueDate") as DateOnly? ?? LocalDates.Today(),
            PaymentTerm: order.GetGuid("paymentTermId"),
            Total: order.GetDecimal("total"),
            CategoryCode: SaleCharges.SalesCategory,
            OfflineAt: offlineAt);
        var payments = PaymentsOf(order);
        var check = await SaleCharges.CheckPaymentsAsync(tx, charge, payments, ct);
        order.Set("changeAmount", check.Change);
        order.Set("cashSessionId", check.Session?.Id);

        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var lines = ExtractStockLines(order);
        if (wasConfirmed)
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);

        // A sale made offline goes through even when it leaves the stock below zero (13 §3)
        var offline = offlineAt.HasValue;
        var moved = await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionOut,
            new StockMoveSource("sale", "sales_order", id), lines, offline, ct);
        if (offline)
            order.Set("stockReview", await BelowZeroAsync(tx, warehouseId, lines, ct));

        // The cost of what did not move the stock (a service, a product without stock control): the
        // average cost of the product
        var itemSpec = OrderSpec.Children[0];
        var unmoved = new List<Guid>();
        for (var i = 0; i < moved.Length; i++)
            if (moved[i] is null)
                unmoved.Add((Guid)order.Children[0][i].Get(itemSpec, "productId")!);
        var average = new Dictionary<Guid, decimal>();
        if (unmoved.Count > 0)
        {
            await using var cmd = tx.CreateCommand("select id, average_cost from product where tenant_id = $1 and id = any($2)");
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(unmoved.ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                average[r.GetGuid(0)] = r.GetDecimal(1);
        }

        var totalCost = 0m;
        for (var i = 0; i < moved.Length; i++)
        {
            var row = order.Children[0][i];
            var unitCost = moved[i]?.UnitCost
                ?? average.GetValueOrDefault((Guid)row.Get(itemSpec, "productId")!);
            totalCost += (decimal)row.Get(itemSpec, "quantity")! * unitCost;
            row.Set(itemSpec, "unitCost", Math.Round(unitCost, 4, MidpointRounding.ToEven));
        }
        order.Set("totalCost", Math.Round(totalCost, 2, MidpointRounding.ToEven));

        await SaleCharges.CollectAsync(tx, charge, payments, check, ct);
        var late = check.Session is { Closed: true };
        order.Set("lateEntry", late);
        if (late)
            await SaleCharges.LateAsync(tx, check.Session!.Id, ct);

        order.Set("paidAmount", FinanceLedgerService.Scale2(order.GetDecimal("total")));
        order.Set("status", "completed");
        order.Set("completedAt", tx.Now);
    }

    private static List<SaleCharges.Payment> PaymentsOf(CrudRecord order)
    {
        var paySpec = OrderSpec.Children[1];
        return order.Children[1].Select(p => new SaleCharges.Payment(
            Method: p.Get(paySpec, "paymentMethodId") as Guid?,
            Amount: (decimal)(p.Get(paySpec, "amount") ?? 0m),
            Installments: p.Get(paySpec, "installments") is short n ? n : 1,
            Received: p.Get(paySpec, "receivedAmount") as decimal?,
            FirstDueDate: p.Get(paySpec, "firstDueDate") as DateOnly?)).ToList();
    }

    /// <summary>The sale left a product of the warehouse with less available than nothing</summary>
    private static async Task<bool> BelowZeroAsync(DbWriteTx tx, Guid warehouseId, StockLine[] lines, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select exists (select 1 from stock_balance where tenant_id = $1 and warehouse_id = $2
                           and product_id = any($3) and quantity - reserved_quantity < 0)
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(warehouseId);
        cmd.Parameters.AddWithValue(lines.Select(l => l.ProductId).ToArray());
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static async Task<IResult> CancelOrderAsync(HttpContext ctx, Guid id, ReasonRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.cancel", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var order = existing.Clone();
        var status = order.GetString("status") ?? string.Empty;
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var lines = ExtractStockLines(order);

        if (status == "confirmed")
        {
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);
        }
        else if (status == "completed")
        {
            var completedAt = order.GetInstant("completedAt");
            if (completedAt.HasValue && (tx.Now - completedAt.Value).TotalDays > CancelWindowDays)
                throw ProblemException.Conflict("cancel_window_expired", $"Vendas concluídas há mais de {CancelWindowDays} dias não podem ser canceladas.");

            var notes = $"Cancelamento de {order.GetString("code")}";
            var itemSpec = OrderSpec.Children[0];
            var returnLines = order.Children[0].Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                (decimal?)r.Get(itemSpec, "unitCost"),
                notes)).ToArray();

            await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionIn,
                new StockMoveSource("sale_return", "sales_order", id), returnLines, allowNegative: true, ct);

            await FinanceLedgerService.CancelTitlesBySourceAsync(tx, "sales_order", id, req.Reason.Trim(), ct);
        }
        else if (status is not ("draft" or "quote" or "expired"))
        {
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");
        }

        order.Set("status", "cancelled");
        order.Set("cancelledAt", tx.Now);
        order.Set("cancelReason", req.Reason.Trim());
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> DuplicateOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.create", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var source = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, false, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(source.GetGuid("storeId"));
        var clone = source.Clone();
        clone.Id = Guid.CreateVersion7();
        clone.Set("number", null);
        clone.Set("code", null);
        clone.Set("status", "draft");
        clone.Set("issueDate", DateOnly.FromDateTime(DateTime.UtcNow));
        clone.Set("cashSessionId", null);
        clone.Set("serviceOrderId", null);
        clone.Set("confirmedAt", null);
        clone.Set("completedAt", null);
        clone.Set("cancelledAt", null);
        clone.Set("cancelReason", null);
        clone.Set("paidAmount", 0m);
        clone.Set("changeAmount", 0m);
        clone.Set("offlineAt", null);
        clone.Children[1].Clear(); // Do not duplicate old payments
        foreach (var item in clone.Children[0]) item.Id = null;

        await OrderSpec.Hooks.ValidateAsync(tx, caller, clone, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, clone, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/sales-orders/{clone.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return Results.Text(GenericCrudEngine.PresentRecord(caller, clone, ctx.RequestServices).ToJsonString(), "application/json", statusCode: StatusCodes.Status201Created);
    }

    private static StockLine[] ExtractStockLines(CrudRecord order)
    {
        var itemSpec = OrderSpec.Children[0];
        return order.Children[0]
            .Select(r => new StockLine((Guid)r.Get(itemSpec, "productId")!, (decimal)r.Get(itemSpec, "quantity")!))
            .ToArray();
    }

    private sealed class SalesOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            // Port of Go's orderHooks.Validate
            var viewAll = caller.Can("sales.view_all");
            // The number is taken last, right before the stock and the money: its sequence stays
            // locked until the commit, so the other sales of the company wait for this one
            var numbering = existing is null && record.Get("number") is null;
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft", "quote", "confirmed");
                record.Set("status", existing.GetString("status"));
                record.Set("offlineAt", existing.Get("offlineAt"));
                if (!viewAll || record.Get("sellerId") is null)
                    record.Set("sellerId", existing.Get("sellerId"));
            }
            else if (numbering)
            {
                if (record.GetInstant("offlineAt") is { } at)
                {
                    // Sold without connection: who may (13 §1); a clock ahead of the server's is taken as now
                    caller.Require("sales.offline");
                    if (at > tx.Now)
                    {
                        at = tx.Now;
                        record.Set("offlineAt", at);
                    }
                    record.Set("issueDate", LocalDates.Of(at));
                }
                if (record.GetString("status") != "quote")
                    record.Set("status", "draft");
                // Only who sees every sale sells in another's name
                if (record.Get("sellerId") is null || !viewAll)
                    record.Set("sellerId", caller.UserId);
                foreach (var name in new[] { "cashSessionId", "serviceOrderId", "approvedDiscountBy", "confirmedAt" })
                    record.Set(name, null);
            }
            foreach (var name in new[] { "completedAt", "cancelledAt", "cancelReason" })
                record.Set(name, null);
            record.Set("stockReview", existing?.Get("stockReview") ?? false);
            foreach (var name in new[] { "paidAmount", "changeAmount", "totalCost" })
                record.Set(name, 0.00m);
            foreach (var row in record.Children[0])
                row.Set(OrderSpec.Children[0], "unitCost", 0.0000m);

            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                await using var defCmd = tx.CreateCommand("select id from warehouse where tenant_id = $1 and store_id = $2 and is_default order by id limit 1");
                defCmd.Parameters.AddWithValue(tx.TenantId);
                defCmd.Parameters.AddWithValue(storeId);
                if (await defCmd.ExecuteScalarAsync(ct) is not Guid defWh)
                    throw ProblemException.Invalid("warehouseId", "A loja não tem depósito padrão.");
                record.Set("warehouseId", defWh);
            }
            else
            {
                await StockService.RequireWarehouseAsync(tx, whId, "warehouseId", ct);
            }

            if (record.GetGuid("customerId") is { } customer)
            {
                await using var cCmd = tx.CreateCommand(
                    "select name, document, is_customer, active from partner where tenant_id = $1 and id = $2");
                cCmd.Parameters.AddWithValue(tx.TenantId);
                cCmd.Parameters.AddWithValue(customer);
                await using var r = await cCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct) || !r.GetBoolean(2) || !r.GetBoolean(3))
                    throw ProblemException.Invalid("customerId", "O parceiro não é um cliente ativo.");
                if (string.IsNullOrWhiteSpace(record.GetString("customerName")))
                    record.Set("customerName", r.GetString(0));
                if (record.Get("customerDocument") is null && !r.IsDBNull(1))
                    record.Set("customerDocument", r.GetString(1));
            }

            if (record.GetGuid("paymentTermId") is { } term &&
                !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, term, ct))
                throw ProblemException.Invalid("paymentTermId", "Condição de pagamento não encontrada.");

            var rules = await CompanyParityEndpoints.LoadSettingsAsync(tx, ct);
            if (record.GetString("status") == "quote" && record.Get("validUntil") is null && record.Get("issueDate") is DateOnly issue)
                record.Set("validUntil", issue.AddDays(rules.QuoteValidityDays));

            var itemSpec = OrderSpec.Children[0];
            if (record.Children[0].Count == 0)
                throw ProblemException.Invalid("items", "não deve estar vazio");
            if (record.Children[0].Count > 500)
                throw ProblemException.Invalid("items", "Máximo de 500 itens.");

            var subtotal = 0m;
            var itemDiscounts = 0m;
            var itemTotals = new decimal[record.Children[0].Count];
            var itemQtys = new decimal[record.Children[0].Count];

            for (var i = 0; i < record.Children[0].Count; i++)
            {
                var row = record.Children[0][i];
                row.Set(itemSpec, "line", (short)(i + 1));

                var pid = (Guid)row.Get(itemSpec, "productId")!;
                string pName, uCode;
                decimal salePrice;

                await using (var pCmd = tx.CreateCommand("""
                    select p.name, p.sale_price, u.code
                    from product p
                    join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                    where p.tenant_id = $1 and p.id = $2
                    """))
                {
                    pCmd.Parameters.AddWithValue(tx.TenantId);
                    pCmd.Parameters.AddWithValue(pid);
                    await using var r = await pCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
                    pName = r.GetString(0);
                    salePrice = r.GetDecimal(1);
                    uCode = r.GetString(2);
                }

                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", pName);
                row.Set(itemSpec, "unitCode", uCode);

                var qty = (decimal)row.Get(itemSpec, "quantity")!;
                var unitPrice = row.Get(itemSpec, "unitPrice") as decimal? ?? salePrice;
                row.Set(itemSpec, "unitPrice", FinanceLedgerService.Scale2(unitPrice));

                var gross = FinanceLedgerService.Scale2(qty * unitPrice);
                var discPct = (decimal)(row.Get(itemSpec, "discountPercent") ?? 0m);
                var discAmt = discPct > 0m
                    ? FinanceLedgerService.Scale2(gross * (discPct / 100m))
                    : (decimal)(row.Get(itemSpec, "discountAmount") ?? 0m);

                if (discAmt > gross)
                    throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

                var lineTotal = FinanceLedgerService.Scale2(gross - discAmt);
                row.Set(itemSpec, "discountAmount", discAmt);
                row.Set(itemSpec, "total", lineTotal);

                itemTotals[i] = lineTotal;
                itemQtys[i] = qty;
                subtotal += gross;
                itemDiscounts += discAmt;
            }

            var itemsNet = FinanceLedgerService.Scale2(subtotal - itemDiscounts);
            var genPct = record.GetDecimal("discountPercent");
            var genDisc = genPct > 0m
                ? FinanceLedgerService.Scale2(itemsNet * (genPct / 100m))
                : record.GetDecimal("generalDiscountAmount");

            if (genDisc > itemsNet)
                throw ProblemException.Invalid("generalDiscountAmount", "O desconto geral não pode ser maior que o subtotal líquido.");

            var apportioned = PurchasesEndpoints.Apportion(genDisc, itemTotals, itemQtys);
            for (var i = 0; i < record.Children[0].Count; i++)
                record.Children[0][i].Set(itemSpec, "apportionedDiscount", apportioned[i]);

            var totalDisc = FinanceLedgerService.Scale2(itemDiscounts + genDisc);
            var freight = record.GetDecimal("freightAmount");
            var other = record.GetDecimal("otherAmount");

            record.Set("subtotal", FinanceLedgerService.Scale2(subtotal));
            record.Set("generalDiscountAmount", genDisc);
            record.Set("discountAmount", totalDisc);
            record.Set("total", FinanceLedgerService.Scale2(subtotal - totalDisc + freight + other));

            if (numbering)
            {
                var seqKey = record.GetString("status") == "quote" ? "sales_quote" : "sales_order";
                var (num, code) = await tx.NextDocumentNumberAsync(seqKey, ct);
                record.Set("number", num);
                record.Set("code", code);
            }

            // POST with "complete": true (POS, mobile, desktop)
            if (existing is null && record.Body?["complete"] is JsonValue complete &&
                complete.TryGetValue(out bool completing) && completing && record.GetString("status") != "completed")
            {
                caller.Require("sales.complete");
                record.Id ??= Guid.CreateVersion7();
                await CompleteAsync(tx, record, wasConfirmed: false, ct);
            }
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft", "quote", "confirmed");
            return Task.CompletedTask;
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, string tenantId)
        {
            var fromRaw = query["dateFrom"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fromRaw))
            {
                if (!DateOnly.TryParseExact(fromRaw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest("Valor inválido no filtro 'dateFrom'.");
                where.Push(" and issue_date >= ").Bind(d);
            }

            var toRaw = query["dateTo"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(toRaw))
            {
                if (!DateOnly.TryParseExact(toRaw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest("Valor inválido no filtro 'dateTo'.");
                where.Push(" and issue_date <= ").Bind(d);
            }
        }
    }
}
