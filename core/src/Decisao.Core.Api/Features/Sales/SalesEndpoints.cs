using System.Globalization;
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
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote" or "confirmed"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        var order = existing.Clone();
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var lines = ExtractStockLines(order);

        if (status == "confirmed")
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);

        var allowNegative = order.GetInstant("offlineAt").HasValue;
        var moved = await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionOut,
            new StockMoveSource("sale", "sales_order", id), lines, allowNegative, ct);

        var itemSpec = OrderSpec.Children[0];
        var totalCost = 0m;
        for (var i = 0; i < order.Children[0].Count; i++)
        {
            var unitCost = moved[i]?.UnitCost ?? 0m;
            var qty = (decimal)order.Children[0][i].Get(itemSpec, "quantity")!;
            order.Children[0][i].Set(itemSpec, "unitCost", unitCost);
            totalCost += FinanceLedgerService.Scale2(qty * unitCost);
        }
        order.Set("totalCost", FinanceLedgerService.Scale2(totalCost));

        // Process payments & financial postings
        var orderTotal = order.GetDecimal("total");
        var paySpec = OrderSpec.Children[1];
        var paidSum = order.Children[1].Sum(p => (decimal)p.Get(paySpec, "amount")!);
        if (orderTotal > 0m && paidSum < orderTotal)
            throw ProblemException.Invalid("payments", "A soma dos pagamentos deve cobrir o total da venda.");

        var changeTotal = 0m;
        var revenueCategory = await FinanceLedgerService.FindSystemCategoryAsync(tx, "1.01", ct);
        var feeCategory = await FinanceLedgerService.FindSystemCategoryAsync(tx, "2.11", ct);
        Guid? activeCashSessionId = null;

        await using (var csCmd = tx.CreateCommand("select id from cash_session where tenant_id = $1 and store_id = $2 and operator_id = $3 and status = 'open' order by opened_at desc limit 1"))
        {
            csCmd.Parameters.AddWithValue(caller.CompanyId);
            csCmd.Parameters.AddWithValue(order.GetGuid("storeId")!.Value);
            csCmd.Parameters.AddWithValue(caller.UserId);
            if (await csCmd.ExecuteScalarAsync(ct) is Guid csid) activeCashSessionId = csid;
        }

        var issueDate = order.Get("issueDate") as DateOnly? ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var code = order.GetString("code") ?? id.ToString();

        foreach (var pay in order.Children[1])
        {
            var pmId = (Guid)pay.Get(paySpec, "paymentMethodId")!;
            var amt = (decimal)pay.Get(paySpec, "amount")!;
            var instCount = (short)(pay.Get(paySpec, "installments") ?? (short)1);
            var received = pay.Get(paySpec, "receivedAmount") as decimal?;
            var firstDue = pay.Get(paySpec, "firstDueDate") as DateOnly? ?? issueDate.AddDays(30);

            string pmKind;
            Guid? accountId;
            decimal feePct;
            bool generatesReceivable, allowsChange;

            await using (var pmCmd = tx.CreateCommand("""
                select kind, financial_account_id, fee_percent, generates_receivable, allows_change
                from payment_method where tenant_id = $1 and id = $2
                """))
            {
                pmCmd.Parameters.AddWithValue(caller.CompanyId);
                pmCmd.Parameters.AddWithValue(pmId);
                await using var r = await pmCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.Invalid("payments", "Forma de pagamento não encontrada.");
                pmKind = r.GetString(0);
                accountId = r.IsDBNull(1) ? null : r.GetGuid(1);
                feePct = r.GetDecimal(2);
                generatesReceivable = r.GetBoolean(3);
                allowsChange = r.GetBoolean(4);
            }

            if (allowsChange && received.HasValue && received.Value > amt)
                changeTotal += FinanceLedgerService.Scale2(received.Value - amt);

            if (pmKind == "cash" && activeCashSessionId.HasValue)
                order.Set("cashSessionId", activeCashSessionId.Value);

            if (generatesReceivable)
            {
                if (revenueCategory.HasValue)
                {
                    var installments = FinanceLedgerService.SplitEqualInstallments(firstDue, instCount, amt, pmId);
                    await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                        Kind: "receivable",
                        PartnerId: order.GetGuid("customerId"),
                        Description: $"Venda {code}",
                        CategoryId: revenueCategory.Value,
                        StoreId: order.GetGuid("storeId"),
                        IssueDate: issueDate,
                        TotalAmount: amt,
                        SourceType: "sales_order",
                        SourceId: id,
                        DocumentNumber: code,
                        Installments: installments), ct);
                }
            }
            else if (accountId.HasValue)
            {
                await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                    AccountId: accountId.Value,
                    Direction: FinanceLedgerService.Credit,
                    Amount: amt,
                    Kind: "sale",
                    Description: $"Venda {code}",
                    TransactionDate: issueDate,
                    CategoryId: revenueCategory,
                    PartnerId: order.GetGuid("customerId"),
                    CashSessionId: pmKind == "cash" ? activeCashSessionId : null), ct);

                if (feePct > 0m)
                {
                    var feeAmount = FinanceLedgerService.Scale2(amt * (feePct / 100m));
                    if (feeAmount > 0m)
                    {
                        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                            AccountId: accountId.Value,
                            Direction: FinanceLedgerService.Debit,
                            Amount: feeAmount,
                            Kind: "card_fee",
                            Description: $"Taxa cartão - Venda {code}",
                            TransactionDate: issueDate,
                            CategoryId: feeCategory,
                            PartnerId: order.GetGuid("customerId")), ct);
                    }
                }
            }
        }

        order.Set("paidAmount", FinanceLedgerService.Scale2(paidSum));
        order.Set("changeAmount", FinanceLedgerService.Scale2(changeTotal));
        order.Set("status", "completed");
        order.Set("completedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices).ToJsonString(), "application/json");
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
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft", "quote", "confirmed");
                record.Set("status", existing.GetString("status"));
            }
            else if (record.Get("number") is null)
            {
                var status = record.GetString("status") ?? "draft";
                if (status is not ("draft" or "quote")) status = "draft";
                var seqKey = status == "quote" ? "sales_quote" : "sales_order";
                var (num, code) = await tx.NextDocumentNumberAsync(seqKey, ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", status);
                if (status == "quote" && record.Get("validUntil") is null)
                    record.Set("validUntil", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(15));
            }

            if (record.GetGuid("sellerId") is null)
                record.Set("sellerId", caller.UserId);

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
