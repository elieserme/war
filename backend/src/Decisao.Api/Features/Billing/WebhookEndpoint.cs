using System.Text;
using System.Text.Json;
using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

public sealed record WebhookAnswer(bool Received);

/// <summary>
/// POST /v1/billing/mercadopago/webhook, public: the notification of Mercado Pago, signed
/// (x-signature) when MERCADOPAGO_WEBHOOK_SECRET is set. Each notification is kept in
/// payment_event once; the payment is read from Mercado Pago, never taken from the body. An
/// error answers 5xx, so Mercado Pago tries again.
/// </summary>
public sealed class WebhookEndpoint(AppDbContext db, AppSettings settings, Payments payments, ILogger<WebhookEndpoint> log)
    : EndpointWithoutRequest<WebhookAnswer>
{
    public override void Configure()
    {
        Post("/v1/billing/mercadopago/webhook");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var mp = MercadoPago.Of(settings) ?? throw MercadoPago.Unavailable();
        string raw;
        using (var reader = new StreamReader(HttpContext.Request.Body, Encoding.UTF8))
        {
            raw = await reader.ReadToEndAsync(ct);
        }
        JsonElement body = default;
        if (raw.Length > 0)
        {
            try
            {
                body = JsonDocument.Parse(raw).RootElement.Clone();
            }
            catch (JsonException)
            {
                throw Problem.BadRequest("O corpo não é um JSON.").ToException();
            }
        }
        static string Text(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
                ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind is JsonValueKind.Null ? "" : v.GetRawText()).Trim()
                : "";
        var query = HttpContext.Request.Query;
        string Query(string name, string fallback) => query.TryGetValue(name, out var v) && v.ToString().Length > 0 ? v.ToString() : fallback;
        var data = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var d) ? d : default;
        var dataId = Query("data.id", Text(data, "id"));
        var topic = Query("type", Text(body, "type"));
        if (topic.Length == 0)
        {
            // The old IPN: ?topic=payment&id=...
            topic = Query("topic", "");
            dataId = Query("id", dataId);
        }
        var requestId = HttpContext.Request.Headers["x-request-id"].ToString();
        // Without the secret nothing proves who sends: the webhook is off
        if (settings.MercadoPagoWebhookSecret.Length == 0)
        {
            throw MercadoPago.Unavailable();
        }
        if (!MercadoPago.SignatureValid(settings.MercadoPagoWebhookSecret, HttpContext.Request.Headers["x-signature"].ToString(),
                requestId, dataId))
        {
            throw new Problem(401, "invalid_signature", "Assinatura inválida", "A assinatura da notificação não confere.").ToException();
        }
        // The id goes into the path of the request to Mercado Pago: digits only
        if (topic == "payment" && dataId.Length > 0 && (dataId.Length > 30 || !dataId.All(char.IsAsciiDigit)))
        {
            throw Problem.BadRequest("Identificador de pagamento inválido.").ToException();
        }
        var external = Text(body, "id");
        if (external.Length == 0)
        {
            external = string.Join(":", topic, dataId, Text(body, "action"), requestId);
        }
        if (raw.Length == 0)
        {
            raw = "{}";
        }
        var inserted = await db.Database.SqlQuery<Guid>($"""
            insert into payment_event (id, provider, external_id, topic, resource_id, payload, received_at)
            values ({Ids.New()}, 'mercadopago', {external}, {topic}, {dataId}, {raw}::jsonb, now())
            on conflict (provider, external_id) do nothing returning id as "Value"
            """).ToListAsync(ct);
        Guid eventId;
        if (inserted.Count == 0)
        {
            var seen = await db.PaymentEvents.AsNoTracking().Where(e => e.Provider == "mercadopago" && e.ExternalId == external)
                .Select(e => new { e.Id, e.ProcessedAt }).FirstAsync(ct);
            if (seen.ProcessedAt is not null)
            {
                await Send.OkAsync(new WebhookAnswer(true), ct);
                return;
            }
            eventId = seen.Id;
        }
        else
        {
            eventId = inserted[0];
        }
        string note;
        try
        {
            if (topic != "payment" || dataId.Length == 0)
            {
                note = "ignored";
            }
            else
            {
                var payment = await mp.GetPayment(dataId, ct);
                (_, note) = await payments.Sync(payment, ct);
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            await Done(eventId, null, failure is ProblemException p ? p.Problem.Detail : failure.Message);
            log.LogWarning(failure, "Webhook of Mercado Pago {External} failed", external);
            throw;
        }
        await Done(eventId, Clock.Now(), note);
        await Send.OkAsync(new WebhookAnswer(true), ct);
    }

    private Task Done(Guid id, DateTime? processed, string message) =>
        db.PaymentEvents.Where(e => e.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(e => e.ProcessedAt, processed)
            .SetProperty(e => e.Error, message.Length == 0 ? null : message), CancellationToken.None);
}
