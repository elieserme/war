using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.Sales;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>What a sale does to the stock and the money (04 §11.1, §11.3)</summary>
public sealed class SaleFlows(AppDbContext db, StockService stock, Charges charges)
{
    public const int CancelWindowDays = 7;

    public static decimal Round(decimal d, int places = 2) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    private static decimal PercentOf(decimal value, decimal percent) => Round(value * percent / 100);

    public static List<StockLine> Lines(SalesOrder order) =>
        order.Items.OrderBy(i => i.Line).Select(i => new StockLine(i.ProductId, i.Quantity, null, null, Lots.Stored(i.Lots))).ToList();

    public Task Reserve(SalesOrder order) => stock.Reserve(order.WarehouseId, Lines(order));

    public Task Release(SalesOrder order) => stock.Release(order.WarehouseId, Lines(order));

    public static List<Payment> PaymentsOf(SalesOrder order) => order.Payments
        .Select(p => new Payment(p.PaymentMethodId, p.Amount, p.Installments, p.ReceivedAmount, p.FirstDueDate)).ToList();

    private static Charge ChargeOf(SalesOrder order) => new("sales_order", order.Id, "Venda " + order.Code, order.CustomerId,
        order.StoreId, order.IssueDate, order.PaymentTermId, order.Total, Ledger.SalesCategory, order.OfflineAt);

    /// <summary>
    /// The lowest price (sale or promotional) each product had from the moment of an offline
    /// sale to now: the version in force then and every later one, from the history. A product
    /// with no history is not answered (its current price stands).
    /// </summary>
    public async Task<Dictionary<Guid, decimal>> LowestSince(DateTime at, IReadOnlyList<Guid> products)
    {
        var since = new DateTimeOffset(at.ToUniversalTime()).ToUnixTimeMilliseconds();
        var rows = await db.Sql.Rows($"""
            select r.entity_id, min(least((r.data->>'salePrice')::numeric,
                coalesce((r.data->>'promoPrice')::numeric, (r.data->>'salePrice')::numeric)))
            from audit_record r join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
            where r.tenant_id = {db.CurrentTenantId} and r.entity_type = 'Product' and r.entity_id = any({products.ToArray()}) and r.rev_type <> 2
              and (v.timestamp >= {since} or r.revision_id = (select max(r2.revision_id) from audit_record r2
                  join audit_revision v2 on v2.tenant_id = r2.tenant_id and v2.id = r2.revision_id
                  where r2.tenant_id = {db.CurrentTenantId} and r2.entity_type = 'Product' and r2.entity_id = r.entity_id and v2.timestamp < {since}))
            group by r.entity_id
            """, r => new LowestPrice(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetDecimal(1)));
        return rows.Where(r => r.Price is not null).ToDictionary(r => r.Id, r => r.Price!.Value);
    }

    private sealed record LowestPrice(Guid Id, decimal? Price);

    public static void QuoteExpired(SalesOrder order)
    {
        if (order is { Status: "quote", ValidUntil: { } valid } && valid < Clock.Today())
        {
            throw Problem.Conflict("quote_expired", $"O orçamento venceu em {valid:dd/MM/yyyy}.").ToException();
        }
    }

    /// <summary>
    /// Completes the sale with its payments: the stock goes out at the average cost, and each
    /// payment becomes a receivable of the sale
    /// </summary>
    public async Task Complete(SalesOrder order, bool wasConfirmed)
    {
        QuoteExpired(order);
        var charge = ChargeOf(order);
        var payments = PaymentsOf(order);
        var check = await charges.CheckPayments(charge, payments);
        order.ChangeAmount = check.Change;
        order.CashSessionId = check.Session?.Id;
        if (wasConfirmed)
        {
            await Release(order);
        }
        var rows = order.Items.OrderBy(i => i.Line).ToList();
        // Sold offline: the goods are gone already, so it may take more than the stock had
        var offline = order.OfflineAt is not null;
        // A sale made offline goes through without the lots it did not give (13 §3)
        var moved = await stock.MoveLines(order.WarehouseId, StockService.Out,
            StockSource.Of("sale", "sales_order", order.Id) with { LotsOptional = offline }, Lines(order), offline);
        if (offline)
        {
            var products = order.Items.Select(i => i.ProductId).ToList();
            order.StockReview = await db.Sql.Exists<StockBalance>(
                $"t.warehouse_id = {order.WarehouseId} and t.product_id = any({products.ToArray()}) and t.quantity - t.reserved_quantity < 0");
        }
        decimal totalCost = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var unitCost = moved[i]?.UnitCost
                ?? (await db.Sql.Find<Product>(rows[i].ProductId))?.AverageCost ?? 0;
            totalCost += rows[i].Quantity * unitCost;
            rows[i].UnitCost = Round(unitCost, 4);
        }
        order.TotalCost = Round(totalCost);
        await charges.Collect(charge, payments, check);
        order.LateEntry = check.Session is { Closed: true };
        if (check.Session is { Closed: true } late)
        {
            await charges.Late(late.Id);
        }
        order.PaidAmount = Round(order.Total);
        order.Status = "completed";
        order.CompletedAt = Clock.Now();
    }

    /// <summary>
    /// Cancels a completed sale within the window: the goods come back at the cost they left
    /// with, the money paid at once is reversed and the titles are cancelled
    /// </summary>
    public async Task CancelCompleted(SalesOrder order)
    {
        if (order.CompletedAt is { } completed && completed.AddDays(CancelWindowDays) < Clock.Now())
        {
            throw Problem.Conflict("cancel_window", $"A venda só pode ser cancelada até {CancelWindowDays} dias depois de concluída.")
                .ToException();
        }
        await charges.Undo("sales_order", order.Id, "Cancelamento da venda " + order.Code);
        var back = order.Items.OrderBy(i => i.Line)
            .Select(i => new StockLine(i.ProductId, i.Quantity, i.UnitCost, null, Lots.Stored(i.Lots))).ToList();
        await stock.MoveLines(order.WarehouseId, StockService.In,
            StockSource.Of("sale_return", "sales_order", order.Id) with { LotsOptional = true }, back, false);
    }

    /// <summary>
    /// The totals of a sale (04 §11.1), always by the server: item total = round2(quantity ×
    /// unit price) − discount (the percent gives the discount); the general discount (percent
    /// of the items' total, or an amount) is apportioned between the items by their totals, the
    /// last taking the cents; total = subtotal − discounts + freight + other. Fills the snapshot
    /// of each product (description, unit, current price); prices are the ones given (null:
    /// the current price).
    /// </summary>
    /// <remarks>
    /// Answers the markdown: what the unit prices typed below the price of the catalog take off
    /// (API-14), which counts as discount for the approval. The reference of a product is its
    /// current price, or the lowest price it had in the sale before the edit (previous), so a
    /// price raised after the sale was made does not block editing it.
    /// </remarks>
    public async Task<decimal> Compute(SalesOrder order, IReadOnlyList<decimal?> prices,
        IReadOnlyDictionary<Guid, decimal>? previous = null)
    {
        decimal subtotal = 0, itemsDiscount = 0, itemsTotal = 0, markdown = 0;
        var now = Clock.Now();
        for (var i = 0; i < order.Items.Count; i++)
        {
            var field = $"items[{i}]";
            var row = order.Items[i];
            var p = (await db.Sql.Rows($"""
                    select p.sku, p.name, p.active, p.allow_fraction, p.sale_price, p.promo_price, p.promo_starts_at, p.promo_ends_at, u.code
                    from product p left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                    where p.tenant_id = {db.CurrentTenantId} and p.id = {row.ProductId}
                    """, r => new
                {
                    Sku = r.GetString(0), Name = r.GetString(1), Active = r.GetBoolean(2), AllowFraction = r.GetBoolean(3),
                    SalePrice = r.GetDecimal(4), PromoPrice = r.IsDBNull(5) ? (decimal?)null : r.GetDecimal(5),
                    PromoStartsAt = r.IsDBNull(6) ? (DateTime?)null : r.GetFieldValue<DateTime>(6),
                    PromoEndsAt = r.IsDBNull(7) ? (DateTime?)null : r.GetFieldValue<DateTime>(7), Unit = r.IsDBNull(8) ? null : r.GetString(8),
                })).FirstOrDefault()
                ?? throw Problem.Invalid(field + ".productId", "Produto não encontrado.").ToException();
            if (!p.Active)
            {
                throw Problem.Invalid(field + ".productId", p.Sku + " está inativo.").ToException();
            }
            if (!p.AllowFraction && row.Quantity != decimal.Truncate(row.Quantity))
            {
                throw Problem.Invalid(field + ".quantity", p.Sku + " não é vendido fracionado.").ToException();
            }
            row.Line = (short)(i + 1);
            row.Description = string.IsNullOrWhiteSpace(row.Description) ? p.Name : row.Description.Trim();
            row.UnitCode = p.Unit;
            // The promotional price while it runs, else the sale price
            var current = p.PromoPrice is { } promo && (p.PromoStartsAt is null || p.PromoStartsAt <= now)
                && (p.PromoEndsAt is null || p.PromoEndsAt > now) ? promo : p.SalePrice;
            row.UnitPrice = Round(i < prices.Count && prices[i] is { } given ? given : current);
            var gross = Round(row.Quantity * row.UnitPrice);
            var reference = previous is not null && previous.TryGetValue(row.ProductId, out var before) && before < current
                ? before : current;
            if (row.UnitPrice < reference)
            {
                markdown += Round(row.Quantity * (reference - row.UnitPrice));
            }
            decimal discount;
            if (row.DiscountPercent > 0)
            {
                discount = PercentOf(gross, row.DiscountPercent);
            }
            else
            {
                row.DiscountPercent = 0.0000m;
                discount = Round(row.DiscountAmount);
            }
            row.DiscountAmount = discount;
            if (discount > gross)
            {
                throw Problem.Invalid(field + ".discountAmount", "O desconto não pode ser maior que o valor do item.").ToException();
            }
            row.Total = Round(gross - discount);
            subtotal += gross;
            itemsDiscount += discount;
            itemsTotal += row.Total;
        }
        decimal general;
        if (order.DiscountPercent > 0)
        {
            general = PercentOf(itemsTotal, order.DiscountPercent);
        }
        else
        {
            order.DiscountPercent = 0.0000m;
            general = Round(order.GeneralDiscountAmount);
        }
        order.GeneralDiscountAmount = general;
        if (general > itemsTotal)
        {
            throw Problem.Invalid("generalDiscountAmount", "O desconto não pode ser maior que os itens.").ToException();
        }
        // The general discount by the totals of the items; the last one takes the cents
        decimal given_ = 0;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var share = i == order.Items.Count - 1 ? general - given_
                : itemsTotal == 0 ? 0 : Round(general * order.Items[i].Total / itemsTotal);
            given_ += share;
            order.Items[i].ApportionedDiscount = Round(share);
        }
        var discountAll = itemsDiscount + general;
        order.Subtotal = Round(subtotal);
        order.DiscountAmount = Round(discountAll);
        order.Total = Round(subtotal - discountAll + order.FreightAmount + order.OtherAmount);
        return markdown;
    }

    /// <summary>
    /// A discount above the limit needs sales.discount_override (04 §11.1); who grants it is
    /// recorded. The markdown counts as discount, over the subtotal at the prices of the catalog.
    /// Without the permission, the approvalToken of the body (a manager's, from
    /// POST /v1/auth/verify-approval, for this seller) approves it.
    /// </summary>
    public static async Task ApproveDiscount(Common.Security.JwtTokens jwt, Common.Security.Caller caller, SalesOrder order,
        decimal markdown, decimal limit, string? approvalToken)
    {
        var basis = order.Subtotal + markdown;
        var percent = basis == 0 ? 0 : Math.Round((order.DiscountAmount + markdown) * 100 / basis, 4, MidpointRounding.ToEven);
        if (percent <= limit)
        {
            order.ApprovedDiscountBy = null;
            return;
        }
        if (caller.Can("sales.discount_override"))
        {
            order.ApprovedDiscountBy = caller.UserId;
            return;
        }
        if (!string.IsNullOrEmpty(approvalToken))
        {
            var (claims, code) = await jwt.ValidateApproval(approvalToken);
            if (claims is not { } approval)
            {
                throw Problem.Forbidden("approval_" + code.Replace("token_", ""),
                    "A aprovação do gerente expirou ou é inválida. Peça de novo.").ToException();
            }
            if (approval.Tenant == caller.CompanyId && approval.Seller == caller.UserId)
            {
                order.ApprovedDiscountBy = approval.Manager;
                return;
            }
        }
        throw Problem.Forbidden("discount_requires_approval", $"Desconto acima de {Ledger.Plain(limit)}% exige aprovação.").ToException();
    }
}
