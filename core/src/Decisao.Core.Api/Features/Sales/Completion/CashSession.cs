using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private readonly record struct SaleCashSession(Guid? Id, Guid? AccountId, bool Closed);

    // An offline sale belongs to the session at the time of sale, even if it has since closed.
    private static async Task<SaleCashSession> AssignCashSessionAsync(
        DbWriteTx tx, CallerContext caller, CrudRecord order, bool required, CancellationToken ct)
    {
        var storeId = order.GetGuid("storeId")!.Value;
        var offlineAt = order.GetInstant("offlineAt");
        Guid? sessionId = null;
        Guid? sessionAccountId = null;
        var sessionClosed = false;

        if (offlineAt.HasValue)
        {
            var csCmd = tx.Sql("""
                select id, financial_account_id, status
                from cash_session
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and operator_id = $3 and store_id = $4
                  and opened_at <= $5 and (closed_at is null or closed_at >= $5)
                order by opened_at desc limit 1 for update
                """);
            await using var r = await csCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, caller.UserId, storeId, offlineAt.Value], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                sessionId = r.GetGuid(0);
                sessionAccountId = r.GetGuid(1);
                sessionClosed = r.GetString(2) == "closed";
            }
        }

        if (sessionId is null)
        {
            var csCmd = tx.Sql("""
                select id, financial_account_id
                from cash_session
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and operator_id = $3 and store_id = $4 and status = 'open'
                order by opened_at desc limit 1 for share
                """);
            await using var r = await csCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, caller.UserId, storeId], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                sessionId = r.GetGuid(0);
                sessionAccountId = r.GetGuid(1);
            }
        }

        if (required && sessionId is null)
            throw ProblemException.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.");

        if (sessionId.HasValue)
        {
            order.Set("cashSessionId", sessionId.Value);
            if (sessionClosed)
                order.Set("lateEntry", true);
        }

        return new SaleCashSession(sessionId, sessionAccountId, sessionClosed);
    }

    // Reconcile the closed session against its declared amount without crediting today's open drawer.
    private static async Task ApplyLateCashAsync(
        DbWriteTx tx, CallerContext caller, Guid sessionId, decimal amount, CancellationToken ct)
    {
        await tx.Sql("""
            update cash_session
            set late_cash = late_cash + $1,
                closing_amount_expected = closing_amount_expected + $1,
                difference = closing_amount_declared - (closing_amount_expected + $1),
                updated_at = $2, updated_by = $3
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
              and id = $5
            """).ExecuteAsync([
            FinanceLedgerService.Scale2(amount),
            tx.Now,
            caller.UserId,
            caller.CompanyId,
            sessionId
        ], ct);
    }
}
