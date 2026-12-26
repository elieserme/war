using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineFinancialTitles() =>
        new("financial-titles", "Contas a pagar e receber", "Parcelas por vencimento, com totais por situação.", "reports.financial", "landscape",
        [
            new("group", "Situação", "text"),
            new("dueDate", "Vencimento", "date"),
            new("partner", "Parceiro", "text"),
            new("code", "Título", "text"),
            new("document", "Documento", "text"),
            new("description", "Descrição", "text"),
            new("amount", "Valor", "money", Total: true),
            new("paid", "Pago", "money", Total: true),
            new("remaining", "Saldo", "money", Total: true)
        ], SupportedFormats,
        [
            new("kind", "Tipo", "enum", Required: true, Values: ["receivable", "payable"]),
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("status", "Situação", "enum", false, Values: ["open", "partial", "paid", "cancelled"]),
            new("partnerId", "Parceiro", "uuid")
        ], "contas");

    private static async Task<Dictionary<string, string?>[]> QueryFinancialTitlesAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var kind = query["kind"].FirstOrDefault()?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(kind) && kind is not ("receivable" or "payable"))
            throw ProblemException.Invalid("kind", "Use receivable ou payable.");

        var status = query["status"].FirstOrDefault()?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(status) && status is not ("open" or "partial" or "paid" or "cancelled"))
            throw ProblemException.Invalid("status", "Use open, partial, paid ou cancelled.");

        var partnerId = ParseGuid(query["partnerId"].FirstOrDefault(), "partnerId");

        var qb = new SqlQueryBuilder("""
            select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,
                   t.document_number, t.description, i.amount, i.paid_amount, i.credited_amount
            from active_financial_title t
            join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
            left join active_partner p on p.company_uuid = t.company_uuid and p.id = t.partner_id
            where t.tenant_id =
            """).BindTenant(caller, "t.")
              .Push(" and i.due_date >= ").Bind(from)
              .Push(" and i.due_date <= ").Bind(to);

        if (!string.IsNullOrEmpty(kind)) qb.Push(" and t.kind = ").Bind(kind);
        if (!string.IsNullOrEmpty(status)) qb.Push(" and i.status = ").Bind(status);
        else qb.Push(" and i.status <> 'cancelled'");
        if (partnerId.HasValue) qb.Push(" and t.partner_id = ").Bind(partnerId.Value);

        qb.Push("""
             order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end,
                      i.due_date, t.number, i.installment_number
             limit 20000
            """);

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql(qb.Sql);
        await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var st = r.GetString(0);
            var amt = r.GetDecimal(8);
            var paid = r.GetDecimal(9);
            var rem = st == "cancelled" ? 0m : amt - paid - r.GetDecimal(10);
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = TranslateFinancialStatus(st),
                ["dueDate"] = r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["partner"] = r.IsDBNull(2) ? null : r.GetString(2),
                ["code"] = $"{r.GetString(3)} {r.GetInt16(4)}/{r.GetInt16(5)}",
                ["document"] = r.IsDBNull(6) ? null : r.GetString(6),
                ["description"] = r.GetString(7),
                ["amount"] = Money(amt),
                ["paid"] = Money(paid),
                ["remaining"] = Money(rem)
            });
        }
        return [.. rows];
    }
}
