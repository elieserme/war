using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task<IResult> GetStatementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.read", ct);
        var to = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault(), "dateTo") ?? TodayLocal();
        var from = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault(), "dateFrom") ?? to.AddDays(-29);
        if (from > to)
            throw ProblemException.Invalid("dateFrom", "A data inicial deve ser até a final.");

        var statement = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            string accountName;
            decimal initialOpening;
            await using (var aCmd = new NpgsqlCommand("select name, opening_balance from active_financial_account where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn))
            {
                aCmd.Parameters.AddWithValue(caller.CompanyId);
                aCmd.Parameters.AddWithValue(id);
                await using var r = await aCmd.ExecuteReaderAsync(token);
                if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
                accountName = r.GetString(0);
                initialOpening = r.GetDecimal(1);
            }

            decimal beforeDelta;
            await using (var bCmd = new NpgsqlCommand("""
                select coalesce(sum(case when direction = 'credit' then amount else -amount end), 0)
                from financial_transaction
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and account_id = $2 and transaction_date < $3
                """, conn))
            {
                bCmd.Parameters.AddWithValue(caller.CompanyId);
                bCmd.Parameters.AddWithValue(id);
                bCmd.Parameters.AddWithValue(from);
                beforeDelta = (decimal)(await bCmd.ExecuteScalarAsync(token))!;
            }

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

            var opening = FinanceLedgerService.Scale2(initialOpening + beforeDelta);
            var closing = FinanceLedgerService.Scale2(opening + credits - debits);

            return new AccountStatementResponse(
                id, accountName, FormatDate(from), FormatDate(to),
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
