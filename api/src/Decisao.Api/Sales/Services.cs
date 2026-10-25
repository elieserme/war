using System.Text;
using Decisao.Api.Auth;
using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Sales;

/// <summary>
/// The money of a sale or a service order (04 §11.3): the payments must add up to the
/// total (cash may give change); cash needs the operator's open cash session in the store.
/// Each payment becomes a receivable of the document: open (store credit, bank slip) or
/// settled at once in the account of its method (cash in the session's), less the fee.
/// </summary>
public sealed class Charges(AppDb db)
{
    /// <summary>What is charged: the document (sourceType, sourceId, label as "Venda PV-000001")</summary>
    public sealed record Charge(string SourceType, Guid SourceId, string Label, Guid? CustomerId, Guid StoreId,
        DateOnly IssueDate, Guid? PaymentTermId, decimal Total, string CategoryCode);

    /// <summary>The checked payments: their methods, the change and the cash session they join</summary>
    public sealed record Checked(List<PaymentMethod> Methods, decimal Change, CashSession? Session);

    private readonly FinanceService finance = new(db);

    public async Task<Checked> Check(Charge charge, IReadOnlyList<SalesOrderPayment> payments)
    {
        var methods = new List<PaymentMethod>();
        var paid = 0m;
        var change = 0m;
        for (var i = 0; i < payments.Count; i++)
        {
            var payment = payments[i];
            var field = $"payments[{i}].";
            var method = payment.PaymentMethodId is { } methodId
                ? await db.Set<PaymentMethod>().FirstOrDefaultAsync(m => m.Id == methodId)
                : null;
            if (method is null || !method.Active)
            {
                throw Problem.Validation(field + "paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            }
            if (payment.Installments > method.MaxInstallments)
            {
                throw Problem.Validation(field + "installments", $"{method.Name} aceita até {method.MaxInstallments} parcelas.");
            }
            if (method.GeneratesReceivable && charge.CustomerId is null)
            {
                throw Problem.Validation("customerId", method.Name + " exige o cliente.");
            }
            if (payment.ReceivedAmount is { } received)
            {
                if (!method.AllowsChange)
                {
                    throw Problem.Validation(field + "receivedAmount", method.Name + " não dá troco.");
                }
                if (received < payment.Amount)
                {
                    throw Problem.Validation(field + "receivedAmount", "O valor recebido é menor que o pagamento.");
                }
                change += received - payment.Amount!.Value;
            }
            paid += payment.Amount!.Value;
            methods.Add(method);
        }
        if (paid != charge.Total)
        {
            throw Problem.Validation("payments",
                $"A soma dos pagamentos ({StockService.Plain(paid)}) deve ser igual ao total ({StockService.Plain(charge.Total)}).");
        }
        var cash = methods.Any(method => method.Kind == "cash");
        // The document joins the operator's open session; its cash goes to the session's account
        var session = cash && SalesService.RequireCashSession ? await OpenSession(charge.StoreId) : await FindSession(charge.StoreId);
        return new Checked(methods, change.ToScale(2), session);
    }

    // The open cash session of the user in the store (409 cash_session_required)
    public async Task<CashSession> OpenSession(Guid storeId) => await FindSession(storeId)
        ?? throw Problem.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.");

    public async Task<CashSession?> FindSession(Guid storeId)
    {
        // Shared: the session is not closed while a document takes its money
        var ids = await db.Database.SqlQueryRaw<Guid>(
            "select id as \"Value\" from cash_session where tenant_id = {0} and operator_id = {1} and store_id = {2}"
            + " and status = 'open' for share", db.TenantId, db.Tenant.Actor, storeId).ToListAsync();
        return ids.Count == 0 ? null : await db.Set<CashSession>().FirstAsync(s => s.Id == ids[0]);
    }

    public async Task Collect(Charge charge, IReadOnlyList<SalesOrderPayment> payments, Checked check)
    {
        for (var i = 0; i < payments.Count; i++)
        {
            await Collect(charge, payments[i], check.Methods[i], check.Session, $"payments[{i}].");
        }
    }

    // Without payments: one receivable of the total, by the term from the issue date
    public async Task Receivable(Charge charge, PaymentTerm term)
    {
        if (charge.CustomerId is null)
        {
            throw Problem.Validation("customerId", "A conta a receber exige o cliente.");
        }
        await finance.CreateTitle("receivable", charge.CustomerId, charge.Label, await Category(charge, "paymentTermId"),
            charge.StoreId, charge.SourceType, charge.SourceId, FinanceService.Split(charge.Total, term, charge.IssueDate), null);
    }

    private async Task<Guid> Category(Charge charge, string field) => await finance.CategoryByCode(charge.CategoryCode)
        ?? throw Problem.Validation(field, $"O plano de contas não tem a categoria {charge.CategoryCode}.");

    private async Task Collect(Charge charge, SalesOrderPayment payment, PaymentMethod method, CashSession? session, string field)
    {
        var category = await Category(charge, field + "paymentMethodId");
        var description = $"{charge.Label} ({method.Name})";
        var today = Clock.Today();
        var amount = payment.Amount!.Value;
        if (method.GeneratesReceivable)
        {
            var first = payment.FirstDueDate ?? today.AddDays(30);
            var term = charge.PaymentTermId is { } termId
                ? await db.Set<PaymentTerm>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == termId)
                : null;
            var dues = payment.Installments == 1 && term is not null
                ? FinanceService.Split(amount, term, charge.IssueDate)
                : FinanceService.SplitMonthly(amount, payment.Installments ?? 1, first);
            await finance.CreateTitle("receivable", charge.CustomerId, description, category, charge.StoreId, charge.SourceType,
                charge.SourceId, dues, method.Id);
            return;
        }
        var cashInSession = method.Kind == "cash" && session is not null;
        var account = cashInSession ? session!.FinancialAccountId : method.FinancialAccountId
            ?? throw Problem.Validation(field + "paymentMethodId", method.Name + " não tem conta financeira: informe-a na forma de pagamento.");
        var title = await finance.CreateTitle("receivable", charge.CustomerId, description, category, charge.StoreId,
            charge.SourceType, charge.SourceId, [new FinanceService.Due(today.AddDays(method.DaysToSettle), amount)], method.Id);
        await db.SaveChangesAsync();
        var installment = title.Installments[0];
        await finance.Settle(installment, new FinanceService.Settlement(account, method.Id, today, null, null, null, null,
            cashInSession ? session!.Id : null), field);
        if (method.FeePercent > 0)
        {
            var fee = Math.Round(amount * method.FeePercent / 100, 2, MidpointRounding.AwayFromZero).ToScale(2);
            if (fee > 0)
            {
                await finance.Post(new FinancialTransaction
                {
                    AccountId = account,
                    Direction = FinancialTransaction.Debit,
                    Amount = fee,
                    Description = $"Taxa {method.Name} — {charge.Label}",
                    CategoryId = await finance.CategoryByCode(FinanceService.CardFeesCategory),
                    InstallmentId = installment.Id,
                    Kind = "fee",
                });
                installment.FeeAmount = fee;
            }
        }
    }

    /// <summary>
    /// Undoes the money of the document: the settlements and fees made at once are reversed
    /// and the titles cancelled. A receivable already (partly) paid stops it (409): reverse
    /// its settlements first.
    /// </summary>
    public async Task Undo(string sourceType, Guid sourceId, string reason)
    {
        var titles = await db.Set<FinancialTitle>().Where(t => t.SourceType == sourceType && t.SourceId == sourceId)
            .OrderBy(t => t.Number).ToListAsync();
        foreach (var title in titles)
        {
            foreach (var installment in title.Installments.OrderBy(i => i.InstallmentNumber))
            {
                var method = installment.PaymentMethodId is { } methodId
                    ? await db.Set<PaymentMethod>().FirstOrDefaultAsync(m => m.Id == methodId)
                    : null;
                var transactions = await db.Set<FinancialTransaction>()
                    .Where(t => t.InstallmentId == installment.Id && t.ReversedAt == null && (t.Kind == "settlement" || t.Kind == "fee"))
                    .OrderBy(t => t.Id).ToListAsync();
                if ((method is null || method.GeneratesReceivable) && transactions.Count > 0)
                {
                    throw Problem.Conflict("title_has_settlements", $"O título {title.Code} já tem baixas: estorne-as antes de cancelar.");
                }
                foreach (var transaction in transactions)
                {
                    await finance.Reverse(transaction, reason);
                }
            }
            FinanceService.Cancel(title, reason);
        }
    }
}

/// <summary>
/// The effects of a sale (04 §11.3): the reservation of a confirmed sale, and the stock and
/// money of completing and cancelling it.
/// </summary>
public sealed class SalesService(AppDb db)
{
    // Until the company settings exist (02 §11)
    public const bool RequireCashSession = true;
    public const decimal MaxDiscountPercentWithoutApproval = 10m;
    public const int QuoteValidityDays = 15;
    public static readonly TimeSpan CancelWindow = TimeSpan.FromDays(7);

    private readonly StockService stock = new(db);
    private readonly Charges charges = new(db);

    public static Charges.Charge ChargeOf(SalesOrder order) => new("sales_order", order.Id, "Venda " + order.Code, order.CustomerId,
        order.StoreId!.Value, order.IssueDate, order.PaymentTermId, order.Total, FinanceService.SalesCategory);

    public static List<StockService.Line> Lines(SalesOrder order) =>
        order.Items.Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity)).ToList();

    public Task Reserve(SalesOrder order) => stock.Reserve(order.WarehouseId!.Value, Lines(order));

    public Task Release(SalesOrder order) => stock.Release(order.WarehouseId!.Value, Lines(order));

    /// <summary>
    /// Completes the sale with its payments (Charges): the stock goes out at the average
    /// cost, and each payment becomes a receivable of the sale.
    /// </summary>
    public async Task Complete(SalesOrder order, bool wasConfirmed)
    {
        if (order.ValidUntil is { } validUntil && order.Status == "quote" && validUntil < Clock.Today())
        {
            throw Problem.Conflict("quote_expired", $"O orçamento venceu em {validUntil:yyyy-MM-dd}.");
        }
        var charge = ChargeOf(order);
        var check = await charges.Check(charge, order.Payments);
        order.ChangeAmount = check.Change;
        order.CashSessionId = check.Session?.Id;

        if (wasConfirmed)
        {
            await Release(order);
        }
        var movements = await stock.Move(order.WarehouseId!.Value, StockMovement.Out,
            StockService.Source.Of("sale", "sales_order", order.Id), Lines(order), false);
        var totalCost = 0m;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var item = order.Items[i];
            item.UnitCost = movements[i]?.UnitCost
                ?? (await db.Set<Product>().FirstAsync(p => p.Id == item.ProductId)).AverageCost ?? 0m;
            totalCost += item.Quantity!.Value * item.UnitCost.Value;
        }
        order.TotalCost = totalCost.ToScale(2);

        await charges.Collect(charge, order.Payments, check);
        order.PaidAmount = order.Total;
        order.Status = "completed";
        order.CompletedAt = Clock.Now();
    }

    /// <summary>
    /// Cancels a completed sale within the window: the goods come back at the cost they
    /// left with, the money paid at once is reversed and the titles are cancelled. A
    /// receivable already (partly) paid stops it: reverse its settlements first.
    /// </summary>
    public async Task CancelCompleted(SalesOrder order)
    {
        if (order.CompletedAt is { } completed && completed + CancelWindow < DateTimeOffset.UtcNow)
        {
            throw Problem.Conflict("cancel_window", $"A venda só pode ser cancelada até {CancelWindow.TotalDays:0} dias depois de concluída.");
        }
        await charges.Undo("sales_order", order.Id, "Cancelamento da venda " + order.Code);
        var back = order.Items.Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity, item.UnitCost)).ToList();
        await stock.Move(order.WarehouseId!.Value, StockMovement.In, StockService.Source.Of("sale_return", "sales_order", order.Id),
            back, false);
    }
}

/// <summary>
/// Totals of a sale (04 §11.1), always by the server: item total = round2(quantity × unit
/// price) − discount (the percent gives the discount); the general discount (percent of
/// the items' total, or an amount) is apportioned between the items by their totals, the
/// last taking the cents; total = subtotal − discounts + freight + other.
/// </summary>
public static class SalesTotals
{
    // Fills the snapshot of each product (description, unit, current price) and every total
    public static async Task Compute(AppDb db, SalesOrder order)
    {
        var subtotal = 0.00m;
        var itemsDiscount = 0.00m;
        var itemsTotal = 0.00m;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var item = order.Items[i];
            var field = $"items[{i}]";
            var product = item.ProductId is { } productId
                ? await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId)
                : null;
            if (product is null)
            {
                throw Problem.Validation(field + ".productId", "Produto não encontrado.");
            }
            if (!product.Active)
            {
                throw Problem.Validation(field + ".productId", product.Sku + " está inativo.");
            }
            if (!product.AllowFraction && item.Quantity!.Value != decimal.Truncate(item.Quantity.Value))
            {
                throw Problem.Validation(field + ".quantity", product.Sku + " não é vendido fracionado.");
            }
            item.Line = (short)(i + 1);
            item.Description = string.IsNullOrWhiteSpace(item.Description) ? product.Name : item.Description.Trim();
            item.UnitCode = await db.Set<Unit>().Where(u => u.Id == product.UnitId).Select(u => u.Code).FirstOrDefaultAsync();
            item.UnitPrice ??= CurrentPrice(product);
            var gross = (item.Quantity!.Value * item.UnitPrice.Value).ToScale(2);
            if (item.DiscountPercent is > 0)
            {
                item.DiscountAmount = PercentOf(gross, item.DiscountPercent.Value);
            }
            else
            {
                item.DiscountPercent = 0m;
                item.DiscountAmount ??= 0m;
            }
            if (item.DiscountAmount > gross)
            {
                throw Problem.Validation(field + ".discountAmount", "O desconto não pode ser maior que o valor do item.");
            }
            item.Total = gross - item.DiscountAmount.Value;
            subtotal += gross;
            itemsDiscount += item.DiscountAmount.Value;
            itemsTotal += item.Total;
        }

        if (order.DiscountPercent is > 0)
        {
            order.GeneralDiscountAmount = PercentOf(itemsTotal, order.DiscountPercent.Value);
        }
        else
        {
            order.DiscountPercent = 0m;
            order.GeneralDiscountAmount ??= 0m;
        }
        if (order.GeneralDiscountAmount > itemsTotal)
        {
            throw Problem.Validation("generalDiscountAmount", "O desconto não pode ser maior que os itens.");
        }
        Apportion(order, itemsTotal);

        order.Subtotal = subtotal;
        order.DiscountAmount = itemsDiscount + order.GeneralDiscountAmount.Value;
        order.Total = subtotal - order.DiscountAmount + order.FreightAmount!.Value + order.OtherAmount!.Value;
    }

    // The general discount by the totals of the items; the last one takes the cents
    private static void Apportion(SalesOrder order, decimal itemsTotal)
    {
        var general = order.GeneralDiscountAmount!.Value;
        var given = 0m;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var item = order.Items[i];
            item.ApportionedDiscount = i == order.Items.Count - 1
                ? general - given
                : itemsTotal == 0 ? 0.00m : Math.Round(general * item.Total / itemsTotal, 2, MidpointRounding.AwayFromZero).ToScale(2);
            given += item.ApportionedDiscount;
        }
    }

    // The promotional price while it runs, else the sale price
    public static decimal CurrentPrice(Product product)
    {
        var now = DateTimeOffset.UtcNow;
        var promo = product.PromoPrice is not null && (product.PromoStartsAt is null || product.PromoStartsAt <= now)
            && (product.PromoEndsAt is null || product.PromoEndsAt > now);
        return promo ? product.PromoPrice!.Value : product.SalePrice;
    }

    // Discount over the subtotal, in percent (4 places)
    public static decimal DiscountPercentOf(SalesOrder order) => order.Subtotal == 0
        ? 0m
        : Math.Round(order.DiscountAmount * 100 / order.Subtotal, 4, MidpointRounding.AwayFromZero);

    private static decimal PercentOf(decimal value, decimal percent) =>
        Math.Round(value * percent / 100, 2, MidpointRounding.AwayFromZero).ToScale(2);
}

/// <summary>
/// The data of a printed sale (04 §8): company, store, customer, items, payments and the
/// total in words, ready for the layout.
/// </summary>
public static class SalesPrint
{
    public sealed record Party(string? Name, string? Document, string? Email, string? Phone, string? Address);

    public sealed record Payment(string? Method, decimal? Amount, short? Installments, decimal? ReceivedAmount);

    public sealed record Document(Party? Company, Party? Store, Party Customer, SalesOrder Order, List<Payment> Payments,
        string TotalInWords);

    public static async Task<Document> Of(AppDb db, string? companyId, SalesOrder order)
    {
        var partner = order.CustomerId is { } customerId
            ? await db.Set<Partner>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == customerId)
            : null;
        var customer = new Party(order.CustomerName ?? "Consumidor final", order.CustomerDocument, partner?.Email, partner?.Phone, null);
        var payments = new List<Payment>();
        foreach (var payment in order.Payments)
        {
            var method = await db.Set<PaymentMethod>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == payment.PaymentMethodId);
            payments.Add(new Payment(method?.Name, payment.Amount, payment.Installments, payment.ReceivedAmount));
        }
        return new Document(await CompanyParty(db, companyId), await StoreParty(db, order.StoreId), customer, order, payments,
            InWords(order.Total));
    }

    public static async Task<Party?> CompanyParty(AppDb db, string? companyId)
    {
        var company = companyId is null ? null : await db.Set<Company>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId);
        return company is null
            ? null
            : new Party(company.LegalName, company.Id, company.Email, company.Phone,
                Address(company.Street, company.Number, company.District, company.City, company.State));
    }

    public static async Task<Party?> StoreParty(AppDb db, Guid? storeId)
    {
        var store = storeId is { } id ? await db.Set<Store>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id) : null;
        return store is null ? null : new Party(store.Name, store.Cnpj, null, null, null);
    }

    private static string? Address(string? street, string? number, string? district, string? city, string? state)
    {
        var parts = new List<string>();
        if (street is not null)
        {
            parts.Add(number is null ? street : street + ", " + number);
        }
        if (district is not null)
        {
            parts.Add(district);
        }
        if (city is not null)
        {
            parts.Add(state is null ? city : city + "/" + state);
        }
        return parts.Count == 0 ? null : string.Join(" — ", parts);
    }

    private static readonly string[] Units = ["zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez",
        "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"];

    private static readonly string[] Tens = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta",
        "noventa"];

    private static readonly string[] Hundreds = ["", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos",
        "setecentos", "oitocentos", "novecentos"];

    // "cento e oitenta reais e trinta e cinco centavos"
    public static string InWords(decimal amount)
    {
        var value = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var reais = (long)decimal.Truncate(value);
        var centavos = (int)((value - reais) * 100);
        var words = new StringBuilder();
        if (reais > 0 || centavos == 0)
        {
            words.Append(Integer(reais)).Append(reais == 1 ? " real" : MillionsExact(reais) ? " de reais" : " reais");
        }
        if (centavos > 0)
        {
            if (words.Length > 0)
            {
                words.Append(" e ");
            }
            words.Append(Integer(centavos)).Append(centavos == 1 ? " centavo" : " centavos");
        }
        return words.ToString();
    }

    // "um milhão de reais", but "um milhão e cem reais"
    private static bool MillionsExact(long value) => value >= 1_000_000 && value % 1_000_000 == 0;

    public static string Integer(long value)
    {
        if (value == 0)
        {
            return Units[0];
        }
        string[][] scales = [["", ""], ["mil", "mil"], ["milhão", "milhões"], ["bilhão", "bilhões"]];
        var groups = new List<string?>();
        var numbers = new List<int>();
        for (var scale = 0; value > 0; scale++, value /= 1000)
        {
            var group = (int)(value % 1000);
            numbers.Insert(0, group);
            if (group == 0)
            {
                groups.Insert(0, null);
                continue;
            }
            var text = scale == 1 && group == 1
                ? "mil"
                : HundredsOf(group) + (scale == 0 ? "" : " " + (group == 1 ? scales[scale][0] : scales[scale][1]));
            groups.Insert(0, text);
        }
        var words = new StringBuilder();
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i] is null)
            {
                continue;
            }
            if (words.Length > 0)
            {
                // "e" before the last group when it is below 100 or a round hundred
                var last = groups.Skip(i + 1).All(each => each is null);
                var number = numbers[i];
                words.Append(last && (number < 100 || number % 100 == 0) ? " e " : ", ");
            }
            words.Append(groups[i]);
        }
        return words.ToString();
    }

    private static string HundredsOf(int value)
    {
        if (value == 100)
        {
            return "cem";
        }
        var parts = new List<string>();
        if (value >= 100)
        {
            parts.Add(Hundreds[value / 100]);
        }
        var rest = value % 100;
        if (rest >= 20)
        {
            parts.Add(rest % 10 == 0 ? Tens[rest / 10] : Tens[rest / 10] + " e " + Units[rest % 10]);
        }
        else if (rest > 0)
        {
            parts.Add(Units[rest]);
        }
        return string.Join(" e ", parts);
    }
}
