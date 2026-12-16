using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Purchases;

/// <summary>
/// The rules the orders and receipts share (04 §7, §11.1): the totals are always computed by
/// the server. item total = round2(quantity × unitCost) − discount; document total =
/// subtotal − discounts + freight + other costs.
/// </summary>
public static class PurchaseRules
{
    public static decimal Round(decimal d, int places = 2) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    public static decimal Gross(decimal quantity, decimal unitCost) => Round(quantity * unitCost);

    /// <summary>An item of a document, as the totals see it</summary>
    public interface IItem
    {
        decimal Quantity { get; }
        decimal UnitCost { get; }
        decimal DiscountAmount { get; }
        decimal Total { set; }
    }

    /// <summary>The item totals, and the subtotal, discount and total of the document</summary>
    public static (decimal Subtotal, decimal Discount, decimal Total) Totals(IReadOnlyList<IItem> items, decimal freight, decimal other)
    {
        decimal subtotal = 0, discount = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var gross = Gross(items[i].Quantity, items[i].UnitCost);
            if (items[i].DiscountAmount > gross)
            {
                throw Problem.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.").ToException();
            }
            items[i].Total = Round(gross - items[i].DiscountAmount);
            subtotal += gross;
            discount += items[i].DiscountAmount;
        }
        return (Round(subtotal), Round(discount), Round(subtotal - discount + freight + other));
    }

    /// <summary>
    /// Splits amount between the items in proportion to their totals (by quantity when every
    /// total is zero); the last item gets the cents left by the rounding
    /// </summary>
    public static List<decimal> Apportion(decimal amount, IReadOnlyList<decimal> totals, IReadOnlyList<decimal> quantities)
    {
        var weights = totals.Sum() > 0 ? totals : quantities;
        var basis = weights.Sum();
        decimal given = 0;
        var shares = new List<decimal>();
        for (var i = 0; i < weights.Count; i++)
        {
            var share = i == weights.Count - 1 ? amount - given : basis == 0 ? 0.00m : Round(amount * weights[i] / basis);
            given += share;
            shares.Add(share);
        }
        return shares;
    }

    /// <summary>The cost of each unit received: (item total + its share of freight and other costs) / quantity</summary>
    public static decimal EntryCost(decimal total, decimal apportioned, decimal quantity) => Round((total + apportioned) / quantity, 4);

    public static async Task RequireSupplier(AppDbContext db, Guid? id)
    {
        var found = id is null ? null : await db.Partners.Where(p => p.Id == id).Select(p => new { p.IsSupplier, p.Active }).FirstOrDefaultAsync();
        if (found is null)
        {
            throw Problem.Invalid("supplierId", "Fornecedor não encontrado.").ToException();
        }
        if (!found.IsSupplier || !found.Active)
        {
            throw Problem.Invalid("supplierId", "O parceiro não é um fornecedor ativo.").ToException();
        }
    }

    /// <summary>The name of the product of the item; 422 when there is none</summary>
    public static async Task<string> ProductName(AppDbContext db, Guid product, int index) =>
        await db.Products.Where(p => p.Id == product).Select(p => p.Name).FirstOrDefaultAsync()
        ?? throw Problem.Invalid($"items[{index}].productId", "Produto não encontrado.").ToException();

    public static async Task RequireTerm(AppDbContext db, Guid? id)
    {
        if (id is { } term && !await db.Sql.Exists<Domain.Entities.PaymentTerm>($"t.id = {term}"))
        {
            throw Problem.Invalid("paymentTermId", "Condição de pagamento não encontrada.").ToException();
        }
    }
}
