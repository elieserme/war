using Decisao.Core.Api.Features.Billing;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> RefundInvoiceAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        IHttpClientFactory httpFactory,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);

        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "amount", out var requestedAmount))
            errors.Add("amount", "Valor inválido.");
        var reason = PlatformShared.GetString(body, "reason");
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmedReason = reason!.Trim();
        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await PlatformBillingLogic.LockSubscriptionForInvoiceAsync(conn, tx, id, tok);

            var sel = conn.Sql("""
                select number, status, total, paid_amount, refunded, payment_method, mp_payment_id, company_name
                from invoice
                where id = $1
                for update
                """, tx);

            long number;
            string status, companyName;
            decimal total, refunded;
            decimal? paidAmount;
            string? paymentMethod, mpPaymentId;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                total = r.GetDecimal(2);
                paidAmount = r.IsDBNull(3) ? null : r.GetDecimal(3);
                refunded = r.GetDecimal(4);
                paymentMethod = r.IsDBNull(5) ? null : r.GetString(5);
                mpPaymentId = r.IsDBNull(6) ? null : r.GetString(6);
                companyName = r.GetString(7);
            }

            var paid = paidAmount ?? total;
            var refundable = status == "paid" ? Math.Max(paid - refunded, 0m) : 0m;
            if (status != "paid" || refundable <= 0m)
                throw ProblemException.Conflict("invoice_not_paid", $"A fatura {number} não tem valor pago a reembolsar.");

            var refundAmount = requestedAmount ?? refundable;
            var amountErrors = new ValidationErrors();
            PlatformShared.CheckMoney(amountErrors, "amount", refundAmount, refundable);
            amountErrors.ThrowIfAny();

            string? mpRefundId = null;
            if (!string.IsNullOrEmpty(mpPaymentId) &&
                !string.IsNullOrEmpty(paymentMethod) &&
                paymentMethod is not ("manual" or "credit"))
            {
                if (string.IsNullOrWhiteSpace(settings.MercadoPagoAccessToken))
                    throw ProblemException.Unavailable("payment_unavailable", "Pagamento indisponível", "O Mercado Pago não está configurado.");

                var idempKey = $"refund-{id}-{PlatformShared.FormatMoney(refunded)}-{PlatformShared.FormatMoney(refundAmount)}";
                decimal? partial = refundAmount == paid ? null : refundAmount;
                mpRefundId = await RefundMercadoPagoAsync(httpFactory, settings, mpPaymentId, partial, idempKey, tok);
            }

            var insRef = conn.Sql("""
                insert into invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """, tx);
            await insRef.ExecuteAsync([
                Guid.CreateVersion7(),
                id,
                refundAmount,
                trimmedReason,
                mpRefundId,
                caller.AccountId,
                now
            ], tok);

            await PartnerCommissions.ReverseAsync(conn, tx, id, company, refundAmount, now, tok);

            var nextRefunded = refunded + refundAmount;
            var nextStatus = nextRefunded < paid ? "paid" : "refunded";
            await conn.Sql("update invoice set refunded = $1, status = $2, updated_at = $3 where id = $4", tx).ExecuteAsync([nextRefunded, nextStatus, now, id], tok);

            var data = new JsonObject
            {
                ["amount"] = PlatformShared.FormatMoney(refundAmount),
                ["reason"] = trimmedReason,
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.refunded", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<string?> RefundMercadoPagoAsync(
        IHttpClientFactory httpFactory,
        AppSettings settings,
        string paymentId,
        decimal? amount,
        string idempotencyKey,
        CancellationToken ct)
    {
        var client = httpFactory.CreateClient("ExternalLookups");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{settings.MercadoPagoApiUrl}/v1/payments/{Uri.EscapeDataString(paymentId)}/refunds");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.MercadoPagoAccessToken);
        req.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        var payload = amount.HasValue ? new JsonObject { ["amount"] = amount.Value } : new JsonObject();
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await client.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new ProblemException(502, "payment_provider_error", "Falha no Mercado Pago", "Não foi possível processar o reembolso no Mercado Pago.");

        try
        {
            var node = JsonNode.Parse(text) as JsonObject;
            if (node is not null && node.TryGetPropertyValue("id", out var idNode) && idNode is not null)
                return idNode.ToString();
        }
        catch (JsonException)
        {
            // ignore parse failures
        }
        return null;
    }
}
