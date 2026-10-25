using Decisao.Api.Core;
using Decisao.Api.Registers;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Finance;

/// <summary>
/// The only way money moves (04 §11.6): every transaction locks its account until the
/// commit of the caller's transaction, keeps its current balance and records the balance
/// after it. Titles, installments and their settlements and reversals are kept here too.
/// </summary>
public sealed class FinanceService(AppDb db)
{
    // Codes of the seeded chart of accounts (02 §11)
    public const string SalesCategory = "1.01";
    public const string ServicesCategory = "1.02";
    public const string PurchasesCategory = "2.01";
    public const string CardFeesCategory = "2.11";

    public sealed record Due(DateOnly DueDate, decimal Amount);

    /// <summary>A settlement of an installment: amount is the principal (null = what is left)</summary>
    public sealed record Settlement(Guid? AccountId, Guid? PaymentMethodId, DateOnly? PaidAt, decimal? Amount,
        decimal? Interest, decimal? Fine, decimal? Discount, Guid? CashSessionId);

    public async Task<FinancialAccount> RequireAccount(Guid? accountId, string field)
    {
        var account = accountId is { } id ? await db.Set<FinancialAccount>().FirstOrDefaultAsync(a => a.Id == id) : null;
        if (account is null)
        {
            throw Problem.Validation(field, "Conta financeira não encontrada.");
        }
        if (!account.Active)
        {
            throw Problem.Validation(field, "A conta financeira está inativa.");
        }
        return account;
    }

    public async Task<FinancialCategory> RequireCategory(Guid? categoryId, string? kind, string field)
    {
        var category = categoryId is { } id ? await db.Set<FinancialCategory>().FirstOrDefaultAsync(c => c.Id == id) : null;
        if (category is null)
        {
            throw Problem.Validation(field, "Categoria financeira não encontrada.");
        }
        if (kind is not null && kind != category.Kind)
        {
            throw Problem.Validation(field, kind == "income" ? "Informe uma categoria de receita." : "Informe uma categoria de despesa.");
        }
        return category;
    }

    // A category of the seed by its code; null when the company removed or recoded it
    public async Task<Guid?> CategoryByCode(string code) =>
        await db.Set<FinancialCategory>().Where(c => c.Code == code).Select(c => (Guid?)c.Id).FirstOrDefaultAsync();

    /// <summary>
    /// Posts the transaction on its account: locks the account, moves its current balance
    /// and records the balance after. The caller fills the rest.
    /// </summary>
    public async Task<FinancialTransaction> Post(FinancialTransaction transaction)
    {
        if (transaction.Amount <= 0)
        {
            throw Problem.Validation("amount", "O valor deve ser maior que zero.");
        }
        if (!await db.Lock<FinancialAccount>(transaction.AccountId))
        {
            throw Problem.Validation("accountId", "Conta financeira não encontrada.");
        }
        // The row is locked: the balance read now is the one committed, unless this transaction already moved it
        var tracked = db.ChangeTracker.Entries<FinancialAccount>().FirstOrDefault(e => e.Entity.Id == transaction.AccountId);
        if (tracked is not null && !tracked.Property(a => a.CurrentBalance).IsModified)
        {
            await tracked.ReloadAsync();
        }
        var account = tracked?.Entity ?? await db.Set<FinancialAccount>().FirstAsync(a => a.Id == transaction.AccountId);
        transaction.Amount = transaction.Amount.ToScale(2);
        account.CurrentBalance = (account.CurrentBalance + transaction.Signed()).ToScale(2);
        transaction.BalanceAfter = account.CurrentBalance;
        transaction.CreatedBy = db.Tenant.Actor;
        if (transaction.TransactionDate == default)
        {
            transaction.TransactionDate = Clock.Today();
        }
        db.Add(transaction);
        return transaction;
    }

    public Task<FinancialTransaction> Post(Guid accountId, string direction, decimal amount, string kind, string description,
        Guid? cashSessionId = null) => Post(new FinancialTransaction
        {
            AccountId = accountId,
            Direction = direction,
            Amount = amount,
            Kind = kind,
            Description = description,
            CashSessionId = cashSessionId,
        });

    /// <summary>The opposite transaction (kind reversal), once; a settlement reopens its installment</summary>
    public async Task<FinancialTransaction> Reverse(FinancialTransaction original, string? description)
    {
        if (original.Kind == "reversal")
        {
            throw Problem.Conflict("not_reversible", "Um estorno não é estornado.");
        }
        if (original.ReversedAt is not null)
        {
            throw Problem.Conflict("already_reversed", "Este lançamento já foi estornado.");
        }
        var reversal = await Post(new FinancialTransaction
        {
            AccountId = original.AccountId,
            Direction = original.Direction == FinancialTransaction.Credit ? FinancialTransaction.Debit : FinancialTransaction.Credit,
            Amount = original.Amount,
            Description = description ?? "Estorno: " + original.Description,
            CategoryId = original.CategoryId,
            CostCenterId = original.CostCenterId,
            PartnerId = original.PartnerId,
            InstallmentId = original.InstallmentId,
            TransferId = original.TransferId,
            CashSessionId = original.CashSessionId,
            Kind = "reversal",
            ReversalOf = original.Id,
        });
        original.ReversedAt = Clock.Now();

        if (original.InstallmentId is { } installmentId && original.Kind == "settlement")
        {
            await db.Lock<FinancialInstallment>(installmentId);
            var installment = await db.Set<FinancialInstallment>().FirstAsync(i => i.Id == installmentId);
            installment.PaidAmount -= original.PrincipalAmount ?? 0;
            installment.InterestAmount -= original.InterestAmount ?? 0;
            installment.FineAmount -= original.FineAmount ?? 0;
            installment.DiscountAmount -= original.DiscountAmount ?? 0;
            if (installment.Status != "cancelled")
            {
                installment.Status = installment.PaidAmount == 0 ? "open" : "partial";
            }
            installment.PaidAt = installment.PaidAmount == 0 ? null : installment.PaidAt;
            Refresh(await TitleOf(installment));
        }
        return reversal;
    }

    /// <summary>
    /// Settles (part of) the installment: the principal, plus interest and fine, less the
    /// discount, enters (receivable) or leaves (payable) the account in one transaction.
    /// </summary>
    public async Task<FinancialTransaction> Settle(FinancialInstallment installment, Settlement settlement, string field)
    {
        var title = await TitleOf(installment);
        if (title.Status == "cancelled" || installment.Status == "cancelled")
        {
            throw Problem.Conflict("invalid_status", "O título " + title.Code + " está cancelado.");
        }
        if (installment.Status == "paid")
        {
            throw Problem.Conflict("invalid_status", "A parcela já está paga.");
        }
        await RequireAccount(settlement.AccountId, field + "accountId");
        var remaining = installment.Remaining!.Value;
        var principal = settlement.Amount ?? remaining;
        var interest = settlement.Interest ?? 0;
        var fine = settlement.Fine ?? 0;
        var discount = settlement.Discount ?? 0;
        if (principal <= 0 || principal > remaining)
        {
            throw Problem.Validation(field + "amount", "O valor deve ser maior que zero e até " + StockService.Plain(remaining) + ".");
        }
        var paid = principal + interest + fine - discount;
        if (paid <= 0)
        {
            throw Problem.Validation(field + "discount", "O desconto deve ser menor que o valor da baixa.");
        }
        var paidAt = settlement.PaidAt ?? Clock.Today();
        if (paidAt > Clock.Today())
        {
            throw Problem.Validation(field + "paidAt", "A data da baixa não pode ser futura.");
        }

        var transaction = await Post(new FinancialTransaction
        {
            AccountId = settlement.AccountId!.Value,
            Direction = title.Kind == "receivable" ? FinancialTransaction.Credit : FinancialTransaction.Debit,
            Amount = paid,
            TransactionDate = paidAt,
            Description = $"{title.Description} ({installment.InstallmentNumber}/{installment.InstallmentsCount})",
            CategoryId = title.CategoryId,
            CostCenterId = title.CostCenterId,
            PartnerId = title.PartnerId,
            InstallmentId = installment.Id,
            PrincipalAmount = principal.ToScale(2),
            InterestAmount = interest.ToScale(2),
            FineAmount = fine.ToScale(2),
            DiscountAmount = discount.ToScale(2),
            CashSessionId = settlement.CashSessionId,
            Kind = "settlement",
        });

        installment.PaidAmount = (installment.PaidAmount + principal).ToScale(2);
        installment.InterestAmount = (installment.InterestAmount + interest).ToScale(2);
        installment.FineAmount = (installment.FineAmount + fine).ToScale(2);
        installment.DiscountAmount = (installment.DiscountAmount + discount).ToScale(2);
        installment.Status = installment.PaidAmount >= installment.Amount ? "paid" : "partial";
        installment.PaidAt = paidAt;
        if (settlement.PaymentMethodId is not null)
        {
            installment.PaymentMethodId = settlement.PaymentMethodId;
        }
        Refresh(title);
        return transaction;
    }

    // The status of the title follows its installments
    public static void Refresh(FinancialTitle title)
    {
        title.PaidAmount = title.Installments.Sum(each => each.PaidAmount).ToScale(2);
        if (title.Status == "cancelled")
        {
            return;
        }
        var all = title.Installments.All(each => each.Status == "paid");
        var any = title.Installments.Any(each => each.PaidAmount > 0);
        title.Status = all ? "paid" : any ? "partial" : "open";
    }

    public async Task<FinancialTitle> TitleOf(FinancialInstallment installment) =>
        await db.Set<FinancialTitle>().FirstAsync(t => t.Installments.Any(i => i.Id == installment.Id));

    /// <summary>
    /// A new title with its installments (number from the sequence), added. The
    /// installments come from dues, in order.
    /// </summary>
    public async Task<FinancialTitle> CreateTitle(string kind, Guid? partnerId, string description, Guid? categoryId,
        Guid? storeId, string sourceType, Guid sourceId, IReadOnlyList<Due> dues, Guid? paymentMethodId)
    {
        var title = new FinancialTitle
        {
            Id = Ids.New(),
            Kind = kind,
            PartnerId = partnerId,
            Description = description,
            CategoryId = categoryId,
            StoreId = storeId,
            SourceType = sourceType,
            SourceId = sourceId,
            TotalAmount = dues.Sum(d => d.Amount).ToScale(2),
        };
        title.CompetenceDate = title.IssueDate;
        await Number(title);
        foreach (var due in dues)
        {
            title.Installments.Add(new FinancialInstallment
            {
                Id = Ids.New(),
                DueDate = due.DueDate,
                Amount = due.Amount.ToScale(2),
                PaymentMethodId = paymentMethodId,
            });
        }
        NumberInstallments(title);
        db.Add(title);
        return title;
    }

    public async Task Number(FinancialTitle title)
    {
        var next = await db.NextNumber("financial_title");
        title.Number = next.Number;
        title.Code = next.Code;
    }

    public static void NumberInstallments(FinancialTitle title)
    {
        for (var i = 0; i < title.Installments.Count; i++)
        {
            title.Installments[i].InstallmentNumber = (short)(i + 1);
            title.Installments[i].InstallmentsCount = (short)title.Installments.Count;
        }
    }

    // Only without settlements (reverse them first)
    public static void Cancel(FinancialTitle title, string? reason)
    {
        if (title.Status == "cancelled")
        {
            return;
        }
        if (title.Installments.Any(each => each.PaidAmount > 0))
        {
            throw Problem.Conflict("title_has_settlements", "O título " + title.Code + " tem baixas: estorne-as antes de cancelar.");
        }
        title.Status = "cancelled";
        title.CancelledAt = Clock.Now();
        title.CancelReason = reason;
        title.Installments.ForEach(each => each.Status = "cancelled");
    }

    /// <summary>
    /// Splits the total by the term (04 §11.6): each installment is its percent of the
    /// total, due its days after base; the cents left go to the first.
    /// </summary>
    public static List<Due> Split(decimal total, PaymentTerm term, DateOnly start)
    {
        var dues = new List<Due>();
        var given = 0m;
        foreach (var each in term.Installments)
        {
            // Down, so what is left is never negative
            var amount = Math.Round(total * each.Percent!.Value / 100, 2, MidpointRounding.ToZero).ToScale(2);
            dues.Add(new Due(start.AddDays(each.Days!.Value), amount));
            given += amount;
        }
        return FirstTakesTheCents(dues, total - given);
    }

    // count equal monthly installments from first; the cents left go to the first
    public static List<Due> SplitMonthly(decimal total, int count, DateOnly first)
    {
        var each = Math.Round(total / count, 2, MidpointRounding.ToZero).ToScale(2);
        var dues = Enumerable.Range(0, count).Select(i => new Due(first.AddMonths(i), each)).ToList();
        return FirstTakesTheCents(dues, total - each * count);
    }

    private static List<Due> FirstTakesTheCents(List<Due> dues, decimal left)
    {
        if (left != 0 && dues.Count > 0)
        {
            dues[0] = dues[0] with { Amount = (dues[0].Amount + left).ToScale(2) };
        }
        if (dues.Any(due => due.Amount <= 0))
        {
            throw Problem.Validation("installments", "O valor é pequeno demais para tantas parcelas.");
        }
        return dues;
    }
}
