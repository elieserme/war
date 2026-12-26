using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static readonly Dictionary<string, string> RejectionReasons = new(StringComparer.Ordinal)
    {
        ["cc_rejected_insufficient_amount"] = "O cartão não tem limite para este valor.",
        ["cc_rejected_bad_filled_security_code"] = "O código de segurança do cartão não confere.",
        ["cc_rejected_bad_filled_date"] = "A validade do cartão não confere.",
        ["cc_rejected_bad_filled_card_number"] = "O número do cartão não confere.",
        ["cc_rejected_bad_filled_other"] = "Confira os dados do cartão.",
        ["cc_rejected_call_for_authorize"] = "O banco do cartão pede que você autorize o pagamento. Ligue para ele e tente de novo.",
        ["cc_rejected_card_disabled"] = "O cartão está desativado. Fale com o banco ou use outro.",
        ["cc_rejected_duplicated_payment"] = "Um pagamento igual acabou de ser feito. Use outro cartão ou aguarde.",
        ["cc_rejected_high_risk"] = "O pagamento foi recusado pela análise de segurança. Tente Pix ou outro cartão.",
        ["cc_rejected_max_attempts"] = "Muitas tentativas com este cartão. Use outro ou Pix.",
    };

    private static async Task<IResult> PayInvoiceAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var (inv, planName) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var found = await FindInvoiceAsync(conn, id, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            var name = await GetPlanNameAsync(conn, found.PlanId, token);
            return (found, name);
        }, ct);

        var req = ParseAndValidatePaymentRequest(body!, caller.Email);
        if (inv.Status != "open")
            throw InvoiceNotOpen(inv.Number);

        RequireMercadoPagoCheckout(settings);
        var logger = loggerFactory.CreateLogger("Decisao.Core.Billing");

        if (req.PaymentMethodId == "pix")
        {
            var waiting = await GetWaitingPixAsync(db, settings, logger, inv, ct);
            if (waiting is not null)
            {
                var waitingAnswer = await BuildPaymentAnswerAsync(db, caller.CompanyId, id, waiting, ct);
                return Results.Json(waitingAnswer, AppJsonContext.Default.JsonObject);
            }
        }

        var idempotencyKey = ctx.Request.Headers["X-Idempotency-Key"].ToString().Trim();
        if (!Guid.TryParse(idempotencyKey, out _))
            idempotencyKey = Guid.CreateVersion7().ToString();

        var payment = await MpCreatePaymentAsync(settings, inv, planName, req, "payment-" + idempotencyKey, ct);
        if (!Guid.TryParse(payment.ExternalReference, out var reference) || reference != inv.Id)
            throw ProblemException.Invalid("paymentId", "não é um pagamento desta fatura");
        if (payment.Status == "approved")
        {
            await SyncPaymentAsync(db, settings, logger, payment, ct);
        }
        else if (payment.Waiting)
        {
            await db.WriteGlobalAsync(async (conn, tx, token) =>
            {
                var cmd = conn.Sql("""
                    update invoice
                    set pending_payment_id = $1, updated_at = $2
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
                      and id = $3 and status = 'open'
                    """, tx);
                await cmd.ExecuteAsync([payment.Id, DateTimeOffset.UtcNow, inv.Id, caller.CompanyId], token);
                return true;
            }, ct);
        }
        else
        {
            var detail = RejectionReasons.GetValueOrDefault(payment.StatusDetail,
                "O pagamento foi recusado. Tente outro cartão ou Pix.");
            throw new ProblemException(422, "payment_rejected", "Pagamento recusado", detail);
        }

        var answer = await BuildPaymentAnswerAsync(db, caller.CompanyId, id, payment, ct);
        return Results.Json(answer, AppJsonContext.Default.JsonObject);
    }
}
