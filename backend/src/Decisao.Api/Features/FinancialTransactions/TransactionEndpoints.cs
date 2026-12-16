using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Finance;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.FinancialTransactions;

/// <summary>GET /v1/financial-transactions: the entries, newest first</summary>
public sealed class ListTransactions(AppDbContext db) : EndpointWithoutRequest<List<TransactionResponse>>
{
    public override void Configure()
    {
        Get("/v1/financial-transactions");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("financial_transactions.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var where = new SqlText("true");
        if (parameters.Uuid("accountId") is { } account)
        {
            where.Append($" and t.account_id = {account}");
        }
        if (parameters.Uuid("categoryId") is { } category)
        {
            where.Append($" and t.category_id = {category}");
        }
        if (parameters.Uuid("cashSessionId") is { } session)
        {
            where.Append($" and t.cash_session_id = {session}");
        }
        if (parameters.Get("direction") is { Length: > 0 } direction)
        {
            where.Append($" and t.direction = {direction}");
        }
        if (parameters.Get("kind") is { Length: > 0 } kind)
        {
            where.Append($" and t.kind = {kind}");
        }
        if (parameters.Date("dateFrom") is { } from)
        {
            where.Append($" and t.transaction_date >= {from}");
        }
        if (parameters.Date("dateTo") is { } to)
        {
            where.Append($" and t.transaction_date <= {to}");
        }
        var sql = db.Sql;
        var total = await sql.Scalar<long>(new SqlText("select count(*) from financial_transaction t where t.tenant_id = ").Value(sql.TenantId)
            .Push(" and ").Also(x => Crud.Append(x, where)), ct);
        var list = await sql.List<Domain.Entities.FinancialTransaction>(sql.From<Domain.Entities.FinancialTransaction>().Push(" and ")
            .Also(x => Crud.Append(x, where)).Push(" order by t.transaction_date desc, t.id desc limit ").Value(size)
            .Push(" offset ").Value(page * size), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list.Select(TransactionResponse.Of).ToList(), ct);
    }
}

public sealed class GetTransaction(AppDbContext db) : Endpoint<RecordPath, TransactionResponse>
{
    public override void Configure()
    {
        Get("/v1/financial-transactions/{recordId}");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        await this.Caller("financial_transactions.read");
        var id = Ids.FromPath(path.RecordId);
        var found = await db.Sql.Find<Domain.Entities.FinancialTransaction>(id, ct)
            ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(TransactionResponse.Of(found), ct);
    }
}

/// <summary>POST /v1/financial-transactions: an income or expense paid on the spot</summary>
public sealed class CreateTransaction(Writes writes, Ledger ledger, AppDbContext db) : Endpoint<EntryRequest, TransactionResponse>
{
    public override void Configure()
    {
        Post("/v1/financial-transactions");
    }

    public override async Task HandleAsync(EntryRequest e, CancellationToken ct)
    {
        var caller = await this.Caller("financial_transactions.create");
        Domain.Entities.FinancialTransaction posted;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await ledger.RequireAccount(e.AccountId, "accountId");
            var credit = e.Direction == Ledger.Credit;
            await ledger.RequireCategory(e.CategoryId, credit ? "income" : "expense", "categoryId");
            if (e.CostCenterId is { } center && !await db.Sql.Exists<Domain.Entities.CostCenter>($"t.id = {center}", ct))
            {
                throw Problem.Invalid("costCenterId", "Centro de custo não encontrado.").ToException();
            }
            if (e.PartnerId is { } partner && !await db.Sql.Exists<Domain.Entities.Partner>($"t.id = {partner}", ct))
            {
                throw Problem.Invalid("partnerId", "Parceiro não encontrado.").ToException();
            }
            if (e.TransactionDate > Clock.Today())
            {
                throw Problem.Invalid("transactionDate", "A data não pode ser futura.").ToException();
            }
            var t = Ledger.NewTransaction(e.AccountId!.Value, credit ? Ledger.Credit : Ledger.Debit, e.Amount!.Value, "manual",
                e.Description!.Trim());
            t.TransactionDate = e.TransactionDate ?? default;
            t.CategoryId = e.CategoryId;
            t.CostCenterId = e.CostCenterId;
            t.PartnerId = e.PartnerId;
            posted = await ledger.Post(t);
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Url(HttpContext.Request).TrimEnd('/') + "/" + posted.Id;
        await Send.ResponseAsync(TransactionResponse.Of(posted), 201, ct);
    }
}

/// <summary>
/// POST /v1/financial-transactions/{id}/reverse: the opposite entry; transfers are reversed by
/// deleting them, and the entries of a cash session by its own actions
/// </summary>
public sealed class ReverseTransaction(Writes writes, Ledger ledger) : Endpoint<ReverseRequest, TransactionResponse>
{
    private static readonly string[] CashKinds = ["transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment"];

    public override void Configure()
    {
        Post("/v1/financial-transactions/{recordId}/reverse");
    }

    public override async Task HandleAsync(ReverseRequest request, CancellationToken ct)
    {
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        var caller = await this.Caller("financial_transactions.reverse");
        Domain.Entities.FinancialTransaction reversal;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var original = await ledger.LockTransaction(id) ?? throw Problem.NotFound().ToException();
            if (CashKinds.Contains(original.Kind))
            {
                throw Problem.Conflict("not_reversible", original.Kind == "transfer"
                    ? "Exclua a transferência para estorná-la."
                    : "Lançamentos do caixa não são estornados aqui.").ToException();
            }
            reversal = await ledger.Reverse(original, request.Description?.Trim() ?? "");
            await write.Commit(ct);
        }
        await Send.OkAsync(TransactionResponse.Of(reversal), ct);
    }
}
