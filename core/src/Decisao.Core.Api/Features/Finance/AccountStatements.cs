using System.Text.Json.Nodes;
using Dapper;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    internal sealed record StatementKey(Guid TenantId, Guid CompanyUuid, Guid AccountId, DateOnly StartDate,
        CancellationToken CancellationToken);
    internal sealed record StatementOpening(string Name, decimal Balance);

    [DapperAot]
    private static Task<StatementOpening?> LoadOpeningAsync(NpgsqlConnection conn, StatementKey key) =>
        conn.QuerySingleOrDefaultAsync<StatementOpening>("""
            select a.name, a.opening_balance + coalesce((
                select sum(case when t.direction = 'credit' then t.amount else -t.amount end)
                from financial_transaction t
                where t.tenant_id = @TenantId and t.company_uuid = @CompanyUuid
                  and t.account_id = a.id and t.transaction_date < @StartDate
            ), 0) as balance
            from active_financial_account a
            where a.tenant_id = @TenantId and a.company_uuid = @CompanyUuid and a.id = @AccountId
            """, key);

    private static async Task<IResult> GetStatementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var to = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo") ?? TodayLocal();
        var from = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom") ?? to.AddDays(-29);
        if (from > to)
            throw ProblemException.Invalid("dateFrom", "A data inicial deve ser até a final.");

        var statement = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var account = await LoadOpeningAsync(conn, new StatementKey(caller.TenantId, caller.CompanyUuid, id, from, token))
                ?? throw ProblemException.NotFound();

            var txs = new List<FinancialTransactionResponse>();
            decimal credits = 0m, debits = 0m;
            await using (var tCmd = new NpgsqlCommand($"""
                select {TransactionSelectCols}
                from financial_transaction
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and account_id = $2 and transaction_date >= $3 and transaction_date <= $4
                order by transaction_date, created_at, id
                """, conn))
            {
                tCmd.Parameters.AddWithValue(caller.CompanyId);
                tCmd.Parameters.AddWithValue(id);
                tCmd.Parameters.AddWithValue(from);
                tCmd.Parameters.AddWithValue(to);
                await using var r = await tCmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                {
                    var item = ReadTransaction(r);
                    var amt = r.GetDecimal(3);
                    if (item.Direction == FinanceLedgerService.Credit) credits += amt;
                    else debits += amt;
                    txs.Add(item);
                }
            }

            var opening = FinanceLedgerService.Scale2(account.Balance);
            var closing = FinanceLedgerService.Scale2(opening + credits - debits);

            return new AccountStatementResponse(
                id, account.Name, FormatDate(from), FormatDate(to),
                Money(opening), Money(credits), Money(debits), Money(closing), [.. txs]);
        }, ct);

        return Results.Ok(statement);
    }

    private static async Task<IResult> GetFinancialCategoryTreeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_categories.read", ct);
        var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cols = "id, " + string.Join(", ", RegistersEndpoints.FinancialCategorySpec.Fields.Select(f => f.SqlColumn));
            await using var cmd = new NpgsqlCommand($"select {cols} from active_financial_category where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) order by code, name, id", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            return await GenericCrudEngine.ReadRecordsAsync(cmd, RegistersEndpoints.FinancialCategorySpec, token);
        }, ct);

        var known = records.Select(r => r.Id!.Value).ToHashSet();
        var byParent = new Dictionary<Guid, List<CrudRecord>>();
        var roots = new List<CrudRecord>();
        foreach (var rec in records)
        {
            var p = rec.GetGuid("parentId");
            if (p is null || !known.Contains(p.Value)) roots.Add(rec);
            else
            {
                if (!byParent.TryGetValue(p.Value, out var list)) byParent[p.Value] = list = [];
                list.Add(rec);
            }
        }

        var visited = new HashSet<Guid>();
        JsonArray Build(List<CrudRecord> list)
        {
            var arr = new JsonArray();
            foreach (var r in list)
            {
                var id = r.Id!.Value;
                if (!visited.Add(id)) continue;
                arr.Add((JsonNode)new JsonObject
                {
                    ["data"] = GenericCrudEngine.PresentRecord(caller, r, ctx.RequestServices),
                    ["children"] = byParent.TryGetValue(id, out var sub) ? Build(sub) : new JsonArray()
                });
            }
            return arr;
        }

        return Results.Text(Build(roots).ToJsonString(), "application/json");
    }
}
