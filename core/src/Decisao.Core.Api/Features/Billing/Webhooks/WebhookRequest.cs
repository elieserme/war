using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<(string ExternalId, string Topic, string DataId, string Payload)> ReadWebhookAsync(
        HttpContext ctx, AppSettings settings, CancellationToken ct)
    {
        string raw;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
            raw = await reader.ReadToEndAsync(ct);

        JsonElement body = default;
        if (raw.Length > 0)
        {
            try
            {
                using var parsedDoc = JsonDocument.Parse(raw);
                body = parsedDoc.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw ProblemException.BadRequest("O corpo não é um JSON.");
            }
        }

        static string JsonText(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
                ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty
                    : v.ValueKind == JsonValueKind.Null ? string.Empty
                    : v.GetRawText()).Trim()
                : string.Empty;

        var query = ctx.Request.Query;
        string QueryVal(string name, string fallback) =>
            query.TryGetValue(name, out var v) && v.ToString().Length > 0 ? v.ToString() : fallback;

        var dataEl = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var dProp) ? dProp : default;
        var dataId = QueryVal("data.id", JsonText(dataEl, "id"));
        var topic = QueryVal("type", JsonText(body, "type"));
        if (topic.Length == 0)
        {
            topic = QueryVal("topic", string.Empty);
            dataId = QueryVal("id", dataId);
        }

        var requestId = ctx.Request.Headers["x-request-id"].ToString();
        var signature = ctx.Request.Headers["x-signature"].ToString();

        if (!IsWebhookSignatureValid(settings.MercadoPagoWebhookSecret, signature, requestId, dataId))
            throw new ProblemException(401, "invalid_signature", "Assinatura inválida",
                "A assinatura da notificação não confere.");

        if (topic == "payment" && dataId.Length > 0 && (dataId.Length > 30 || !dataId.All(char.IsAsciiDigit)))
            throw ProblemException.BadRequest("Identificador de pagamento inválido.");

        var externalId = JsonText(body, "id");
        if (externalId.Length == 0)
            externalId = string.Join(":", topic, dataId, JsonText(body, "action"), requestId);
        if (externalId.Length > 100)
            externalId = externalId[..100];

        var payloadJson = raw.Length == 0 ? "{}" : raw;

        return (externalId, topic, dataId, payloadJson);
    }
}
