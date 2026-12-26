using Decisao.Core.Api.Features.Billing;
using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static async Task MarkInvoicePaidAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        Guid invoiceId,
        string method,
        decimal paidAmount,
        string? mpPaymentId,
        string? note,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string companyId, companyName;
        long number;
        DateTimeOffset periodStart;

        {
            var upd = conn.Sql("""
                update invoice
                set status = 'paid',
                    paid_at = $1,
                    payment_method = $2,
                    paid_amount = $3,
                    mp_payment_id = coalesce($4, mp_payment_id),
                    note = coalesce($5, note),
                    pending_payment_id = null,
                    updated_at = $1
                where id = $6
                returning company_id, company_name, number, period_start
                """, tx);
            await using var r = await upd.ExecuteReaderAsync([
                now,
                method,
                paidAmount,
                mpPaymentId,
                note,
                invoiceId
            ], cancellationToken: ct);
            await r.ReadAsync(ct);
            companyId = r.GetString(0);
            companyName = r.GetString(1);
            number = r.GetInt64(2);
            periodStart = r.GetFieldValue<DateTimeOffset>(3);
        }

        if (paidAmount > 0m)
        {
            await conn.Sql("update subscription set last_paid_at = $1, updated_at = $1 where company_id = $2", tx).ExecuteAsync([now, companyId], ct);

            await PartnerCommissions.EarnAsync(conn, tx, invoiceId, companyId, companyName, periodStart, paidAmount, now, ct);
        }

        // Notify owners via email_outbox
        var owners = new List<(string Email, string Name)>();
        {
            var oCmd = conn.Sql("""
                select u.email, u.name
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles)
                """, tx);
            await using var r = await oCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                owners.Add((r.GetString(0), r.GetString(1)));
        }

        foreach (var (email, name) in owners)
        {
            await PlatformShared.EnqueueMailAsync(conn, tx, companyId, email, "invoice_paid", new JsonObject
            {
                ["name"] = name,
                ["company"] = companyName,
                ["number"] = number.ToString(CultureInfo.InvariantCulture),
                ["total"] = PlatformShared.FormatMoney(paidAmount),
                ["link"] = settings.WebUrl.TrimEnd('/') + "/settings/billing"
            }, now, ct);
        }
    }
}
