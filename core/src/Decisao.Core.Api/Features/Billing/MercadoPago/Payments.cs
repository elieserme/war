using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private const int PixMinutes = 30;

    private static async Task<MpPayment> MpCreatePaymentAsync(
        AppSettings settings,
        InvoiceRow inv,
        string planName,
        MpPaymentRequest r,
        string idempotencyKey,
        CancellationToken ct)
    {
        var payer = new JsonObject { ["email"] = r.Email };
        if (r.DocumentNumber.Length > 0)
        {
            payer["identification"] = new JsonObject
            {
                ["type"] = r.DocumentType,
                ["number"] = r.DocumentNumber
            };
        }

        var body = new JsonObject
        {
            ["transaction_amount"] = JsonValue.Create(Round2(inv.Total)),
            ["description"] = $"Plano {planName} — fatura {inv.Number} ({FormatDatePtBr(inv.PeriodStart)} a {FormatDatePtBr(inv.PeriodEnd)})",
            ["external_reference"] = inv.Id.ToString(),
            ["payment_method_id"] = r.PaymentMethodId,
            ["payer"] = payer,
            ["statement_descriptor"] = "DECISAO",
            ["metadata"] = new JsonObject
            {
                ["company_id"] = inv.CompanyId,
                ["invoice_number"] = inv.Number
            }
        };

        if (r.PaymentMethodId == "pix")
        {
            body["date_of_expiration"] = DateTimeOffset.UtcNow.AddMinutes(PixMinutes)
                .ToOffset(SaoPauloOffset)
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        }
        else
        {
            body["token"] = r.Token;
            body["installments"] = 1;
            if (r.IssuerId.Length > 0 && long.TryParse(r.IssuerId, NumberStyles.None, CultureInfo.InvariantCulture, out var issuerLong))
                body["issuer_id"] = issuerLong;
        }

        if (!string.IsNullOrEmpty(settings.MercadoPagoNotificationUrl))
            body["notification_url"] = settings.MercadoPagoNotificationUrl;

        JsonElement answer;
        try
        {
            answer = await MpSendAsync(settings, HttpMethod.Post, "/v1/payments", idempotencyKey, body, ct);
        }
        catch (MpProviderResponseException ex) when (ex.Status == (int)HttpStatusCode.BadRequest)
        {
            throw new ProblemException(422, "payment_rejected", "Pagamento recusado",
                $"O Mercado Pago não aceitou os dados do pagamento. Confira o e-mail, o CPF ou CNPJ e o cartão. ({ex.Message})");
        }
        catch (Exception ex) when (ex is MpProviderResponseException or HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw PaymentProviderError(ex.Message);
        }

        var payment = ParseMpPayment(answer);
        return payment.Id.Length == 0 ? throw PaymentProviderError("payment without id") : payment;
    }

    private static async Task<MpPayment> MpGetPaymentAsync(AppSettings settings, string paymentId, CancellationToken ct)
    {
        try
        {
            var el = await MpSendAsync(settings, HttpMethod.Get, "/v1/payments/" + paymentId, string.Empty, null, ct);
            return ParseMpPayment(el);
        }
        catch (Exception ex) when (ex is MpProviderResponseException or HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw PaymentProviderError(ex.Message);
        }
    }

    private static async Task MpRefundPaymentAsync(AppSettings settings, string paymentId, decimal? amount, string idempotencyKey, CancellationToken ct)
    {
        var body = new JsonObject();
        if (amount.HasValue)
            body["amount"] = JsonValue.Create(Round2(amount.Value));

        try
        {
            await MpSendAsync(settings, HttpMethod.Post, $"/v1/payments/{paymentId}/refunds", idempotencyKey, body, ct);
        }
        catch (Exception ex) when (ex is MpProviderResponseException or HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw PaymentProviderError(ex.Message);
        }
    }
}
