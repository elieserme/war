using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static decimal PriceOrder(CrudRecord record, CrudRecord? existing, Dictionary<Guid, SaleProduct> products)
    {
        var itemSpec = OrderSpec.Children[0];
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
            if (!products.TryGetValue(pid, out var product))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
            var catalogPrice = product.Price;
            if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                row.Set(itemSpec, "description", product.Name);
            row.Set(itemSpec, "unitCode", product.Unit);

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

        // A lowered unit price counts toward the approval threshold even without an explicit discount.
        var netAfterAllDiscounts = FinanceLedgerService.Scale2(subtotal - totalDisc);
        return referenceSubtotal > 0m
            ? ((referenceSubtotal - netAfterAllDiscounts) / referenceSubtotal) * 100m
            : 0m;
    }

    private static void CheckDiscountApproval(CrudRecord record, CallerContext caller,
        decimal effectiveDiscountPct, decimal limit)
    {
        var approvalToken = record.RawBody is not null ? AuthParitySupport.OptionalString(record.RawBody, "approvalToken") : null;
        if (!string.IsNullOrWhiteSpace(approvalToken))
        {
            var appSettings = record.Services?.GetService<AppSettings>()
                ?? throw ProblemException.Internal();
            var approverId = AuthParityEndpoints.VerifyApprovalToken(appSettings, approvalToken.Trim(), caller.UserId, caller.CompanyId);
            record.Set("approvedDiscountBy", approverId);
        }
        else if (effectiveDiscountPct > limit)
        {
            if (caller.Can("sales.discount_override"))
                record.Set("approvedDiscountBy", caller.UserId);
            else
                throw ProblemException.Forbidden("discount_requires_approval",
                    $"Desconto acima de {limit:F2}% exige aprovação de um gerente.");
        }
    }
}
