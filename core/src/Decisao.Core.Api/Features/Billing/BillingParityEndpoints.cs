using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Billing;

/// <summary>
/// Full Billing parity endpoints matching backend/src/Decisao.Api/Features/Billing/
/// (100% Native AOT compatible, zero reflection, parameterized Npgsql SQL).
/// </summary>
public static partial class BillingParityEndpoints
{
    private const int PixMinutes = 30;
    private static readonly TimeSpan WebhookTolerance = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);

    private static readonly HttpClient MpHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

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

    [GeneratedRegex("^[0-9]{1,30}$")]
    private static partial Regex PaymentIdRegex();

    [GeneratedRegex("^[a-z_]{2,30}$")]
    private static partial Regex PaymentMethodRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{8,200}$")]
    private static partial Regex CardTokenRegex();

    [GeneratedRegex("^[0-9]{11}$|^[0-9]{14}$")]
    private static partial Regex DocumentRegex();

    public static void MapBillingParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/billing").WithTags("Billing");

        MapRefundReviews(routes);
        group.MapGet("/invoices/{id:guid}", GetInvoiceDetailAsync)
            .WithSummary("Get billing invoice details including refunds and NFS-e summary");

        group.MapGet("/invoices/{id:guid}/checkout", GetInvoiceCheckoutAsync)
            .WithSummary("Get Mercado Pago Checkout Transparente payload and waiting Pix for an open invoice");

        group.MapPost("/invoices/{id:guid}/payments", PayInvoiceAsync)
            .WithSummary("Create a Mercado Pago card or Pix payment for an open invoice");

        group.MapPost("/invoices/{id:guid}/confirm", ConfirmInvoicePaymentAsync)
            .WithSummary("Fetch payment status from Mercado Pago and sync invoice/subscription immediately");

        group.MapGet("/invoices/{id:guid}/nfse/pdf", GetInvoiceNfsePdfAsync)
            .WithSummary("Get presigned URL for the platform NFS-e PDF of a paid invoice");

        group.MapGet("/invoices/{id:guid}/nfse/xml", GetInvoiceNfseXmlAsync)
            .WithSummary("Get presigned URL for the platform NFS-e XML of a paid invoice");

        group.MapPost("/mercadopago/webhook", HandleMercadoPagoWebhookAsync)
            .WithSummary("Receive Mercado Pago payment webhook notifications with HMAC-SHA256 verification");

        group.MapPut("/subscription/plan", ChangeSubscriptionPlanAsync)
            .WithSummary("Upgrade, downgrade, or cancel scheduled plan change for the current company subscription");
    }

    // =========================================================================
    // GET /v1/billing/invoices/{id:guid}
    // =========================================================================

    private static async Task<IResult> GetInvoiceDetailAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);
        var detail = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var inv = await FindInvoiceAsync(conn, id, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            return await BuildInvoiceDetailAsync(conn, inv, token);
        }, ct);

        return Results.Json(detail, AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // GET /v1/billing/invoices/{id:guid}/checkout
    // =========================================================================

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

    // =========================================================================
    // POST /v1/billing/invoices/{id:guid}/payments
    // =========================================================================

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
                await using var cmd = new NpgsqlCommand("""
                    update invoice
                    set pending_payment_id = $1, updated_at = $2
                    where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $3 and status = 'open'
                    """, conn, tx);
                cmd.Parameters.AddWithValue(payment.Id);
                cmd.Parameters.AddWithValue(DateTimeOffset.UtcNow);
                cmd.Parameters.AddWithValue(inv.Id);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await cmd.ExecuteNonQueryAsync(token);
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

    // =========================================================================
    // POST /v1/billing/invoices/{id:guid}/confirm
    // =========================================================================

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

    // =========================================================================
    // GET /v1/billing/invoices/{id:guid}/nfse/pdf & /xml
    // =========================================================================

    private static Task<IResult> GetInvoiceNfsePdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetInvoiceNfseFileAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetInvoiceNfseXmlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetInvoiceNfseFileAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetInvoiceNfseFileAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);

        var doc = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, invoice_number, number, customer_name, amount, xml_path, pdf_path, status
                from platform_fiscal_document
                where invoice_id = $1 and company_id = $2 and status in ('authorized', 'cancelling', 'cancelled')
                order by created_at desc
                limit 1
                """, conn);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("NFS-e da fatura");

            return (
                Id: r.GetGuid(0),
                InvoiceNumber: r.GetInt64(1),
                Number: r.IsDBNull(2) ? null : r.GetString(2),
                CustomerName: r.IsDBNull(3) ? null : r.GetString(3),
                Amount: r.GetDecimal(4),
                XmlPath: r.IsDBNull(5) ? null : r.GetString(5),
                PdfPath: r.IsDBNull(6) ? null : r.GetString(6),
                Status: r.GetString(7));
        }, ct);

        var path = fileKind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var (providerName, providerCnpj, description) = await db.ReadGlobalAsync(async (conn, token) =>
                {
                    await using var pCmd = new NpgsqlCommand("""
                        select coalesce(legal_name, 'decisao.net'),
                               coalesce(cnpj, '00000000000000'),
                               coalesce(nullif(nfse_description, ''), 'Licença de uso do software decisao.net (SaaS)')
                        from platform_fiscal_settings
                        where id = 1
                        """, conn);
                    await using var r = await pCmd.ExecuteReaderAsync(token);
                    if (await r.ReadAsync(token))
                        return (r.GetString(0), r.GetString(1), r.GetString(2));
                    return ("decisao.net", "00000000000000", "Licença de uso do software decisao.net (SaaS)");
                }, ct);

                var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                    Number: doc.Number ?? doc.InvoiceNumber.ToString(CultureInfo.InvariantCulture),
                    ProviderName: providerName,
                    ProviderCnpj: providerCnpj,
                    CustomerName: doc.CustomerName ?? caller.CompanyId,
                    ServiceDescription: $"{description} — Fatura {doc.InvoiceNumber}",
                    Amount: doc.Amount), ct);

                path = $"platform/fiscal/nfse/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await db.WriteGlobalAsync(async (conn, tx, token) =>
                {
                    await using var upd = new NpgsqlCommand("update platform_fiscal_document set pdf_path = $1, updated_at = $2 where id = $3", conn, tx);
                    upd.Parameters.AddWithValue(path);
                    upd.Parameters.AddWithValue(DateTimeOffset.UtcNow);
                    upd.Parameters.AddWithValue(doc.Id);
                    await upd.ExecuteNonQueryAsync(token);
                    return true;
                }, ct);
            }
            else
            {
                throw ProblemException.NotFound("XML da NFS-e da fatura não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var fileLabel = doc.Number ?? $"Fatura-{doc.InvoiceNumber}";
        var response = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"nfse-{fileLabel}.{fileKind}"
        };
        return Results.Json(response, AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // POST /v1/billing/mercadopago/webhook
    // =========================================================================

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

        var (eventId, alreadyProcessed) = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            Guid? insertedId = null;
            await using (var insCmd = new NpgsqlCommand("""
                insert into payment_event (id, provider, external_id, topic, resource_id, payload, received_at)
                values ($1, 'mercadopago', $2, $3, $4, $5::jsonb, now())
                on conflict (provider, external_id) do nothing
                returning id
                """, conn, tx))
            {
                insCmd.Parameters.AddWithValue(Guid.CreateVersion7());
                insCmd.Parameters.AddWithValue(externalId);
                insCmd.Parameters.AddWithValue(topic.Length > 50 ? topic[..50] : topic);
                insCmd.Parameters.AddWithValue(string.IsNullOrEmpty(dataId) ? (object)DBNull.Value : dataId);
                insCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, payloadJson);
                var scalar = await insCmd.ExecuteScalarAsync(token);
                if (scalar is Guid g) insertedId = g;
            }

            if (insertedId.HasValue)
                return (insertedId.Value, false);

            await using var findCmd = new NpgsqlCommand("""
                select id, processed_at
                from payment_event
                where provider = 'mercadopago' and external_id = $1
                """, conn, tx);
            findCmd.Parameters.AddWithValue(externalId);
            await using var r = await findCmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.Internal();
            return (r.GetGuid(0), !r.IsDBNull(1));
        }, ct);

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
                var payment = await MpGetPaymentAsync(settings, dataId, ct);
                note = await SyncPaymentAsync(db, settings, logger, payment, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var errMsg = ex is ProblemException pe ? pe.Detail : ex.Message;
            await MarkPaymentEventDoneAsync(db, eventId, processedAt: null, error: errMsg);
            logger.LogWarning(ex, "Mercado Pago webhook {ExternalId} failed", externalId);
            throw;
        }

        await MarkPaymentEventDoneAsync(db, eventId, processedAt: DateTimeOffset.UtcNow, error: note.Length == 0 ? null : note);
        return Results.Json(new JsonObject { ["received"] = true }, AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // PUT /v1/billing/subscription/plan
    // =========================================================================

    private static async Task<IResult> ChangeSubscriptionPlanAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var planIdStr = GetString(body, "planId")?.Trim();
        if (string.IsNullOrEmpty(planIdStr) || !Guid.TryParse(planIdStr, out var targetPlanId))
            throw ProblemException.Invalid("planId", "não deve ser nulo");

        caller.Require("billing.manage");

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;

            var sub = await LoadSubscriptionLockedAsync(conn, tx, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Assinatura");

            if (sub.Status == "canceled")
                throw ProblemException.Conflict("subscription_canceled", "A assinatura foi cancelada. Fale com o suporte.");

            var currentPlan = await LoadPlanByIdAsync(conn, tx, sub.PlanId, token)
                ?? throw ProblemException.NotFound("Plano");

            var targetPlan = await LoadActivePublicPlanByIdAsync(conn, tx, targetPlanId, token)
                ?? throw ProblemException.InvalidReference("planId");

            var (users, stores) = await LoadUsageCountsAsync(conn, tx, caller.CompanyId, now, token);

            Guid newPlanId = sub.PlanId;
            Guid? newNextPlanId = sub.NextPlanId;

            if (targetPlan.Id == currentPlan.Id)
            {
                newNextPlanId = null;
            }
            else if (sub.Status == "trialing" || targetPlan.Price >= currentPlan.Price)
            {
                EnsureUsageFitsPlan(targetPlan, users, stores);
                newPlanId = targetPlan.Id;
                newNextPlanId = null;
            }
            else
            {
                EnsureUsageFitsPlan(targetPlan, users, stores);
                newNextPlanId = targetPlan.Id;
            }

            await using (var updCmd = new NpgsqlCommand("""
                update subscription
                set plan_id = $1, next_plan_id = $2, updated_at = $3
                where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and company_id = $4
                """, conn, tx))
            {
                updCmd.Parameters.AddWithValue(newPlanId);
                updCmd.Parameters.AddWithValue(newNextPlanId.HasValue ? (object)newNextPlanId.Value : DBNull.Value);
                updCmd.Parameters.AddWithValue(now);
                updCmd.Parameters.AddWithValue(caller.CompanyId);
                await updCmd.ExecuteNonQueryAsync(token);
            }

            var updatedSub = sub with { PlanId = newPlanId, NextPlanId = newNextPlanId, UpdatedAt = now };
            var effectivePlan = newNextPlanId.HasValue
                ? (await LoadPlanByIdAsync(conn, tx, newNextPlanId.Value, token) ?? targetPlan)
                : (newPlanId == targetPlan.Id ? targetPlan : currentPlan);

            await RepriceOpenInvoicesAsync(conn, tx, settings, updatedSub, effectivePlan, now, token);
            return true;
        }, ct);

        var subView = await db.ReadGlobalAsync(async (conn, token) =>
            await BuildSubscriptionViewAsync(conn, caller.CompanyId, DateTimeOffset.UtcNow, token), ct);

        return Results.Json(subView, AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // Payment Sync, Reprice, Subscription Settlement & Commissions
    // =========================================================================

    private static async Task<string> SyncPaymentAsync(
        DbSession db,
        AppSettings settings,
        ILogger logger,
        MpPayment payment,
        CancellationToken ct)
    {
        if (!Guid.TryParse(payment.ExternalReference, out var invoiceId))
            return "external_reference is not an invoice";

        var companyId = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("select company_id from invoice where id = $1", conn);
            cmd.Parameters.AddWithValue(invoiceId);
            return await cmd.ExecuteScalarAsync(token) as string;
        }, ct);

        if (string.IsNullOrEmpty(companyId))
            return "invoice not found";

        var duplicate = false;
        var note = string.Empty;
        long invoiceNumber = 0;
        string invoiceStatus = string.Empty;

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sub = await LoadSubscriptionLockedAsync(conn, tx, companyId, token);

            await using (var lockInv = new NpgsqlCommand("select 1 from invoice where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and id = $1 for update", conn, tx))
            {
                lockInv.Parameters.AddWithValue(invoiceId);
                lockInv.Parameters.AddWithValue(companyId);
                await lockInv.ExecuteScalarAsync(token);
            }

            var inv = await FindInvoiceAsync(conn, invoiceId, companyId, token, tx);
            if (inv is null)
            {
                note = "invoice not found";
                return true;
            }

            invoiceNumber = inv.Number;
            invoiceStatus = inv.Status;

            if (payment.Status is "refunded" or "charged_back" &&
                !string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal))
                await RecordNoticeAsync(conn, tx, companyId, invoiceId, payment, token);

            switch (payment.Status)
            {
                case "approved" when inv.Status == "open" && payment.TransactionAmount < inv.Total:
                    note = string.Create(CultureInfo.InvariantCulture,
                        $"payment {payment.Id} approved for {payment.TransactionAmount:0.00}, below invoice {inv.Number} total {inv.Total:0.00}: ignored");
                    logger.LogWarning("Billing underpayment ignored: payment {Payment}, invoice {Invoice}, paid {Paid}, total {Total}",
                        payment.Id, inv.Id, payment.TransactionAmount, inv.Total);
                    break;

                case "approved" when inv.Status == "open":
                    await MarkInvoicePaidAsync(conn, tx, settings, inv, payment.Method, payment.TransactionAmount, payment.Id, null, now, token);
                    if (sub is not null)
                        await SettleSubscriptionAsync(conn, tx, settings, sub, now, token);
                    break;

                case "approved" when string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal):
                    break;

                case "approved":
                    duplicate = true;
                    break;

                case "refunded" or "charged_back"
                    when inv.Status == "paid" && string.Equals(inv.MpPaymentId, payment.Id, StringComparison.Ordinal) && RefundableAmount(inv) > 0:
                    var reason = payment.Status == "charged_back"
                        ? "Contestação do pagamento (chargeback)"
                        : "Estornado no Mercado Pago";
                    await RecordRefundAsync(conn, tx, inv, RefundableAmount(inv), reason, null, null, now, token);
                    break;
            }

            return true;
        }, ct);

        if (duplicate)
        {
            note = $"payment {payment.Id} approved for invoice {invoiceNumber}, which is {invoiceStatus}: refunded";
            if (!string.IsNullOrEmpty(settings.MercadoPagoAccessToken))
                await MpRefundPaymentAsync(settings, payment.Id, amount: null, idempotencyKey: "duplicate-" + payment.Id, ct);
        }

        return note;
    }

    private static async Task<bool> RepriceOpenInvoicesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        SubscriptionRow sub,
        PlanRow effectivePlan,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var openInvoices = new List<InvoiceRow>();
        await using (var cmd = new NpgsqlCommand($"""
            select {InvoiceSelectColumns}
            from invoice
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and status = 'open' and not annual_seat
            order by due_at asc, number asc
            for update
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(sub.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                openInvoices.Add(ReadInvoiceRow(r));
        }

        var statusChanged = false;
        foreach (var inv in openInvoices)
        {
            var amount = effectivePlan.Price;
            var discount = 0m;
            if (sub.DiscountPercent is { } pct && (sub.DiscountUntil is null || inv.PeriodStart < sub.DiscountUntil.Value))
                discount = Round2(amount * pct / 100m);

            await using (var delCred = new NpgsqlCommand("delete from company_credit where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and invoice_id = $1", conn, tx))
            {
                delCred.Parameters.AddWithValue(inv.Id);
                delCred.Parameters.AddWithValue(inv.CompanyId);
                await delCred.ExecuteNonQueryAsync(ct);
            }

            var balance = await LoadCreditBalanceAsync(conn, sub.CompanyId, ct, tx);
            var rest = Math.Max(amount - discount, 0m);
            var credit = 0m;
            if (balance > 0 && rest > 0)
            {
                credit = Math.Min(balance, rest);
                await using var insCred = new NpgsqlCommand("""
                    insert into company_credit (id, company_id, amount, invoice_id, reason, created_at)
                    values ($1, $2, $3, $4, 'Abatido na fatura', $5)
                    """, conn, tx);
                insCred.Parameters.AddWithValue(Guid.CreateVersion7());
                insCred.Parameters.AddWithValue(sub.CompanyId);
                insCred.Parameters.AddWithValue(-credit);
                insCred.Parameters.AddWithValue(inv.Id);
                insCred.Parameters.AddWithValue(now);
                await insCred.ExecuteNonQueryAsync(ct);
            }

            var total = Math.Max(rest - credit, 0m);
            var pendingId = inv.Total != total ? null : inv.PendingPaymentId;

            await using (var updInv = new NpgsqlCommand("""
                update invoice
                set plan_id = $1, amount = $2, discount = $3, credit_applied = $4,
                    total = $5, pending_payment_id = $6, updated_at = $7
                where tenant_id = public.core_tenant($9) and company_uuid = public.core_company($9) and id = $8
                """, conn, tx))
            {
                updInv.Parameters.AddWithValue(effectivePlan.Id);
                updInv.Parameters.AddWithValue(amount);
                updInv.Parameters.AddWithValue(discount);
                updInv.Parameters.AddWithValue(credit);
                updInv.Parameters.AddWithValue(total);
                updInv.Parameters.AddWithValue((object?)pendingId ?? DBNull.Value);
                updInv.Parameters.AddWithValue(now);
                updInv.Parameters.AddWithValue(inv.Id);
                updInv.Parameters.AddWithValue(inv.CompanyId);
                await updInv.ExecuteNonQueryAsync(ct);
            }

            if (total == 0m)
            {
                var repriced = inv with
                {
                    PlanId = effectivePlan.Id,
                    Amount = amount,
                    Discount = discount,
                    CreditApplied = credit,
                    Total = 0m,
                    PendingPaymentId = null
                };
                await MarkInvoicePaidAsync(conn, tx, settings, repriced, "credit", 0m, null, null, now, ct);
                if (await SettleSubscriptionAsync(conn, tx, settings, sub, now, ct))
                    statusChanged = true;
            }
        }

        return statusChanged;
    }

    private static async Task MarkInvoicePaidAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        InvoiceRow inv,
        string method,
        decimal amount,
        string? mpPaymentId,
        string? note,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using (var updInv = new NpgsqlCommand("""
            update invoice
            set status = 'paid',
                paid_at = $1,
                payment_method = $2,
                paid_amount = $3,
                mp_payment_id = coalesce($4, mp_payment_id),
                note = coalesce($5, note),
                pending_payment_id = null,
                updated_at = $1
            where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and id = $6
            """, conn, tx))
        {
            updInv.Parameters.AddWithValue(now);
            updInv.Parameters.AddWithValue(method);
            updInv.Parameters.AddWithValue(amount);
            updInv.Parameters.AddWithValue((object?)mpPaymentId ?? DBNull.Value);
            updInv.Parameters.AddWithValue((object?)note ?? DBNull.Value);
            updInv.Parameters.AddWithValue(inv.Id);
            updInv.Parameters.AddWithValue(inv.CompanyId);
            await updInv.ExecuteNonQueryAsync(ct);
        }

        if (amount > 0m)
        {
            await using var updSub = new NpgsqlCommand("""
                update subscription
                set last_paid_at = $1, updated_at = $1
                where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and company_id = $2
                """, conn, tx);
            updSub.Parameters.AddWithValue(now);
            updSub.Parameters.AddWithValue(inv.CompanyId);
            await updSub.ExecuteNonQueryAsync(ct);
        }

        await EarnCommissionAsync(conn, tx, inv, amount, now, ct);
        await EnqueueInvoiceNotificationAsync(conn, tx, settings, inv, amount, now, ct);
    }

    private static async Task<bool> SettleSubscriptionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        SubscriptionRow sub,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (sub.Status == "canceled")
            return false;

        var periodStart = sub.PeriodStart;
        var periodEnd = sub.PeriodEnd;
        var planId = sub.PlanId;
        var nextPlanId = sub.NextPlanId;

        var months = new List<(DateTimeOffset Start, DateTimeOffset End, Guid PlanId)>();
        await using (var mCmd = new NpgsqlCommand("""
            select period_start, period_end, plan_id
            from invoice
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1
              and status = 'paid' and not annual_seat
              and period_start <= $2
              and ($3::timestamptz is null or period_end > $3::timestamptz)
            order by period_start asc
            """, conn, tx))
        {
            mCmd.Parameters.AddWithValue(sub.CompanyId);
            mCmd.Parameters.AddWithValue(now);
            mCmd.Parameters.Add(new NpgsqlParameter
            {
                NpgsqlDbType = NpgsqlDbType.TimestampTz,
                Value = periodEnd.HasValue ? (object)periodEnd.Value : DBNull.Value
            });
            await using var r = await mCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                months.Add((
                    r.GetFieldValue<DateTimeOffset>(0),
                    r.GetFieldValue<DateTimeOffset>(1),
                    r.GetGuid(2)));
            }
        }

        foreach (var m in months)
        {
            periodStart = m.Start;
            periodEnd = m.End;
            planId = m.PlanId;
            if (nextPlanId == m.PlanId)
                nextPlanId = null;
        }

        DateTimeOffset? minDue = null;
        await using (var dueCmd = new NpgsqlCommand("""
            select min(due_at)
            from invoice
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and status = 'open' and not annual_seat
            """, conn, tx))
        {
            dueCmd.Parameters.AddWithValue(sub.CompanyId);
            var obj = await dueCmd.ExecuteScalarAsync(ct);
            if (obj is DateTimeOffset dto) minDue = dto;
            else if (obj is DateTime dt) minDue = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        var graceDays = settings.BillingGraceDays;
        var newStatus = minDue is { } d && now >= d.AddDays(graceDays) ? "read_only"
            : minDue is { } d2 && now >= d2 ? "past_due"
            : periodEnd.HasValue ? "active"
            : "trialing";

        var statusChanged = !string.Equals(newStatus, sub.Status, StringComparison.Ordinal);
        if (statusChanged || months.Count > 0)
        {
            await using var updCmd = new NpgsqlCommand("""
                update subscription
                set status = $1, period_start = $2, period_end = $3, plan_id = $4, next_plan_id = $5, updated_at = $6
                where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and company_id = $7
                """, conn, tx);
            updCmd.Parameters.AddWithValue(newStatus);
            updCmd.Parameters.AddWithValue(periodStart.HasValue ? (object)periodStart.Value : DBNull.Value);
            updCmd.Parameters.AddWithValue(periodEnd.HasValue ? (object)periodEnd.Value : DBNull.Value);
            updCmd.Parameters.AddWithValue(planId);
            updCmd.Parameters.AddWithValue(nextPlanId.HasValue ? (object)nextPlanId.Value : DBNull.Value);
            updCmd.Parameters.AddWithValue(now);
            updCmd.Parameters.AddWithValue(sub.CompanyId);
            await updCmd.ExecuteNonQueryAsync(ct);
        }

        return statusChanged;
    }

    private static async Task RecordRefundAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        InvoiceRow inv,
        decimal amount,
        string reason,
        string? mpRefundId,
        Guid? accountId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using (var ins = new NpgsqlCommand("""
            insert into invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
            values ($1, $2, $3, $4, $5, $6, $7)
            """, conn, tx))
        {
            ins.Parameters.AddWithValue(Guid.CreateVersion7());
            ins.Parameters.AddWithValue(inv.Id);
            ins.Parameters.AddWithValue(amount);
            ins.Parameters.AddWithValue(reason);
            ins.Parameters.AddWithValue((object?)mpRefundId ?? DBNull.Value);
            ins.Parameters.AddWithValue(accountId.HasValue ? (object)accountId.Value : DBNull.Value);
            ins.Parameters.AddWithValue(now);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await TakeBackCommissionAsync(conn, tx, inv, amount, now, ct);

        var newRefunded = inv.Refunded + amount;
        var paid = inv.PaidAmount ?? inv.Total;
        var newStatus = newRefunded < paid ? "paid" : "refunded";

        await using var upd = new NpgsqlCommand("""
            update invoice
            set refunded = $1, status = $2, updated_at = $3
            where tenant_id = public.core_tenant($5) and company_uuid = public.core_company($5) and id = $4
            """, conn, tx);
        upd.Parameters.AddWithValue(newRefunded);
        upd.Parameters.AddWithValue(newStatus);
        upd.Parameters.AddWithValue(now);
        upd.Parameters.AddWithValue(inv.Id);
        upd.Parameters.AddWithValue(inv.CompanyId);
        await upd.ExecuteNonQueryAsync(ct);
    }

    private static async Task EarnCommissionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        InvoiceRow inv,
        decimal paid,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (paid <= 0m) return;

        Guid partnerId = Guid.Empty;
        decimal pct = 0m;
        int? months = null;
        DateTimeOffset? since = null;
        var found = false;

        await using (var cmd = new NpgsqlCommand("""
            select p.id, p.commission_percent, p.commission_months, s.partner_since
            from subscription s
            join platform_partner p on p.id = s.partner_id
            where s.tenant_id = public.core_tenant($1) and s.company_uuid = public.core_company($1) and s.company_id = $1 and p.status = 'active'
            limit 1
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(inv.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                found = true;
                partnerId = r.GetGuid(0);
                pct = r.GetDecimal(1);
                months = r.IsDBNull(2) ? null : r.GetInt32(2);
                since = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            }
        }

        if (!found) return;

        var within = !months.HasValue || (since.HasValue && inv.PeriodStart < since.Value.AddMonths(months.Value));
        var commissionAmount = Round2(paid * pct / 100m);
        if (!within || commissionAmount <= 0m) return;

        await using (var dup = new NpgsqlCommand("select exists (select 1 from partner_commission where invoice_id = $1 and amount > 0)", conn, tx))
        {
            dup.Parameters.AddWithValue(inv.Id);
            if ((bool)(await dup.ExecuteScalarAsync(ct) ?? false))
                return;
        }

        await using var ins = new NpgsqlCommand("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, conn, tx);
        ins.Parameters.AddWithValue(Guid.CreateVersion7());
        ins.Parameters.AddWithValue(partnerId);
        ins.Parameters.AddWithValue(inv.CompanyId);
        ins.Parameters.AddWithValue(inv.CompanyName);
        ins.Parameters.AddWithValue(inv.Id);
        ins.Parameters.AddWithValue(Round2(paid));
        ins.Parameters.AddWithValue(pct);
        ins.Parameters.AddWithValue(commissionAmount);
        ins.Parameters.AddWithValue(now);
        await ins.ExecuteNonQueryAsync(ct);
    }

    private static async Task TakeBackCommissionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        InvoiceRow inv,
        decimal refunded,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid partnerId = Guid.Empty;
        string companyName = inv.CompanyName;
        decimal pct = 0m;
        var found = false;

        await using (var cmd = new NpgsqlCommand("""
            select partner_id, company_name, percent
            from partner_commission
            where invoice_id = $1 and amount > 0
            limit 1
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(inv.Id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                found = true;
                partnerId = r.GetGuid(0);
                companyName = r.GetString(1);
                pct = r.GetDecimal(2);
            }
        }

        if (!found) return;

        await using var leftCmd = new NpgsqlCommand("select coalesce(sum(amount), 0) from partner_commission where invoice_id = $1", conn, tx);
        leftCmd.Parameters.AddWithValue(inv.Id);
        var left = Convert.ToDecimal(await leftCmd.ExecuteScalarAsync(ct) ?? 0m, CultureInfo.InvariantCulture);

        var takeBack = Math.Min(Round2(refunded * pct / 100m), left);
        if (takeBack <= 0m) return;

        await using var ins = new NpgsqlCommand("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, conn, tx);
        ins.Parameters.AddWithValue(Guid.CreateVersion7());
        ins.Parameters.AddWithValue(partnerId);
        ins.Parameters.AddWithValue(inv.CompanyId);
        ins.Parameters.AddWithValue(companyName);
        ins.Parameters.AddWithValue(inv.Id);
        ins.Parameters.AddWithValue(-Round2(refunded));
        ins.Parameters.AddWithValue(pct);
        ins.Parameters.AddWithValue(-takeBack);
        ins.Parameters.AddWithValue(now);
        await ins.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnqueueInvoiceNotificationAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        InvoiceRow inv,
        decimal paidAmount,
        DateTimeOffset now,
        CancellationToken ct,
        string template = "invoice_paid")
    {
        var owners = new List<(string Name, string Email)>();
        await using (var cmd = new NpgsqlCommand("""
            select u.name, u.email
            from user_company uc
            join custom_user u on u.id = uc.user_id
            where uc.tenant_id = public.core_tenant($1) and uc.company_uuid = public.core_company($1) and uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) and u.blocked_at is null
            order by u.email
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(inv.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                owners.Add((r.GetString(0), r.GetString(1)));
        }

        if (owners.Count == 0) return;

        var planName = await GetPlanNameAsync(conn, inv.PlanId, ct, tx);
        foreach (var (name, email) in owners)
        {
            var payload = new JsonObject
            {
                ["name"] = name,
                ["company"] = inv.CompanyName,
                ["number"] = inv.Number.ToString(CultureInfo.InvariantCulture),
                ["total"] = FormatBrl(paidAmount),
                ["plan"] = planName,
                ["period"] = $"{FormatDatePtBr(inv.PeriodStart)} a {FormatDatePtBr(inv.PeriodEnd)}",
                ["dueOn"] = FormatDatePtBr(inv.DueAt),
                ["readOnlyOn"] = FormatDatePtBr(inv.DueAt.AddDays(settings.BillingGraceDays)),
                ["link"] = settings.WebUrl.TrimEnd('/') + "/settings/billing"
            };

            await using var ins = new NpgsqlCommand("""
                insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
                values ($1, $2, $3, $6, $4::jsonb, 'pending', 0, $5, $5)
                """, conn, tx);
            ins.Parameters.AddWithValue(Guid.CreateVersion7());
            ins.Parameters.AddWithValue(inv.CompanyId);
            ins.Parameters.AddWithValue(email);
            ins.Parameters.AddWithValue(NpgsqlDbType.Jsonb, payload.ToJsonString());
            ins.Parameters.AddWithValue(now);
            ins.Parameters.AddWithValue(template);
            await ins.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task MarkPaymentEventDoneAsync(DbSession db, Guid eventId, DateTimeOffset? processedAt, string? error)
    {
        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                update payment_event
                set processed_at = $1, error = $2
                where id = $3
                """, conn, tx);
            cmd.Parameters.AddWithValue(processedAt.HasValue ? (object)processedAt.Value : DBNull.Value);
            cmd.Parameters.AddWithValue((object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue(eventId);
            await cmd.ExecuteNonQueryAsync(token);
            return true;
        }, CancellationToken.None);
    }

    // =========================================================================
    // Mercado Pago HTTP Client + HMAC-SHA256 Verification (Zero Reflection)
    // =========================================================================

    private sealed record MpPaymentRequest(
        string PaymentMethodId,
        string Token,
        string IssuerId,
        string Email,
        string DocumentType,
        string DocumentNumber);

    private sealed record MpPayment(
        string Id,
        string Status,
        string StatusDetail,
        string ExternalReference,
        decimal TransactionAmount,
        decimal? RefundedAmount,
        string PaymentTypeId,
        string PaymentMethodId,
        DateTimeOffset? DateApproved,
        DateTimeOffset? DateOfExpiration,
        string QrCode,
        string QrCodeBase64,
        string TicketUrl)
    {
        public bool Waiting => Status is "pending" or "in_process" or "authorized";

        public string Method => PaymentMethodId == "pix" || PaymentTypeId == "bank_transfer" ? "pix"
            : PaymentTypeId == "ticket" ? "boleto"
            : PaymentTypeId.Length > 0 ? PaymentTypeId
            : "mercadopago";
    }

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

    private static MpPayment ParseMpPayment(JsonElement e)
    {
        static string FieldText(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
                ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() ?? string.Empty,
                    JsonValueKind.Number => v.GetRawText(),
                    _ => string.Empty
                }
                : string.Empty;

        DateTimeOffset? FieldInstant(string name) =>
            DateTimeOffset.TryParse(FieldText(e, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToUniversalTime()
                : null;

        var txData = e.ValueKind == JsonValueKind.Object
            && e.TryGetProperty("point_of_interaction", out var poi) && poi.ValueKind == JsonValueKind.Object
            && poi.TryGetProperty("transaction_data", out var td)
            ? td
            : default;

        var amount = decimal.TryParse(FieldText(e, "transaction_amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;

        return new MpPayment(
            Id: FieldText(e, "id"),
            Status: FieldText(e, "status"),
            StatusDetail: FieldText(e, "status_detail"),
            ExternalReference: FieldText(e, "external_reference"),
            TransactionAmount: amount,
            RefundedAmount: decimal.TryParse(FieldText(e, "transaction_amount_refunded"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var refunded) ? refunded : null,
            PaymentTypeId: FieldText(e, "payment_type_id"),
            PaymentMethodId: FieldText(e, "payment_method_id"),
            DateApproved: FieldInstant("date_approved"),
            DateOfExpiration: FieldInstant("date_of_expiration"),
            QrCode: FieldText(txData, "qr_code"),
            QrCodeBase64: FieldText(txData, "qr_code_base64"),
            TicketUrl: FieldText(txData, "ticket_url"));
    }

    internal static bool IsWebhookSignatureValid(string secret, string signature, string requestId, string dataId)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signature))
            return false;

        string ts = string.Empty, v1 = string.Empty;
        foreach (var part in signature.Split(','))
        {
            var pair = part.Trim().Split('=', 2);
            var value = pair.Length > 1 ? pair[1].Trim() : string.Empty;
            if (pair[0].Equals("ts", StringComparison.Ordinal))
                ts = value;
            else if (pair[0].Equals("v1", StringComparison.Ordinal))
                v1 = value;
        }

        if (ts.Length == 0 || v1.Length == 0 ||
            !long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var tsNum))
        {
            return false;
        }

        var tsInstant = tsNum > 1_000_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(tsNum)
            : DateTimeOffset.FromUnixTimeSeconds(Math.Min(tsNum, 253_402_300_799));

        var age = DateTimeOffset.UtcNow - tsInstant;
        if (age < -WebhookTolerance || age > WebhookTolerance)
            return false;

        var manifest = new StringBuilder();
        if (dataId.Length > 0)
            manifest.Append("id:").Append(dataId.ToLowerInvariant()).Append(';');
        if (requestId.Length > 0)
            manifest.Append("request-id:").Append(requestId).Append(';');
        manifest.Append("ts:").Append(ts).Append(';');

        var expectedHex = Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest.ToString())));

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedHex),
            Encoding.UTF8.GetBytes(v1.ToLowerInvariant()));
    }

    // =========================================================================
    // Validation & View Builders
    // =========================================================================

    private static MpPaymentRequest ParseAndValidatePaymentRequest(JsonObject body, string callerEmail)
    {
        var errors = new ValidationErrors();
        var method = string.Empty;
        var token = string.Empty;
        var issuer = string.Empty;
        var email = callerEmail;
        var documentType = string.Empty;
        var documentNumber = string.Empty;

        var rawMethod = GetString(body, "paymentMethodId");
        if (rawMethod is null || !PaymentMethodRegex().IsMatch(rawMethod))
            errors.Add("paymentMethodId", "deve ser pix ou a bandeira do cartão");
        else
            method = rawMethod;

        if (method != "pix" && method.Length > 0)
        {
            var rawToken = GetString(body, "token");
            if (rawToken is null || !CardTokenRegex().IsMatch(rawToken))
                errors.Add("token", "deve ser o token do cartão");
            else
                token = rawToken;

            var rawIssuer = GetString(body, "issuerId");
            if (!string.IsNullOrEmpty(rawIssuer))
            {
                if (!PaymentIdRegex().IsMatch(rawIssuer))
                    errors.Add("issuerId", "deve ser um número");
                issuer = rawIssuer;
            }
        }

        if (body.TryGetPropertyValue("payer", out var payerNode) && payerNode is JsonObject payerObj)
        {
            var rawEmail = GetString(payerObj, "email");
            if (!string.IsNullOrEmpty(rawEmail))
            {
                if (!rawEmail.Contains('@') || rawEmail.Length > 254)
                    errors.Add("payer.email", "deve ser um e-mail");
                email = rawEmail.Trim();
            }

            if (payerObj.TryGetPropertyValue("identification", out var idNode) && idNode is JsonObject idObj)
            {
                var rawNumber = GetString(idObj, "number");
                if (!string.IsNullOrEmpty(rawNumber))
                {
                    var digits = new string(rawNumber.Where(char.IsAsciiDigit).ToArray());
                    if (!DocumentRegex().IsMatch(digits))
                        errors.Add("payer.identification.number", "deve ser um CPF ou um CNPJ");
                    documentType = digits.Length == 14 ? "CNPJ" : "CPF";
                    documentNumber = digits;
                }
            }
        }

        errors.ThrowIfAny();
        return new MpPaymentRequest(method, token, issuer, email, documentType, documentNumber);
    }

    private static void EnsureUsageFitsPlan(PlanRow plan, long users, long stores)
    {
        if (plan.MaxUsers is { } maxUsers && users > maxUsers)
        {
            var unit = maxUsers == 1 ? "1 usuário" : $"{maxUsers} usuários";
            throw ProblemException.Conflict("plan_limit",
                $"O plano {plan.Name} permite até {unit}, e a empresa tem {users} (com os convites pendentes). Troque de plano em Configurações > Assinatura.");
        }
        if (plan.MaxStores is { } maxStores && stores > maxStores)
        {
            var unit = maxStores == 1 ? "1 loja" : $"{maxStores} lojas";
            throw ProblemException.Conflict("plan_limit",
                $"O plano {plan.Name} permite até {unit}, e a empresa tem {stores}. Troque de plano em Configurações > Assinatura.");
        }
    }

    private static JsonObject BuildPaymentView(MpPayment p)
    {
        JsonObject? pix = null;
        if (p.Method == "pix" && p.QrCode.Length > 0)
        {
            pix = new JsonObject
            {
                ["qrCode"] = p.QrCode,
                ["qrCodeBase64"] = p.QrCodeBase64,
                ["ticketUrl"] = p.TicketUrl,
                ["expiresAt"] = FormatInstantNullable(p.DateOfExpiration)
            };
        }

        return new JsonObject
        {
            ["id"] = p.Id,
            ["status"] = p.Status,
            ["statusDetail"] = p.StatusDetail,
            ["paymentMethod"] = p.Method,
            ["pix"] = pix
        };
    }

    private static async Task<JsonObject> BuildPaymentAnswerAsync(
        DbSession db,
        string companyId,
        Guid invoiceId,
        MpPayment payment,
        CancellationToken ct)
    {
        var invoiceDetail = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var inv = await FindInvoiceAsync(conn, invoiceId, companyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            return await BuildInvoiceDetailAsync(conn, inv, token);
        }, ct);

        return new JsonObject
        {
            ["payment"] = BuildPaymentView(payment),
            ["invoice"] = invoiceDetail
        };
    }

    private static async Task<JsonObject> BuildInvoiceDetailAsync(NpgsqlConnection conn, InvoiceRow inv, CancellationToken ct)
    {
        var planName = await GetPlanNameAsync(conn, inv.PlanId, ct);
        var obj = BuildInvoiceView(inv, planName);

        await using (var nfseCmd = new NpgsqlCommand("""
            select id, status, number, environment
            from platform_fiscal_document
            where invoice_id = $1
            order by created_at desc
            limit 1
            """, conn))
        {
            nfseCmd.Parameters.AddWithValue(inv.Id);
            await using var r = await nfseCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                obj["nfse"] = new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["status"] = r.GetString(1),
                    ["number"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["environment"] = r.GetString(3)
                };
            }
            else
            {
                obj["nfse"] = null;
            }
        }

        var refunds = new JsonArray();
        await using (var refCmd = new NpgsqlCommand("""
            select r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at
            from invoice_refund r
            left join platform_account a on a.id = r.account_id
            where r.invoice_id = $1
            order by r.created_at asc, r.id asc
            """, conn))
        {
            refCmd.Parameters.AddWithValue(inv.Id);
            await using var r = await refCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                refunds.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["amount"] = FormatMoney2(r.GetDecimal(1)),
                    ["reason"] = r.GetString(2),
                    ["mercadoPagoRefundId"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["by"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = FormatInstant(r.GetFieldValue<DateTimeOffset>(5))
                });
            }
        }

        obj["refunds"] = refunds;
        return obj;
    }

    private static JsonObject BuildInvoiceView(InvoiceRow inv, string planName) => new()
    {
        ["id"] = inv.Id.ToString(),
        ["number"] = inv.Number,
        ["companyId"] = inv.CompanyId,
        ["companyName"] = inv.CompanyName,
        ["plan"] = new JsonObject
        {
            ["id"] = inv.PlanId.ToString(),
            ["name"] = planName
        },
        ["periodStart"] = FormatInstant(inv.PeriodStart),
        ["periodEnd"] = FormatInstant(inv.PeriodEnd),
        ["amount"] = FormatMoney2(inv.Amount),
        ["discount"] = FormatMoney2(inv.Discount),
        ["creditApplied"] = FormatMoney2(inv.CreditApplied),
        ["total"] = FormatMoney2(inv.Total),
        ["refunded"] = FormatMoney2(inv.Refunded),
        ["refundable"] = FormatMoney2(RefundableAmount(inv)),
        ["paidAmount"] = inv.PaidAmount.HasValue ? FormatMoney2(inv.PaidAmount.Value) : null,
        ["status"] = inv.Status,
        ["dueAt"] = FormatInstant(inv.DueAt),
        ["paidAt"] = FormatInstantNullable(inv.PaidAt),
        ["paymentMethod"] = inv.PaymentMethod,
        ["paymentId"] = inv.MpPaymentId,
        ["note"] = inv.Note,
        ["createdAt"] = FormatInstant(inv.CreatedAt)
    };

    private static JsonObject BuildPlanView(PlanRow p) => new()
    {
        ["id"] = p.Id.ToString(),
        ["code"] = p.Code,
        ["name"] = p.Name,
        ["description"] = p.Description,
        ["price"] = FormatMoney2(p.Price),
        ["maxUsers"] = p.MaxUsers,
        ["maxStores"] = p.MaxStores,
        ["maxFiscalDocuments"] = p.MaxFiscalDocuments,
        ["active"] = p.Active,
        ["public"] = p.Public,
        ["isDefault"] = p.IsDefault,
        ["sortOrder"] = p.SortOrder
    };

    internal static async Task<JsonObject> BuildSubscriptionViewAsync(
        NpgsqlConnection conn,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        SubscriptionRow? sub = null;
        await using (var cmd = new NpgsqlCommand("""
            select company_id, plan_id, status, trial_ends_at, period_start, period_end,
                   next_plan_id, last_paid_at, discount_percent, discount_until, created_at, updated_at
            from subscription
            where tenant_id = public.core_tenant($1)
            """, conn))
        {
            cmd.Parameters.AddWithValue(companyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                sub = ReadSubscriptionRow(r);
        }

        if (sub is null)
            throw ProblemException.NotFound("Assinatura");

        var plan = await LoadPlanByIdAsync(conn, null, sub.PlanId, ct) ?? throw ProblemException.NotFound("Plano");
        if (plan.MaxUsers is int included)
        {
            await using var seats = new NpgsqlCommand("""
                select coalesce(sum(a.quantity),0) from seat_addon a join annual_seat_cycle c
                    on (c.tenant_id,c.company_uuid,c.id)=(a.tenant_id,a.company_uuid,a.cycle_id)
                where a.tenant_id=public.core_tenant($1) and c.starts_on <= $2 and c.ends_on > $2
                    and not exists (
                        select 1 from invoice i where i.tenant_id=a.tenant_id and i.company_uuid=a.company_uuid
                            and i.id=a.invoice_id and i.status in ('refunded','void'))
                    and a.deleted_at is null and c.deleted_at is null
                """, conn);
            seats.Parameters.AddWithValue(companyId);
            seats.Parameters.AddWithValue(BusinessDate.At(now));
            var extra = (long)(await seats.ExecuteScalarAsync(ct))!;
            plan = plan with { MaxUsers = (int)Math.Min(int.MaxValue, included + extra) };
        }
        var nextPlan = sub.NextPlanId.HasValue ? await LoadPlanByIdAsync(conn, null, sub.NextPlanId.Value, ct) : null;
        var (users, stores) = await LoadUsageCountsAsync(conn, null, companyId, now, ct);

        var local = now.ToOffset(SaoPauloOffset);
        var monthStart = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, SaoPauloOffset).ToUniversalTime();
        await using var fdCmd = new NpgsqlCommand("""
            select (select count(*) from fiscal_document where tenant_id = public.core_tenant($1) and created_at >= $2)
                 + (select count(*) from fiscal_event where tenant_id = public.core_tenant($1) and created_at >= $2)
            """, conn);
        fdCmd.Parameters.AddWithValue(companyId);
        fdCmd.Parameters.AddWithValue(monthStart);
        var fiscalDocs = (long)(await fdCmd.ExecuteScalarAsync(ct) ?? 0L);

        var credit = await LoadCreditBalanceAsync(conn, companyId, ct);

        JsonObject? openInvoiceView = null;
        await using (var openCmd = new NpgsqlCommand($"""
            select {InvoiceSelectColumns}
            from invoice
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and status = 'open'
            order by due_at asc, number asc
            limit 1
            """, conn))
        {
            openCmd.Parameters.AddWithValue(companyId);
            InvoiceRow? openInv = null;
            await using (var r = await openCmd.ExecuteReaderAsync(ct))
            {
                if (await r.ReadAsync(ct))
                    openInv = ReadInvoiceRow(r);
            }
            if (openInv is not null)
            {
                var openPlanName = await GetPlanNameAsync(conn, openInv.PlanId, ct);
                openInvoiceView = BuildInvoiceView(openInv, openPlanName);
            }
        }

        return new JsonObject
        {
            ["status"] = sub.Status,
            ["readOnly"] = sub.Status == "read_only",
            ["plan"] = BuildPlanView(plan),
            ["nextPlan"] = nextPlan is null ? null : BuildPlanView(nextPlan),
            ["trialEndsAt"] = FormatInstantNullable(sub.TrialEndsAt),
            ["periodStart"] = FormatInstantNullable(sub.PeriodStart),
            ["periodEnd"] = FormatInstantNullable(sub.PeriodEnd),
            ["lastPaidAt"] = FormatInstantNullable(sub.LastPaidAt),
            ["usage"] = new JsonObject
            {
                ["users"] = users,
                ["stores"] = stores,
                ["fiscalDocuments"] = fiscalDocs
            },
            ["discountPercent"] = sub.DiscountPercent.HasValue ? FormatMoney2(sub.DiscountPercent.Value) : null,
            ["discountUntil"] = FormatInstantNullable(sub.DiscountUntil),
            ["credit"] = FormatMoney2(credit),
            ["openInvoice"] = openInvoiceView,
            ["createdAt"] = FormatInstant(sub.CreatedAt)
        };
    }

    // =========================================================================
    // Data Models & Low-Level SQL Helpers
    // =========================================================================

    private const string InvoiceSelectColumns = """
        id, number, company_id, company_name, plan_id, period_start, period_end,
        amount, discount, credit_applied, total, refunded, paid_amount, status,
        due_at, paid_at, payment_method, mp_payment_id, pending_payment_id, note, created_at
        """;

    private sealed record InvoiceRow(
        Guid Id,
        long Number,
        string CompanyId,
        string CompanyName,
        Guid PlanId,
        DateTimeOffset PeriodStart,
        DateTimeOffset PeriodEnd,
        decimal Amount,
        decimal Discount,
        decimal CreditApplied,
        decimal Total,
        decimal Refunded,
        decimal? PaidAmount,
        string Status,
        DateTimeOffset DueAt,
        DateTimeOffset? PaidAt,
        string? PaymentMethod,
        string? MpPaymentId,
        string? PendingPaymentId,
        string? Note,
        DateTimeOffset CreatedAt);

    private sealed record SubscriptionRow(
        string CompanyId,
        Guid PlanId,
        string Status,
        DateTimeOffset? TrialEndsAt,
        DateTimeOffset? PeriodStart,
        DateTimeOffset? PeriodEnd,
        Guid? NextPlanId,
        DateTimeOffset? LastPaidAt,
        decimal? DiscountPercent,
        DateTimeOffset? DiscountUntil,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt);

    private sealed record PlanRow(
        Guid Id,
        string Code,
        string Name,
        string? Description,
        decimal Price,
        int? MaxUsers,
        int? MaxStores,
        int? MaxFiscalDocuments,
        bool Active,
        bool Public,
        bool IsDefault,
        int SortOrder);

    private static async Task<InvoiceRow?> FindInvoiceAsync(
        NpgsqlConnection conn,
        Guid id,
        string companyId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var sql = string.IsNullOrEmpty(companyId)
            ? $"select {InvoiceSelectColumns} from invoice where id = $1"
            : $"select {InvoiceSelectColumns} from invoice where id = $1 and tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and company_id = $2";

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(id);
        if (!string.IsNullOrEmpty(companyId))
            cmd.Parameters.AddWithValue(companyId);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadInvoiceRow(r) : null;
    }

    private static InvoiceRow ReadInvoiceRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        Number: r.GetInt64(1),
        CompanyId: r.GetString(2),
        CompanyName: r.GetString(3),
        PlanId: r.GetGuid(4),
        PeriodStart: r.GetFieldValue<DateTimeOffset>(5),
        PeriodEnd: r.GetFieldValue<DateTimeOffset>(6),
        Amount: r.GetDecimal(7),
        Discount: r.GetDecimal(8),
        CreditApplied: r.GetDecimal(9),
        Total: r.GetDecimal(10),
        Refunded: r.GetDecimal(11),
        PaidAmount: r.IsDBNull(12) ? null : r.GetDecimal(12),
        Status: r.GetString(13),
        DueAt: r.GetFieldValue<DateTimeOffset>(14),
        PaidAt: r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
        PaymentMethod: r.IsDBNull(16) ? null : r.GetString(16),
        MpPaymentId: r.IsDBNull(17) ? null : r.GetString(17),
        PendingPaymentId: r.IsDBNull(18) ? null : r.GetString(18),
        Note: r.IsDBNull(19) ? null : r.GetString(19),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(20));

    private static async Task<SubscriptionRow?> LoadSubscriptionLockedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select company_id, plan_id, status, trial_ends_at, period_start, period_end,
                   next_plan_id, last_paid_at, discount_percent, discount_until, created_at, updated_at
            from subscription
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1
            for update
            """, conn, tx);
        cmd.Parameters.AddWithValue(companyId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadSubscriptionRow(r) : null;
    }

    private static SubscriptionRow ReadSubscriptionRow(NpgsqlDataReader r) => new(
        CompanyId: r.GetString(0),
        PlanId: r.GetGuid(1),
        Status: r.GetString(2),
        TrialEndsAt: r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
        PeriodStart: r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
        PeriodEnd: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        NextPlanId: r.IsDBNull(6) ? null : r.GetGuid(6),
        LastPaidAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
        DiscountPercent: r.IsDBNull(8) ? null : r.GetDecimal(8),
        DiscountUntil: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(10),
        UpdatedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11));

    private static async Task<PlanRow?> LoadPlanByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid planId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1
            """, conn, tx);
        cmd.Parameters.AddWithValue(planId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadPlanRow(r) : null;
    }

    private static async Task<PlanRow?> LoadActivePublicPlanByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid planId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1 and active = true and public = true
            """, conn, tx);
        cmd.Parameters.AddWithValue(planId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadPlanRow(r) : null;
    }

    private static PlanRow ReadPlanRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        Code: r.GetString(1),
        Name: r.GetString(2),
        Description: r.IsDBNull(3) ? null : r.GetString(3),
        Price: r.GetDecimal(4),
        MaxUsers: r.IsDBNull(5) ? null : r.GetInt32(5),
        MaxStores: r.IsDBNull(6) ? null : r.GetInt32(6),
        MaxFiscalDocuments: r.IsDBNull(7) ? null : r.GetInt32(7),
        Active: r.GetBoolean(8),
        Public: r.GetBoolean(9),
        IsDefault: r.GetBoolean(10),
        SortOrder: r.GetInt32(11));

    private static async Task<string> GetPlanNameAsync(NpgsqlConnection conn, Guid planId, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand("select name from plan where id = $1", conn, tx);
        cmd.Parameters.AddWithValue(planId);
        return (await cmd.ExecuteScalarAsync(ct) as string) ?? string.Empty;
    }

    private static async Task<(long Users, long Stores)> LoadUsageCountsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select public.core_used_seats(public.core_tenant($1), $2),
                (select count(*) from active_store where tenant_id = public.core_tenant($1))
            """, conn, tx);
        cmd.Parameters.AddWithValue(companyId);
        cmd.Parameters.AddWithValue(now);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return (r.GetInt64(0), r.GetInt64(1));
    }

    private static async Task<decimal> LoadCreditBalanceAsync(
        NpgsqlConnection conn,
        string companyId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand("select coalesce(sum(amount), 0) from company_credit where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1", conn, tx);
        cmd.Parameters.AddWithValue(companyId);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync(ct) ?? 0m, CultureInfo.InvariantCulture);
    }

    private static decimal RefundableAmount(InvoiceRow inv) =>
        inv.Status != "paid" ? 0m : Math.Max((inv.PaidAmount ?? inv.Total) - inv.Refunded, 0m);

    private static ProblemException InvoiceNotOpen(long number) =>
        ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");

    private static async Task<JsonObject?> ReadJsonObjectAsync(HttpContext ctx, bool required, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 && !contentType.StartsWith("application/json", StringComparison.Ordinal) && !contentType.Contains("+json", StringComparison.Ordinal))
            throw ProblemException.UnsupportedMediaType();

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (required)
                throw ProblemException.Invalid("request", "não deve ser nulo");
            return null;
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw ProblemException.BadRequest($"JSON inválido: {ex.Message}");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }

    private static string? GetString(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
    }

    private static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    private static string FormatMoney2(decimal d) => Round2(d).ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatDatePtBr(DateTimeOffset dt) =>
        dt.ToOffset(SaoPauloOffset).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string FormatBrl(decimal d)
    {
        var text = Round2(d).ToString("F2", CultureInfo.InvariantCulture);
        var sign = string.Empty;
        if (text.StartsWith('-'))
        {
            sign = "-";
            text = text[1..];
        }
        var whole = text[..^3];
        var cents = text[^2..];
        var groups = new List<string>();
        while (whole.Length > 3)
        {
            groups.Insert(0, whole[^3..]);
            whole = whole[..^3];
        }
        groups.Insert(0, whole);
        return sign + "R$ " + string.Join(".", groups) + "," + cents;
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? FormatInstantNullable(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;
}
