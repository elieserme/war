using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineCashFlow() =>
        new("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia.", "reports.financial", "portrait",
        [
            new("date", "Data", "date"),
            new("inflow", "Entradas", "money", Total: true),
            new("outflow", "Saídas", "money", Total: true),
            new("net", "Resultado", "money", Total: true),
            new("balance", "Saldo", "money")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("accountId", "Conta", "uuid"),
            new("mode", "Modo", "enum", false, "realized", ["realized", "projected"])
        ], "fluxo-de-caixa");

    private static async Task<Dictionary<string, string?>[]> QueryCashFlowAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accountId = ParseGuid(query["accountId"].FirstOrDefault(), "accountId");
        var mode = (query["mode"].FirstOrDefault() ?? "realized").Trim().ToLowerInvariant();
        if (mode is not ("realized" or "projected"))
            throw ProblemException.Invalid("mode", "Use realized ou projected.");

        var openQb = new SqlQueryBuilder("select coalesce(sum(a.opening_balance), 0) from active_financial_account a where a.tenant_id = ")
            .BindTenant(caller, "a.");
        if (accountId.HasValue) openQb.Push(" and a.id = ").Bind(accountId.Value);

        decimal opening;
        opening = (decimal)(await conn.Sql(openQb.Sql).ExecuteScalarAsync([.. openQb.Parameters], ct) ?? 0m);

        var beforeQb = new SqlQueryBuilder("""
            select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)
            from financial_transaction t
            where t.tenant_id =
            """).BindTenant(caller, "t.").Push(" and t.transaction_date < ").Bind(from);
        if (accountId.HasValue) beforeQb.Push(" and t.account_id = ").Bind(accountId.Value);
        else beforeQb.Push(" and t.kind <> 'transfer'");

        opening += (decimal)(await conn.Sql(beforeQb.Sql).ExecuteScalarAsync([.. beforeQb.Parameters], ct) ?? 0m);

        var days = new SortedDictionary<DateOnly, (decimal In, decimal Out)>();
        void AddDay(DateOnly d, decimal inflow, decimal outflow)
        {
            var cur = days.TryGetValue(d, out var v) ? v : (0m, 0m);
            days[d] = (cur.Item1 + inflow, cur.Item2 + outflow);
        }

        var periodQb = new SqlQueryBuilder("""
            select t.transaction_date,
                   sum(case when t.direction = 'credit' then t.amount else 0 end),
                   sum(case when t.direction = 'debit' then t.amount else 0 end)
            from financial_transaction t
            where t.tenant_id =
            """).BindTenant(caller, "t.")
              .Push(" and t.transaction_date >= ").Bind(from)
              .Push(" and t.transaction_date <= ").Bind(to);
        if (accountId.HasValue) periodQb.Push(" and t.account_id = ").Bind(accountId.Value);
        else periodQb.Push(" and t.kind <> 'transfer'");
        periodQb.Push(" group by t.transaction_date");

        await using (var r = await conn.Sql(periodQb.Sql).ExecuteReaderAsync([.. periodQb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
                AddDay(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1), r.GetDecimal(2));
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (mode == "projected" && to >= today)
        {
            var projStart = today > from ? today : from;
            var pCmd = conn.Sql("""
                select i.due_date, t.kind, sum(i.amount - i.paid_amount - i.credited_amount)
                from active_financial_title t
                join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
                where t.tenant_id = $1 and t.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and i.status in ('open', 'partial')
                  and i.due_date >= $3 and i.due_date <= $4
                group by i.due_date, t.kind
                """);
            await using var pr = await pCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, projStart, to], cancellationToken: ct);
            while (await pr.ReadAsync(ct))
            {
                var d = pr.GetFieldValue<DateOnly>(0);
                var amt = pr.GetDecimal(2);
                if (pr.GetString(1) == "receivable") AddDay(d, amt, 0m);
                else AddDay(d, 0m, amt);
            }
        }

        var balance = opening;
        var rows = new List<Dictionary<string, string?>>(days.Count);
        foreach (var (d, flow) in days)
        {
            var net = flow.In - flow.Out;
            balance += net;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["date"] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["inflow"] = Money(flow.In),
                ["outflow"] = Money(flow.Out),
                ["net"] = Money(net),
                ["balance"] = Money(balance)
            });
        }
        return [.. rows];
    }
}
