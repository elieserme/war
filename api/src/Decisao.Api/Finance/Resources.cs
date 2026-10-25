using Decisao.Api.Stock;
using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Finance;

public sealed class CostCenterResource : Resource<CostCenter>
{
    protected override string Permission => "cost_centers";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Name"];
}

public sealed class FinancialAccountResource : Resource<FinancialAccount>
{
    protected override string Permission => "financial_accounts";

    protected override IReadOnlyList<string> SearchFields => ["Name", "BankName"];

    protected override void Routes(RouteGroupBuilder group) =>
        group.On<FinancialAccountResource>("GET", "/{id}/statement", r => r.Statement()).Produces<StatementView>()
            .ProducesNotFound();

    /// <summary>
    /// The current balance starts at the opening balance and moves with the transactions;
    /// the opening balance only changes while the account has none.
    /// </summary>
    protected override async Task Validate(FinancialAccount entity, FinancialAccount? existing)
    {
        if (entity.StoreId is { } storeId && !await Db.Set<Store>().AnyAsync(s => s.Id == storeId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        entity.OpeningBalance = entity.OpeningBalance.ToScale(2);
        if (existing is null)
        {
            entity.CurrentBalance = entity.OpeningBalance;
            return;
        }
        if (entity.OpeningBalance != existing.OpeningBalance
                && await Db.Set<FinancialTransaction>().AnyAsync(t => t.AccountId == existing.Id))
        {
            throw Problem.Validation("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.");
        }
        entity.CurrentBalance = (existing.CurrentBalance + entity.OpeningBalance - existing.OpeningBalance).ToScale(2);
    }

    public sealed record StatementView(Guid AccountId, string? Name, DateOnly DateFrom, DateOnly DateTo, decimal OpeningBalance,
        decimal Credits, decimal Debits, decimal ClosingBalance, List<FinancialTransaction> Transactions);

    /// <summary>
    /// The statement of the days (the last 30 by default): the balance before them, the
    /// entries by date and the balance at the end.
    /// </summary>
    private async Task<IResult> Statement()
    {
        var id = PathId();
        var dateFrom = QueryDate("dateFrom");
        var dateTo = QueryDate("dateTo");
        await Require("financial_transactions.read");
        var account = await Find(id) ?? throw Problem.NotFound();
        var to = dateTo ?? Clock.Today();
        var from = dateFrom ?? to.AddDays(-29);
        if (from > to)
        {
            throw Problem.Validation("dateFrom", "A data inicial deve ser até a final.");
        }
        var entries = Db.Set<FinancialTransaction>().AsNoTracking().Where(t => t.AccountId == id);
        var before = await entries.Where(t => t.TransactionDate < from)
            .SumAsync(t => t.Direction == FinancialTransaction.Credit ? t.Amount : -t.Amount);
        var transactions = await entries.Where(t => t.TransactionDate >= from && t.TransactionDate <= to)
            .OrderBy(t => t.TransactionDate).ThenBy(t => t.Id).ToListAsync();
        var credits = transactions.Where(t => t.Direction == FinancialTransaction.Credit).Sum(t => t.Amount).ToScale(2);
        var debits = transactions.Where(t => t.Direction != FinancialTransaction.Credit).Sum(t => t.Amount).ToScale(2);
        var opening = (account.OpeningBalance + before).ToScale(2);
        return Core.Http.Json(new StatementView(id, account.Name, from, to, opening, credits, debits,
            (opening + credits - debits).ToScale(2), transactions));
    }
}

public sealed class FinancialCategoryResource : Resource<FinancialCategory>
{
    protected override string Permission => "financial_categories";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Name"];

    protected override void Routes(RouteGroupBuilder group) =>
        group.On<FinancialCategoryResource>("GET", "/tree", r => r.Tree()).Produces<List<Node<FinancialCategory>>>();

    // Every category, as a tree ordered by code and name
    private async Task<IResult> Tree()
    {
        await RequireAction(".read");
        var all = await Records.AsNoTracking().OrderBy(c => c.Code == null).ThenBy(c => c.Code).ThenBy(c => c.Name)
            .ToListAsync();
        return Core.Http.Json(Core.Tree.Of(await Presented(all), c => c.Id, c => c.ParentId));
    }

    // The parent has the same kind; a category is never under itself
    protected override async Task Validate(FinancialCategory entity, FinancialCategory? existing)
    {
        entity.IsSystem = existing is not null && existing.IsSystem;
        if (entity.ParentId is not { } parentId)
        {
            return;
        }
        var parent = await Records.AsNoTracking().FirstOrDefaultAsync(c => c.Id == parentId)
            ?? throw Problem.Validation("parentId", "Categoria pai não encontrada.");
        if (parent.Kind != entity.Kind)
        {
            throw Problem.Validation("parentId", "A categoria pai deve ser do mesmo tipo.");
        }
        await Core.Tree.CheckNoCycle(entity.Id, parentId,
            async id => (await Records.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id))?.ParentId, int.MaxValue);
    }

    protected override Task BeforeDelete(FinancialCategory existing) => existing.IsSystem
        ? throw Problem.Conflict("system_record", "As categorias padrão não podem ser excluídas.")
        : Task.CompletedTask;
}

/// <summary>
/// Accounts receivable and payable (04 §10). A manual title gives its installments, or a
/// paymentTermId (with firstDueDate) to split the total; it changes and is deleted only
/// while open and without settlements. The titles of sales and receipts follow them.
/// </summary>
public sealed class FinancialTitleResource : DocumentResource<FinancialTitle>
{
    public sealed class CancelRequest
    {
        [NotBlank, Size(max: 1000)]
        public string? Reason { get; set; }
    }

    protected override string Permission => "financial_titles";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Description", "DocumentNumber"];

    protected override ISet<string> ExtraParams => new HashSet<string> { "dueFrom", "dueTo", "overdue" };

    protected override string StatusOf(FinancialTitle entity) => entity.Status;

    protected override ISet<string> EditableStatuses => new HashSet<string> { "open" };

    protected override void Routes(RouteGroupBuilder group) =>
        group.On<FinancialTitleResource>("POST", "/{id}/cancel", r => r.Cancel()).AcceptsJson<CancelRequest>()
            .ProducesTransition<FinancialTitle>();

    // Titles with an installment in the dates (or overdue)
    protected override Task<IQueryable<FinancialTitle>> Extra(IQueryable<FinancialTitle> query)
    {
        var from = QueryDate("dueFrom");
        var to = QueryDate("dueTo");
        var overdue = QueryBool("overdue");
        if (from is null && to is null && !overdue)
        {
            return Task.FromResult(query);
        }
        var today = Clock.Today();
        return Task.FromResult(query.Where(t => t.Installments.Any(i => (from == null || i.DueDate >= from)
            && (to == null || i.DueDate <= to)
            && (!overdue || i.DueDate < today && (i.Status == "open" || i.Status == "partial")))));
    }

    protected override async Task KeepReadOnly(FinancialTitle entity, FinancialTitle? existing)
    {
        if (existing is not null)
        {
            if (existing.SourceType != "manual")
            {
                throw FromDocument(existing);
            }
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.SourceType = existing.SourceType;
            entity.SourceId = existing.SourceId;
            entity.CancelledAt = existing.CancelledAt;
            entity.CancelReason = existing.CancelReason;
        }
        else if (entity.Number is null)
        {
            await new FinanceService(Db).Number(entity);
            entity.Status = "open";
            entity.SourceType = "manual";
            entity.SourceId = null;
            entity.CancelledAt = null;
            entity.CancelReason = null;
        }
        entity.PaidAmount = 0.00m;
        foreach (var each in entity.Installments)
        {
            each.PaidAmount = 0.00m;
            each.InterestAmount = 0.00m;
            each.FineAmount = 0.00m;
            each.DiscountAmount = 0.00m;
            each.FeeAmount = 0.00m;
            each.Status = "open";
            each.PaidAt = null;
        }
    }

    protected override async Task ValidateDocument(FinancialTitle entity, FinancialTitle? existing)
    {
        var finance = new FinanceService(Db);
        await finance.RequireCategory(entity.CategoryId, entity.Kind == "receivable" ? "income" : "expense", "categoryId");
        if (entity.PartnerId is { } partnerId && !await Db.Set<Partner>().AnyAsync(p => p.Id == partnerId))
        {
            throw Problem.Validation("partnerId", "Parceiro não encontrado.");
        }
        if (entity.CostCenterId is { } costCenterId && !await Db.Set<CostCenter>().AnyAsync(c => c.Id == costCenterId))
        {
            throw Problem.Validation("costCenterId", "Centro de custo não encontrado.");
        }
        if (entity.StoreId is { } storeId && !await Db.Set<Store>().AnyAsync(s => s.Id == storeId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        if (existing is not null && existing.Installments.Any(each => each.PaidAmount > 0))
        {
            throw Problem.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.");
        }
        entity.CompetenceDate ??= entity.IssueDate;
        var first = entity.FirstDueDate ?? entity.IssueDate;
        var total = entity.TotalAmount!.Value;
        if (entity.PaymentTermId is { } termId)
        {
            var term = await Db.Set<PaymentTerm>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == termId)
                ?? throw Problem.Validation("paymentTermId", "Condição de pagamento não encontrada.");
            entity.Installments.Clear();
            Installments(entity, FinanceService.Split(total, term, first));
        }
        else if (entity.Installments.Count == 0)
        {
            Installments(entity, [new FinanceService.Due(first, total)]);
        }
        else
        {
            var sum = entity.Installments.Sum(each => each.Amount ?? 0);
            if (sum != total)
            {
                throw Problem.Validation("installments", $"A soma das parcelas ({Stock.StockService.Plain(sum)}) deve ser igual ao total.");
            }
            // Stable, as Java's List.sort
            var sorted = entity.Installments.OrderBy(each => each.DueDate).ToList();
            entity.Installments.Clear();
            entity.Installments.AddRange(sorted);
        }
        FinanceService.NumberInstallments(entity);
    }

    private static void Installments(FinancialTitle title, IEnumerable<FinanceService.Due> dues)
    {
        foreach (var due in dues)
        {
            title.Installments.Add(new FinancialInstallment { DueDate = due.DueDate, Amount = due.Amount });
        }
    }

    protected override async Task BeforeDelete(FinancialTitle existing)
    {
        if (existing.SourceType != "manual")
        {
            throw FromDocument(existing);
        }
        await base.BeforeDelete(existing);
        if (existing.Installments.Any(each => each.PaidAmount > 0))
        {
            throw Problem.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.");
        }
    }

    private static Problem FromDocument(FinancialTitle title) => Problem.Conflict("source_document",
        $"O título {title.Code} é de um documento ({title.SourceType}): mude o documento.");

    private async Task<IResult> Cancel()
    {
        var cancel = await Required<CancelRequest>("cancel");
        return await Transition("financial_titles.cancel", title =>
        {
            if (title.Status == "cancelled")
            {
                throw Problem.InvalidStatus(title.Status, "cancelar");
            }
            if (title.SourceType != "manual")
            {
                throw FromDocument(title);
            }
            FinanceService.Cancel(title, cancel.Reason!.Trim());
        });
    }
}

/// <summary>
/// The installments as an agenda of receivables and payables, and their settlements
/// (04 §10, §11.6). A settlement may be partial; its reversal (financial-transactions)
/// reopens the installment.
/// </summary>
public sealed class InstallmentEndpoints : ApiEndpoint
{
    public sealed record InstallmentView(Guid Id, Guid TitleId, string? TitleCode, string? Kind, string? Description,
        Guid? PartnerId, string? PartnerName, Guid? CategoryId, short InstallmentNumber, short InstallmentsCount,
        DateOnly? DueDate, decimal? Amount, decimal PaidAmount, decimal? Remaining, string Status, bool Overdue,
        DateOnly? PaidAt, Guid? PaymentMethodId, string SourceType, Guid? SourceId);

    public sealed class Settle
    {
        [NotNull]
        public Guid? AccountId { get; set; }

        public Guid? PaymentMethodId { get; set; }

        public DateOnly? PaidAt { get; set; }

        [DecimalMin("0", false), Digits(13, 2)]
        public decimal? Amount { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Interest { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Fine { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Discount { get; set; }
    }

    public sealed class BatchItem
    {
        [NotNull]
        public Guid? InstallmentId { get; set; }

        [DecimalMin("0", false), Digits(13, 2)]
        public decimal? Amount { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Interest { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Fine { get; set; }

        [DecimalMin("0"), Digits(13, 2)]
        public decimal? Discount { get; set; }
    }

    // Every item in the same account, method and date; all or none
    public sealed class SettleBatch
    {
        [NotNull]
        public Guid? AccountId { get; set; }

        public Guid? PaymentMethodId { get; set; }

        public DateOnly? PaidAt { get; set; }

        [NotEmpty, Size(max: 200), Valid(ElementsNotNull = true)]
        public List<BatchItem?>? Items { get; set; }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/financial-installments").WithTags("FinancialInstallment");
        group.On<InstallmentEndpoints>("GET", "/", e => e.List()).ProducesPage<InstallmentView>();
        group.On<InstallmentEndpoints>("POST", "/settle-batch", e => e.SettleMany()).AcceptsJson<SettleBatch>()
            .Produces<List<InstallmentView>>().ProducesNotFound().ProducesConflict();
        group.On<InstallmentEndpoints>("GET", "/{id}", e => e.One()).Produces<InstallmentView>().ProducesNotFound();
        group.On<InstallmentEndpoints>("POST", "/{id}/settle", e => e.SettleOne()).AcceptsJson<Settle>()
            .ProducesTransition<InstallmentView>();
    }

    private sealed class Row
    {
        public required FinancialTitle T { get; init; }
        public required FinancialInstallment I { get; init; }
        public string? PartnerName { get; init; }
    }

    private IQueryable<Row> Rows() =>
        from t in Db.Set<FinancialTitle>().AsNoTracking().IgnoreAutoIncludes()
        from i in t.Installments
        join p in Db.Set<Partner>() on t.PartnerId equals p.Id into partners
        from p in partners.DefaultIfEmpty()
        select new Row { T = t, I = i, PartnerName = p.Name };

    private static InstallmentView View(Row row) => new(row.I.Id, row.T.Id, row.T.Code, row.T.Kind, row.T.Description,
        row.T.PartnerId, row.PartnerName, row.T.CategoryId, row.I.InstallmentNumber, row.I.InstallmentsCount, row.I.DueDate,
        row.I.Amount, row.I.PaidAmount, row.I.Remaining, row.I.Status, row.I.Overdue, row.I.PaidAt, row.I.PaymentMethodId,
        row.T.SourceType, row.T.SourceId);

    // Installments by due date
    private async Task<IResult> List()
    {
        await Require("financial_titles.read");
        var (page, size) = Pages.Of(Http.Request);
        var kind = Query("kind");
        var status = Query("status");
        var partnerId = QueryGuid("partnerId");
        var categoryId = QueryGuid("categoryId");
        var dueFrom = QueryDate("dueFrom");
        var dueTo = QueryDate("dueTo");
        var overdue = QueryBool("overdue");
        var sourceType = Query("sourceType");
        var q = Query("q");
        var rows = Rows();
        if (kind is not null) rows = rows.Where(r => r.T.Kind == kind);
        if (status is not null) rows = rows.Where(r => r.I.Status == status);
        if (partnerId is not null) rows = rows.Where(r => r.T.PartnerId == partnerId);
        if (categoryId is not null) rows = rows.Where(r => r.T.CategoryId == categoryId);
        if (dueFrom is not null) rows = rows.Where(r => r.I.DueDate >= dueFrom);
        if (dueTo is not null) rows = rows.Where(r => r.I.DueDate <= dueTo);
        if (sourceType is not null) rows = rows.Where(r => r.T.SourceType == sourceType);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var like = "%" + q.Trim().ToLowerInvariant() + "%";
            rows = rows.Where(r => EF.Functions.Like(r.T.Code!.ToLower(), like) || EF.Functions.Like(r.T.Description!.ToLower(), like)
                || EF.Functions.Like(r.PartnerName!.ToLower(), like));
        }
        if (overdue)
        {
            var today = Clock.Today();
            rows = rows.Where(r => r.I.DueDate < today && (r.I.Status == "open" || r.I.Status == "partial"));
        }
        var total = await rows.LongCountAsync();
        var items = await rows.OrderBy(r => r.I.DueDate).ThenBy(r => r.T.Number).ThenBy(r => r.I.InstallmentNumber)
            .Skip(page * size).Take(size).ToListAsync();
        return Pages.Response(Http, items.Select(View), page, size, total);
    }

    private async Task<IResult> One()
    {
        var id = PathId();
        await Require("financial_titles.read");
        return Core.Http.Json(await Get(id));
    }

    private async Task<IResult> SettleOne()
    {
        var id = PathId();
        var settle = await Required<Settle>("settle");
        await Require("financial_titles.settle");
        await InTransaction(() => SettleInstallment(id, new FinanceService.Settlement(settle.AccountId, settle.PaymentMethodId,
            settle.PaidAt, settle.Amount, settle.Interest, settle.Fine, settle.Discount, null), ""));
        Db.ChangeTracker.Clear();
        return Core.Http.Json(await Get(id));
    }

    private async Task<IResult> SettleMany()
    {
        var batch = await Required<SettleBatch>("batch");
        await Require("financial_titles.settle");
        var items = batch.Items!;
        await InTransaction(async () =>
        {
            // Locks in id order, as the stock does
            foreach (var i in Enumerable.Range(0, items.Count).OrderBy(i => items[i]!.InstallmentId))
            {
                var item = items[i]!;
                await SettleInstallment(item.InstallmentId!.Value, new FinanceService.Settlement(batch.AccountId,
                    batch.PaymentMethodId, batch.PaidAt, item.Amount, item.Interest, item.Fine, item.Discount, null), $"items[{i}].");
            }
        });
        Db.ChangeTracker.Clear();
        var views = new List<InstallmentView>();
        foreach (var item in items)
        {
            views.Add(await Get(item!.InstallmentId!.Value));
        }
        return Core.Http.Json(views);
    }

    private async Task SettleInstallment(Guid id, FinanceService.Settlement settlement, string field)
    {
        if (!await Db.Lock<FinancialInstallment>(id))
        {
            throw field.Length == 0 ? Problem.NotFound() : Problem.Validation(field + "installmentId", "Parcela não encontrada.");
        }
        var installment = await Db.Set<FinancialInstallment>().FirstAsync(i => i.Id == id);
        if (settlement.PaymentMethodId is { } methodId && !await Db.Set<PaymentMethod>().AnyAsync(m => m.Id == methodId))
        {
            throw Problem.Validation(field + "paymentMethodId", "Forma de pagamento não encontrada.");
        }
        await new FinanceService(Db).Settle(installment, settlement, field);
        // The next settlement of the batch sees this one
        await Db.SaveChangesAsync();
    }

    private async Task<InstallmentView> Get(Guid id) =>
        View(await Rows().FirstOrDefaultAsync(r => r.I.Id == id) ?? throw Problem.NotFound());
}

/// <summary>
/// The statements (04 §10): reads, entries of income or expense paid on the spot, and
/// reversals (a settlement reopens its installment).
/// </summary>
public sealed class TransactionEndpoints : ApiEndpoint
{
    public sealed class Entry
    {
        [NotNull]
        public Guid? AccountId { get; set; }

        [NotNull, Pattern("credit|debit")]
        public string? Direction { get; set; }

        [NotNull, DecimalMin("0", false), Digits(13, 2)]
        public decimal? Amount { get; set; }

        public DateOnly? TransactionDate { get; set; }

        [NotBlank, Size(max: 255)]
        public string? Description { get; set; }

        [NotNull]
        public Guid? CategoryId { get; set; }

        public Guid? CostCenterId { get; set; }

        public Guid? PartnerId { get; set; }
    }

    public sealed class ReverseRequest
    {
        [Size(max: 255)]
        public string? Description { get; set; }
    }

    private static readonly HashSet<string> CashKinds = ["transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment"];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/financial-transactions").WithTags("FinancialTransaction");
        group.On<TransactionEndpoints>("GET", "/", e => e.List()).ProducesPage<FinancialTransaction>();
        group.On<TransactionEndpoints>("GET", "/{id}", e => e.One()).Produces<FinancialTransaction>().ProducesNotFound();
        group.On<TransactionEndpoints>("POST", "/", e => e.Create()).AcceptsJson<Entry>()
            .Produces<FinancialTransaction>(StatusCodes.Status201Created);
        group.On<TransactionEndpoints>("POST", "/{id}/reverse", e => e.Reverse()).AcceptsJson<ReverseRequest>()
            .ProducesTransition<FinancialTransaction>();
    }

    // Entries, newest first
    private async Task<IResult> List()
    {
        await Require("financial_transactions.read");
        var (page, size) = Pages.Of(Http.Request);
        var accountId = QueryGuid("accountId");
        var direction = Query("direction");
        var kind = Query("kind");
        var categoryId = QueryGuid("categoryId");
        var cashSessionId = QueryGuid("cashSessionId");
        var dateFrom = QueryDate("dateFrom");
        var dateTo = QueryDate("dateTo");
        var rows = Db.Set<FinancialTransaction>().AsNoTracking();
        if (accountId is not null) rows = rows.Where(t => t.AccountId == accountId);
        if (direction is not null) rows = rows.Where(t => t.Direction == direction);
        if (kind is not null) rows = rows.Where(t => t.Kind == kind);
        if (categoryId is not null) rows = rows.Where(t => t.CategoryId == categoryId);
        if (cashSessionId is not null) rows = rows.Where(t => t.CashSessionId == cashSessionId);
        if (dateFrom is not null) rows = rows.Where(t => t.TransactionDate >= dateFrom);
        if (dateTo is not null) rows = rows.Where(t => t.TransactionDate <= dateTo);
        var total = await rows.LongCountAsync();
        var items = await rows.OrderByDescending(t => t.TransactionDate).ThenByDescending(t => t.Id)
            .Skip(page * size).Take(size).ToListAsync();
        return Pages.Response(Http, items, page, size, total);
    }

    private async Task<IResult> One()
    {
        var id = PathId();
        await Require("financial_transactions.read");
        return Core.Http.Json(await Get(id));
    }

    private async Task<FinancialTransaction> Get(Guid id) =>
        await Db.Set<FinancialTransaction>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id) ?? throw Problem.NotFound();

    // Income or expense paid on the spot
    private async Task<IResult> Create()
    {
        var entry = await Required<Entry>("entry");
        await Require("financial_transactions.create");
        var finance = new FinanceService(Db);
        var id = await InTransaction(async () =>
        {
            await finance.RequireAccount(entry.AccountId, "accountId");
            await finance.RequireCategory(entry.CategoryId, entry.Direction == "credit" ? "income" : "expense", "categoryId");
            if (entry.CostCenterId is { } costCenterId && !await Db.Set<CostCenter>().AnyAsync(c => c.Id == costCenterId))
            {
                throw Problem.Validation("costCenterId", "Centro de custo não encontrado.");
            }
            if (entry.PartnerId is { } partnerId && !await Db.Set<Partner>().AnyAsync(p => p.Id == partnerId))
            {
                throw Problem.Validation("partnerId", "Parceiro não encontrado.");
            }
            if (entry.TransactionDate is { } date && date > Clock.Today())
            {
                throw Problem.Validation("transactionDate", "A data não pode ser futura.");
            }
            var transaction = await finance.Post(new FinancialTransaction
            {
                AccountId = entry.AccountId!.Value,
                Direction = entry.Direction!,
                Amount = entry.Amount!.Value,
                TransactionDate = entry.TransactionDate ?? default,
                Description = entry.Description!.Trim(),
                CategoryId = entry.CategoryId,
                CostCenterId = entry.CostCenterId,
                PartnerId = entry.PartnerId,
                Kind = "manual",
            });
            return transaction.Id;
        });
        var location = $"{Http.Request.Scheme}://{Http.Request.Host}{Http.Request.PathBase}{Http.Request.Path.Value!.TrimEnd('/')}/{id}";
        return Core.Http.Created(Http, await Get(id), location);
    }

    // Transfers are reversed by deleting them, and the cash session by its own actions
    private async Task<IResult> Reverse()
    {
        var id = PathId();
        var reverse = await Body<ReverseRequest>(required: false, "reverse");
        await Require("financial_transactions.reverse");
        var reversal = await InTransaction(async () =>
        {
            if (!await Db.Lock<FinancialTransaction>(id))
            {
                throw Problem.NotFound();
            }
            var original = await Db.Set<FinancialTransaction>().FirstAsync(t => t.Id == id);
            if (CashKinds.Contains(original.Kind))
            {
                throw Problem.Conflict("not_reversible", original.Kind == "transfer"
                    ? "Exclua a transferência para estorná-la."
                    : "Lançamentos do caixa não são estornados aqui.");
            }
            var description = string.IsNullOrWhiteSpace(reverse?.Description) ? null : reverse.Description.Trim();
            return (await new FinanceService(Db).Reverse(original, description)).Id;
        });
        return Core.Http.Json(await Get(reversal));
    }
}

/// <summary>
/// Transfers between accounts (04 §10): creating one posts the debit and the credit;
/// deleting it reverses both. A transfer is not changed: delete it and make another.
/// </summary>
public sealed class FinancialTransferResource : Resource<FinancialTransfer>
{
    protected override string Permission => "financial_transfers";

    protected override IReadOnlyList<string> SearchFields => ["Description"];

    protected override async Task Validate(FinancialTransfer entity, FinancialTransfer? existing)
    {
        if (existing is not null)
        {
            throw Problem.Conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.");
        }
        var finance = new FinanceService(Db);
        await finance.RequireAccount(entity.FromAccountId, "fromAccountId");
        await finance.RequireAccount(entity.ToAccountId, "toAccountId");
        if (entity.FromAccountId == entity.ToAccountId)
        {
            throw Problem.Validation("toAccountId", "O destino deve ser outra conta.");
        }
        if (entity.TransferDate > Clock.Today())
        {
            throw Problem.Validation("transferDate", "A data não pode ser futura.");
        }
    }

    protected override async Task AfterCreate(FinancialTransfer entity)
    {
        if (entity.Id == Guid.Empty)
        {
            entity.Id = Ids.New();
        }
        var description = string.IsNullOrWhiteSpace(entity.Description) ? "Transferência" : entity.Description.Trim();
        var finance = new FinanceService(Db);
        foreach (var (accountId, direction) in new[]
        {
            (entity.FromAccountId!.Value, FinancialTransaction.Debit),
            (entity.ToAccountId!.Value, FinancialTransaction.Credit),
        })
        {
            await finance.Post(new FinancialTransaction
            {
                AccountId = accountId,
                Direction = direction,
                Amount = entity.Amount!.Value,
                TransactionDate = entity.TransferDate,
                Description = description,
                TransferId = entity.Id,
                Kind = "transfer",
            });
        }
    }

    protected override async Task BeforeDelete(FinancialTransfer existing)
    {
        var finance = new FinanceService(Db);
        var transactions = await Db.Set<FinancialTransaction>()
            .Where(t => t.TransferId == existing.Id && t.Kind == "transfer" && t.ReversedAt == null).OrderBy(t => t.Id).ToListAsync();
        foreach (var transaction in transactions)
        {
            await finance.Reverse(transaction, null);
        }
    }
}
