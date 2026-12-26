using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<IResult> ConfirmInvoicePaymentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var inv = await db.ReadGlobalAsync(async (conn, token) =>
            await FindInvoiceAsync(conn, id, caller.CompanyId, token) ?? throw ProblemException.NotFound("Fatura"), ct);

        var paymentId = GetString(body, "paymentId")?.Trim();
        if (string.IsNullOrEmpty(paymentId) || !PaymentIdRegex().IsMatch(paymentId))
            throw ProblemException.Invalid("paymentId", "deve ser o número do pagamento");

        RequireMercadoPagoCheckout(settings);
        var payment = await MpGetPaymentAsync(settings, paymentId, ct);
        if (!string.Equals(payment.ExternalReference, inv.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            throw ProblemException.Invalid("paymentId", "não é um pagamento desta fatura");

        var logger = loggerFactory.CreateLogger("Decisao.Core.Billing");
        await SyncPaymentAsync(db, settings, logger, payment, ct);

        var detail = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var refreshed = await FindInvoiceAsync(conn, id, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            return await BuildInvoiceDetailAsync(conn, refreshed, token);
        }, ct);

        detail["paymentStatus"] = payment.Status;
        return Results.Json(detail, AppJsonContext.Default.JsonObject);
    }
}
