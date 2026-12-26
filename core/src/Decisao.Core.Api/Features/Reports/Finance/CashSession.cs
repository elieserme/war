using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineCashSession() =>
        new("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro.", "cash_sessions.open", "portrait",
        [
            new("method", "Forma de pagamento", "text"),
            new("amount", "Valor", "money", Total: true)
        ], SupportedFormats,
        [
            new("sessionId", "Sessão de caixa", "uuid", Required: true)
        ], "fechamento-de-caixa");

    private static async Task<ReportQueryResult> QueryCashSessionAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] columns, IQueryCollection query, CancellationToken ct)
    {
        var sessionId = ParseGuid(query["sessionId"].FirstOrDefault(), "sessionId")
            ?? throw ProblemException.Invalid("sessionId", "Obrigatório.");

        Guid storeId, operatorId;
        decimal openingAmount;
        {
            var sCmd = conn.Sql("select store_id, operator_id, opening_amount from cash_session where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
            await using var r = await sCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, sessionId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Sessão de caixa não encontrada.");
            storeId = r.GetGuid(0);
            operatorId = r.GetGuid(1);
            openingAmount = r.GetDecimal(2);
        }

        caller.RequireStoreAccess(storeId);
        if (operatorId != caller.UserId && !caller.Can(CashSessionsEndpoints.ReadAllPermission))
            throw ProblemException.Forbidden("forbidden", "Sem acesso a este caixa.");

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql("""
            select pm.name, coalesce(sum(p.amount), 0)
            from active_sales_order_payment p
            join active_sales_order o on o.company_uuid = p.company_uuid and o.id = p.sales_order_id
            join active_payment_method pm on pm.company_uuid = p.company_uuid and pm.id = p.payment_method_id
            where p.tenant_id = $1 and p.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and o.cash_session_id = $3 and o.status = 'completed'
            group by pm.id, pm.name, pm.sort_order
            order by pm.sort_order, pm.name
            """);
        await using var reader = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, sessionId], cancellationToken: ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["method"] = reader.GetString(0),
                ["amount"] = Money(reader.GetDecimal(1))
            });
        }
        return new(columns, [.. rows], null, [$"Abertura: {Cells.Brl(openingAmount)}"]);
    }
}
