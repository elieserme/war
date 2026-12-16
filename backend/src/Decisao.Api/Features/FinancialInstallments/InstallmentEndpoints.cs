using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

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

    /// <summary>The from of the installments with their titles and partners (i, t, p), of the company, where the condition (on them) holds</summary>
    public static SqlText From(Sql sql) => new SqlText(" from financial_installment i join financial_title t on t.tenant_id = i.tenant_id"
        + " and t.id = i.title_id left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id where i.tenant_id = ").Value(sql.TenantId);

    /// <summary>The rows of the from (and what follows it)</summary>
    public static Task<List<Row>> Rows(Sql sql, SqlText from, CancellationToken ct)
    {
        var (installments, titles) = (Table<FinancialInstallment>.Map, Table<FinancialTitle>.Map);
        return sql.Rows(new SqlText("select p.name, " + installments.Select("i") + ", " + titles.Select("t")).Also(x => Crud.Append(x, from)),
            r => new Row
            {
                PartnerName = r.IsDBNull(0) ? null : r.GetString(0), I = installments.Read(r, 1), T = titles.Read(r, 1 + installments.Width),
            }, ct);
    }

    public static InstallmentResponse View(Row r, DateOnly today) => new(r.I.Id, r.T.Id, r.T.Code, r.T.Kind, r.T.Description,
        r.T.PartnerId, r.PartnerName, r.T.CategoryId, r.I.InstallmentNumber, r.I.InstallmentsCount, r.I.DueDate, r.I.Amount,
        r.I.PaidAmount, r.I.Amount - r.I.PaidAmount, r.I.Status, r.I.Status is "open" or "partial" && r.I.DueDate < today, r.I.PaidAt,
        r.I.PaymentMethodId, r.T.SourceType, r.T.SourceId);

    public static async Task<InstallmentResponse> One(AppDbContext db, Guid id, CancellationToken ct)
    {
        var row = (await Rows(db.Sql, From(db.Sql).Append($" and i.id = {id}"), ct)).FirstOrDefault() ?? throw Problem.NotFound().ToException();
        return View(row, Clock.Today());
    }

    /// <summary>Settles the installment in the write; field prefixes the errors of a batch item</summary>
    public static async Task Settle(AppDbContext db, Ledger ledger, Guid id, Settlement s, string field)
    {
        var locked = await ledger.FindTitleOf(id) ?? throw (field.Length == 0
            ? Problem.NotFound()
            : Problem.Invalid(field + "installmentId", "Parcela não encontrada.")).ToException();
        if (s.PaymentMethod is { } method && !await db.Sql.Exists<Domain.Entities.PaymentMethod>($"t.id = {method}"))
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
        var sql = db.Sql;
        var query = Installments.From(sql);
        if (parameters.Get("kind") is { Length: > 0 } kind)
        {
            query.Append($" and t.kind = {kind}");
        }
        if (parameters.Get("status") is { Length: > 0 } status)
        {
            query.Append($" and i.status = {status}");
        }
        if (parameters.Get("sourceType") is { Length: > 0 } source)
        {
            query.Append($" and t.source_type = {source}");
        }
        if (partner is { } p)
        {
            query.Append($" and t.partner_id = {p}");
        }
        if (category is { } c)
        {
            query.Append($" and t.category_id = {c}");
        }
        if (from is { } f)
        {
            query.Append($" and i.due_date >= {f}");
        }
        if (to is { } t)
        {
            query.Append($" and i.due_date <= {t}");
        }
        if (parameters.Get("q")?.Trim() is { Length: > 0 } text)
        {
            var pattern = query.Param("%" + ListQuery.EscapeLike(text) + "%");
            query.Push(" and (" + string.Join(" or ", new[] { "t.code", "t.description", "p.name" }.Select(c => ListQuery.Searched(c, pattern))) + ")");
        }
        if (parameters.Flag("overdue"))
        {
            query.Append($" and i.due_date < {today} and i.status in ('open', 'partial')");
        }
        var total = await sql.Scalar<long>(new SqlText("select count(*)").Also(x => Crud.Append(x, query)), ct);
        var rows = await Installments.Rows(sql, query.Push(" order by i.due_date, t.number, i.installment_number limit ").Value(size)
            .Push(" offset ").Value(page * size), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(rows.Select(r => Installments.View(r, today)).ToList(), ct);
    }
}

public sealed class GetInstallment(AppDbContext db) : Endpoint<RecordPath, InstallmentResponse>
{
    public override void Configure()
    {
        Get("/v1/financial-installments/{recordId}");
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
