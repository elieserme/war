using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task EnqueueInvoiceNotificationAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        InvoiceRow inv,
        decimal paidAmount,
        DateTimeOffset now,
        CancellationToken ct,
        string template = "invoice_paid")
    {
        var owners = new List<(string Name, string Email)>();
        {
            var cmd = conn.Sql("""
                select u.name, u.email
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where (uc.tenant_id, uc.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) and u.blocked_at is null
                order by u.email
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([inv.CompanyId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                owners.Add((r.GetString(0), r.GetString(1)));
        }

        if (owners.Count == 0) return;

        var planName = await GetPlanNameAsync(conn, inv.PlanId, ct, tx);
        foreach (var (name, email) in owners)
        {
            var payload = new JsonObject
            {
                ["name"] = name,
                ["company"] = inv.CompanyName,
                ["number"] = inv.Number.ToString(CultureInfo.InvariantCulture),
                ["total"] = FormatBrl(paidAmount),
                ["plan"] = planName,
                ["period"] = $"{FormatDatePtBr(inv.PeriodStart)} a {FormatDatePtBr(inv.PeriodEnd)}",
                ["dueOn"] = FormatDatePtBr(inv.DueAt),
                ["readOnlyOn"] = FormatDatePtBr(inv.DueAt.AddDays(settings.BillingGraceDays)),
                ["link"] = settings.WebUrl.TrimEnd('/') + "/settings/billing"
            };

            var ins = conn.Sql("""
                insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
                values ($1, $2, $3, $6, $4::jsonb, 'pending', 0, $5, $5)
                """, tx);
            await ins.ExecuteAsync([
                Guid.CreateVersion7(),
                inv.CompanyId,
                email,
                PgSql.Typed(NpgsqlDbType.Jsonb, payload.ToJsonString()),
                now,
                template
            ], ct);
        }
    }
}
