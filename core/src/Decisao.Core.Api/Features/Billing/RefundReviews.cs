using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Platform;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static void MapRefundReviews(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/billing/refund-reviews", PendingReviewsAsync)
            .WithTags("Billing").WithSummary("List unresolved refund notices for the billing company").Produces<JsonArray>();
        var group = routes.MapGroup("/v1/platform/tenants/{tenant:guid}/companies/{company:guid}/invoices/{invoice:guid}/refund-reviews")
            .WithTags("Platform");
        group.MapGet("", ReviewAsync).WithSummary("Inspect refund notices for one invoice").Produces<JsonObject>();
        group.MapPost("/dismiss", DismissAsync).WithSummary("Dismiss a mismatched refund notice without issuing a refund")
            .Produces(StatusCodes.Status204NoContent);
    }

    // Only the provider lookup supplies the payment and amount. The invoice is locked by SyncPaymentAsync.
    private static async Task RecordNoticeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string companyId,
        Guid invoice, MpPayment payment, CancellationToken ct)
    {
        var amount = payment.RefundedAmount is > 0 ? payment.RefundedAmount.Value : payment.TransactionAmount;
        if (amount <= 0 || amount > payment.TransactionAmount || amount != Round2(amount) ||
            string.IsNullOrWhiteSpace(payment.Id) || payment.Id.Length > 50) return;
        await using var cmd = new NpgsqlCommand("""
            insert into refund_notice (tenant_id, company_uuid, id, invoice_id, payment_id, cumulative_amount, received_at)
            values (public.core_tenant($1), public.core_company($1), $2, $3, $4, $5, now())
            on conflict (tenant_id, company_uuid, invoice_id, payment_id, cumulative_amount) do nothing
            """, conn, tx);
        cmd.Parameters.AddWithValue(companyId);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(invoice);
        cmd.Parameters.AddWithValue(payment.Id);
        cmd.Parameters.AddWithValue(amount);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<IResult> PendingReviewsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var items = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                with latest as (
                    select distinct on (n.invoice_id, n.payment_id)
                        n.invoice_id, n.cumulative_amount, n.received_at, n.dismissed_at
                    from refund_notice n
                    join invoice i on (i.tenant_id,i.company_uuid,i.id) = (n.tenant_id,n.company_uuid,n.invoice_id)
                    join tenant t on t.id = i.tenant_id and t.billing_company_id = i.company_id
                    where n.tenant_id = $1 and n.company_uuid = $2 and n.deleted_at is null
                      and i.mp_payment_id is distinct from n.payment_id
                    order by n.invoice_id, n.payment_id, n.cumulative_amount desc
                )
                select invoice_id, max(cumulative_amount), max(received_at)
                from latest where dismissed_at is null group by invoice_id order by max(received_at) desc, invoice_id
                """, conn);
            cmd.Parameters.AddWithValue(caller.TenantId);
            cmd.Parameters.AddWithValue(caller.CompanyUuid);
            var rows = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                var invoice = r.GetGuid(0);
                rows.Add((JsonNode)new JsonObject
                {
                    ["invoiceId"] = invoice.ToString(),
                    ["reviewReference"] = $"{caller.TenantId}/{caller.CompanyUuid}/{invoice}",
                    ["pendingRefundAmount"] = FormatMoney2(r.GetDecimal(1)),
                    ["lastReceivedAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(2))
                });
            }
            return rows;
        }, ct);
        return PlatformShared.JsonOk(items);
    }

    // Operators have global access. Resolve the billing scope on the server and check the supplied reference.
    private static async Task<Guid> BillingTenantAsync(NpgsqlConnection conn, NpgsqlTransaction? tx,
        Guid company, Guid expected, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select t.id from tenant t join company c on c.tenant_id = t.id and c.id = t.billing_company_id
            where c.company_uuid = $1 and c.deleted_at is null
            """, conn, tx);
        cmd.Parameters.AddWithValue(company);
        if (await cmd.ExecuteScalarAsync(ct) is not Guid resolved || resolved != expected)
            throw ProblemException.NotFound();
        return resolved;
    }

    private static async Task<IResult> ReviewAsync(HttpContext ctx, Guid tenant, Guid company, Guid invoice,
        DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var result = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var scope = await BillingTenantAsync(conn, null, company, tenant, token);
            await using var cmd = new NpgsqlCommand("""
                select i.mp_payment_id, n.payment_id, n.cumulative_amount, n.dismissed_at, n.administrator_id, n.reason
                from invoice i
                left join refund_notice n on (n.tenant_id,n.company_uuid,n.invoice_id) = (i.tenant_id,i.company_uuid,i.id)
                    and n.deleted_at is null
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                order by n.payment_id, n.cumulative_amount desc
                """, conn);
            cmd.Parameters.AddWithValue(scope);
            cmd.Parameters.AddWithValue(company);
            cmd.Parameters.AddWithValue(invoice);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            var approved = r.IsDBNull(0) ? null : r.GetString(0);
            var pending = new JsonArray();
            var dismissed = new JsonArray();
            string? previous = null;
            do
            {
                if (r.IsDBNull(1)) break;
                var payment = r.GetString(1);
                var notice = new JsonObject
                {
                    ["paymentId"] = payment,
                    ["cumulativeAmount"] = FormatMoney2(r.GetDecimal(2))
                };
                if (!r.IsDBNull(3))
                {
                    notice["dismissedAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(3));
                    notice["administratorId"] = r.GetGuid(4).ToString();
                    notice["reason"] = r.GetString(5);
                    dismissed.Add((JsonNode)notice);
                }
                else if (payment != previous && payment != approved)
                    pending.Add((JsonNode)notice);
                previous = payment;
            } while (await r.ReadAsync(token));
            return new JsonObject { ["approvedPaymentId"] = approved, ["pending"] = pending, ["dismissed"] = dismissed };
        }, ct);
        return PlatformShared.JsonOk(result);
    }

    private static async Task<IResult> DismissAsync(HttpContext ctx, Guid tenant, Guid company, Guid invoice,
        DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var payment = AuthParitySupport.OptionalString(body, "paymentId")?.Trim();
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        var amount = AuthParitySupport.GetOptionalDecimal(body, "cumulativeAmount") ?? 0;
        if (string.IsNullOrEmpty(payment) || payment.Length > 50)
            throw ProblemException.Invalid("paymentId", "Informe o pagamento.");
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            throw ProblemException.Invalid("reason", "Informe uma justificativa de até 500 caracteres.");
        if (amount <= 0 || amount != Round2(amount))
            throw ProblemException.Invalid("cumulativeAmount", "Valor acumulado inválido.");

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var scope = await BillingTenantAsync(conn, tx, company, tenant, token);
            await using var invoiceLock = new NpgsqlCommand("""
                select mp_payment_id from invoice where tenant_id = $1 and company_uuid = $2 and id = $3 for update
                """, conn, tx);
            invoiceLock.Parameters.AddWithValue(scope);
            invoiceLock.Parameters.AddWithValue(company);
            invoiceLock.Parameters.AddWithValue(invoice);
            var approved = await invoiceLock.ExecuteScalarAsync(token) ?? throw ProblemException.NotFound();

            await using var find = new NpgsqlCommand("""
                select id, cumulative_amount, administrator_id, reason from refund_notice
                where tenant_id = $1 and company_uuid = $2 and invoice_id = $3 and payment_id = $4 and deleted_at is null
                order by (cumulative_amount = $5 and dismissed_at is not null) desc, cumulative_amount desc limit 1
                """, conn, tx);
            find.Parameters.AddWithValue(scope);
            find.Parameters.AddWithValue(company);
            find.Parameters.AddWithValue(invoice);
            find.Parameters.AddWithValue(payment);
            find.Parameters.AddWithValue(amount);
            Guid id;
            await using (var reader = await find.ExecuteReaderAsync(token))
            {
                if (!await reader.ReadAsync(token)) throw ProblemException.NotFound();
                if (reader.GetDecimal(1) != amount)
                    throw ProblemException.Conflict("notice_changed", "Atualize o valor do aviso.");
                if (!reader.IsDBNull(2))
                {
                    if (reader.GetGuid(2) == caller.AccountId && reader.GetString(3) == reason) return false;
                    throw ProblemException.Conflict("already_dismissed", "Aviso já encerrado.");
                }
                if (approved is not string confirmed || confirmed == payment)
                    throw ProblemException.Conflict("payment_not_mismatched", "Não há pagamento divergente confirmado.");
                id = reader.GetGuid(0);
            }

            await using var update = new NpgsqlCommand("""
                update refund_notice set dismissed_at = now(), administrator_id = $4, reason = $5
                where tenant_id = $1 and company_uuid = $2 and id = $3 and dismissed_at is null and deleted_at is null
                """, conn, tx);
            update.Parameters.AddWithValue(scope);
            update.Parameters.AddWithValue(company);
            update.Parameters.AddWithValue(id);
            update.Parameters.AddWithValue(caller.AccountId);
            update.Parameters.AddWithValue(reason);
            if (await update.ExecuteNonQueryAsync(token) != 1)
                throw ProblemException.Conflict("notice_changed", "Atualize o aviso.");
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "refund.dismissed", "invoice", invoice.ToString(),
                new JsonObject { ["noticeId"] = id.ToString(), ["reason"] = reason }, DateTimeOffset.UtcNow, token);
            return true;
        }, ct);
        return Results.NoContent();
    }
}
