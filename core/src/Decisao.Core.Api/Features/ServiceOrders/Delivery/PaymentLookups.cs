using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private sealed record DeliveryMethod(
        string Name, string Kind, Guid? AccountId, decimal FeePercent, int DaysToSettle,
        short MaxInstallments, bool GeneratesReceivable, bool AllowsChange, bool Active);

    private static async Task<(Dictionary<Guid, DeliveryMethod> Methods, Guid? Session, Guid? Account, Guid? Revenue, Guid? Fee)>
        LoadDeliveryPaymentsAsync(DbWriteTx tx, CallerContext caller, Guid storeId, string categoryCode,
            List<ParsedDeliverPayment> payments, CancellationToken ct)
    {
        // Fetch each method once. Each payment still has its own validation index, settlement and fee.
        var ids = payments.Select(payment => payment.PaymentMethodId).Distinct().ToArray();
        var batch = new PgReadBatch(tx.Connection, tx.Transaction);
        batch.Add("""
            select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                   generates_receivable, allows_change, active
            from active_payment_method
            where tenant_id = $1 and company_uuid = $2 and id = any($3)
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
            """, [caller.TenantId, caller.CompanyUuid, ids]);
        batch.Add("""
            select id, financial_account_id
            from cash_session
            where tenant_id = $1 and company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and store_id = $3 and operator_id = $4 and status = 'open'
            order by opened_at desc limit 1
            """, [caller.TenantId, caller.CompanyUuid, storeId, caller.UserId]);
        batch.Add("""
            select distinct on (code) code, id
            from active_financial_category
            where (tenant_id, company_uuid) = (
                select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and code in ($2, '2.11')
            order by code, id
            """, [caller.CompanyId, categoryCode]);

        var methods = new Dictionary<Guid, DeliveryMethod>(ids.Length);
        await using var r = await batch.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            methods.Add(r.GetGuid(0), new(r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.GetDecimal(4), r.GetInt32(5), r.GetInt16(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9)));
        }

        await r.NextResultAsync(ct);
        Guid? session = null, account = null;
        if (await r.ReadAsync(ct))
        {
            session = r.GetGuid(0);
            account = r.GetGuid(1);
        }

        await r.NextResultAsync(ct);
        Guid? revenue = null, fee = null;
        while (await r.ReadAsync(ct))
        {
            if (r.GetString(0) == categoryCode) revenue = r.GetGuid(1);
            else fee = r.GetGuid(1);
        }
        return (methods, session, account, revenue, fee);
    }
}
