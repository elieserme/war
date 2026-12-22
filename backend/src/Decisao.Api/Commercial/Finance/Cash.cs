using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class FinanceService
{
    /// <summary>Queries cash entries within the current finance scope.</summary>
    private IQueryable<CashEntry> Entries()
    {
        var accounts = Accounts();
        return Finance<CashEntry>().Where(e => accounts.Any(a => a.Id == e.AccountId));
    }

    /// <summary>Projects the posted entry with its source and settlement amounts.</summary>
    internal static object EntryView(CashEntry e) => new
    {
        e.Id, e.OperationId, e.AccountId, e.PaymentMethodId, e.PaymentMethodName, e.InstallmentId, e.CategoryId, e.CostCenterId, e.Kind, e.Description,
        e.SaleId, e.CashSessionId, e.ReversalOf, transactionDate = e.Date, direction = e.Delta > 0 ? "credit" : "debit",
        amount = Money(Math.Abs(e.Delta)), principal = Money(e.Principal), interest = Money(e.Interest),
        fine = Money(e.Fine), discount = Money(e.Discount), fee = Money(e.Fee)
    };

    /// <summary>Recomputes financial status after a payment or reversal.</summary>
    internal static void UpdateStatus(FinanceTitle title, Installment[] parts) =>
        title.Status = parts.All(p => p.Remaining == 0) ? "paid" : parts.Any(p => p.Paid > 0) ? "partial" : "open";

    /// <summary>Loads the installment that will receive the posting.</summary>
    private async Task<(FinanceTitle Title, Installment[] Parts, Installment Part)> LoadDue(Guid id)
    {
        var docs = Obligations();
        var title = await (from t in docs join i in Finance<Installment>() on t.Id equals i.TitleId
                           where i.Id == id select t).SingleOrDefaultAsync(Ct) ?? throw Missing();
        var parts = await Finance<Installment>().Where(x => x.TitleId == title.Id).ToArrayAsync(Ct);
        return (title, parts, parts.Single(x => x.Id == id));
    }

    /// <summary>Records the accounting effect of a cash entry.</summary>
    internal void Journal(CashEntry e, Guid? store, bool income, bool reverse = false)
    {
        var sign = (income ? 1 : -1) * (reverse ? -1 : 1);
        string account = CashCode(e.AccountId);
        var other = e.InstallmentId != null ? income ? "receivable" : "payable" : income ? "income" : "expense";
        Pair(e.Id, store, e.Date, e.Kind, account, other, sign * e.Principal);
        Pair(e.Id, store, e.Date, e.Kind, account, "interest", sign * e.Interest);
        Pair(e.Id, store, e.Date, e.Kind, account, "fine", sign * e.Fine);
        Pair(e.Id, store, e.Date, e.Kind, "discount", account, sign * e.Discount);
        Pair(e.Id, store, e.Date, e.Kind, "fee", account, (reverse ? -1 : 1) * e.Fee);
    }

    /// <summary>Applies a cash posting to the account and linked obligation.</summary>
    internal async Task<IResult> PostCash(string kind, CashInput input, Guid? single = null)
    {
        Require(kind switch { "settlement" => "financial_titles.settle", "transfer" => "financial_transfers.create",
            _ => "financial_transactions.create" });
        await Lock();
        if (!single.HasValue && input.ExpectedRemaining != null) throw Invalid("expectedRemaining");
        var operation = Child(input.Id ?? Guid.Empty);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, input, single })));
        var previous = await Finance<CashEntry>().Where(x => x.OperationId == operation).OrderBy(x => x.Id).ToListAsync(Ct);
        if (previous.Any(x => x.ActorId != db.Scope.ActorId || x.Fingerprint != hash)) throw Conflict("operation_conflict");
        var replay = previous.Count > 0;
        PaymentMethod? method = null;
        if (!replay && input.PaymentMethodId is Guid methodId)
        {
            if (kind != "settlement") throw Invalid("paymentMethodId");
            Require("payment_methods.read");
            method = await Find<PaymentMethod>(methodId);
            if (!method.Active || method.FinancialAccountId is Guid fixedBank && fixedBank != input.AccountId)
                throw Invalid("paymentMethodId");
        }
        var bank = await Bank(kind == "transfer" ? input.FromAccountId : input.AccountId, !replay);
        var date = (kind == "transfer" ? input.TransferDate : input.PaymentDate ?? input.TransactionDate) ?? Today;
        if (date < bank.OpeningDate || date > Today) throw Invalid("transactionDate");
        // Creates a signed account movement under the current cash operation ID.
        CashEntry Entry(Guid account, decimal delta, string description) => Book(new CashEntry
        {
            ActorId = db.Scope.ActorId, OperationId = operation, AccountId = account, Kind = kind, Date = date,
            Fingerprint = hash, Description = description, Delta = delta, Principal = Math.Abs(delta)
        });
        if (kind != "settlement")
        {
            var amount = input.Amount ?? 0;
            Number(amount, "amount");
            if (amount == 0) throw Invalid("amount");
            if (kind == "transfer")
            {
                if (input.ToAccountId == bank.Id) throw Invalid("toAccountId");
                var other = await Bank(input.ToAccountId, !replay);
                if (date < other.OpeningDate || other.StoreId != bank.StoreId) throw Invalid("toAccountId");
                if (!replay)
                {
                    Entry(bank.Id, -amount, input.Description ?? "Transferência");
                    Entry(other.Id, amount, input.Description ?? "Transferência");
                    Pair(operation, bank.StoreId, date, "transfer", CashCode(other.Id), CashCode(bank.Id), amount);
                }
                return Results.Json(new { id = operation, input.FromAccountId, input.ToAccountId, transferDate = date,
                    amount = Money(amount), input.Description }, statusCode: replay ? 200 : 201);
            }
            if (replay) return Results.Ok(EntryView(previous.Single()));
            if (input.Direction is not ("credit" or "debit")) throw Invalid("direction");
            var income = input.Direction == "credit";
            await Dimensions(income ? "income" : "expense", input.CategoryId, input.CostCenterId);
            var manual = Entry(bank.Id, income ? amount : -amount, Text(input.Description, "description"));
            manual.CategoryId = input.CategoryId;
            manual.CostCenterId = input.CostCenterId;
            Journal(manual, bank.StoreId, income);
            return Results.Json(EntryView(manual), statusCode: 201);
        }
        Payment[] batch = single.HasValue ? [new Payment(single.Value, input.Amount, input.Interest, input.Fine, input.Discount, input.Fee)]
            : input.Items ?? [];
        if (batch.Length is 0 or > 100 || batch.Any(x => x == null) ||
            batch.DistinctBy(x => x.InstallmentId).Count() != batch.Length) throw Invalid("items");
        var result = new List<object>();
        string? batchKind = null;
        foreach (var item in batch)
        {
            var (t, parts, p) = await LoadDue(item.InstallmentId);
            batchKind ??= t.Kind;
            if (batchKind != t.Kind || bank.StoreId != t.StoreId) throw Invalid("accountId");
            if (!replay)
            {
                if (t.Status is not ("open" or "partial") || p.Remaining <= 0) throw Conflict("invalid_status");
                if ((single.HasValue ? input.ExpectedRemaining : item.ExpectedRemaining) is decimal expected && expected != p.Remaining)
                    throw Conflict("installment_changed");
                var amount = item.Amount ?? p.Remaining;
                Number(amount, "amount");
                Number(item.Interest, "interest");
                Number(item.Fine, "fine");
                Number(item.Discount, "discount");
                Number(item.Fee, "fee");
                if (amount <= 0 || amount > p.Remaining || item.Discount > amount) throw Invalid("amount");
                var income = t.Kind == "receivable";
                var net = amount + item.Interest + item.Fine - item.Discount + (income ? -item.Fee : item.Fee);
                Number(net, "net");
                if (net == 0) throw Invalid("net");
                var e = Entry(bank.Id, income ? net : -net, t.Description);
                e.InstallmentId = p.Id;
                e.PaymentMethodId = method?.Id;
                e.PaymentMethodName = method?.Name;
                e.CategoryId = t.CategoryId;
                e.CostCenterId = t.CostCenterId;
                e.Principal = amount;
                e.Interest = item.Interest;
                e.Fine = item.Fine;
                e.Discount = item.Discount;
                e.Fee = item.Fee;
                p.Paid += amount;
                UpdateStatus(t, parts);
                Journal(e, t.StoreId, income);
            }
            result.Add(PartView(p, t, parts.Length));
        }
        return Results.Ok(single.HasValue ? result.Single() : result);
    }

    /// <summary>Posts the inverse effect while retaining the original cash entry.</summary>
    internal async Task<IResult> ReverseCash(Guid id, FinanceAction? body, bool transfer = false)
    {
        Require(transfer ? "financial_transfers.delete" : "financial_transactions.reverse");
        await Lock();
        var entries = Entries();
        var originals = await entries.Where(x => transfer ? x.OperationId == id && x.Kind == "transfer" : x.Id == id).ToListAsync(Ct);
        if (originals.Count != (transfer ? 2 : 1)) throw Missing();
        var first = originals[0];
        if (first.SaleId != null || first.CashSessionId != null || first.ReversalOf != null || !transfer && first.Kind == "transfer") throw Conflict("not_reversible");
        var operation = Child(body?.Id ?? Guid.Empty);
        var ids = originals.Select(x => x.Id).ToArray();
        var prior = await entries.Where(x => x.ReversalOf != null && ids.Contains(x.ReversalOf.Value)).ToListAsync(Ct);
        if (prior.Count > 0)
        {
            if (transfer) return Results.NoContent();
            if (prior[0].OperationId == operation && prior[0].ActorId == db.Scope.ActorId) return Results.Ok(EntryView(prior[0]));
            throw Conflict("already_reversed");
        }
        if (await Finance<CashEntry>().AnyAsync(x => x.OperationId == operation, Ct)) throw Conflict("operation_conflict");
        if (await Finance<BankLine>().AnyAsync(x => x.EntryId != null && ids.Contains(x.EntryId.Value), Ct))
            throw Conflict("reconciled");
        CashEntry? reversal = null;
        foreach (var e in originals)
        {
            var bank = await Bank(e.AccountId, false);
            if (e.InstallmentId is Guid partId)
            {
                var (title, parts, part) = await LoadDue(partId);
                if (title.SaleId is Guid saleId && await Finance<Sale>().AnyAsync(x => x.Id == saleId && x.ReturnedAmount > 0, Ct))
                    throw Conflict("sale_has_returns");
                part.Paid -= e.Principal;
                UpdateStatus(title, parts);
            }
            reversal = Book(new CashEntry { AccountId = e.AccountId, Kind = "reversal", OperationId = operation,
                ActorId = db.Scope.ActorId, ReversalOf = e.Id, PaymentMethodId = e.PaymentMethodId, PaymentMethodName = e.PaymentMethodName, Delta = -e.Delta, Principal = e.Principal,
                Interest = e.Interest, Fine = e.Fine, Discount = e.Discount, Fee = e.Fee, InstallmentId = e.InstallmentId,
                CategoryId = e.CategoryId, CostCenterId = e.CostCenterId, Description = body?.Reason ?? "Estorno",
                Date = Today, Fingerprint = "reversal" });
            if (!transfer) Journal(reversal, bank.StoreId, e.Delta > 0, true);
            else if (e.Delta < 0) Pair(operation, bank.StoreId, Today, "transfer_reversal", CashCode(e.AccountId),
                CashCode(originals.Single(o => o.Delta > 0).AccountId), -e.Delta);
        }
        return transfer ? Results.NoContent() : Results.Ok(EntryView(reversal!));
    }

    /// <summary>Lists account postings under the requested filters.</summary>
    internal async Task<IResult> Transactions()
    {
        Require("financial_transactions.read");
        var q = Entries();
        if (Filter("cashSessionId") is Guid sessionId)
        {
            if (!await Registers().AnyAsync(s => s.Id == sessionId, Ct)) throw Missing();
            q = q.Where(x => x.CashSessionId == sessionId);
        }
        if (Filter("accountId") is Guid bank) q = q.Where(x => x.AccountId == bank);
        if (Filter("installmentId") is Guid part) q = q.Where(x => x.InstallmentId == part);
        if (Query("kind") is string kind) q = q.Where(x => x.Kind == kind);
        return Results.Ok((await QueryPageAsync(q.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id))).Select(EntryView));
    }

    /// <summary>Pairs outgoing and incoming entries by operation ID for the transfer list.</summary>
    internal async Task<IResult> Transfers()
    {
        Require("financial_transfers.read");
        var entries = Entries();
        var q = from a in entries join b in entries on a.OperationId equals b.OperationId
                where a.Kind == "transfer" && a.Delta < 0 && b.Delta > 0
                orderby a.Id descending
                select new { id = a.OperationId, fromAccountId = a.AccountId, toAccountId = b.AccountId,
                    transferDate = a.Date, a.Description, amount = Money(b.Delta), reversed = entries.Any(x => x.ReversalOf == a.Id) };
        return Results.Ok(await QueryPageAsync(q));
    }
}
