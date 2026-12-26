using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static readonly HttpClient MpHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private sealed class MpProviderResponseException(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    private static void RequireMercadoPagoCheckout(AppSettings settings)
    {
        if (string.IsNullOrEmpty(settings.MercadoPagoAccessToken) || string.IsNullOrEmpty(settings.MercadoPagoPublicKey))
            throw BillingUnavailable();
    }

    private static ProblemException BillingUnavailable() =>
        ProblemException.Unavailable("billing_unavailable", "Pagamento indisponível",
            "O pagamento on-line não está disponível no momento. Fale com o suporte.");

    private static ProblemException PaymentProviderError(string message) =>
        new(502, "payment_provider_error", "Falha no Mercado Pago",
            $"O Mercado Pago não respondeu como esperado. Tente de novo em instantes. ({message})");

    private static async Task<JsonElement> MpSendAsync(
        AppSettings settings,
        HttpMethod method,
        string path,
        string idempotencyKey,
        JsonObject? body,
        CancellationToken ct)
    {
        var url = settings.MercadoPagoApiUrl + path;
        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.MercadoPagoAccessToken);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (body is not null)
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (idempotencyKey.Length > 0)
            req.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);

        using var resp = await MpHttp.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (text.Length > 1 << 20)
            text = text[..(1 << 20)];

        if ((int)resp.StatusCode >= 300)
        {
            var shown = text.Trim();
            if (shown.Length > 300) shown = shown[..300];
            throw new MpProviderResponseException((int)resp.StatusCode, $"{method.Method} {path}: {(int)resp.StatusCode} {shown}");
        }

        if (text.Length == 0)
            return default;

        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
