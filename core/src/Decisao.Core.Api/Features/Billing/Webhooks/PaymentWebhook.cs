using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<IResult> HandleMercadoPagoWebhookAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger("Decisao.Core.Billing.Webhook");
        if (string.IsNullOrWhiteSpace(settings.MercadoPagoAccessToken) || string.IsNullOrWhiteSpace(settings.MercadoPagoWebhookSecret))
            throw BillingUnavailable();

        var (externalId, topic, dataId, payloadJson) = await ReadWebhookAsync(ctx, settings, ct);
        var (eventId, alreadyProcessed) = await ReceivePaymentEventAsync(db, externalId, topic, dataId, payloadJson, ct);
        if (alreadyProcessed)
            return Results.Json(new JsonObject { ["received"] = true }, AppJsonContext.Default.JsonObject);

        string note;
        try
        {
            if (topic != "payment" || dataId.Length == 0)
            {
                note = "ignored";
            }
            else
            {
                // The notification identifies the payment. Only the provider lookup supplies its amount and status.
                var payment = await MpGetPaymentAsync(settings, dataId, ct);
                note = await SyncPaymentAsync(db, settings, logger, payment, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var errMsg = ex is ProblemException pe ? pe.Detail : ex.Message;
            await SavePaymentEventResultAsync(db, eventId, processedAt: null, error: errMsg);
            logger.LogWarning(ex, "Mercado Pago webhook {ExternalId} failed", externalId);
            throw;
        }

        await SavePaymentEventResultAsync(db, eventId, processedAt: DateTimeOffset.UtcNow, error: note.Length == 0 ? null : note);
        return Results.Json(new JsonObject { ["received"] = true }, AppJsonContext.Default.JsonObject);
    }
}
