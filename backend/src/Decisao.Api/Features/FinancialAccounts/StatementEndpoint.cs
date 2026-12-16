using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.FinancialTransactions;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.FinancialAccounts;

/// <summary>The statement of the days: the balance before them, the entries by date and the balance at the end</summary>
public sealed record StatementResponse(
    Guid AccountId, string Name, DateOnly DateFrom, DateOnly DateTo,
    [property: Scale(2)] decimal OpeningBalance,
    [property: Scale(2)] decimal Credits,
    [property: Scale(2)] decimal Debits,
    [property: Scale(2)] decimal ClosingBalance,
    IReadOnlyList<TransactionResponse> Transactions);

/// <summary>GET /v1/financial-accounts/{id}/statement?dateFrom&amp;dateTo: the last 30 days by default</summary>
public sealed class StatementEndpoint(AppDbContext db) : Endpoint<RecordPath, StatementResponse>
{
    public override void Configure()
    {
        Get("/v1/financial-accounts/{recordId}/statement");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var parameters = QueryParams.Of(HttpContext.Request);
        var dateFrom = parameters.Date("dateFrom");
        var dateTo = parameters.Date("dateTo");
        await this.Caller("financial_transactions.read");
        var to = dateTo ?? Clock.Today();
        var from = dateFrom ?? to.AddDays(-29);
        var account = await db.Sql.Find<Domain.Entities.FinancialAccount>(id, ct)
            ?? throw Problem.NotFound().ToException();
        if (from > to)
        {
            throw Problem.Invalid("dateFrom", "A data inicial deve ser até a final.").ToException();
        }
        var before = await db.Sql.Scalar<decimal>($"""
            select coalesce(sum(case when direction = {Ledger.Credit} then amount else -amount end), 0) from financial_transaction
            where tenant_id = {db.CurrentTenantId} and account_id = {id} and transaction_date < {from}
            """, ct);
        var list = await db.Sql.List<Domain.Entities.FinancialTransaction>(
            $"t.account_id = {id} and t.transaction_date >= {from} and t.transaction_date <= {to}", "t.transaction_date, t.id", ct);
        var credits = list.Where(t => t.Direction == Ledger.Credit).Sum(t => t.Amount);
        var debits = list.Where(t => t.Direction != Ledger.Credit).Sum(t => t.Amount);
        var opening = Ledger.Round(account.OpeningBalance + before);
        await Send.OkAsync(new StatementResponse(id, account.Name, from, to, opening, credits, debits, opening + credits - debits,
            list.Select(TransactionResponse.Of).ToList()), ct);
    }
}
