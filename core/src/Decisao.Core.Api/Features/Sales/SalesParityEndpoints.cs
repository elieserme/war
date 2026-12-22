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
using PdfSharp.Drawing;
using PdfSharp.Pdf;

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
/// Parity endpoints for SalesOrders: stateless cart calculation, PDF receipt rendering (PDFsharp 6.x),
/// and offline negative-stock review resolution.
/// </summary>
public static class SalesParityEndpoints
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static void MapSalesParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/calculate", CalculateOrderAsync)
            .WithTags("SalesOrders")
            .WithSummary("Preview sales order totals, item/general discounts, freight, and apportioned discounts without persisting");

        routes.MapGet("/v1/sales-orders/{id:guid}/print", PrintOrderPdfAsync)
            .WithTags("SalesOrders")
            .WithSummary("Render sales order / quote receipt as PDF via PDFsharp 6.x");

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
                from product p
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                where p.tenant_id = public.core_tenant($1) and p.id = any($2)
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
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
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
                await using var cmd = new NpgsqlCommand("select email, phone from partner where tenant_id = public.core_tenant($1) and id = $2", conn);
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
                await using var cmd = new NpgsqlCommand("select id, name from payment_method where tenant_id = public.core_tenant($1) and id = any($2)", conn);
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
                where tenant_id = public.core_tenant($1) and source_type = 'sales_order' and source_id = $2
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

    private static byte[] RenderSaleOrderPdf(SalePdfContext ctx)
    {
        PdfDocumentRenderer.EnsureFontResolver();

        using var document = new PdfDocument();
        var order = ctx.Order;
        var code = order.GetString("code") ?? "-";
        var status = order.GetString("status") ?? "draft";
        var isQuote = status == "quote";
        var docTitle = isQuote ? $"ORÇAMENTO {code}" : $"PEDIDO DE VENDA {code}";

        document.Info.Title = docTitle;
        document.Info.Creator = "decisao.net Core AOT";

        var titleFont = new XFont("Sans", 14, XFontStyleEx.Bold);
        var sectionFont = new XFont("Sans", 10, XFontStyleEx.Bold);
        var boldFont = new XFont("Sans", 8.5, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 8.5, XFontStyleEx.Regular);
        var smallFont = new XFont("Sans", 7.5, XFontStyleEx.Regular);

        const double margin = 36;
        const double lineH = 14;

        PdfPage page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        var gfx = XGraphics.FromPdfPage(page);
        double pageWidth = page.Width.Point;
        double usableW = pageWidth - (margin * 2);
        double y = margin;

        void EnsureSpace(double needed)
        {
            if (y + needed <= page.Height.Point - margin) return;
            gfx.Dispose();
            page = document.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            gfx = XGraphics.FromPdfPage(page);
            y = margin;
        }

        // Header
        gfx.DrawString(ctx.CompanyName, titleFont, XBrushes.Black, new XPoint(margin, y + 12));
        gfx.DrawString(docTitle, titleFont, XBrushes.Black, new XRect(margin, y, usableW, 16), XStringFormats.TopRight);
        y += 18;

        var metaLeft = $"CNPJ: {FormatDoc(ctx.CompanyDoc)}" + (ctx.StoreName is not null ? $"  |  Loja: {ctx.StoreName}" : "");
        gfx.DrawString(metaLeft, smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
        gfx.DrawString($"Situação: {TranslateSaleStatus(status)}", boldFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 12;

        if (!string.IsNullOrWhiteSpace(ctx.CompanyAddress))
        {
            gfx.DrawString(Truncate(ctx.CompanyAddress, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }
        if (!string.IsNullOrWhiteSpace(ctx.CompanyPhone))
        {
            gfx.DrawString($"Telefone: {ctx.CompanyPhone}", smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }

        y += 4;
        gfx.DrawLine(XPens.Black, margin, y, pageWidth - margin, y);
        y += 10;

        // Order dates & customer
        var issueDate = order.Get("issueDate") is DateOnly d ? d.ToString("dd/MM/yyyy", PtBr) : "-";
        var validUntil = order.Get("validUntil") is DateOnly vu ? vu.ToString("dd/MM/yyyy", PtBr) : null;
        var deliveryDate = order.Get("deliveryDate") is DateOnly dd ? dd.ToString("dd/MM/yyyy", PtBr) : null;

        gfx.DrawString($"Emissão: {issueDate}", bodyFont, XBrushes.Black, new XPoint(margin, y + 10));
        if (validUntil is not null)
            gfx.DrawString($"Validade: {validUntil}", bodyFont, XBrushes.Black, new XPoint(margin + 130, y + 10));
        if (deliveryDate is not null)
            gfx.DrawString($"Entrega: {deliveryDate}", bodyFont, XBrushes.Black, new XPoint(margin + 260, y + 10));
        if (!string.IsNullOrWhiteSpace(ctx.SellerName))
            gfx.DrawString($"Vendedor: {Truncate(ctx.SellerName, 32)}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 16;

        gfx.DrawString($"Cliente: {Truncate(ctx.CustomerName, 60)}", boldFont, XBrushes.Black, new XPoint(margin, y + 10));
        if (!string.IsNullOrWhiteSpace(ctx.CustomerDoc))
            gfx.DrawString($"CPF/CNPJ: {FormatDoc(ctx.CustomerDoc)}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 13;

        if (!string.IsNullOrWhiteSpace(ctx.CustomerPhone) || !string.IsNullOrWhiteSpace(ctx.CustomerEmail))
        {
            var contact = string.Join("  |  ", new[] { ctx.CustomerPhone, ctx.CustomerEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
            gfx.DrawString($"Contato: {Truncate(contact, 85)}", smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 13;
        }

        y += 6;
        // Items table header
        void DrawItemsHeader()
        {
            gfx.DrawRectangle(XBrushes.LightGray, margin, y, usableW, 16);
            gfx.DrawString("#", boldFont, XBrushes.Black, new XPoint(margin + 3, y + 11));
            gfx.DrawString("Descrição", boldFont, XBrushes.Black, new XPoint(margin + 24, y + 11));
            gfx.DrawString("Un", boldFont, XBrushes.Black, new XPoint(margin + 275, y + 11));
            gfx.DrawString("Qtd", boldFont, XBrushes.Black, new XRect(margin + 300, y + 2, 50, 12), XStringFormats.TopRight);
            gfx.DrawString("Vl. Unit.", boldFont, XBrushes.Black, new XRect(margin + 355, y + 2, 58, 12), XStringFormats.TopRight);
            gfx.DrawString("Desc.", boldFont, XBrushes.Black, new XRect(margin + 416, y + 2, 48, 12), XStringFormats.TopRight);
            gfx.DrawString("Total", boldFont, XBrushes.Black, new XRect(margin + 466, y + 2, usableW - 469, 12), XStringFormats.TopRight);
            y += 18;
        }

        DrawItemsHeader();

        var itemSpec = SalesEndpoints.OrderSpec.Children[0];
        foreach (var item in order.Children[0])
        {
            if (y + lineH > page.Height.Point - margin - 20)
            {
                EnsureSpace(40);
                DrawItemsHeader();
            }

            var line = item.Get(itemSpec, "line")?.ToString() ?? "";
            var desc = Truncate(item.Get(itemSpec, "description") as string ?? "", 46);
            var unit = item.Get(itemSpec, "unitCode") as string ?? "UN";
            var qty = (decimal)(item.Get(itemSpec, "quantity") ?? 0m);
            var price = (decimal)(item.Get(itemSpec, "unitPrice") ?? 0m);
            var disc = (decimal)(item.Get(itemSpec, "discountAmount") ?? 0m);
            var lineTot = (decimal)(item.Get(itemSpec, "total") ?? 0m);

            gfx.DrawString(line, bodyFont, XBrushes.Black, new XPoint(margin + 3, y + 10));
            gfx.DrawString(desc, bodyFont, XBrushes.Black, new XPoint(margin + 24, y + 10));
            gfx.DrawString(unit, bodyFont, XBrushes.Black, new XPoint(margin + 275, y + 10));
            gfx.DrawString(qty.ToString("0.####", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 300, y + 1, 50, 12), XStringFormats.TopRight);
            gfx.DrawString(price.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 355, y + 1, 58, 12), XStringFormats.TopRight);
            gfx.DrawString(disc.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 416, y + 1, 48, 12), XStringFormats.TopRight);
            gfx.DrawString(lineTot.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 466, y + 1, usableW - 469, 12), XStringFormats.TopRight);
            y += lineH;
        }

        // Totals block
        EnsureSpace(95);
        y += 4;
        gfx.DrawLine(XPens.Gray, margin, y, pageWidth - margin, y);
        y += 8;

        void DrawTotalRow(string label, decimal amount, bool emphasize = false)
        {
            var f = emphasize ? sectionFont : bodyFont;
            gfx.DrawString(label, f, XBrushes.Black, new XRect(margin + 300, y, 120, 14), XStringFormats.TopRight);
            gfx.DrawString(amount.ToString("C", PtBr), f, XBrushes.Black, new XRect(margin + 425, y, usableW - 428, 14), XStringFormats.TopRight);
            y += emphasize ? 16 : 13;
        }

        DrawTotalRow("Subtotal:", order.GetDecimal("subtotal"));
        var discTotal = order.GetDecimal("discountAmount");
        if (discTotal > 0m) DrawTotalRow("Descontos:", -discTotal);
        var freight = order.GetDecimal("freightAmount");
        if (freight > 0m) DrawTotalRow("Frete:", freight);
        var other = order.GetDecimal("otherAmount");
        if (other > 0m) DrawTotalRow("Outras despesas:", other);
        DrawTotalRow("TOTAL:", order.GetDecimal("total"), emphasize: true);

        // Payments
        if (order.Children[1].Count > 0)
        {
            EnsureSpace(40 + order.Children[1].Count * lineH);
            y += 6;
            gfx.DrawString("Formas de Pagamento", sectionFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 15;

            var paySpec = SalesEndpoints.OrderSpec.Children[1];
            foreach (var p in order.Children[1])
            {
                var pmId = (Guid)p.Get(paySpec, "paymentMethodId")!;
                var pmName = ctx.PaymentMethodNames.GetValueOrDefault(pmId, "Pagamento");
                var inst = (short)(p.Get(paySpec, "installments") ?? (short)1);
                var amt = (decimal)(p.Get(paySpec, "amount") ?? 0m);
                var label = inst > 1 ? $"{pmName} ({inst}x)" : pmName;
                gfx.DrawString(label, bodyFont, XBrushes.Black, new XPoint(margin + 6, y + 10));
                gfx.DrawString(amt.ToString("C", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 200, y + 1, 120, 12), XStringFormats.TopRight);
                y += lineH;
            }

            var change = order.GetDecimal("changeAmount");
            if (change > 0m)
            {
                gfx.DrawString($"Troco: {change.ToString("C", PtBr)}", smallFont, XBrushes.DarkSlateGray, new XPoint(margin + 6, y + 9));
                y += 12;
            }
        }

        // Notes & Fiscal info
        var notes = order.GetString("notes");
        if (!string.IsNullOrWhiteSpace(notes))
        {
            EnsureSpace(36);
            y += 8;
            gfx.DrawString("Observações:", boldFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 13;
            foreach (var wrapped in WrapText(notes, 95))
            {
                EnsureSpace(14);
                gfx.DrawString(wrapped, smallFont, XBrushes.Black, new XPoint(margin, y + 9));
                y += 11;
            }
        }

        if (!string.IsNullOrWhiteSpace(ctx.FiscalInfo))
        {
            EnsureSpace(24);
            y += 8;
            gfx.DrawString(Truncate(ctx.FiscalInfo, 105), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 12;
        }

        gfx.Dispose();
        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    private static string TranslateSaleStatus(string status) => status switch
    {
        "draft" => "Rascunho",
        "quote" => "Orçamento",
        "confirmed" => "Confirmado",
        "completed" => "Concluído",
        "cancelled" => "Cancelado",
        "expired" => "Expirado",
        _ => status
    };

    private static string FormatDoc(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return "-";
        var d = doc.Trim();
        if (d.Length == 14) return $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}";
        if (d.Length == 11) return $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}";
        return d;
    }

    private static string? FormatAddress(string? street, string? number, string? district, string? city, string? state, string? zip)
    {
        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(street))
            parts.Add(string.IsNullOrWhiteSpace(number) ? street.Trim() : $"{street.Trim()}, {number.Trim()}");
        if (!string.IsNullOrWhiteSpace(district)) parts.Add(district.Trim());
        if (!string.IsNullOrWhiteSpace(city))
            parts.Add(string.IsNullOrWhiteSpace(state) ? city.Trim() : $"{city.Trim()}/{state.Trim()}");
        if (!string.IsNullOrWhiteSpace(zip)) parts.Add($"CEP {zip.Trim()}");
        return parts.Count > 0 ? string.Join(" - ", parts) : null;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    private static IEnumerable<string> WrapText(string text, int maxChars)
    {
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (paragraph.Length <= maxChars)
            {
                yield return paragraph;
                continue;
            }
            var words = paragraph.Split(' ');
            var line = string.Empty;
            foreach (var word in words)
            {
                if (line.Length == 0)
                {
                    line = word;
                }
                else if (line.Length + 1 + word.Length <= maxChars)
                {
                    line += " " + word;
                }
                else
                {
                    yield return line;
                    line = word;
                }
            }
            if (line.Length > 0) yield return line;
        }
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

    private sealed record SalePdfContext(
        CrudRecord Order,
        string CompanyName,
        string CompanyDoc,
        string? CompanyPhone,
        string? CompanyAddress,
        string? StoreName,
        string? SellerName,
        string CustomerName,
        string? CustomerDoc,
        string? CustomerPhone,
        string? CustomerEmail,
        Dictionary<Guid, string> PaymentMethodNames,
        string? FiscalInfo);
}
