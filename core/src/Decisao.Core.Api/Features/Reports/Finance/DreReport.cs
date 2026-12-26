using System.Globalization;
using Dapper;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineDreReport() =>
        new("dre", "DRE simplificado", "Demonstração do resultado por competência.", "reports.financial", "portrait",
        [
            new("line", "Conta", "text"),
            new("amount", "Valor", "money"),
            new("percent", "% da receita", "percent")
        ], SupportedFormats,
        [
            new("month", "Mês", "month"),
            new("dateFrom", "De", "date"),
            new("dateTo", "Até", "date")
        ], "dre");

    internal sealed record DrePeriod(Guid TenantId, Guid CompanyUuid, DateOnly StartDate, DateOnly EndDate,
        CancellationToken CancellationToken);
    internal sealed record DreCategory(string Code, string Name, string? DreGroup, decimal Amount);

    private static readonly (string Group, string Label)[] DreGroups =
    [
        ("gross_revenue", "Receita bruta"),
        ("deductions", "(−) Deduções"),
        ("cogs", "(−) Custo das mercadorias"),
        ("operating_expenses", "(−) Despesas operacionais"),
        ("financial_income", "(+) Receitas financeiras"),
        ("financial_expenses", "(−) Despesas financeiras"),
        ("other", "(±) Outras receitas e despesas"),
    ];

    [DapperAot]
    private static async Task<ReportQueryResult> QueryDreAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] columns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var monthRaw = query["month"].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(monthRaw))
        {
            if (!DateOnly.TryParseExact(monthRaw + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
                throw ProblemException.Invalid("month", "Informe o mês (AAAA-MM).");
            from = m;
            to = m.AddMonths(1).AddDays(-1);
        }

        var categories = await conn.QueryAsync<DreCategory>("""
            with titles as (
                select category_id, sum(total_amount) as amount
                from active_financial_title
                where tenant_id = @TenantId and company_uuid = @CompanyUuid and status <> 'cancelled'
                  and coalesce(competence_date, issue_date) between @StartDate and @EndDate
                group by category_id
            ), entries as (
                select t.category_id, sum(case when t.direction = 'credit' then t.amount else -t.amount end) as amount
                from financial_transaction t
                where t.tenant_id = @TenantId and t.company_uuid = @CompanyUuid and t.kind <> 'settlement'
                  and t.transaction_date between @StartDate and @EndDate
                  and not exists (
                      select 1 from financial_transaction rev
                      where rev.tenant_id = @TenantId and rev.company_uuid = @CompanyUuid
                        and rev.id = t.reversal_of and rev.kind = 'settlement'
                  )
                group by t.category_id
            )
            select coalesce(c.code, '') as code, c.name, c.dre_group as DreGroup,
                   (case when c.kind = 'income' then 1 else -1 end) * coalesce(titles.amount, 0)
                     + coalesce(entries.amount, 0) as amount
            from active_financial_category c
            left join titles on titles.category_id = c.id
            left join entries on entries.category_id = c.id
            where c.tenant_id = @TenantId and c.company_uuid = @CompanyUuid and c.parent_id is not null
            order by c.code, c.name
            """, new DrePeriod(caller.TenantId, caller.CompanyUuid, from, to, ct));

        var groupTotals = DreGroups.ToDictionary(g => g.Group, _ => 0m, StringComparer.Ordinal);
        var groupLines = DreGroups.ToDictionary(g => g.Group, _ => new List<(string Label, decimal Amount)>(), StringComparer.Ordinal);

        foreach (var cat in categories)
        {
            if (cat.Amount == 0m) continue;
            var grp = cat.DreGroup is not null && groupTotals.ContainsKey(cat.DreGroup) ? cat.DreGroup : "other";
            groupTotals[grp] += cat.Amount;
            groupLines[grp].Add(($"    {cat.Code} {cat.Name}".TrimEnd(), cat.Amount));
        }

        var gross = groupTotals["gross_revenue"];
        var rows = new List<Dictionary<string, string?>>();
        void PushLine(string label, decimal amount)
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["line"] = label,
                ["amount"] = Money(amount),
                ["percent"] = gross == 0m ? null : Percent(amount, gross)
            });
        }

        var running = 0m;
        foreach (var (grp, label) in DreGroups)
        {
            PushLine(label, groupTotals[grp]);
            foreach (var (catLabel, catAmt) in groupLines[grp])
                PushLine(catLabel, catAmt);

            running += groupTotals[grp];
            switch (grp)
            {
                case "deductions": PushLine("= Receita líquida", running); break;
                case "cogs": PushLine("= Lucro bruto", running); break;
                case "operating_expenses": PushLine("= Resultado operacional", running); break;
            }
        }
        PushLine("= Resultado líquido", running);

        return new(columns, [.. rows], [$"Período: {Cells.Day(from)} a {Cells.Day(to)}"]);
    }
}
