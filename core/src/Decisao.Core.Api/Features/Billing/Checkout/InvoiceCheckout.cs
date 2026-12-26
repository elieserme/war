using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<IResult> GetInvoiceCheckoutAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var inv = await db.ReadGlobalAsync(async (conn, token) =>
            await FindInvoiceAsync(conn, id, caller.CompanyId, token) ?? throw ProblemException.NotFound("Fatura"), ct);

        if (inv.Status != "open")
            throw InvoiceNotOpen(inv.Number);

        RequireMercadoPagoCheckout(settings);
        var logger = loggerFactory.CreateLogger("Decisao.Core.Billing");
        var waiting = await GetWaitingPixAsync(db, settings, logger, inv, ct);

        var checkout = new JsonObject
        {
            ["publicKey"] = settings.MercadoPagoPublicKey,
            ["amount"] = FormatMoney2(inv.Total),
            ["payerEmail"] = caller.Email,
            ["pending"] = waiting is not null && waiting.Status != "approved" ? BuildPaymentView(waiting) : null
        };
        return Results.Json(checkout, AppJsonContext.Default.JsonObject);
    }

    private static async Task<MpPayment?> GetWaitingPixAsync(
        DbSession db,
        AppSettings settings,
        ILogger logger,
        InvoiceRow inv,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(inv.PendingPaymentId))
            return null;

        var p = await MpGetPaymentAsync(settings, inv.PendingPaymentId, ct);
        if (!Guid.TryParse(p.ExternalReference, out var reference) || reference != inv.Id)
            return null;
        if (p.Status == "approved")
        {
            await SyncPaymentAsync(db, settings, logger, p, ct);
            return p;
        }

        if (p.Method != "pix" || p.Status != "pending" || p.TransactionAmount != inv.Total
            || p.DateOfExpiration is not { } exp || exp < DateTimeOffset.UtcNow.AddMinutes(2))
        {
            return null;
        }

        return p;
    }
}
