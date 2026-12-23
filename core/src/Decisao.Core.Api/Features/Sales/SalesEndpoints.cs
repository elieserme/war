using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Sales;

/// <summary>
/// Port of api/internal/sales/sales.go + charges.go: SalesOrder (/v1/sales-orders), quotes, stock reservations,
/// POS completion with financial postings & receivables, discount approvals, cancellation, and duplication.
/// </summary>
public static partial class SalesEndpoints
{
    public const int CancelWindowDays = 7;

    private static DateOnly TodayLocal() => BusinessDate.Today;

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
            new("returnedAmount", "returned_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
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
                new("returnedQuantity", "returned_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("unitPrice", "unit_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("discountPercent", "discount_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("apportionedDiscount", "apportioned_discount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m, ReadPermission: ProductsEndpoints.ViewCostPermission),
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

        routes.MapGet("/v1/sales-orders/{id:guid}/returns", ReturnsAsync)
            .WithSummary("Read the sale refund history").Produces<JsonArray>();
        routes.MapPost("/v1/sales-orders/{id:guid}/returns", ReturnAsync)
            .WithSummary("Return sold items and refund from the open cash session").Produces<JsonObject>(201).Produces<JsonObject>();
        routes.MapCrudResource("/v1/sales-orders", OrderSpec, "SalesOrders");
    }

    /// <summary>
    /// Expires quotes past their valid_until date (America/Sao_Paulo). Port of Go ExpireQuotes.
    /// </summary>
    public static async Task<long> ExpireQuotesAsync(DbSession db, CancellationToken ct = default)
    {
        return await db.GlobalAsync(async (conn, token) =>
        {
            await using var tx = await conn.BeginTransactionAsync(token);
            await using (var lockCmd = new NpgsqlCommand("select pg_try_advisory_xact_lock(1101)", conn, tx))
            {
                if (await lockCmd.ExecuteScalarAsync(token) is not true)
                    return 0L;
            }

            var companies = new List<string>();
            await using (var cCmd = new NpgsqlCommand("select id from public.company where deleted_at is null and status = 'active' order by id", conn, tx))
            await using (var r = await cCmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                    companies.Add(r.GetString(0));
            }

            long expired = 0;
            foreach (var company in companies)
            {
                await using var uCmd = new NpgsqlCommand("""
                    update active_sales_order
                    set status = 'expired', updated_at = now()
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and deleted_at is null and status = 'quote'
                      and valid_until < (now() at time zone 'America/Sao_Paulo')::date
                    """, conn, tx);
                uCmd.Parameters.AddWithValue(company);
                expired += await uCmd.ExecuteNonQueryAsync(token);
            }

            await tx.CommitAsync(token);
            return expired;
        }, ct);
    }

    private static async Task<CrudRecord> FindVisibleForUpdateAsync(DbWriteTx tx, CallerContext caller, Guid id, CancellationToken ct)
    {
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();
        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, existing))
            throw ProblemException.NotFound();
        return existing;
    }

    private static async Task<IResult> ConvertToQuoteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "transformar em orçamento");

        var updated = existing.Clone();
        updated.Set("status", "quote");
        if (updated.Get("validUntil") is null)
        {
            var settings = await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);
            var issueDate = updated.Get("issueDate") as DateOnly? ?? TodayLocal();
            updated.Set("validUntil", issueDate.AddDays(settings.QuoteValidityDays));
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> ConfirmOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "confirmar");

        if (status == "quote" && existing.Get("validUntil") is DateOnly vu && vu < TodayLocal())
            throw ProblemException.Conflict("quote_expired", "O orçamento venceu.");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        await StockService.ReserveAsync(tx, warehouseId, ExtractStockLines(updated), ct);

        updated.Set("status", "confirmed");
        updated.Set("confirmedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> CompleteOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote" or "confirmed"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        if (status == "quote" && existing.Get("validUntil") is DateOnly vu && vu < TodayLocal())
            throw ProblemException.Conflict("quote_expired", "O orçamento venceu.");

        var order = existing.Clone();
        if (body.Count > 0)
        {
            if (!body.TryGetPropertyValue("payments", out var payNode) || payNode is null)
                throw ProblemException.Invalid("payments", "não deve ser nulo");
            if (payNode is not JsonArray arr)
                throw ProblemException.BadRequest("JSON inválido: 'payments' deve ser uma lista.");

            order.Children[1].Clear();
            var paySpec = OrderSpec.Children[1];
            var errors = new ValidationErrors();
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject pObj)
                    throw ProblemException.BadRequest($"JSON inválido: item {i} de 'payments' deve ser um objeto.");

                var row = new ChildRow(paySpec.Fields.Count);
                var pmStr = AuthParitySupport.OptionalString(pObj, "paymentMethodId");
                if (string.IsNullOrWhiteSpace(pmStr) || !Guid.TryParse(pmStr, out var pmGuid))
                    errors.Add($"payments[{i}].paymentMethodId", "não deve ser nulo");
                else
                    row.Set(paySpec, "paymentMethodId", pmGuid);

                if (!TryReadDecimal(pObj, "amount", out var amt) || amt < 0.01m)
                    errors.Add($"payments[{i}].amount", "deve ser maior que zero");
                else
                    row.Set(paySpec, "amount", FinanceLedgerService.Scale2(amt));

                short inst = 1;
                if (pObj.TryGetPropertyValue("installments", out var instNode) && instNode is not null)
                {
                    if (instNode is not JsonValue iv || !iv.TryGetValue<short>(out inst))
                        throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].installments' deve ser um número inteiro.");
                    if (inst < 1 || inst > 48)
                        errors.Add($"payments[{i}].installments", "deve estar entre 1 e 48");
                }
                row.Set(paySpec, "installments", inst);

                if (pObj.TryGetPropertyValue("receivedAmount", out var recNode) && recNode is not null)
                {
                    if (!TryReadDecimal(pObj, "receivedAmount", out var recVal) || recVal < 0m)
                        errors.Add($"payments[{i}].receivedAmount", "deve ser maior ou igual a 0");
                    else
                        row.Set(paySpec, "receivedAmount", FinanceLedgerService.Scale2(recVal));
                }

                row.Set(paySpec, "authorizationCode", AuthParitySupport.OptionalString(pObj, "authorizationCode"));
                row.Set(paySpec, "cardBrand", AuthParitySupport.OptionalString(pObj, "cardBrand"));
                row.Set(paySpec, "pixTxid", AuthParitySupport.OptionalString(pObj, "pixTxid"));
                var dueStr = AuthParitySupport.OptionalString(pObj, "firstDueDate");
                if (!string.IsNullOrWhiteSpace(dueStr))
                {
                    if (!DateOnly.TryParseExact(dueStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].firstDueDate' deve ser uma data.");
                    row.Set(paySpec, "firstDueDate", d);
                }
                row.Set(paySpec, "notes", AuthParitySupport.OptionalString(pObj, "notes"));
                order.Children[1].Add(row);
            }
            errors.ThrowIfAny();
        }

        await CompleteOrderInTxAsync(tx, caller, existing, order, status, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, order, ctx.RequestServices);
    }

    private sealed record PaymentMethodMeta(
        Guid Id,
        string Name,
        string Kind,
        Guid? FinancialAccountId,
        decimal FeePercent,
        int DaysToSettle,
        short MaxInstallments,
        bool GeneratesReceivable,
        bool AllowsChange,
        bool Active);

    private static async Task CompleteOrderInTxAsync(DbWriteTx tx, CallerContext caller, CrudRecord existing, CrudRecord order, string status, CancellationToken ct)
    {
        var id = order.Id!.Value;
        var storeId = order.GetGuid("storeId")!.Value;
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var offlineAt = order.GetInstant("offlineAt");
        var companySettings = await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);

        // 1. Validate payments & cash session BEFORE touching stock
        var orderTotal = order.GetDecimal("total");
        var paySpec = OrderSpec.Children[1];
        var pmMetas = new List<PaymentMethodMeta>(order.Children[1].Count);
        var paidSum = 0m;
        var changeTotal = 0m;
        var hasCash = false;

        for (var i = 0; i < order.Children[1].Count; i++)
        {
            var pay = order.Children[1][i];
            var pmId = (Guid)pay.Get(paySpec, "paymentMethodId")!;
            var amt = (decimal)pay.Get(paySpec, "amount")!;
            var instCount = (short)(pay.Get(paySpec, "installments") ?? (short)1);
            var received = pay.Get(paySpec, "receivedAmount") as decimal?;

            PaymentMethodMeta? meta = null;
            await using (var pmCmd = tx.CreateCommand("""
                select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                       generates_receivable, allows_change, active
                from active_payment_method where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
                """))
            {
                pmCmd.Parameters.AddWithValue(caller.CompanyId);
                pmCmd.Parameters.AddWithValue(pmId);
                await using var r = await pmCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    meta = new PaymentMethodMeta(
                        r.GetGuid(0), r.GetString(1), r.GetString(2),
                        r.IsDBNull(3) ? null : r.GetGuid(3),
                        r.GetDecimal(4), r.GetInt32(5), r.GetInt16(6),
                        r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9));
                }
            }

            if (meta is null || !meta.Active)
                throw ProblemException.Invalid($"payments[{i}].paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            if (instCount > meta.MaxInstallments)
                throw ProblemException.Invalid($"payments[{i}].installments", $"{meta.Name} aceita até {meta.MaxInstallments} parcelas.");
            if (meta.GeneratesReceivable && order.GetGuid("customerId") is null)
                throw ProblemException.Invalid("customerId", $"{meta.Name} exige o cliente.");
            if (received.HasValue)
            {
                if (!meta.AllowsChange)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", $"{meta.Name} não dá troco.");
                if (received.Value < amt)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", "O valor recebido é menor que o pagamento.");
                changeTotal += FinanceLedgerService.Scale2(received.Value - amt);
            }
            if (meta.Kind == "cash") hasCash = true;
            paidSum += amt;
            pmMetas.Add(meta);
        }

        paidSum = FinanceLedgerService.Scale2(paidSum);
        if (orderTotal > 0m && order.Children[1].Count == 0 && order.GetGuid("paymentTermId") is null)
            throw ProblemException.Invalid("payments", "Informe os pagamentos da venda.");
        if (order.Children[1].Count > 0 && paidSum != orderTotal)
            throw ProblemException.Invalid("payments", $"A soma dos pagamentos ({paidSum:F2}) deve ser igual ao total ({orderTotal:F2}).");

        Guid? sessionId = null;
        Guid? sessionAccountId = null;
        var sessionClosed = false;

        if (offlineAt.HasValue)
        {
            await using var csCmd = tx.CreateCommand("""
                select id, financial_account_id, status
                from cash_session
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and operator_id = $2 and store_id = $3
                  and opened_at <= $4 and (closed_at is null or closed_at >= $4)
                order by opened_at desc limit 1 for update
                """);
            csCmd.Parameters.AddWithValue(caller.CompanyId);
            csCmd.Parameters.AddWithValue(caller.UserId);
            csCmd.Parameters.AddWithValue(storeId);
            csCmd.Parameters.AddWithValue(offlineAt.Value);
            await using var r = await csCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                sessionId = r.GetGuid(0);
                sessionAccountId = r.GetGuid(1);
                sessionClosed = r.GetString(2) == "closed";
            }
        }

        if (sessionId is null)
        {
            await using var csCmd = tx.CreateCommand("""
                select id, financial_account_id
                from cash_session
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and operator_id = $2 and store_id = $3 and status = 'open'
                order by opened_at desc limit 1 for share
                """);
            csCmd.Parameters.AddWithValue(caller.CompanyId);
            csCmd.Parameters.AddWithValue(caller.UserId);
            csCmd.Parameters.AddWithValue(storeId);
            await using var r = await csCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                sessionId = r.GetGuid(0);
                sessionAccountId = r.GetGuid(1);
            }
        }

        if (hasCash && sessionId is null && companySettings.RequireCashSession)
            throw ProblemException.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.");

        if (sessionId.HasValue)
        {
            order.Set("cashSessionId", sessionId.Value);
            if (sessionClosed)
                order.Set("lateEntry", true);
        }

        // 2. Move stock out
        await StockService.CheckItemLotsAsync(tx, order, 0, required: true, ct);
        var lines = ExtractStockLines(order);

        if (status == "confirmed")
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);

        var allowNegative = offlineAt.HasValue || companySettings.AllowNegativeStock;
        var moved = await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionOut,
            new StockMoveSource("sale", "sales_order", id), lines, allowNegative, ct);

        var itemSpec = OrderSpec.Children[0];
        var totalCost = 0m;
        var wentNegative = false;
        for (var i = 0; i < order.Children[0].Count; i++)
        {
            var unitCost = moved[i]?.UnitCost ?? 0m;
            if (moved[i] is not null && moved[i]!.BalanceAfter < 0m) wentNegative = true;
            var qty = (decimal)order.Children[0][i].Get(itemSpec, "quantity")!;
            order.Children[0][i].Set(itemSpec, "unitCost", unitCost);
            totalCost += FinanceLedgerService.Scale2(qty * unitCost);
        }
        order.Set("totalCost", FinanceLedgerService.Scale2(totalCost));
        if (offlineAt.HasValue && wentNegative)
            order.Set("stockReview", true);

        // 3. Post financial titles & settlements
        var revenueCategory = await FinanceLedgerService.FindSystemCategoryAsync(tx, "1.01", ct);
        var feeCategory = await FinanceLedgerService.FindSystemCategoryAsync(tx, "2.11", ct);
        var issueDate = order.Get("issueDate") as DateOnly? ?? TodayLocal();
        var today = TodayLocal();
        var code = order.GetString("code") ?? id.ToString();
        var lateCashAdded = 0m;

        if (order.Children[1].Count == 0 && orderTotal > 0m && revenueCategory.HasValue)
        {
            var insts = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, order.GetGuid("paymentTermId"), issueDate, orderTotal, ct);
            await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                Kind: "receivable",
                PartnerId: order.GetGuid("customerId"),
                Description: $"Venda {code}",
                CategoryId: revenueCategory.Value,
                StoreId: storeId,
                IssueDate: issueDate,
                TotalAmount: orderTotal,
                SourceType: "sales_order",
                SourceId: id,
                DocumentNumber: code,
                Installments: insts), ct);
        }

        for (var i = 0; i < order.Children[1].Count; i++)
        {
            var pay = order.Children[1][i];
            var meta = pmMetas[i];
            var amt = (decimal)pay.Get(paySpec, "amount")!;
            var instCount = (short)(pay.Get(paySpec, "installments") ?? (short)1);
            var firstDue = pay.Get(paySpec, "firstDueDate") as DateOnly? ?? today.AddDays(30);
            var desc = $"Venda {code} ({meta.Name})";

            if (meta.GeneratesReceivable)
            {
                if (revenueCategory.HasValue)
                {
                    var installments = (order.GetGuid("paymentTermId") is { } ptId && instCount == 1)
                        ? await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, ptId, issueDate, amt, ct)
                        : FinanceLedgerService.SplitEqualInstallments(firstDue, instCount, amt, meta.Id);
                    await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                        Kind: "receivable",
                        PartnerId: order.GetGuid("customerId"),
                        Description: desc,
                        CategoryId: revenueCategory.Value,
                        StoreId: storeId,
                        IssueDate: issueDate,
                        TotalAmount: amt,
                        SourceType: "sales_order",
                        SourceId: id,
                        DocumentNumber: code,
                        Installments: installments), ct);
                }
            }
            else
            {
                var useSession = meta.Kind == "cash" && sessionId.HasValue && sessionAccountId.HasValue;
                var accountId = useSession
                    ? sessionAccountId!.Value
                    : meta.FinancialAccountId ?? throw ProblemException.Invalid($"payments[{i}].paymentMethodId", $"{meta.Name} não tem conta financeira: informe-a na forma de pagamento.");

                Guid? installmentId = null;
                if (revenueCategory.HasValue)
                {
                    var due = today.AddDays(Math.Max(meta.DaysToSettle, 0));
                    var insts = new (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] { (due, amt, meta.Id) };
                    var titleId = await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                        Kind: "receivable",
                        PartnerId: order.GetGuid("customerId"),
                        Description: desc,
                        CategoryId: revenueCategory.Value,
                        StoreId: storeId,
                        IssueDate: issueDate,
                        TotalAmount: amt,
                        SourceType: "sales_order",
                        SourceId: id,
                        DocumentNumber: code,
                        Installments: insts), ct);

                    await using (var iCmd = tx.CreateCommand("select id from active_financial_installment where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and title_id = $2 limit 1"))
                    {
                        iCmd.Parameters.AddWithValue(caller.CompanyId);
                        iCmd.Parameters.AddWithValue(titleId);
                        installmentId = await iCmd.ExecuteScalarAsync(ct) as Guid?;
                    }

                    var feeAmount = meta.FeePercent > 0m ? FinanceLedgerService.Scale2(amt * (meta.FeePercent / 100m)) : 0m;
                    if (installmentId.HasValue)
                    {
                        await using var updInst = tx.CreateCommand("""
                            update active_financial_installment
                            set status = 'paid', paid_amount = amount, paid_at = $1, fee_amount = $2, updated_at = $3, updated_by = $4
                            where tenant_id = public.core_tenant($5) and company_uuid = public.core_company($5) and id = $6
                            """);
                        updInst.Parameters.AddWithValue(today);
                        updInst.Parameters.AddWithValue(feeAmount);
                        updInst.Parameters.AddWithValue(tx.Now);
                        updInst.Parameters.AddWithValue(caller.UserId);
                        updInst.Parameters.AddWithValue(caller.CompanyId);
                        updInst.Parameters.AddWithValue(installmentId.Value);
                        await updInst.ExecuteNonQueryAsync(ct);

                        await using var updTitle = tx.CreateCommand("""
                            update active_financial_title
                            set status = 'paid', paid_amount = total_amount, updated_at = $1, updated_by = $2
                            where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and id = $4
                            """);
                        updTitle.Parameters.AddWithValue(tx.Now);
                        updTitle.Parameters.AddWithValue(caller.UserId);
                        updTitle.Parameters.AddWithValue(caller.CompanyId);
                        updTitle.Parameters.AddWithValue(titleId);
                        await updTitle.ExecuteNonQueryAsync(ct);
                    }
                }

                if (useSession && sessionClosed)
                {
                    lateCashAdded += amt;
                }
                else
                {
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: accountId,
                        Direction: FinanceLedgerService.Credit,
                        Amount: amt,
                        Kind: "settlement",
                        Description: desc,
                        TransactionDate: today,
                        CategoryId: revenueCategory,
                        PartnerId: order.GetGuid("customerId"),
                        InstallmentId: installmentId,
                        CashSessionId: useSession ? sessionId : null,
                        PrincipalAmount: amt), ct);
                }

                if (meta.FeePercent > 0m)
                {
                    var feeAmount = FinanceLedgerService.Scale2(amt * (meta.FeePercent / 100m));
                    if (feeAmount > 0m)
                    {
                        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                            AccountId: accountId,
                            Direction: FinanceLedgerService.Debit,
                            Amount: feeAmount,
                            Kind: "fee",
                            Description: $"Taxa {meta.Name} — Venda {code}",
                            TransactionDate: today,
                            CategoryId: feeCategory,
                            PartnerId: order.GetGuid("customerId"),
                            InstallmentId: installmentId), ct);
                    }
                }
            }
        }

        if (lateCashAdded > 0m && sessionId.HasValue)
        {
            await using var lateCmd = tx.CreateCommand("""
                update cash_session
                set late_cash = late_cash + $1,
                    closing_amount_expected = closing_amount_expected + $1,
                    difference = closing_amount_declared - (closing_amount_expected + $1),
                    updated_at = $2, updated_by = $3
                where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
                """);
            lateCmd.Parameters.AddWithValue(FinanceLedgerService.Scale2(lateCashAdded));
            lateCmd.Parameters.AddWithValue(tx.Now);
            lateCmd.Parameters.AddWithValue(caller.UserId);
            lateCmd.Parameters.AddWithValue(caller.CompanyId);
            lateCmd.Parameters.AddWithValue(sessionId.Value);
            await lateCmd.ExecuteNonQueryAsync(ct);
        }

        order.Set("paidAmount", FinanceLedgerService.Scale2(orderTotal));
        order.Set("changeAmount", FinanceLedgerService.Scale2(changeTotal));
        order.Set("status", "completed");
        order.Set("completedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
    }

    private static async Task<IResult> CancelOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.cancel", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        if (existing.GetDecimal("returnedAmount") > 0)
            throw ProblemException.Conflict("sale_returned", "Venda com devoluções não pode ser cancelada.");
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
                notes,
                StockService.ItemLots(itemSpec, r))).ToArray();

            await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionIn,
                new StockMoveSource("sale_return", "sales_order", id, LotsOptional: true), returnLines, allowNegative: true, ct);

            await UndoSalesChargesAsync(tx, "sales_order", id, reason, ct);
        }
        else if (status is not ("draft" or "quote" or "expired"))
        {
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");
        }

        order.Set("status", "cancelled");
        order.Set("cancelledAt", tx.Now);
        order.Set("cancelReason", reason);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, order, ctx.RequestServices);
    }

    /// <summary>
    /// Exact port of api/internal/sales/charges.go Undo: reverses immediate settlement & fee transactions,
    /// blocks with 409 title_has_settlements if a generates_receivable title already has settlements,
    /// and cancels all titles & installments of the source document.
    /// </summary>
    private static async Task UndoSalesChargesAsync(DbWriteTx tx, string sourceType, Guid sourceId, string reason, CancellationToken ct)
    {
        var titles = new List<(Guid Id, string Code)>();
        await using (var cmd = tx.CreateCommand("""
            select id, code from active_financial_title
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and source_type = $2 and source_id = $3 and status <> 'cancelled'
            order by number for update
            """))
        {
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(sourceType);
            cmd.Parameters.AddWithValue(sourceId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                titles.Add((r.GetGuid(0), r.GetString(1)));
        }

        foreach (var (titleId, titleCode) in titles)
        {
            var instRows = new List<(Guid InstId, bool GeneratesReceivable)>();
            await using (var icmd = tx.CreateCommand("""
                select i.id, coalesce(pm.generates_receivable, true)
                from active_financial_installment i
                left join active_payment_method pm on pm.company_uuid = i.company_uuid and pm.id = i.payment_method_id
                where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.title_id = $2
                order by i.installment_number
                """))
            {
                icmd.Parameters.AddWithValue(tx.TenantId);
                icmd.Parameters.AddWithValue(titleId);
                await using var r = await icmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    instRows.Add((r.GetGuid(0), r.GetBoolean(1)));
            }

            foreach (var (instId, genRec) in instRows)
            {
                var txs = new List<(Guid Id, Guid AccountId, string Direction, decimal Amount, string Description, Guid? CategoryId, Guid? CostCenterId, Guid? PartnerId, Guid? CashSessionId)>();
                await using (var tcmd = tx.CreateCommand("""
                    select id, account_id, direction, amount, description, category_id, cost_center_id, partner_id, cash_session_id
                    from financial_transaction
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and installment_id = $2 and reversed_at is null and kind in ('settlement', 'fee')
                    order by id for update
                    """))
                {
                    tcmd.Parameters.AddWithValue(tx.TenantId);
                    tcmd.Parameters.AddWithValue(instId);
                    await using var r = await tcmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        txs.Add((
                            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.GetString(4),
                            r.IsDBNull(5) ? null : r.GetGuid(5),
                            r.IsDBNull(6) ? null : r.GetGuid(6),
                            r.IsDBNull(7) ? null : r.GetGuid(7),
                            r.IsDBNull(8) ? null : r.GetGuid(8)));
                    }
                }

                if (genRec && txs.Count > 0)
                    throw ProblemException.Conflict("title_has_settlements", $"O título {titleCode} já tem baixas: estorne-as antes de cancelar.");

                foreach (var t in txs)
                {
                    var opposite = t.Direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: t.AccountId,
                        Direction: opposite,
                        Amount: t.Amount,
                        Kind: "reversal",
                        Description: $"Estorno: {t.Description}",
                        TransactionDate: TodayLocal(),
                        CategoryId: t.CategoryId,
                        CostCenterId: t.CostCenterId,
                        PartnerId: t.PartnerId,
                        InstallmentId: instId,
                        CashSessionId: t.CashSessionId,
                        ReversalOf: t.Id), ct);

                    await using var mark = tx.CreateCommand("update financial_transaction set reversed_at = $1 where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and id = $3");
                    mark.Parameters.AddWithValue(tx.Now);
                    mark.Parameters.AddWithValue(tx.TenantId);
                    mark.Parameters.AddWithValue(t.Id);
                    await mark.ExecuteNonQueryAsync(ct);
                }
            }

            await using (var updI = tx.CreateCommand("""
                update active_financial_installment
                set status = 'cancelled', updated_at = $1, updated_by = $2
                where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and title_id = $4
                """))
            {
                updI.Parameters.AddWithValue(tx.Now);
                updI.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                updI.Parameters.AddWithValue(tx.TenantId);
                updI.Parameters.AddWithValue(titleId);
                await updI.ExecuteNonQueryAsync(ct);
            }

            await using (var updT = tx.CreateCommand("""
                update active_financial_title
                set status = 'cancelled', cancelled_at = $1, cancel_reason = $2, updated_at = $1, updated_by = $3
                where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
                """))
            {
                updT.Parameters.AddWithValue(tx.Now);
                updT.Parameters.AddWithValue(reason);
                updT.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                updT.Parameters.AddWithValue(tx.TenantId);
                updT.Parameters.AddWithValue(titleId);
                await updT.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static async Task<IResult> DuplicateOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.create", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var source = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, false, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(source.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, source))
            throw ProblemException.NotFound();

        var clone = source.Clone();
        clone.Id = Guid.CreateVersion7();
        clone.Services = ctx.RequestServices;
        clone.Set("number", null);
        clone.Set("code", null);
        clone.Set("status", "draft");
        clone.Set("issueDate", TodayLocal());
        clone.Set("validUntil", null);
        clone.Set("cashSessionId", null);
        clone.Set("serviceOrderId", null);
        clone.Set("approvedDiscountBy", null);
        clone.Set("confirmedAt", null);
        clone.Set("completedAt", null);
        clone.Set("cancelledAt", null);
        clone.Set("cancelReason", null);
        clone.Set("returnedAmount", 0m);
        clone.Set("paidAmount", 0m);
        clone.Set("changeAmount", 0m);
        clone.Set("offlineAt", null);
        clone.Set("stockReview", false);
        clone.Set("lateEntry", false);
        clone.Children[1].Clear();
        var itemSpec = OrderSpec.Children[0];
        foreach (var item in clone.Children[0])
        {
            item.Id = null;
            item.Set(itemSpec, "unitPrice", null);
            item.Set(itemSpec, "unitCost", 0m);
            item.Set(itemSpec, "returnedQuantity", 0m);
            item.Set(itemSpec, "description", null);
            if (item.Get(itemSpec, "discountPercent") is decimal dp && dp > 0m)
                item.Set(itemSpec, "discountAmount", 0m);
        }

        await OrderSpec.Hooks.ValidateAsync(tx, caller, clone, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, clone, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/sales-orders/{clone.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, clone, ctx.RequestServices, StatusCodes.Status201Created);
    }

    private static StockLine[] ExtractStockLines(CrudRecord order)
    {
        var itemSpec = OrderSpec.Children[0];
        return order.Children[0]
            .Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                Lots: StockService.ItemLots(itemSpec, r)))
            .ToArray();
    }

    private static bool TryReadDecimal(JsonObject obj, string prop, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetPropertyValue(prop, out var node) || node is not JsonValue jv) return false;
        if (jv.TryGetValue<decimal>(out value)) return true;
        if (jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    private sealed class SalesOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var companySettings = await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);

            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft", "quote", "confirmed");
                record.Set("status", existing.GetString("status"));
                record.Set("offlineAt", existing.GetInstant("offlineAt"));
                record.Set("approvedDiscountBy", existing.GetGuid("approvedDiscountBy"));
            }
            else if (record.Get("number") is null)
            {
                var status = record.GetString("status") ?? "draft";
                if (status is not ("draft" or "quote")) status = "draft";
                var (num, code) = await tx.NextDocumentNumberAsync("sales_order", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", status);

                if (record.GetInstant("offlineAt") is { } offAt)
                {
                    caller.Require("sales.offline");
                    if (offAt > tx.Now)
                    {
                        offAt = tx.Now;
                        record.Set("offlineAt", offAt);
                    }
                    if (!record.ProvidedFields.Contains("issueDate"))
                        record.Set("issueDate", DateOnly.FromDateTime(offAt.AddHours(-3).DateTime));
                }

                if (status == "quote" && record.Get("validUntil") is null)
                {
                    var issue = record.Get("issueDate") as DateOnly? ?? TodayLocal();
                    record.Set("validUntil", issue.AddDays(companySettings.QuoteValidityDays));
                }
            }

            if (record.GetGuid("sellerId") is null)
                record.Set("sellerId", caller.UserId);

            if (record.GetGuid("customerId") is { } custId)
            {
                await using var pCmd = tx.CreateCommand("select name, document, active from active_partner where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
                pCmd.Parameters.AddWithValue(tx.TenantId);
                pCmd.Parameters.AddWithValue(custId);
                await using var r = await pCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct) || !r.GetBoolean(2))
                    throw ProblemException.Invalid("customerId", "Cliente não encontrado.");
                if (string.IsNullOrWhiteSpace(record.GetString("customerName")))
                    record.Set("customerName", r.GetString(0));
                if (string.IsNullOrWhiteSpace(record.GetString("customerDocument")) && !r.IsDBNull(1))
                    record.Set("customerDocument", r.GetString(1));
            }

            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                await using var defCmd = tx.CreateCommand("select id from active_warehouse where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and store_id = $2 and is_default order by id limit 1");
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

            // Remember existing prices on PUT so a later catalog price increase doesn't block editing
            var existingPriceByProduct = new Dictionary<Guid, decimal>();
            if (existing is not null)
            {
                foreach (var oldRow in existing.Children[0])
                {
                    if (oldRow.Get(itemSpec, "productId") is Guid opid && oldRow.Get(itemSpec, "unitPrice") is decimal oprice)
                    {
                        if (!existingPriceByProduct.TryGetValue(opid, out var prev) || oprice < prev)
                            existingPriceByProduct[opid] = oprice;
                    }
                }
            }

            var subtotal = 0m;
            var referenceSubtotal = 0m;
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
                decimal? promoPrice;
                DateTimeOffset? promoStart, promoEnd;

                await using (var pCmd = tx.CreateCommand("""
                    select p.name, p.sale_price, p.promo_price, p.promo_starts_at, p.promo_ends_at, u.code
                    from active_product p
                    join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                    where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and p.id = $2
                    """))
                {
                    pCmd.Parameters.AddWithValue(tx.TenantId);
                    pCmd.Parameters.AddWithValue(pid);
                    await using var r = await pCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
                    pName = r.GetString(0);
                    salePrice = r.GetDecimal(1);
                    promoPrice = r.IsDBNull(2) ? null : r.GetDecimal(2);
                    promoStart = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
                    promoEnd = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
                    uCode = r.GetString(5);
                }

                var promoActive = promoPrice.HasValue
                    && (promoStart is null || promoStart <= tx.Now)
                    && (promoEnd is null || promoEnd > tx.Now);
                var catalogPrice = promoActive ? promoPrice!.Value : salePrice;

                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", pName);
                row.Set(itemSpec, "unitCode", uCode);

                var qty = (decimal)row.Get(itemSpec, "quantity")!;
                var unitPrice = row.Get(itemSpec, "unitPrice") as decimal? ?? catalogPrice;
                unitPrice = FinanceLedgerService.Scale2(unitPrice);
                row.Set(itemSpec, "unitPrice", unitPrice);

                var refUnit = existingPriceByProduct.TryGetValue(pid, out var prevPrice)
                    ? Math.Min(catalogPrice, prevPrice)
                    : catalogPrice;
                if (unitPrice > refUnit) refUnit = unitPrice;
                referenceSubtotal += FinanceLedgerService.Scale2(qty * refUnit);

                var gross = FinanceLedgerService.Scale2(qty * unitPrice);
                var discPct = (decimal)(row.Get(itemSpec, "discountPercent") ?? 0m);
                var discAmt = discPct > 0m
                    ? FinanceLedgerService.Scale2(gross * (discPct / 100m))
                    : FinanceLedgerService.Scale2((decimal)(row.Get(itemSpec, "discountAmount") ?? 0m));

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

            // Check discount approval limit
            var netAfterAllDiscounts = FinanceLedgerService.Scale2(subtotal - totalDisc);
            var effectiveDiscountPct = referenceSubtotal > 0m
                ? ((referenceSubtotal - netAfterAllDiscounts) / referenceSubtotal) * 100m
                : 0m;

            var approvalToken = record.RawBody is not null ? AuthParitySupport.OptionalString(record.RawBody, "approvalToken") : null;
            if (!string.IsNullOrWhiteSpace(approvalToken))
            {
                var appSettings = record.Services?.GetService<AppSettings>()
                    ?? throw ProblemException.Internal();
                var approverId = AuthParityEndpoints.VerifyApprovalToken(appSettings, approvalToken.Trim(), caller.UserId, caller.CompanyId);
                record.Set("approvedDiscountBy", approverId);
            }
            else if (effectiveDiscountPct > companySettings.MaxDiscountPercentWithoutApproval)
            {
                if (caller.Can("sales.discount_override"))
                    record.Set("approvedDiscountBy", caller.UserId);
                else
                    throw ProblemException.Forbidden("discount_requires_approval",
                        $"Desconto acima de {companySettings.MaxDiscountPercentWithoutApproval:F2}% exige aprovação de um gerente.");
            }

            var completeNow = record.RawBody?["complete"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb;
            await StockService.CheckItemLotsAsync(tx, record, 0, required: completeNow, ct);

            // Rebalance stock reservations on PUT of a confirmed order
            if (existing is not null && existing.GetString("status") == "confirmed")
            {
                var oldWh = existing.GetGuid("warehouseId")!.Value;
                var newWh = record.GetGuid("warehouseId")!.Value;
                await StockService.ReleaseAsync(tx, oldWh, ExtractStockLines(existing), ct);
                await StockService.ReserveAsync(tx, newWh, ExtractStockLines(record), ct);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.RawBody?["complete"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb)
            {
                caller.Require("sales.complete");
                var existing = record.Clone();
                await CompleteOrderInTxAsync(tx, caller, existing, record, existing.GetString("status") ?? "draft", ct);
            }
        }

        public void Scope(CallerContext caller, SqlQueryBuilder where)
        {
            if (!caller.Can("sales.view_all"))
                where.Push(" and seller_id = ").Bind(caller.UserId);
        }

        public bool CanSee(CallerContext caller, CrudRecord record) =>
            caller.Can("sales.view_all") || record.GetGuid("sellerId") == caller.UserId;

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
