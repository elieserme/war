using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.FinancialTitles;
using Decisao.Api.Features.PaymentTerms;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Finance;

/// <summary>An installment to be: its due date and amount</summary>
public sealed record Due(DateOnly DueDate, decimal Amount);

/// <summary>A settlement of an installment: Amount is the principal (null = what is left)</summary>
public sealed record Settlement(Guid? Account, Guid? PaymentMethod, Guid? CashSession, DateOnly? PaidAt, decimal? Amount,
    decimal? Interest, decimal? Fine, decimal? Discount);

/// <summary>What a document (a sale, a purchase receipt) says of its title</summary>
public sealed record NewTitle(string Kind, Guid? Partner, string Description, Guid? Category, Guid? Store, string SourceType,
    Guid SourceId, IReadOnlyList<Due> Dues, Guid? PaymentMethod, string? DocumentNumber);

/// <summary>A title locked for a change, the index of one of its installments and the title as it was</summary>
public sealed record LockedTitle(FinancialTitle Title, int At, string Before)
{
    public FinancialInstallment Row => Title.Installments[At];
}

/// <summary>
/// The only way money moves (04 §11.6): every entry locks its account until the commit, keeps
/// its current balance and records the balance after it. Titles, installments and their
/// settlements and reversals are kept here too, through the title, so its history has every
/// change.
/// </summary>
public sealed class Ledger(AppDbContext db, AuditTrail trail)
{
    public const string Credit = "credit";
    public const string Debit = "debit";

    // Codes of the seeded chart of accounts (02 §11)
    public const string SalesCategory = "1.01";
    public const string ServicesCategory = "1.02";
    public const string PurchasesCategory = "2.01";
    public const string CardFeesCategory = "2.11";

    /// <summary>Two places, half away from zero</summary>
    public static decimal Round(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    private static decimal Truncate(decimal d) => Math.Truncate(d * 100) / 100;

    /// <summary>The decimal without trailing zeros (60.00 is 60), as the messages show it</summary>
    public static string Plain(decimal d) => d.ToString("0.############################", CultureInfo.InvariantCulture);

    private static ProblemException Invalid(string field, string message) => Problem.Invalid(field, message).ToException();

    public static FinancialTransaction NewTransaction(Guid account, string direction, decimal amount, string kind, string description) =>
        new() { AccountId = account, Direction = direction, Amount = amount, Kind = kind, Description = description };

    public static decimal Signed(FinancialTransaction t) => t.Direction == Credit ? t.Amount : -t.Amount;

    /// <summary>422 on field unless the account exists and is active</summary>
    public async Task RequireAccount(Guid? id, string field)
    {
        var active = id is null ? null : (await db.Sql.Find<FinancialAccount>(id.Value))?.Active;
        if (active is null)
        {
            throw Invalid(field, "Conta financeira não encontrada.");
        }
        if (active == false)
        {
            throw Invalid(field, "A conta financeira está inativa.");
        }
    }

    /// <summary>422 on field unless the category exists and, when kind is given, is of it</summary>
    public async Task RequireCategory(Guid? id, string? kind, string field)
    {
        var found = id is null ? null : (await db.Sql.Find<FinancialCategory>(id.Value))?.Kind;
        if (found is null)
        {
            throw Invalid(field, "Categoria financeira não encontrada.");
        }
        if (kind is not null && found != kind)
        {
            throw Invalid(field, kind == "income" ? "Informe uma categoria de receita." : "Informe uma categoria de despesa.");
        }
    }

    /// <summary>A category of the seed by its code; null when the company removed or recoded it</summary>
    public async Task<Guid?> CategoryByCode(string code) => (await db.Sql.First<FinancialCategory>($"t.code = {code}", "t.id"))?.Id;

    /// <summary>Posts the entry on its account: locks the account, moves its current balance and records the balance after</summary>
    public async Task<FinancialTransaction> Post(FinancialTransaction t)
    {
        if (t.Amount <= 0)
        {
            throw Invalid("amount", "O valor deve ser maior que zero.");
        }
        var account = (await db.Sql.List<FinancialAccount>(db.Sql.From<FinancialAccount>($"t.id = {t.AccountId}").Push(" for update")))
            .FirstOrDefault() ?? throw Invalid("accountId", "Conta financeira não encontrada.");
        t.Amount = Round(t.Amount);
        t.BalanceAfter = Round(account.CurrentBalance + Signed(t));
        account.CurrentBalance = t.BalanceAfter;
        t.Id = Ids.New();
        t.CreatedAt = Clock.Now();
        t.CreatedBy = db.Tenant.ActorId;
        if (t.TransactionDate == default)
        {
            t.TransactionDate = Clock.Today();
        }
        await db.Sql.Update(account);
        await db.Sql.Insert(t);
        return t;
    }

    /// <summary>The entry, locked until the commit; null when there is none</summary>
    public async Task<FinancialTransaction?> LockTransaction(Guid id) =>
        (await db.Sql.List<FinancialTransaction>(db.Sql.From<FinancialTransaction>($"t.id = {id}").Push(" for update"))).FirstOrDefault();

    /// <summary>Posts the opposite entry (kind reversal), once; a settlement reopens its installment</summary>
    public async Task<FinancialTransaction> Reverse(FinancialTransaction original, string description)
    {
        if (original.Kind == "reversal")
        {
            throw Problem.Conflict("not_reversible", "Um estorno não é estornado.").ToException();
        }
        if (original.ReversedAt is not null)
        {
            throw Problem.Conflict("already_reversed", "Este lançamento já foi estornado.").ToException();
        }
        var reversal = NewTransaction(original.AccountId, original.Direction == Credit ? Debit : Credit, original.Amount, "reversal",
            description.Length == 0 ? "Estorno: " + original.Description : description);
        reversal.CategoryId = original.CategoryId;
        reversal.CostCenterId = original.CostCenterId;
        reversal.PartnerId = original.PartnerId;
        reversal.InstallmentId = original.InstallmentId;
        reversal.TransferId = original.TransferId;
        reversal.CashSessionId = original.CashSessionId;
        reversal.ReversalOf = original.Id;
        reversal = await Post(reversal);
        original.ReversedAt = Clock.Now();
        await db.Sql.Update(original);
        if (original is { InstallmentId: { } installment, Kind: "settlement" })
        {
            var locked = await FindTitleOf(installment) ?? throw Problem.NotFound().ToException();
            var row = locked.Row;
            row.PaidAmount = Round(row.PaidAmount - (original.PrincipalAmount ?? 0));
            row.InterestAmount = Round(row.InterestAmount - (original.InterestAmount ?? 0));
            row.FineAmount = Round(row.FineAmount - (original.FineAmount ?? 0));
            row.DiscountAmount = Round(row.DiscountAmount - (original.DiscountAmount ?? 0));
            if (row.Status != "cancelled")
            {
                row.Status = row.PaidAmount == 0 ? "open" : "partial";
            }
            if (row.PaidAmount == 0)
            {
                row.PaidAt = null;
            }
            Refresh(locked.Title);
            await Write(locked);
        }
        return reversal;
    }

    /// <summary>The title of the installment, locked, with the index of the installment; null when the company has no such installment</summary>
    public async Task<LockedTitle?> FindTitleOf(Guid installment)
    {
        var titleId = (await db.Sql.Find<FinancialInstallment>(installment))?.TitleId;
        if (titleId is null)
        {
            return null;
        }
        var title = await LockTitle(titleId.Value);
        if (title is null)
        {
            return null;
        }
        return new LockedTitle(title, title.Installments.FindIndex(i => i.Id == installment), Crud.Json(FinancialTitleResource.Snap(title)));
    }

    /// <summary>The title with its installments in order, locked until the commit; null when there is none</summary>
    public async Task<FinancialTitle?> LockTitle(Guid id)
    {
        var title = (await db.Sql.List<FinancialTitle>(db.Sql.From<FinancialTitle>($"t.id = {id}").Push(" for update"))).FirstOrDefault();
        if (title is not null)
        {
            await db.Sql.Children([title], t => t.Installments, nameof(FinancialInstallment.TitleId), i => i.TitleId,
                "t.installment_number, t.id");
        }
        return title;
    }

    /// <summary>The installments by number (the order of the answer)</summary>
    public static void Order(FinancialTitle title)
    {
        var sorted = title.Installments.OrderBy(i => i.InstallmentNumber).ThenBy(i => i.Id).ToList();
        title.Installments.Clear();
        title.Installments.AddRange(sorted);
    }

    /// <summary>Saves the change of a locked title, with its history when it changed</summary>
    public async Task Write(LockedTitle locked)
    {
        var snapshot = FinancialTitleResource.Snap(locked.Title);
        if (Crud.Json(snapshot) != locked.Before)
        {
            trail.Record(FinancialTitleResource.EntityName, locked.Title.Id, RevType.Update, snapshot);
        }
        // The title and its installments as the change left them (the lock holds them)
        await db.Sql.Update(locked.Title);
        await db.Sql.UpdateMany(locked.Title.Installments);
    }

    /// <summary>
    /// Settles (part of) the installment: the principal, plus interest and fine, less the
    /// discount, enters (receivable) or leaves (payable) the account in one entry. field
    /// prefixes the errors of a batch item.
    /// </summary>
    public async Task<FinancialTransaction> Settle(LockedTitle locked, Settlement s, string field)
    {
        var title = locked.Title;
        var row = locked.Row;
        if (title.Status == "cancelled" || row.Status == "cancelled")
        {
            throw Problem.Conflict("invalid_status", $"O título {title.Code} está cancelado.").ToException();
        }
        if (row.Status == "paid")
        {
            throw Problem.Conflict("invalid_status", "A parcela já está paga.").ToException();
        }
        await RequireAccount(s.Account, field + "accountId");
        var remaining = row.Amount - row.PaidAmount;
        var principal = s.Amount ?? remaining;
        decimal interest = s.Interest ?? 0, fine = s.Fine ?? 0, discount = s.Discount ?? 0;
        if (principal <= 0 || principal > remaining)
        {
            throw Invalid(field + "amount", $"O valor deve ser maior que zero e até {Plain(remaining)}.");
        }
        var paid = principal + interest + fine - discount;
        if (paid <= 0)
        {
            throw Invalid(field + "discount", "O desconto deve ser menor que o valor da baixa.");
        }
        var today = Clock.Today();
        var paidAt = s.PaidAt ?? today;
        if (paidAt > today)
        {
            throw Invalid(field + "paidAt", "A data da baixa não pode ser futura.");
        }
        var t = NewTransaction(s.Account!.Value, title.Kind == "receivable" ? Credit : Debit, paid, "settlement",
            $"{title.Description} ({row.InstallmentNumber}/{row.InstallmentsCount})");
        t.TransactionDate = paidAt;
        t.CategoryId = title.CategoryId;
        t.CostCenterId = title.CostCenterId;
        t.PartnerId = title.PartnerId;
        t.InstallmentId = row.Id;
        t.PrincipalAmount = Round(principal);
        t.InterestAmount = Round(interest);
        t.FineAmount = Round(fine);
        t.DiscountAmount = Round(discount);
        t.CashSessionId = s.CashSession;
        t = await Post(t);
        row.PaidAmount = Round(row.PaidAmount + principal);
        row.InterestAmount = Round(row.InterestAmount + interest);
        row.FineAmount = Round(row.FineAmount + fine);
        row.DiscountAmount = Round(row.DiscountAmount + discount);
        row.Status = row.PaidAmount >= row.Amount ? "paid" : "partial";
        row.PaidAt = paidAt;
        if (s.PaymentMethod is { } method)
        {
            row.PaymentMethodId = method;
        }
        Refresh(title);
        return t;
    }

    /// <summary>The status of the title follows its installments</summary>
    public static void Refresh(FinancialTitle title)
    {
        var rows = title.Installments;
        title.PaidAmount = Round(rows.Sum(r => r.PaidAmount));
        if (title.Status == "cancelled")
        {
            return;
        }
        title.Status = rows.All(r => r.Status == "paid") ? "paid" : rows.Any(r => r.PaidAmount > 0) ? "partial" : "open";
    }

    /// <summary>The installments of the title get their number and count, in their order</summary>
    public static void NumberInstallments(FinancialTitle title)
    {
        var count = (short)title.Installments.Count;
        for (var i = 0; i < count; i++)
        {
            title.Installments[i].InstallmentNumber = (short)(i + 1);
            title.Installments[i].InstallmentsCount = count;
        }
    }

    /// <summary>A new installment, open, of the due</summary>
    public static FinancialInstallment Installment(Due due, Guid? paymentMethod) => new()
    {
        Id = Ids.New(), DueDate = due.DueDate, Amount = Round(due.Amount), PaymentMethodId = paymentMethod, Status = "open",
    };

    /// <summary>Creates the title of a document with its installments (number from the sequence), in the order of the dues</summary>
    public async Task<FinancialTitle> CreateTitle(NewTitle n)
    {
        var today = Clock.Today();
        var (number, code) = await DocumentNumbers.Next(db, "financial_title");
        var title = new FinancialTitle
        {
            Id = Ids.New(), Number = number, Code = code, Kind = n.Kind, PartnerId = n.Partner, Description = n.Description,
            CategoryId = n.Category ?? Guid.Empty, StoreId = n.Store, SourceType = n.SourceType, SourceId = n.SourceId,
            TotalAmount = Round(n.Dues.Sum(d => d.Amount)), IssueDate = today, CompetenceDate = today, Status = "open",
            DocumentNumber = n.DocumentNumber,
        };
        title.Installments.AddRange(n.Dues.Select(d => Installment(d, n.PaymentMethod)));
        NumberInstallments(title);
        foreach (var row in title.Installments)
        {
            row.TitleId = title.Id;
        }
        await db.Sql.Insert(title);
        await db.Sql.InsertMany(title.Installments);
        trail.Record(FinancialTitleResource.EntityName, title.Id, RevType.Create, FinancialTitleResource.Snap(title));
        return title;
    }

    /// <summary>Cancels the title, only without settlements (reverse them first)</summary>
    public static void Cancel(FinancialTitle title, string? reason, DateTime now)
    {
        if (title.Status == "cancelled")
        {
            return;
        }
        if (title.Installments.Any(i => i.PaidAmount > 0))
        {
            throw Problem.Conflict("title_has_settlements", $"O título {title.Code} tem baixas: estorne-as antes de cancelar.").ToException();
        }
        title.Status = "cancelled";
        title.CancelledAt = now;
        title.CancelReason = reason;
        foreach (var row in title.Installments)
        {
            row.Status = "cancelled";
        }
    }

    /// <summary>
    /// The total split by the installments of a term (04 §11.6): each is its percent of the
    /// total, due its days after start; the cents left go to the first
    /// </summary>
    public static List<Due> Split(decimal total, IReadOnlyList<TermInstallment> terms, DateOnly start)
    {
        var dues = new List<Due>();
        foreach (var term in terms)
        {
            var days = term.Days is >= 0 and <= 36500 ? (int)term.Days.Value : 0;
            // Down, so what is left is never negative
            dues.Add(new Due(start.AddDays(days), Truncate(total * (term.Percent ?? 0) / 100)));
        }
        return FirstTakesTheCents(dues, total - dues.Sum(d => d.Amount));
    }

    /// <summary>The date plus n months, on the last day of a shorter month</summary>
    public static DateOnly AddMonths(DateOnly date, int n) => date.AddMonths(n);

    /// <summary>count equal monthly installments from first; the cents left go to the first</summary>
    public static List<Due> SplitMonthly(decimal total, int count, DateOnly first)
    {
        var each = Truncate(total / count);
        var dues = Enumerable.Range(0, count).Select(i => new Due(AddMonths(first, i), each)).ToList();
        return FirstTakesTheCents(dues, total - each * count);
    }

    private static List<Due> FirstTakesTheCents(List<Due> dues, decimal left)
    {
        if (left != 0 && dues.Count > 0)
        {
            dues[0] = dues[0] with { Amount = Round(dues[0].Amount + left) };
        }
        if (dues.Any(d => d.Amount <= 0))
        {
            throw Invalid("installments", "O valor é pequeno demais para tantas parcelas.");
        }
        return dues;
    }
}
