using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    public static async Task RunInvoiceCycleAsync(NpgsqlConnection conn, AppSettings settings,
        string companyId, DateTimeOffset now, CancellationToken ct)
    {
        now = now.ToUniversalTime();
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sub = await LoadSubscriptionLockedAsync(conn, tx, companyId, ct);
        if (sub is null || sub.Status == "canceled") return;

        await SettleSubscriptionAsync(conn, tx, settings, sub, now, ct);
        sub = (await LoadSubscriptionLockedAsync(conn, tx, companyId, ct))!;
        var start = sub.PeriodEnd ?? sub.TrialEndsAt;
        if (start is { } due && due <= now.AddDays(settings.BillingInvoiceDaysBefore))
        {
            var plan = await LoadPlanByIdAsync(conn, tx, sub.NextPlanId ?? sub.PlanId, ct)
                ?? throw new InvalidOperationException("Missing subscription plan.");
            var id = Guid.CreateVersion7();
            var issue = conn.Sql("""
                insert into invoice (id, company_id, company_name, plan_id, period_start, period_end,
                                     amount, discount, credit_applied, total, refunded, status, due_at, created_at)
                select $1, c.id, coalesce(nullif(c.trade_name, ''), c.legal_name), $3, $4, $5,
                       $6, 0, 0, $6, 0, 'open', $4, $7
                from company c where c.id = $2 and not exists (
                    select 1 from invoice i where i.tenant_id = c.tenant_id and i.company_id = c.id and not i.annual_seat
                    and (i.status = 'open' or (i.status = 'paid' and i.period_start = $4)))
                """, tx);
            if (await issue.ExecuteAsync([
                id,
                companyId,
                plan.Id,
                due,
                due.ToOffset(SaoPauloOffset).AddMonths(1).ToUniversalTime(),
                plan.Price,
                now
            ], ct) == 1)
            {
                await RepriceOpenInvoicesAsync(conn, tx, settings, sub, plan, now, ct);
                var invoice = await FindInvoiceAsync(conn, id, companyId, ct, tx);
                if (invoice is { Status: "open" })
                {
                    await EnqueueInvoiceNotificationAsync(conn, tx, settings, invoice, invoice.Total, now, ct, "invoice_created");
                    await SettleSubscriptionAsync(conn, tx, settings, sub, now, ct);
                }
            }
        }

        var notices = conn.Sql($"""
            select {InvoiceSelectColumns}, due_soon_sent_at, overdue_sent_at, read_only_sent_at
            from invoice where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and company_id = $1 and status = 'open' and not annual_seat and due_at <= $2 for update
            """, tx);
        var pending = new List<(InvoiceRow Invoice, string Template, string Column)>();
        await using (var r = await notices.ExecuteReaderAsync([companyId, now.AddDays(1)], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                var invoice = ReadInvoiceRow(r);
                if (now >= invoice.DueAt.AddDays(settings.BillingGraceDays))
                {
                    if (r.IsDBNull(23)) pending.Add((invoice, "subscription_read_only", "read_only_sent_at"));
                }
                else if (now >= invoice.DueAt)
                {
                    if (r.IsDBNull(22)) pending.Add((invoice, "invoice_overdue", "overdue_sent_at"));
                }
                else if (r.IsDBNull(21)) pending.Add((invoice, "invoice_due_soon", "due_soon_sent_at"));
            }
        }
        foreach (var (invoice, template, column) in pending)
        {
            await EnqueueInvoiceNotificationAsync(conn, tx, settings, invoice, invoice.Total, now, ct, template);
            await conn.Sql($"update invoice set {column} = $1 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and company_id = $2 and id = $3", tx).ExecuteAsync([now, companyId, invoice.Id], ct);
        }
        await tx.CommitAsync(ct);
    }

    internal static async Task<IResult> ListInvoicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var page = PageRequest.Parse(ctx.Request.Query);

        var (items, total) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var cnt = conn.Sql("select count(*) from invoice where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and company_id = $1 and status <> 'void'");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([caller.CompanyId], token) ?? 0L);

            var cmd = conn.Sql($"""
                select {InvoiceSelectColumns}, (select name from plan where id = i.plan_id)
                from invoice i
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1 and status <> 'void'
                order by period_start desc, number desc
                limit $2 offset $3
                """);

            var list = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, page.Size, page.Offset], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add((JsonNode)BuildInvoiceView(ReadInvoiceRow(r), r.GetString(21)));
            return (list, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }
}
