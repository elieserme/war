using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    /// <summary>
    /// Expires quotes past their valid_until date (America/Sao_Paulo).
    /// </summary>
    public static async Task<long> ExpireQuotesAsync(DbSession db, CancellationToken ct = default)
    {
        return await db.GlobalAsync(async (conn, token) =>
        {
            await using var tx = await conn.BeginTransactionAsync(token);
            {
                var lockCmd = conn.Sql("select pg_try_advisory_xact_lock(1101)", tx);
                if (await lockCmd.ExecuteScalarAsync([], token) is not true)
                    return 0L;
            }

            var companies = new List<string>();
            await using (var r = await conn.Sql("select id from public.company where deleted_at is null and status = 'active' order by id", tx).ExecuteReaderAsync([], cancellationToken: token))
            {
                while (await r.ReadAsync(token))
                    companies.Add(r.GetString(0));
            }

            long expired = 0;
            foreach (var company in companies)
            {
                var uCmd = conn.Sql("""
                    update active_sales_order
                    set status = 'expired', updated_at = now()
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and deleted_at is null and status = 'quote'
                      and valid_until < (now() at time zone 'America/Sao_Paulo')::date
                    """, tx);
                expired += await uCmd.ExecuteAsync([company], token);
            }

            await tx.CommitAsync(token);
            return expired;
        }, ct);
    }

    private static async Task<IResult> ConvertToQuoteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.update", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "transformar em orçamento");

        var updated = existing.Clone();
        updated.Set("status", "quote");
        if (updated.Get("validUntil") is null)
        {
            var settings = await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);
            var issueDate = updated.Get("issueDate") as DateOnly? ?? TodayLocal();
            updated.Set("validUntil", issueDate.AddDays(settings.QuoteValidityDays));
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }
}
