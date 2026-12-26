using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private readonly record struct PreviewLine(short Line, Guid ProductId, string Description, string UnitCode,
        decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal DiscountAmount, decimal Total,
        decimal CommissionPercent, string? Notes);

    private static JsonObject PreviewOrder(CalculateSalesOrderRequest req, CalculateSalesOrderItemRequest[] items,
        Dictionary<Guid, ProductCalcInfo> products, CallerContext caller, DateTimeOffset now)
    {
        var genPct = req.DiscountPercent ?? 0m;
        var genAmtInput = req.GeneralDiscountAmount ?? 0m;
        var freight = FinanceLedgerService.Scale2(req.FreightAmount ?? 0m);
        var other = FinanceLedgerService.Scale2(req.OtherAmount ?? 0m);

        var subtotal = 0m;
        var itemDiscounts = 0m;
        var lineTotals = new decimal[items.Length];
        var lineQtys = new decimal[items.Length];
        var computed = new PreviewLine[items.Length];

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
            var discAmt = DiscountAmount(gross, discPct, it.DiscountAmount ?? 0m, i);
            var lineTotal = FinanceLedgerService.Scale2(gross - discAmt);
            var desc = string.IsNullOrWhiteSpace(it.Description) ? p.Name : it.Description.Trim();
            var commPct = Math.Round(it.CommissionPercent ?? 0m, 4, MidpointRounding.AwayFromZero);

            lineTotals[i] = lineTotal;
            lineQtys[i] = qty;
            subtotal += gross;
            itemDiscounts += discAmt;
            computed[i] = new((short)(i + 1), pid, desc, p.UnitCode, qty, unitPrice, discPct, discAmt, lineTotal, commPct, it.Notes?.Trim());
        }

        var itemsNet = FinanceLedgerService.Scale2(subtotal - itemDiscounts);
        var effectiveGenPct = Math.Round(genPct, 4, MidpointRounding.AwayFromZero);
        var genDisc = DiscountAmount(itemsNet, effectiveGenPct, genAmtInput);

        var apportioned = PurchasesEndpoints.Apportion(genDisc, lineTotals, lineQtys);
        var totalDisc = FinanceLedgerService.Scale2(itemDiscounts + genDisc);
        var total = FinanceLedgerService.Scale2(subtotal - totalDisc + freight + other);

        var canViewCost = caller.Can(ProductsEndpoints.ViewCostPermission);
        return new JsonObject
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
            ["issueDate"] = BusinessDate.At(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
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
            ["totalCost"] = canViewCost ? "0.00" : null,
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
            ["items"] = PresentPreviewItems(computed, apportioned, canViewCost),
            ["payments"] = new JsonArray()
        };
    }

    // The offline clients consume fixed-scale strings, including trailing zeros.
    private static JsonArray PresentPreviewItems(PreviewLine[] computed, decimal[] apportioned, bool canViewCost)
    {
        var itemsArr = new JsonArray();
        for (var i = 0; i < computed.Length; i++)
        {
            var c = computed[i];
            itemsArr.Add((JsonNode)new JsonObject
            {
                ["id"] = null,
                ["line"] = c.Line,
                ["productId"] = c.ProductId.ToString(),
                ["description"] = c.Description,
                ["unitCode"] = c.UnitCode,
                ["quantity"] = c.Quantity.ToString("F4", CultureInfo.InvariantCulture),
                ["unitPrice"] = c.UnitPrice.ToString("F2", CultureInfo.InvariantCulture),
                ["discountPercent"] = c.DiscountPercent.ToString("F4", CultureInfo.InvariantCulture),
                ["discountAmount"] = c.DiscountAmount.ToString("F2", CultureInfo.InvariantCulture),
                ["apportionedDiscount"] = apportioned[i].ToString("F2", CultureInfo.InvariantCulture),
                ["total"] = c.Total.ToString("F2", CultureInfo.InvariantCulture),
                ["unitCost"] = canViewCost ? "0.0000" : null,
                ["commissionPercent"] = c.CommissionPercent.ToString("F4", CultureInfo.InvariantCulture),
                ["notes"] = c.Notes,
                ["lots"] = new JsonArray()
            });
        }
        return itemsArr;
    }
}
