using System.Buffers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineAging() =>
        new("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso.", "reports.financial", "portrait",
        [
            new("partner", "Parceiro", "text"),
            new("days30", "1–30 dias", "money", Total: true),
            new("days60", "31–60 dias", "money", Total: true),
            new("days90", "61–90 dias", "money", Total: true),
            new("over90", "Mais de 90", "money", Total: true),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("kind", "Tipo", "enum", Required: true, Values: ["receivable", "payable"])
        ], "vencidos-por-faixa");

    private static async Task<Dictionary<string, string?>[]> QueryAgingAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var kind = (query["kind"].FirstOrDefault() ?? "receivable").Trim().ToLowerInvariant();
        if (kind is not ("receivable" or "payable"))
            throw ProblemException.Invalid("kind", "Use receivable ou payable.");

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var cmd = conn.Sql("""
            select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount - i.credited_amount
            from active_financial_title t
            join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
            left join active_partner p on p.company_uuid = t.company_uuid and p.id = t.partner_id
            where t.tenant_id = $1 and t.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and i.status in ('open', 'partial') and t.kind = $3 and i.due_date < $4
            """);

        var buckets = new Dictionary<string, (decimal D30, decimal D60, decimal D90, decimal Over90)>(StringComparer.Ordinal);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, kind, today], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var partner = r.GetString(0);
            var due = r.GetFieldValue<DateOnly>(1);
            var rem = r.GetDecimal(2);
            var late = today.DayNumber - due.DayNumber;
            var cur = buckets.TryGetValue(partner, out var b) ? b : (D30: 0m, D60: 0m, D90: 0m, Over90: 0m);
            buckets[partner] = late <= 30
                ? (cur.D30 + rem, cur.D60, cur.D90, cur.Over90)
                : late <= 60
                    ? (cur.D30, cur.D60 + rem, cur.D90, cur.Over90)
                    : late <= 90
                        ? (cur.D30, cur.D60, cur.D90 + rem, cur.Over90)
                        : (cur.D30, cur.D60, cur.D90, cur.Over90 + rem);
        }

        return buckets
            .Select(kv => (Partner: kv.Key, kv.Value.D30, kv.Value.D60, kv.Value.D90, kv.Value.Over90, Total: kv.Value.D30 + kv.Value.D60 + kv.Value.D90 + kv.Value.Over90))
            .OrderByDescending(x => x.Total)
            .Select(x => new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["partner"] = x.Partner,
                ["days30"] = Money(x.D30),
                ["days60"] = Money(x.D60),
                ["days90"] = Money(x.D90),
                ["over90"] = Money(x.Over90),
                ["total"] = Money(x.Total)
            })
            .ToArray();
    }
}
