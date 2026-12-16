using Decisao.Api.Common;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.Sales;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.ServiceOrders;

/// <summary>What a service order does to the stock and the money (04 §9, §11.4)</summary>
public sealed class ServiceOrderFlows(AppDbContext db, StockService stock, Charges charges)
{
    public AppDbContext Db => db;

    public static readonly string[] Done = ["completed", "delivered", "cancelled"];
    public static readonly string[] Editable = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];
    public static readonly string[] Board = [.. Editable, "completed"];

    public static decimal Round(decimal d, int places = 2) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    /// <summary>What POST /status may do; approved, completed and delivered have their own actions</summary>
    public static string[] Transitions(string from) => from switch
    {
        "open" => ["diagnosing", "in_progress", "cancelled"],
        "diagnosing" => ["awaiting_approval", "in_progress", "cancelled"],
        "awaiting_approval" => ["cancelled"],
        "approved" => ["in_progress", "cancelled"],
        "in_progress" => ["awaiting_parts", "cancelled"],
        "awaiting_parts" => ["in_progress", "cancelled"],
        "completed" => ["in_progress", "cancelled"],
        _ => [],
    };

    public static bool Overdue(DateTime? promised, string status) => promised is { } at && at < Clock.Now() && !Done.Contains(status);

    private static bool Unapplied(ServiceOrderItem i) => i is { Kind: "product", StockApplied: false };

    /// <summary>The parts (products) not yet out of the stock</summary>
    public static List<StockLine> Parts(IEnumerable<ServiceOrderItem> items) =>
        items.OrderBy(i => i.Line).Where(Unapplied).Select(i => new StockLine(i.ProductId, i.Quantity, null, null, Lots.Stored(i.Lots))).ToList();

    public Task Reserve(ServiceOrder order) => stock.Reserve(order.WarehouseId, Parts(order.Items));

    public Task Release(Guid warehouse, IEnumerable<ServiceOrderItem> items) => stock.Release(warehouse, Parts(items));

    public async Task RequireMember(Guid user, string field)
    {
        if (!await db.Memberships.AnyAsync(m => m.UserId == user && m.Status == "active"))
        {
            throw Problem.Invalid(field, "O usuário não é um membro ativo da empresa.").ToException();
        }
    }

    /// <summary>
    /// item total = round2(quantity × price) − discount; subtotals by kind; total less the
    /// general discount. prices are the ones given (null: the price of the product).
    /// </summary>
    public async Task Totals(ServiceOrder order, IReadOnlyList<decimal?> prices)
    {
        // The lots of the parts may still be missing until the order is completed
        await stock.CheckItemLots(order.Items, i => i.ProductId, i => i.Quantity, i => i.Lots, (i, lots) => i.Lots = lots, false);
        decimal products = 0, services = 0;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var field = $"items[{i}]";
            var row = order.Items[i];
            var p = await db.Products.Where(x => x.Id == row.ProductId).Select(x => new { x.Kind, x.Name, x.SalePrice, x.Active, x.ServiceCode })
                .FirstOrDefaultAsync();
            if (p is not { Active: true })
            {
                throw Problem.Invalid(field + ".productId", "Produto não encontrado ou inativo.").ToException();
            }
            if (row.TechnicianId is { } technician)
            {
                await RequireMember(technician, field + ".technicianId");
            }
            row.Line = (short)(i + 1);
            row.Kind = p.Kind == "service" ? "service" : "product";
            row.ServiceCode = row.Kind == "service" && !string.IsNullOrEmpty(p.ServiceCode) ? p.ServiceCode : null;
            row.Description = string.IsNullOrWhiteSpace(row.Description) ? p.Name : row.Description.Trim();
            row.UnitPrice = Round(i < prices.Count && prices[i] is { } given ? given : p.SalePrice);
            row.DiscountAmount = Round(row.DiscountAmount);
            var gross = Round(row.Quantity * row.UnitPrice);
            if (row.DiscountAmount > gross)
            {
                throw Problem.Invalid(field + ".discountAmount", "O desconto não pode ser maior que o valor do item.").ToException();
            }
            row.Total = Round(gross - row.DiscountAmount);
            if (row.Kind == "service")
            {
                services += row.Total;
            }
            else
            {
                products += row.Total;
            }
        }
        if (order.DiscountAmount > products + services)
        {
            throw Problem.Invalid("discountAmount", "O desconto não pode ser maior que os itens.").ToException();
        }
        order.SubtotalProducts = Round(products);
        order.SubtotalServices = Round(services);
        order.Total = Round(products + services - order.DiscountAmount + order.OtherAmount);
    }

    /// <summary>Records a change of status</summary>
    public void History(ServiceOrder order, string? from, string to, string? notes)
    {
        var now = Clock.Now();
        order.StatusHistory.Add(new ServiceOrderStatusHistory
        {
            Id = Ids.New(), CreatedAt = now, CreatedBy = db.Tenant.ActorId, ServiceOrderId = order.Id, FromStatus = from, ToStatus = to,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), ChangedAt = now,
        });
    }

    /// <summary>Moves the status, recording it</summary>
    public void MoveTo(ServiceOrder order, string to, string? notes)
    {
        var from = order.Status;
        order.Status = to;
        History(order, from, to, notes);
    }

    /// <summary>The parts that left the stock come back at the cost they left with</summary>
    public async Task ReturnParts(ServiceOrder order)
    {
        var applied = order.Items.Where(i => i.StockApplied).OrderBy(i => i.Line).ToList();
        if (applied.Count > 0)
        {
            await stock.MoveLines(order.WarehouseId, StockService.In,
                StockSource.Of("service_order_return", "service_order", order.Id) with { LotsOptional = true },
                applied.Select(i => new StockLine(i.ProductId, i.Quantity, i.UnitCost, null, Lots.Stored(i.Lots))).ToList(), false);
        }
        foreach (var item in order.Items)
        {
            item.StockApplied = false;
        }
    }

    /// <summary>The parts out of the stock at the average cost: → completed</summary>
    public async Task Complete(ServiceOrder order)
    {
        if (order.StockReserved)
        {
            await Release(order.WarehouseId, order.Items);
            order.StockReserved = false;
        }
        var pieces = order.Items.OrderBy(i => i.Line).Where(Unapplied).ToList();
        var moved = await stock.MoveLines(order.WarehouseId, StockService.Out, StockSource.Of("service_order", "service_order", order.Id),
            Parts(order.Items), false);
        for (var n = 0; n < pieces.Count; n++)
        {
            var unitCost = n < moved.Length && moved[n] is { } m ? m.UnitCost
                : await db.Products.Where(p => p.Id == pieces[n].ProductId).Select(p => p.AverageCost).FirstOrDefaultAsync();
            pieces[n].UnitCost = Round(unitCost, 4);
            pieces[n].StockApplied = true;
        }
        order.CompletedAt = Clock.Now();
        order.WarrantyUntil = Clock.Today().AddDays(Math.Max(order.WarrantyDays, 0));
        MoveTo(order, "completed", null);
    }

    /// <summary>
    /// Delivers a completed order: payments covering the total or a payment term (one
    /// receivable), with the rules of the sale (04 §11.3), in the category of what weighs more
    /// (services or parts)
    /// </summary>
    public async Task Deliver(ServiceOrder order, Guid? term, IReadOnlyList<Payment> payments)
    {
        if (order.Status != "completed")
        {
            throw DocumentNumbers.InvalidStatus(order.Status, "entregar");
        }
        var category = order.SubtotalServices < order.SubtotalProducts ? Ledger.SalesCategory : Ledger.ServicesCategory;
        term ??= order.PaymentTermId;
        var charge = new Charge("service_order", order.Id, "OS " + order.Code, order.CustomerId, order.StoreId, Clock.Today(), term,
            order.Total, category);
        if (payments.Count == 0 && order.Total > 0)
        {
            if (term is not { } t || !await db.Sql.Exists<Domain.Entities.PaymentTerm>($"t.id = {t}"))
            {
                throw Problem.Invalid("payments", "Informe os pagamentos ou a condição de pagamento.").ToException();
            }
            await charges.Receivable(charge);
        }
        else if (payments.Count > 0)
        {
            var check = await charges.CheckPayments(charge, payments);
            await charges.Collect(charge, payments, check);
        }
        order.PaidAmount = Round(order.Total);
        order.DeliveredAt = Clock.Now();
        MoveTo(order, "delivered", null);
    }

    /// <summary>Any status before delivered → cancelled: the reservation is released and the parts come back</summary>
    public async Task Cancel(ServiceOrder order, string reason)
    {
        if (order.Status is "delivered" or "cancelled")
        {
            throw DocumentNumbers.InvalidStatus(order.Status, "cancelar");
        }
        if (order.StockReserved)
        {
            await Release(order.WarehouseId, order.Items);
            order.StockReserved = false;
        }
        await ReturnParts(order);
        reason = reason.Trim();
        order.CancelledAt = Clock.Now();
        order.CancelReason = reason;
        MoveTo(order, "cancelled", reason);
    }
}
