using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Billing;

/// <summary>A payment of Mercado Pago, as the invoices need it</summary>
public sealed record MpPayment(string Id, string Status, string StatusDetail, string ExternalReference, decimal TransactionAmount,
    string PaymentTypeId, string PaymentMethodId, DateTime? DateApproved, DateTime? DateOfExpiration, string QrCode,
    string QrCodeBase64, string TicketUrl)
{
    /// <summary>A payment not decided yet: a Pix not paid, a card in review</summary>
    public bool Waiting => Status is "pending" or "in_process" or "authorized";

    /// <summary>How the payment was made, as the invoices say it</summary>
    public string Method => PaymentMethodId == "pix" || PaymentTypeId == "bank_transfer" ? "pix"
        : PaymentTypeId == "ticket" ? "boleto"
        : PaymentTypeId.Length > 0 ? PaymentTypeId
        : "mercadopago";

    public PaymentView View() => new(Id, Status, StatusDetail, Method,
        Method == "pix" && QrCode.Length > 0 ? new PixView(QrCode, QrCodeBase64, TicketUrl, DateOfExpiration) : null);

    public static MpPayment Parse(JsonElement e)
    {
        string Text(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? "",
                JsonValueKind.Number => v.GetRawText(),
                _ => "",
            }
            : "";
        DateTime? Instant(string name) => DateTimeOffset.TryParse(Text(e, name), CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var t) ? t.UtcDateTime : null;
        var data = e.TryGetProperty("point_of_interaction", out var poi) && poi.ValueKind == JsonValueKind.Object
            && poi.TryGetProperty("transaction_data", out var td) ? td : default;
        var amount = decimal.TryParse(Text(e, "transaction_amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a : 0m;
        return new MpPayment(Text(e, "id"), Text(e, "status"), Text(e, "status_detail"), Text(e, "external_reference"), amount,
            Text(e, "payment_type_id"), Text(e, "payment_method_id"), Instant("date_approved"), Instant("date_of_expiration"),
            Text(data, "qr_code"), Text(data, "qr_code_base64"), Text(data, "ticket_url"));
    }
}

/// <summary>
/// What the Payment Brick of the frontend collects: the card token (made by Mercado Pago in
/// the browser; the card itself never reaches the API) or "pix", and the payer
/// </summary>
public sealed record MpPaymentRequest(string PaymentMethodId, string Token, string IssuerId, string Email, string DocumentType,
    string DocumentNumber);

/// <summary>
/// The client of the API of Mercado Pago (docs/10 §3.4): the payments of the Checkout
/// Transparente (card and Pix) and their refunds. Every write carries X-Idempotency-Key.
/// </summary>
public sealed class MercadoPago
{
    /// <summary>How long a Pix of an invoice can be paid</summary>
    public const int PixMinutes = 30;

    // One client for the process; its connections are renewed every 5 minutes, so a change of the
    // DNS of Mercado Pago is seen
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };
    private readonly string baseUrl;
    private readonly string token;

    private MercadoPago(string baseUrl, string token) => (this.baseUrl, this.token) = (baseUrl.TrimEnd('/'), token);

    /// <summary>The client of the settings, or null when the payments are off (no token)</summary>
    public static MercadoPago? Of(AppSettings settings) =>
        settings.MercadoPagoAccessToken.Length == 0 ? null : new MercadoPago(settings.MercadoPagoApiUrl, settings.MercadoPagoAccessToken);

    /// <summary>503 billing_unavailable: the payments are off</summary>
    public static ProblemException Unavailable() => new Problem(503, "billing_unavailable", "Pagamento indisponível",
        "O pagamento on-line não está disponível no momento. Fale com o suporte.").ToException();

    private static ProblemException ProviderError(string message) => new Problem(502, "payment_provider_error", "Falha no Mercado Pago",
        "O Mercado Pago não respondeu como esperado. Tente de novo em instantes. (" + message + ")").ToException();

    /// <summary>An answer of Mercado Pago other than 2xx</summary>
    private sealed class ProviderResponse(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    private async Task<JsonElement> Send(HttpMethod method, string path, string key, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, baseUrl + path);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        if (key.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Idempotency-Key", key);
        }
        using var response = await Http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Length > 1 << 20)
        {
            text = text[..(1 << 20)];
        }
        if ((int)response.StatusCode >= 300)
        {
            var shown = text.Trim();
            if (shown.Length > 300)
            {
                shown = shown[..300];
            }
            throw new ProviderResponse((int)response.StatusCode, $"{method.Method} {path}: {(int)response.StatusCode} {shown}");
        }
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<JsonElement> Call(HttpMethod method, string path, string key, JsonNode? body, CancellationToken ct)
    {
        try
        {
            return await Send(method, path, key, body, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw ProviderError(e.Message);
        }
    }

    private static string Day(DateTime t) => Clock.Text(t);

    /// <summary>
    /// Charges the open invoice: its total, never an amount of the client, in one installment;
    /// a Pix expires in PixMinutes
    /// </summary>
    public async Task<MpPayment> CreatePayment(AppSettings settings, Invoice inv, string planName, MpPaymentRequest r, string key,
        CancellationToken ct = default)
    {
        var payer = new JsonObject { ["email"] = r.Email };
        if (r.DocumentNumber.Length > 0)
        {
            payer["identification"] = new JsonObject { ["type"] = r.DocumentType, ["number"] = r.DocumentNumber };
        }
        var body = new JsonObject
        {
            ["transaction_amount"] = JsonValue.Create(Math.Round(inv.Total, 2)),
            ["description"] = $"Plano {planName} — fatura {inv.Number} ({Day(inv.PeriodStart)} a {Day(inv.PeriodEnd)})",
            ["external_reference"] = inv.Id.ToString(),
            ["payment_method_id"] = r.PaymentMethodId,
            ["payer"] = payer,
            ["statement_descriptor"] = "DECISAO",
            ["metadata"] = new JsonObject { ["company_id"] = inv.CompanyId, ["invoice_number"] = inv.Number },
        };
        if (r.PaymentMethodId == "pix")
        {
            body["date_of_expiration"] = new DateTimeOffset(Clock.Now().AddMinutes(PixMinutes)).ToOffset(Clock.SaoPaulo)
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        }
        else
        {
            body["token"] = r.Token;
            body["installments"] = 1;
            if (r.IssuerId.Length > 0)
            {
                body["issuer_id"] = long.Parse(r.IssuerId, CultureInfo.InvariantCulture);
            }
        }
        if (settings.MercadoPagoNotificationUrl.Length > 0)
        {
            body["notification_url"] = settings.MercadoPagoNotificationUrl;
        }
        JsonElement answer;
        try
        {
            answer = await Send(HttpMethod.Post, "/v1/payments", key, body, ct);
        }
        catch (ProviderResponse e) when (e.Status == (int)HttpStatusCode.BadRequest)
        {
            // The data of the payment (the e-mail, the document, the token of the card), not a
            // failure of Mercado Pago to try again
            throw new Problem(422, "payment_rejected", "Pagamento recusado",
                "O Mercado Pago não aceitou os dados do pagamento. Confira o e-mail, o CPF ou CNPJ e o cartão. (" + e.Message + ")").ToException();
        }
        catch (Exception e) when (e is ProviderResponse or HttpRequestException or TaskCanceledException or JsonException
                                  && !ct.IsCancellationRequested)
        {
            throw ProviderError(e.Message);
        }
        var payment = MpPayment.Parse(answer);
        return payment.Id.Length == 0 ? throw ProviderError("payment without id") : payment;
    }

    /// <summary>Reads the payment (what a webhook only announces)</summary>
    public async Task<MpPayment> GetPayment(string id, CancellationToken ct = default)
    {
        try
        {
            return MpPayment.Parse(await Send(HttpMethod.Get, "/v1/payments/" + id, "", null, ct));
        }
        catch (ProviderResponse e)
        {
            throw ProviderError(e.Message);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw ProviderError(e.Message);
        }
    }

    /// <summary>Refunds the payment: all of it (amount null) or a part; the id of the refund</summary>
    public async Task<string> RefundPayment(string payment, decimal? amount, string key, CancellationToken ct = default)
    {
        var body = new JsonObject();
        if (amount is { } a)
        {
            body["amount"] = JsonValue.Create(Math.Round(a, 2));
        }
        try
        {
            var answer = await Send(HttpMethod.Post, "/v1/payments/" + payment + "/refunds", key, body, ct);
            return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("id", out var id) ? id.ToString() : "";
        }
        catch (ProviderResponse e)
        {
            throw ProviderError(e.Message);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw ProviderError(e.Message);
        }
    }

    /// <summary>The most the ts of an x-signature may be away from now</summary>
    public static readonly TimeSpan WebhookTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Checks the x-signature of a webhook (ts=...,v1=...): the HMAC-SHA256, with the secret, of
    /// "id:{data.id};request-id:{x-request-id};ts:{ts};", leaving out what is missing; ts (seconds or
    /// milliseconds) within WebhookTolerance of now, so a captured notification is not replayed later
    /// </summary>
    public static bool SignatureValid(string secret, string signature, string requestId, string dataId)
    {
        if (secret.Length == 0)
        {
            return false;
        }
        string ts = "", v1 = "";
        foreach (var part in signature.Split(','))
        {
            var pair = part.Trim().Split('=', 2);
            var value = pair.Length > 1 ? pair[1] : "";
            if (pair[0] == "ts")
            {
                ts = value;
            }
            else if (pair[0] == "v1")
            {
                v1 = value;
            }
        }
        if (ts.Length == 0 || v1.Length == 0
            || !long.TryParse(ts, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
        {
            return false;
        }
        var age = Clock.Now() - (n > 1_000_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(n) : DateTimeOffset.FromUnixTimeSeconds(
            Math.Min(n, 253_402_300_799))).UtcDateTime;
        if (age < -WebhookTolerance || age > WebhookTolerance)
        {
            return false;
        }
        var manifest = new StringBuilder();
        if (dataId.Length > 0)
        {
            manifest.Append("id:").Append(dataId.ToLowerInvariant()).Append(';');
        }
        if (requestId.Length > 0)
        {
            manifest.Append("request-id:").Append(requestId).Append(';');
        }
        manifest.Append("ts:").Append(ts).Append(';');
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest.ToString())));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(v1.ToLowerInvariant()));
    }

    /// <summary>The x-signature of SignatureValid (for the tests and the fake server)</summary>
    public static string Sign(string secret, string requestId, string dataId, long ts)
    {
        var manifest = $"id:{dataId.ToLowerInvariant()};request-id:{requestId};ts:{ts};";
        return $"ts={ts},v1=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest)));
    }
}
