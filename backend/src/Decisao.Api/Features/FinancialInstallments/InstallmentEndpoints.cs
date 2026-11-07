using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.FinancialInstallments;

/// <summary>The installments with their title and partner, as the agenda shows them</summary>
public static class Installments
{
    public sealed class Row
    {
        public required FinancialInstallment I { get; init; }
        public required FinancialTitle T { get; init; }
        public string? PartnerName { get; init; }
    }

    public static IQueryable<Row> Query(AppDbContext db) =>
        from i in db.FinancialInstallments.AsNoTracking()
        join t in db.FinancialTitles.AsNoTracking() on i.TitleId equals t.Id
        join p in db.Partners.AsNoTracking() on t.PartnerId equals p.Id into partners
        from p in partners.DefaultIfEmpty()
        select new Row { I = i, T = t, PartnerName = p == null ? null : p.Name };

    public static InstallmentResponse View(Row r, DateOnly today) => new(r.I.Id, r.T.Id, r.T.Code, r.T.Kind, r.T.Description,
        r.T.PartnerId, r.PartnerName, r.T.CategoryId, r.I.InstallmentNumber, r.I.InstallmentsCount, r.I.DueDate, r.I.Amount,
        r.I.PaidAmount, r.I.Amount - r.I.PaidAmount, r.I.Status, r.I.Status is "open" or "partial" && r.I.DueDate < today, r.I.PaidAt,
        r.I.PaymentMethodId, r.T.SourceType, r.T.SourceId);

    public static async Task<InstallmentResponse> One(AppDbContext db, Guid id, CancellationToken ct)
    {
        var row = await Query(db).FirstOrDefaultAsync(r => r.I.Id == id, ct) ?? throw Problem.NotFound().ToException();
        return View(row, Clock.Today());
    }

    /// <summary>Settles the installment in the write; field prefixes the errors of a batch item</summary>
    public static async Task Settle(AppDbContext db, Ledger ledger, Guid id, Settlement s, string field)
    {
        var locked = await ledger.FindTitleOf(id) ?? throw (field.Length == 0
            ? Problem.NotFound()
            : Problem.Invalid(field + "installmentId", "Parcela não encontrada.")).ToException();
        if (s.PaymentMethod is { } method && !await db.PaymentMethods.AnyAsync(m => m.Id == method))
        {
            throw Problem.Invalid(field + "paymentMethodId", "Forma de pagamento não encontrada.").ToException();
        }
        await ledger.Settle(locked, s, field);
        await ledger.Write(locked);
    }
}

/// <summary>GET /v1/financial-installments: the installments by due date</summary>
public sealed class ListInstallments(AppDbContext db) : EndpointWithoutRequest<List<InstallmentResponse>>
{
    public override void Configure()
    {
        Get("/v1/financial-installments");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("financial_titles.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var partner = parameters.Uuid("partnerId");
        var category = parameters.Uuid("categoryId");
        var from = parameters.Date("dueFrom");
        var to = parameters.Date("dueTo");
        var today = Clock.Today();
        var query = Installments.Query(db);
        if (parameters.Get("kind") is { Length: > 0 } kind)
        {
            query = query.Where(r => r.T.Kind == kind);
        }
        if (parameters.Get("status") is { Length: > 0 } status)
        {
            query = query.Where(r => r.I.Status == status);
        }
        if (parameters.Get("sourceType") is { Length: > 0 } source)
        {
            query = query.Where(r => r.T.SourceType == source);
        }
        if (partner is { } p)
        {
            query = query.Where(r => r.T.PartnerId == p);
        }
        if (category is { } c)
        {
            query = query.Where(r => r.T.CategoryId == c);
        }
        if (from is { } f)
        {
            query = query.Where(r => r.I.DueDate >= f);
        }
        if (to is { } t)
        {
            query = query.Where(r => r.I.DueDate <= t);
        }
        if (parameters.Get("q")?.Trim() is { Length: > 0 } text)
        {
            var pattern = "%" + ListQuery.EscapeLike(text) + "%";
            query = query.Where(r =>
                EF.Functions.Like(AppDbContext.SearchText(r.T.Code), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.T.Description), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.PartnerName), AppDbContext.SearchText(pattern), "!"));
        }
        if (parameters.Flag("overdue"))
        {
            query = query.Where(r => r.I.DueDate < today && (r.I.Status == "open" || r.I.Status == "partial"));
        }
        var total = await query.LongCountAsync(ct);
        var rows = await query.OrderBy(r => r.I.DueDate).ThenBy(r => r.T.Number).ThenBy(r => r.I.InstallmentNumber)
            .Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(rows.Select(r => Installments.View(r, today)).ToList(), ct);
    }
}

public sealed class GetInstallment(AppDbContext db) : Endpoint<RecordPath, InstallmentResponse>
{
    public override void Configure()
    {
        Get("/v1/financial-installments/{recordId}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        await this.Caller("financial_titles.read");
        await Send.OkAsync(await Installments.One(db, Ids.FromPath(path.RecordId), ct), ct);
    }
}

/// <summary>POST /v1/financial-installments/{id}/settle</summary>
public sealed class SettleInstallment(AppDbContext db, Writes writes, Ledger ledger) : Endpoint<SettleRequest, InstallmentResponse>
{
    public override void Configure()
    {
        Post("/v1/financial-installments/{recordId}/settle");
        AllowAnonymous();
    }

    public override async Task HandleAsync(SettleRequest r, CancellationToken ct)
    {
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        var caller = await this.Caller("financial_titles.settle");
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Installments.Settle(db, ledger, id,
                new Settlement(r.AccountId, r.PaymentMethodId, null, r.PaidAt, r.Amount, r.Interest, r.Fine, r.Discount), "");
            await write.Commit(ct);
        }
        await Send.OkAsync(await Installments.One(db, id, ct), ct);
    }
}

/// <summary>POST /v1/financial-installments/settle-batch: all the items or none</summary>
public sealed class SettleBatch(AppDbContext db, Writes writes, Ledger ledger) : Endpoint<SettleBatchRequest, List<InstallmentResponse>>
{
    public override void Configure()
    {
        Post("/v1/financial-installments/settle-batch");
        AllowAnonymous();
    }

    public override async Task HandleAsync(SettleBatchRequest b, CancellationToken ct)
    {
        var caller = await this.Caller("financial_titles.settle");
        var items = b.Items!.Select(i => i!).ToList();
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            // Locks in id order, as the stock does
            foreach (var i in Enumerable.Range(0, items.Count).OrderBy(i => items[i].InstallmentId!.Value.ToString()))
            {
                var item = items[i];
                await Installments.Settle(db, ledger, item.InstallmentId!.Value,
                    new Settlement(b.AccountId, b.PaymentMethodId, null, b.PaidAt, item.Amount, item.Interest, item.Fine, item.Discount),
                    $"items[{i}].");
            }
            await write.Commit(ct);
        }
        var views = new List<InstallmentResponse>();
        foreach (var item in items)
        {
            views.Add(await Installments.One(db, item.InstallmentId!.Value, ct));
        }
        await Send.OkAsync(views, ct);
    }
}
