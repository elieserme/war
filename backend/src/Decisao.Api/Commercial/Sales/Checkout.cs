using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class SalesService
{
    /// <summary>Reserves, releases, sells or restores stock from the saved sale lines.</summary>
    internal async Task SaleStock(Sale d, string action, DateOnly? postingDate = null)
    {
        var source = d.ServiceOrderId == null ? "sales_order" : "service_order";
        var site = await inventoryService.SiteFor(d.WarehouseId, action != "release");
        if (!site.AllowSale && action is "hold" or "sell") throw Conflict("warehouse_inactive");
        await inventoryService.Expire(site);
        var lines = Parse<SoldLine>(d.Lines);
        var stock = lines.Where(x => x.Stock).Select(x => x.Product).ToArray();
        var position = stock.Length == 0 ? null :
            await inventoryService.Positions(site, stock.Select(x => (x.ProductId, (Guid?)x.VariantId)));
        var packages = stock.Length == 0 || action is "undo" or "release" ? null :
            await LoadRows<Package>(stock.Select(x => x.PackageId));
        for (int i = 0; i < lines.Length; i++)
        {
            var x = lines[i];
            if (!x.Stock) continue;
            var p = position!(x.Product.ProductId, x.Product.VariantId);
            var qty = x.Product.BaseQuantity;
            var lots = x.Lots;
            if (action == "release" || action == "sell" && d.Status == "confirmed")
            {
                await inventoryService.Allocate(p, qty, lots, "release", "reservation");
                p.Balance.Reserved -= qty;
                if (p.Balance.Reserved < 0) throw Conflict("reservation_missing");
                if (action == "release") continue;
            }
            if (action != "undo" && (!p.Product.Active || !p.Variant.Active ||
                !(packages!.GetValueOrDefault(x.Product.PackageId) ?? throw Missing()).Sale))
                throw Conflict("inactive");
            if (action == "hold")
            {
                if (p.Balance.Available < qty) throw Conflict("insufficient_stock");
                lots = await inventoryService.Allocate(p, qty, lots, "hold", "reservation");
                p.Balance.Reserved += qty;
                lines[i] = x with { Lots = lots };
            }
            else if (action == "undo")
                await inventoryService.Move(p, qty, x.Cost, "reversal", d.Id, source, lots, reversal: x.MovementId);
            else
            {
                var m = await inventoryService.Move(p, -qty, null, "sale", d.Id, source, lots);
                lines[i] = x with { Cost = m.UnitCost, MovementId = m.Id, Lots = Parse<Batch>(m.Lots) };
            }
        }
        d.Lines = Serialize(lines);
        if (action is "sell" or "undo")
        {
            var cost = lines.Sum(x => Cents((x.Cost ?? 0) * x.Product.BaseQuantity));
            financeService.Pair(d.Id, d.StoreId, action == "sell" ? postingDate ?? d.IssueDate : Today, action, "cogs", "inventory",
                action == "sell" ? cost : -cost);
        }
    }

    /// <summary>Validates the tender split and posts stock, receivables and immediate settlements together.</summary>
    internal async Task FinishSale(Sale d, Tender[]? payments)
    {
        if (d.ServiceOrderId == null) Require("sales.complete");
        else Require("service_orders.complete");
        if (d.Status == "quote" && d.ValidUntil < Today) throw Conflict("quote_expired");
        if (payments is not { Length: > 0 and <= 50 } || payments.Any(x => x == null || x.Amount <= 0 || x.Amount > d.Total)
            || payments.Sum(x => x.Amount) != d.Total) throw Invalid("payments");
        if (d.IssueDate > Today) throw Invalid("issueDate");
        var approval = await financeService.SaleAdjustment(d);
        // Keep the original issue date for history. Only an approved adjustment may move the accounting date.
        var postingDate = approval?.PostingDate ?? d.IssueDate;
        var shift = approval == null ? await OwnSession(d.StoreId) : null;
        // An offline sale cannot be attributed to a shift that opened after the device recorded it.
        if (d.OfflineAt < shift?.OpenedAt) shift = null;
        d.CashSessionId = shift?.Id;
        var title = await financeService.Recognize(new FinanceTitle { SaleId = d.Id, ServiceOrderId = d.ServiceOrderId, PartnerId = d.CustomerId,
            StoreId = d.StoreId, Kind = "receivable", IssueDate = d.IssueDate, CompetenceDate = postingDate,
            Description = "Venda " + SaleCode(d), DocumentNumber = SaleCode(d), TotalAmount = d.Total });
        var paid = new List<PaidLine>();
        var parts = new List<Installment>();
        var scheduled = payments.Count(p => p.Schedule != null);
        if (scheduled > 1) throw Invalid("schedule");
        foreach (var payment in payments)
        {
            Number(payment.Amount, "amount");
            Number(payment.ReceivedAmount, "receivedAmount");
            var method = await Find<PaymentMethod>(payment.PaymentMethodId);
            if (!method.Active || !method.AvailableInPos || payment.Installments < 1 ||
                payment.Installments > method.MaxInstallments) throw Invalid("paymentMethodId");
            var cash = method.Kind == "cash";
            var credit = method.GeneratesReceivable || method.Kind is "store_credit" or "bank_slip" || method.DaysToSettle > 0;
            if (cash && (credit || method.FeePercent != 0 || payment.Installments != 1)) throw Invalid("cash");
            if (cash && shift == null && approval?.CashAccountId == null) throw Conflict(d.OfflineAt == null ? "cash_session_required" : "cash_session_review");
            if (credit && d.CustomerId == null && method.Kind is "store_credit" or "bank_slip") throw Invalid("customerId");
            var received = payment.ReceivedAmount ?? payment.Amount;
            if (received < payment.Amount || received > payment.Amount && (!cash || !method.AllowsChange)) throw Invalid("receivedAmount");
            d.ChangeAmount += received - payment.Amount;
            // The register keeps the net tender. Excess cash is change returned to the customer.
            if (cash && shift != null) shift.CashSales += payment.Amount;
            var accountId = cash ? approval?.CashAccountId ?? shift!.FinancialAccountId : method.FinancialAccountId;
            if (!credit)
            {
                var bank = await financeService.Bank(accountId ?? throw Invalid("financialAccountId"));
                if (bank.StoreId != null && bank.StoreId != d.StoreId || bank.OpeningDate > postingDate ||
                    !cash && bank.Kind == "cash") throw Invalid("financialAccountId");
            }
            var first = payment.FirstDueDate ?? d.IssueDate.AddDays(method.DaysToSettle);
            if (first.Year > 9989) throw Invalid("firstDueDate");
            var schedule = payment.Schedule;
            if (scheduled > 0 && schedule == null && method.Kind is ("store_credit" or "bank_slip"))
                throw Invalid("schedule");
            if (schedule != null)
            {
                if (method.Kind is not ("store_credit" or "bank_slip") ||
                    payment.FirstDueDate != null || schedule.Length != payment.Installments) throw Invalid("schedule");
                var proposal = Parse<StoredDue>(d.PaymentSchedule ?? "[]");
                if (proposal.Length != schedule.Length || payment.Amount != d.Total && proposal.Any(p => p.Percent == null))
                    throw Conflict("payment_schedule_changed");
                // A down payment changes the base. Reapply the saved weights to the credit portion, never to the full sale.
                var expected = payment.Amount == d.Total ? proposal.Select(p => p.Amount).ToArray() :
                    Shares(payment.Amount, proposal.Select(p => p.Percent!.Value).ToArray());
                if (!schedule.SequenceEqual(proposal.Select((p, i) => p.Due(expected[i]))))
                    throw Conflict("payment_schedule_changed");
            }
            var amounts = schedule?.Select(p => p.Amount).ToArray() ??
                Shares(payment.Amount, Enumerable.Repeat(1m, payment.Installments).ToArray());
            for (var i = 0; i < amounts.Length; ++i)
            {
                var amount = amounts[i];
                if (amount <= 0) throw Invalid("installments");
                var part = Book(new Installment { TitleId = title.Id, Number = parts.Count + 1, PaymentMethodId = method.Id,
                    DueDate = schedule?[i].DueDate ?? first.AddMonths(i), Amount = amount, Paid = credit ? 0 : amount });
                parts.Add(part);
                // A receivable remains open until settlement. Posting cash here would collect the same installment twice.
                if (credit) continue;
                var fee = Cents(amount * method.FeePercent / 100);
                if (fee >= amount) throw Invalid("feePercent");
                var e = Book(new CashEntry { SaleId = d.Id, CashSessionId = cash ? shift?.Id : null,
                    InstallmentId = part.Id, PaymentMethodId = method.Id, PaymentMethodName = method.Name, ActorId = db.Scope.ActorId, OperationId = d.Id, AccountId = accountId!.Value,
                    Principal = amount, Delta = amount - fee, Fee = fee, Date = postingDate, Description = title.Description,
                    Kind = "settlement", Fingerprint = d.Fingerprint });
                financeService.Journal(e, d.StoreId, true);
            }
            paid.Add(new(Child(payment.Id ?? Guid.Empty), payment, method.Name, method.Kind));
        }
        if (paid.DistinctBy(x => x.Id).Count() != paid.Count) throw Invalid("payments");
        FinanceService.UpdateStatus(title, parts.ToArray());
        d.Payments = Serialize(paid);
        if (d.ServiceOrderId == null) await SaleStock(d, "sell", postingDate);
        d.Status = "completed";
        d.CompletedAt = DateTime.UtcNow;
    }

    /// <summary>Compensates the sale's posted effects without erasing the original records.</summary>
    private async Task VoidSale(Sale d)
    {
        if (d.ReturnedAmount > 0) throw Conflict("sale_has_returns");
        var t = await financeService.Obligations().SingleAsync(x => x.SaleId == d.Id, Ct);
        var parts = await Finance<Installment>().Where(x => x.TitleId == t.Id).ToArrayAsync(Ct);
        var entries = await Finance<CashEntry>().Where(x => x.SaleId == d.Id).ToListAsync(Ct);
        var ids = entries.Select(x => x.Id).ToArray();
        if (await Finance<BankLine>().AnyAsync(x => x.EntryId != null && ids.Contains(x.EntryId.Value), Ct))
            throw Conflict("reconciled");
        var op = Ids.New();
        foreach (var e in entries)
        {
            if (e.CashSessionId is Guid sessionId)
            {
                var shift = await Registers().SingleOrDefaultAsync(x => x.Id == sessionId, Ct) ?? throw Missing();
                if (shift.Status != "open" || shift.Expected < e.Principal) throw Conflict("cash_session_review");
                shift.CashSales -= e.Principal;
            }
            parts.Single(x => x.Id == e.InstallmentId).Paid -= e.Principal;
            var reversal = Book(new CashEntry { SaleId = d.Id, AccountId = e.AccountId, CashSessionId = e.CashSessionId,
                InstallmentId = e.InstallmentId, ActorId = db.Scope.ActorId, OperationId = op, Kind = "reversal",
                Date = Today, Description = d.CancelReason!, Principal = e.Principal, Fee = e.Fee, Delta = -e.Delta,
                PaymentMethodId = e.PaymentMethodId, PaymentMethodName = e.PaymentMethodName, ReversalOf = e.Id, Fingerprint = d.Fingerprint });
            financeService.Journal(reversal, d.StoreId, true, true);
        }
        FinanceService.UpdateStatus(t, parts);
        await financeService.ReleaseTitle(t, false, d.CancelReason);
        await SaleStock(d, "undo");
    }
}
