using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Sales;

public sealed record CalculateSalesOrderItemRequest(
    [property: Required] Guid? ProductId,
    [property: StringLength(255)] string? Description = null,
    [property: Required, JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? UnitPrice = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountPercent = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? CommissionPercent = null,
    [property: StringLength(5000)] string? Notes = null);

public sealed record CalculateSalesOrderRequest(
    Guid? Id = null,
    Guid? StoreId = null,
    Guid? CustomerId = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountPercent = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? GeneralDiscountAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? FreightAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? OtherAmount = null,
    CalculateSalesOrderItemRequest[]? Items = null);

public sealed record CalculateSalesOrderItemResponse(
    [property: JsonPropertyName("line")] short Line,
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("unitCode")] string UnitCode,
    [property: JsonPropertyName("quantity")] decimal Quantity,
    [property: JsonPropertyName("unitPrice")] decimal UnitPrice,
    [property: JsonPropertyName("discountPercent")] decimal DiscountPercent,
    [property: JsonPropertyName("discountAmount")] decimal DiscountAmount,
    [property: JsonPropertyName("apportionedDiscount")] decimal ApportionedDiscount,
    [property: JsonPropertyName("total")] decimal Total,
    [property: JsonPropertyName("commissionPercent")] decimal CommissionPercent,
    [property: JsonPropertyName("notes")] string? Notes);

public sealed record CalculateSalesOrderResponse(
    [property: JsonPropertyName("id")] Guid? Id,
    [property: JsonPropertyName("subtotal")] decimal Subtotal,
    [property: JsonPropertyName("discountPercent")] decimal DiscountPercent,
    [property: JsonPropertyName("generalDiscountAmount")] decimal GeneralDiscountAmount,
    [property: JsonPropertyName("discountAmount")] decimal DiscountAmount,
    [property: JsonPropertyName("freightAmount")] decimal FreightAmount,
    [property: JsonPropertyName("otherAmount")] decimal OtherAmount,
    [property: JsonPropertyName("total")] decimal Total,
    [property: JsonPropertyName("items")] CalculateSalesOrderItemResponse[] Items);

/// <summary>
/// Parity endpoints for SalesOrders: stateless cart calculation, PDF receipt rendering,
/// and offline negative-stock review resolution.
/// </summary>
public static class SalesParityEndpoints
{

    public static void MapSalesParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/calculate", CalculateOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Preview sales order totals, item/general discounts, freight, and apportioned discounts without persisting");

        routes.MapGet("/v1/sales-orders/{id:guid}/print", PrintOrderPdfAsync)
            .WithTags("SalesOrders")
            .WithSummary("Get data for printing the sales order / quote receipt");

        routes.MapPost("/v1/sales-orders/{id:guid}/review", ReviewOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Mark an offline sales order stock_review flag as resolved");
    }

    private static async Task<IResult> CalculateOrderAsync(
        HttpContext ctx,
        CalculateSalesOrderRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.create", ct);
        if (req.StoreId.HasValue)
            caller.RequireStoreAccess(req.StoreId.Value);

        var items = req.Items ?? [];
        if (items.Length == 0)
            throw ProblemException.Invalid("items", "não deve estar vazio");
        if (items.Length > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var errors = new ValidationErrors();
        var genPct = req.DiscountPercent ?? 0m;
        var genAmtInput = req.GeneralDiscountAmount ?? 0m;
        var freight = FinanceLedgerService.Scale2(req.FreightAmount ?? 0m);
        var other = FinanceLedgerService.Scale2(req.OtherAmount ?? 0m);

        if (genPct < 0m || genPct > 100m)
            errors.Add("discountPercent", "deve estar entre 0 e 100");
        if (genAmtInput < 0m)
            errors.Add("generalDiscountAmount", "deve ser maior ou igual a 0");
        if (freight < 0m)
            errors.Add("freightAmount", "deve ser maior ou igual a 0");
        if (other < 0m)
            errors.Add("otherAmount", "deve ser maior ou igual a 0");

        var productIds = new HashSet<Guid>();
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            if (it.ProductId is null)
                errors.Add($"items[{i}].productId", "não deve ser nulo");
            else
                productIds.Add(it.ProductId.Value);

            if (it.Quantity is null || it.Quantity.Value < 0.0001m)
                errors.Add($"items[{i}].quantity", "deve ser maior que zero");
            if (it.UnitPrice is < 0m)
                errors.Add($"items[{i}].unitPrice", "deve ser maior ou igual a 0");
            if (it.DiscountPercent is < 0m or > 100m)
                errors.Add($"items[{i}].discountPercent", "deve estar entre 0 e 100");
            if (it.DiscountAmount is < 0m)
                errors.Add($"items[{i}].discountAmount", "deve ser maior ou igual a 0");
            if (it.CommissionPercent is < 0m or > 100m)
                errors.Add($"items[{i}].commissionPercent", "deve estar entre 0 e 100");
        }
        errors.ThrowIfAny();

        var products = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var map = new Dictionary<Guid, ProductCalcInfo>(productIds.Count);
            await using var cmd = new NpgsqlCommand("""
                select p.id, p.sku, p.name, p.active, p.allow_fraction, p.sale_price,
                       p.promo_price, p.promo_starts_at, p.promo_ends_at, coalesce(u.code, 'UN')
                from active_product p
                left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and p.id = any($2)
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(productIds.ToArray());

            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                map[r.GetGuid(0)] = new ProductCalcInfo(
                    Sku: r.GetString(1),
                    Name: r.GetString(2),
                    Active: r.GetBoolean(3),
                    AllowFraction: r.GetBoolean(4),
                    SalePrice: r.GetDecimal(5),
                    PromoPrice: r.IsDBNull(6) ? null : r.GetDecimal(6),
                    PromoStartsAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                    PromoEndsAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
                    UnitCode: r.GetString(9));
            }
            return map;
        }, ct);

        var now = DateTimeOffset.UtcNow;
        var subtotal = 0m;
        var itemDiscounts = 0m;
        var lineTotals = new decimal[items.Length];
        var lineQtys = new decimal[items.Length];
        var computed = new (short Line, Guid ProductId, string Sku, string Desc, string UnitCode, decimal Qty, decimal UnitPrice, decimal DiscPct, decimal DiscAmt, decimal Total, decimal CommPct, string? Notes)[items.Length];

        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            var pid = it.ProductId!.Value;
            if (!products.TryGetValue(pid, out var p))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
            if (!p.Active)
                throw ProblemException.Invalid($"items[{i}].productId", $"{p.Sku} está inativo.");

            var qty = Math.Round(it.Quantity!.Value, 4, MidpointRounding.AwayFromZero);
            if (!p.AllowFraction && qty != decimal.Truncate(qty))
                throw ProblemException.Invalid($"items[{i}].quantity", $"{p.Sku} não é vendido fracionado.");

            var promoActive = p.PromoPrice.HasValue
                && (p.PromoStartsAt is null || p.PromoStartsAt <= now)
                && (p.PromoEndsAt is null || p.PromoEndsAt > now);
            var catalogPrice = promoActive ? p.PromoPrice!.Value : p.SalePrice;
            var unitPrice = FinanceLedgerService.Scale2(it.UnitPrice ?? catalogPrice);
            var gross = FinanceLedgerService.Scale2(qty * unitPrice);

            var discPct = Math.Round(it.DiscountPercent ?? 0m, 4, MidpointRounding.AwayFromZero);
            decimal discAmt;
            if (discPct > 0m)
            {
                discAmt = FinanceLedgerService.Scale2(gross * (discPct / 100m));
            }
            else
            {
                discPct = 0m;
                discAmt = FinanceLedgerService.Scale2(it.DiscountAmount ?? 0m);
            }

            if (discAmt > gross)
                throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

            var lineTotal = FinanceLedgerService.Scale2(gross - discAmt);
            var desc = string.IsNullOrWhiteSpace(it.Description) ? p.Name : it.Description.Trim();
            var commPct = Math.Round(it.CommissionPercent ?? 0m, 4, MidpointRounding.AwayFromZero);

            lineTotals[i] = lineTotal;
            lineQtys[i] = qty;
            subtotal += gross;
            itemDiscounts += discAmt;
            computed[i] = ((short)(i + 1), pid, p.Sku, desc, p.UnitCode, qty, unitPrice, discPct, discAmt, lineTotal, commPct, it.Notes?.Trim());
        }

        var itemsNet = FinanceLedgerService.Scale2(subtotal - itemDiscounts);
        var effectiveGenPct = Math.Round(genPct, 4, MidpointRounding.AwayFromZero);
        decimal genDisc;
        if (effectiveGenPct > 0m)
        {
            genDisc = FinanceLedgerService.Scale2(itemsNet * (effectiveGenPct / 100m));
        }
        else
        {
            effectiveGenPct = 0m;
            genDisc = FinanceLedgerService.Scale2(genAmtInput);
        }

        if (genDisc > itemsNet)
            throw ProblemException.Invalid("generalDiscountAmount", "O desconto geral não pode ser maior que o subtotal líquido.");

        var apportioned = PurchasesEndpoints.Apportion(genDisc, lineTotals, lineQtys);
        var responseItems = new CalculateSalesOrderItemResponse[items.Length];
        for (var i = 0; i < computed.Length; i++)
        {
            var c = computed[i];
            responseItems[i] = new CalculateSalesOrderItemResponse(
                Line: c.Line,
                ProductId: c.ProductId,
                Sku: c.Sku,
                Description: c.Desc,
                UnitCode: c.UnitCode,
                Quantity: c.Qty,
                UnitPrice: c.UnitPrice,
                DiscountPercent: c.DiscPct,
                DiscountAmount: c.DiscAmt,
                ApportionedDiscount: apportioned[i],
                Total: c.Total,
                CommissionPercent: c.CommPct,
                Notes: c.Notes);
        }

        var totalDisc = FinanceLedgerService.Scale2(itemDiscounts + genDisc);
        var total = FinanceLedgerService.Scale2(subtotal - totalDisc + freight + other);

        var itemsArr = new JsonArray();
        for (var i = 0; i < computed.Length; i++)
        {
            var c = computed[i];
            itemsArr.Add((JsonNode)new JsonObject
            {
                ["id"] = null,
                ["line"] = c.Line,
                ["productId"] = c.ProductId.ToString(),
                ["description"] = c.Desc,
                ["unitCode"] = c.UnitCode,
                ["quantity"] = c.Qty.ToString("F4", CultureInfo.InvariantCulture),
                ["unitPrice"] = c.UnitPrice.ToString("F2", CultureInfo.InvariantCulture),
                ["discountPercent"] = c.DiscPct.ToString("F4", CultureInfo.InvariantCulture),
                ["discountAmount"] = c.DiscAmt.ToString("F2", CultureInfo.InvariantCulture),
                ["apportionedDiscount"] = apportioned[i].ToString("F2", CultureInfo.InvariantCulture),
                ["total"] = c.Total.ToString("F2", CultureInfo.InvariantCulture),
                ["unitCost"] = caller.Can(ProductsEndpoints.ViewCostPermission) ? "0.0000" : null,
                ["commissionPercent"] = c.CommPct.ToString("F4", CultureInfo.InvariantCulture),
                ["notes"] = c.Notes,
                ["lots"] = new JsonArray()
            });
        }

        var draft = new JsonObject
        {
            ["id"] = null,
            ["number"] = null,
            ["code"] = null,
            ["channel"] = "counter",
            ["status"] = "draft",
            ["customerId"] = req.CustomerId?.ToString(),
            ["customerName"] = null,
            ["customerDocument"] = null,
            ["storeId"] = req.StoreId?.ToString(),
            ["warehouseId"] = null,
            ["sellerId"] = caller.UserId.ToString(),
            ["cashSessionId"] = null,
            ["serviceOrderId"] = null,
            ["issueDate"] = DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddHours(-3).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["validUntil"] = null,
            ["deliveryDate"] = null,
            ["paymentTermId"] = null,
            ["subtotal"] = FinanceLedgerService.Scale2(subtotal).ToString("F2", CultureInfo.InvariantCulture),
            ["discountPercent"] = effectiveGenPct.ToString("F4", CultureInfo.InvariantCulture),
            ["generalDiscountAmount"] = genDisc.ToString("F2", CultureInfo.InvariantCulture),
            ["discountAmount"] = totalDisc.ToString("F2", CultureInfo.InvariantCulture),
            ["freightAmount"] = freight.ToString("F2", CultureInfo.InvariantCulture),
            ["otherAmount"] = other.ToString("F2", CultureInfo.InvariantCulture),
            ["total"] = total.ToString("F2", CultureInfo.InvariantCulture),
            ["totalCost"] = caller.Can(ProductsEndpoints.ViewCostPermission) ? "0.00" : null,
            ["paidAmount"] = "0.00",
            ["changeAmount"] = "0.00",
            ["shippingAddress"] = null,
            ["notes"] = null,
            ["internalNotes"] = null,
            ["approvedDiscountBy"] = null,
            ["confirmedAt"] = null,
            ["completedAt"] = null,
            ["cancelledAt"] = null,
            ["cancelReason"] = null,
            ["offlineAt"] = null,
            ["stockReview"] = false,
            ["lateEntry"] = false,
            ["items"] = itemsArr,
            ["payments"] = new JsonArray()
        };

        return Results.Text(draft.ToJsonString(), "application/json");
    }

    private static async Task<IResult> ReviewOrderAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(
            tx.Connection, tx.Transaction, caller.CompanyId, SalesEndpoints.OrderSpec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));

        var updated = existing.Clone();
        if (existing.GetBool("stockReview"))
        {
            updated.Set("stockReview", false);
            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
        }
        else
        {
            await tx.CommitAsync(ct);
        }

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> PrintOrderPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.read", ct);

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, SalesEndpoints.OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            caller.RequireStoreAccess(order.GetGuid("storeId"));
            if (!SalesEndpoints.OrderSpec.Hooks.CanSee(caller, order))
                throw ProblemException.NotFound();

            var company = await ContractsEndpoints.LoadCompanyPartyAsync(conn, caller.CompanyId, token);
            var store = await ContractsEndpoints.LoadStorePartyAsync(conn, caller.CompanyId, order.GetGuid("storeId"), token);

            string? customerEmail = null, customerPhone = null;
            var customerId = order.GetGuid("customerId");
            if (customerId.HasValue)
            {
                await using var cmd = new NpgsqlCommand("select email, phone from active_partner where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(customerId.Value);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    customerEmail = r.IsDBNull(0) ? null : r.GetString(0);
                    customerPhone = r.IsDBNull(1) ? null : r.GetString(1);
                }
            }

            var cName = order.GetString("customerName");
            var cDoc = order.GetString("customerDocument");
            var customer = new JsonObject
            {
                ["name"] = string.IsNullOrWhiteSpace(cName) ? "Consumidor final" : cName,
                ["document"] = string.IsNullOrWhiteSpace(cDoc) ? null : cDoc,
                ["email"] = customerEmail,
                ["phone"] = customerPhone,
                ["address"] = null
            };

            var paySpec = SalesEndpoints.OrderSpec.Children[1];
            var pmIds = order.Children[1].Select(p => (Guid)p.Get(paySpec, "paymentMethodId")!).Distinct().ToArray();
            var pmNames = new Dictionary<Guid, string>(pmIds.Length);
            if (pmIds.Length > 0)
            {
                await using var cmd = new NpgsqlCommand("select id, name from active_payment_method where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)", conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(pmIds);
                await using var r = await cmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                    pmNames[r.GetGuid(0)] = r.GetString(1);
            }

            var paymentsArr = new JsonArray();
            var methodSummaries = new List<string>();
            foreach (var p in order.Children[1])
            {
                var pmId = (Guid)p.Get(paySpec, "paymentMethodId")!;
                var pmName = pmNames.GetValueOrDefault(pmId, string.Empty);
                var amt = (decimal)(p.Get(paySpec, "amount") ?? 0m);
                var inst = (short)(p.Get(paySpec, "installments") ?? (short)1);
                var rec = p.Get(paySpec, "receivedAmount") as decimal?;
                paymentsArr.Add((JsonNode)new JsonObject
                {
                    ["method"] = pmName,
                    ["amount"] = FinanceLedgerService.Scale2(amt).ToString("F2", CultureInfo.InvariantCulture),
                    ["installments"] = inst,
                    ["receivedAmount"] = FinanceLedgerService.Scale2(rec ?? amt).ToString("F2", CultureInfo.InvariantCulture)
                });
                var mLabel = inst > 1 ? $"{pmName} em {inst}x" : pmName;
                methodSummaries.Add($"{mLabel.Trim()}: {ContractsEndpoints.FormatMoneyPtBr(amt)}");
            }

            JsonObject? nfceObj = null;
            await using (var cmd = new NpgsqlCommand("""
                select series, number, access_key, qr_code, consult_url, environment, authorized_at, contingency is not null
                from fiscal_document
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and source_type = 'sales_order' and source_id = $2
                  and kind = 'nfce' and status = 'authorized'
                order by created_at desc limit 1
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(id);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    nfceObj = new JsonObject
                    {
                        ["series"] = r.IsDBNull(0) ? null : r.GetString(0),
                        ["number"] = r.IsDBNull(1) ? null : r.GetString(1),
                        ["accessKey"] = r.IsDBNull(2) ? null : r.GetString(2),
                        ["qrCode"] = r.IsDBNull(3) ? null : r.GetString(3),
                        ["consultUrl"] = r.IsDBNull(4) ? null : r.GetString(4),
                        ["environment"] = r.GetString(5),
                        ["authorizedAt"] = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["contingency"] = r.GetBoolean(7)
                    };
                }
            }

            var itemSpec = SalesEndpoints.OrderSpec.Children[0];
            var itemDescList = new List<string>(order.Children[0].Count);
            foreach (var row in order.Children[0])
            {
                var qty = (decimal)(row.Get(itemSpec, "quantity") ?? 0m);
                var qtyStr = qty.ToString("0.####", CultureInfo.InvariantCulture).Replace(".", ",", StringComparison.Ordinal);
                var unit = row.Get(itemSpec, "unitCode") as string ?? string.Empty;
                var desc = row.Get(itemSpec, "description") as string ?? string.Empty;
                itemDescList.Add(string.Join(" ", new[] { qtyStr, unit, desc }.Where(s => !string.IsNullOrWhiteSpace(s))));
            }

            var total = order.GetDecimal("total");
            var totalInWords = InWords.Of(total);
            var extraValues = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["venda.numero"] = order.GetString("code") ?? string.Empty,
                ["venda.data"] = order.Get("issueDate") is DateOnly idate ? idate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["venda.entrega"] = order.Get("deliveryDate") is DateOnly ddate ? ddate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["venda.itens"] = string.Join("; ", itemDescList),
                ["venda.pagamento"] = string.Join("; ", methodSummaries),
                ["venda.total"] = ContractsEndpoints.FormatMoneyPtBr(total),
                ["venda.total_extenso"] = totalInWords
            };
            if (!string.IsNullOrWhiteSpace(cName))
                extraValues["cliente.nome"] = cName;
            else if (customerId is null)
                extraValues["cliente.nome"] = "Consumidor final";
            if (!string.IsNullOrWhiteSpace(cDoc))
                extraValues["cliente.documento"] = ContractsEndpoints.FormatDocument(cDoc);

            var contract = await ContractsEndpoints.BuildPrintContractAsync(
                conn, caller.CompanyId, ContractsEndpoints.KindSale, order.GetGuid("storeId"), customerId, extraValues, token);

            return new JsonObject
            {
                ["company"] = company,
                ["store"] = store,
                ["customer"] = customer,
                ["order"] = GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices),
                ["payments"] = paymentsArr,
                ["totalInWords"] = totalInWords,
                ["contract"] = contract,
                ["nfce"] = nfceObj
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }


    private sealed record ProductCalcInfo(
        string Sku,
        string Name,
        bool Active,
        bool AllowFraction,
        decimal SalePrice,
        decimal? PromoPrice,
        DateTimeOffset? PromoStartsAt,
        DateTimeOffset? PromoEndsAt,
        string UnitCode);
}
