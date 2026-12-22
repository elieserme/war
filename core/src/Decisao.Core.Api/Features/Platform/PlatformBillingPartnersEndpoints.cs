using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    [GeneratedRegex("^[A-Z0-9-]{3,30}$")]
    private static partial Regex ReferralCodeRegex();

    public static void MapPlatformBillingPartnersEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        // Invoices (6 ops)
        group.MapGet("/invoices", ListInvoicesAsync)
            .WithSummary("List platform invoices across companies (operator only)");

        group.MapGet("/invoices/{id:guid}", GetInvoiceAsync)
            .WithSummary("Get invoice details with refunds and NFS-e summary (operator only)");

        group.MapPost("/invoices/{id:guid}/due-date", ChangeInvoiceDueDateAsync)
            .WithSummary("Update due date of an open invoice and re-settle subscription (operator only)");

        group.MapPost("/invoices/{id:guid}/mark-paid", MarkInvoicePaidAsync)
            .WithSummary("Manually mark an open invoice as paid (operator only)");

        group.MapPost("/invoices/{id:guid}/nfse", IssueInvoiceNfseAsync)
            .WithSummary("Issue platform NFS-e for a paid invoice (operator only)");

        group.MapPost("/invoices/{id:guid}/refund", RefundInvoiceAsync)
            .WithSummary("Refund a paid invoice (full or partial) and adjust commissions (operator only)");

        // Partner Self-Service Portal (4 ops)
        group.MapGet("/partner", GetMyPartnerAsync)
            .WithSummary("Get authenticated partner profile and balance (partner only)");

        group.MapGet("/partner/commissions", ListMyPartnerCommissionsAsync)
            .WithSummary("List commissions of the authenticated partner (partner only)");

        group.MapGet("/partner/companies", ListMyPartnerCompaniesAsync)
            .WithSummary("List referred companies of the authenticated partner (partner only)");

        group.MapGet("/partner/payouts", ListMyPartnerPayoutsAsync)
            .WithSummary("List payouts of the authenticated partner (partner only)");

        // Partners Operator Management (8 ops)
        group.MapGet("/partners", ListPartnersAsync)
            .WithSummary("List all referral partners (operator only)");

        group.MapPost("/partners", CreatePartnerAsync)
            .WithSummary("Create a new referral partner (operator only)");

        group.MapGet("/partners/{id:guid}", GetPartnerAsync)
            .WithSummary("Get referral partner details and accounts (operator only)");

        group.MapPut("/partners/{id:guid}", UpdatePartnerAsync)
            .WithSummary("Update referral partner details (operator only)");

        group.MapGet("/partners/{id:guid}/commissions", ListPartnerCommissionsAsync)
            .WithSummary("List commissions of a specific partner (operator only)");

        group.MapGet("/partners/{id:guid}/companies", ListPartnerCompaniesAsync)
            .WithSummary("List referred companies of a specific partner (operator only)");

        group.MapGet("/partners/{id:guid}/payouts", ListPartnerPayoutsAsync)
            .WithSummary("List payouts of a specific partner (operator only)");

        group.MapPost("/partners/{id:guid}/payouts", CreatePartnerPayoutAsync)
            .WithSummary("Record a payout settling all unpaid commissions of a partner (operator only)");
    }

    // ---- Invoices ----

    private static async Task<IResult> ListInvoicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var q = ctx.Request.Query["q"].ToString().Trim();
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = ctx.Request.Query["companyId"].ToString().Trim();
        var now = DateTimeOffset.UtcNow;

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var pLike = args.Count;
                args.Add(q.ToUpperInvariant());
                var pUpper = args.Count;
                args.Add(q);
                var pExact = args.Count;
                where.Add($"(i.company_name ilike ${pLike} escape '\\' or i.company_id = ${pUpper} or i.number::text = ${pExact})");
            }
            if (!string.IsNullOrEmpty(status))
            {
                if (status == "overdue")
                {
                    args.Add(now);
                    where.Add($"(i.status = 'open' and i.due_at < ${args.Count})");
                }
                else
                {
                    args.Add(status);
                    where.Add($"i.status = ${args.Count}");
                }
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(companyId);
                where.Add($"i.company_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from invoice i {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                       i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                       i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                       i.mp_payment_id, i.note, i.created_at
                from invoice i
                left join plan p on p.id = i.plan_id
                {whereSql}
                order by i.created_at desc, i.number desc
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var list = new List<(Guid Id, JsonObject View)>();
            await using (var r = await cmd.ExecuteReaderAsync(tok))
            {
                while (await r.ReadAsync(tok))
                {
                    var invId = r.GetGuid(0);
                    list.Add((invId, PlatformBillingLogic.ReadInvoiceView(r)));
                }
            }

            await PlatformBillingLogic.AttachNfseSummariesAsync(conn, list, tok);
            var arr = new JsonArray();
            foreach (var entry in list) arr.Add((JsonNode)entry.View);
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetInvoiceAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> ChangeInvoiceDueDateAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        AccessCache accessCache,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetDateTimeOffset(body, "dueAt", out var dueAt) || dueAt is null)
            throw ProblemException.Invalid("dueAt", "não deve ser nulo");
        if (dueAt.Value <= DateTimeOffset.UtcNow)
            throw ProblemException.Invalid("dueAt", "deve ser uma data futura");

        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await LockInvoiceWithSubscriptionAsync(conn, tx, id, tok);

            await using var sel = new NpgsqlCommand(
                "select number, status, due_at from invoice where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string status;
            DateTimeOffset oldDue;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                oldDue = r.GetFieldValue<DateTimeOffset>(2);
            }

            if (status != "open")
                throw ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");

            await using var upd = new NpgsqlCommand("""
                update invoice
                set due_at = $1, due_soon_sent_at = null, overdue_sent_at = null, read_only_sent_at = null, updated_at = $2
                where id = $3
                """, conn, tx);
            upd.Parameters.AddWithValue(dueAt.Value);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, company, now, tok);

            var data = new JsonObject
            {
                ["from"] = PlatformShared.FormatInstant(oldDue),
                ["to"] = PlatformShared.FormatInstant(dueAt.Value),
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.due_changed", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        accessCache.InvalidateTenant(companyId);
        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> MarkInvoicePaidAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        AccessCache accessCache,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var note = PlatformShared.GetString(body, "note");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "note", note, 500);
        errors.ThrowIfAny();

        var trimmedNote = note!.Trim();
        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await LockInvoiceWithSubscriptionAsync(conn, tx, id, tok);

            await using var sel = new NpgsqlCommand(
                "select number, status, total from invoice where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string status;
            decimal total;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                total = r.GetDecimal(2);
            }

            if (status != "open")
                throw ProblemException.Conflict("invoice_not_open", $"A fatura {number} não está em aberto.");

            await PlatformBillingLogic.MarkInvoicePaidAsync(conn, tx, settings, id, "manual", total, null, trimmedNote, now, tok);
            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, company, now, tok);

            var data = new JsonObject
            {
                ["note"] = trimmedNote,
                ["total"] = PlatformShared.FormatMoney(total),
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.marked_paid", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        accessCache.InvalidateTenant(companyId);
        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> IssueInvoiceNfseAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var doc = await PlatformFiscalLogic.IssueInvoiceNfseAsync(db, sealer, storage, nfse, caller, id, ct);
        return PlatformShared.JsonAccepted(doc);
    }

    private static async Task<IResult> RefundInvoiceAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        IHttpClientFactory httpFactory,
        AccessCache accessCache,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);

        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "amount", out var requestedAmount))
            errors.Add("amount", "Valor inválido.");
        var reason = PlatformShared.GetString(body, "reason");
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmedReason = reason!.Trim();
        var companyId = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var company = await LockInvoiceWithSubscriptionAsync(conn, tx, id, tok);

            await using var sel = new NpgsqlCommand("""
                select number, status, total, paid_amount, refunded, payment_method, mp_payment_id, company_name
                from invoice
                where id = $1
                for update
                """, conn, tx);
            sel.Parameters.AddWithValue(id);

            long number;
            string status, companyName;
            decimal total, refunded;
            decimal? paidAmount;
            string? paymentMethod, mpPaymentId;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Fatura não encontrada.");
                number = r.GetInt64(0);
                status = r.GetString(1);
                total = r.GetDecimal(2);
                paidAmount = r.IsDBNull(3) ? null : r.GetDecimal(3);
                refunded = r.GetDecimal(4);
                paymentMethod = r.IsDBNull(5) ? null : r.GetString(5);
                mpPaymentId = r.IsDBNull(6) ? null : r.GetString(6);
                companyName = r.GetString(7);
            }

            var paid = paidAmount ?? total;
            var refundable = status == "paid" ? Math.Max(paid - refunded, 0m) : 0m;
            if (status != "paid" || refundable <= 0m)
                throw ProblemException.Conflict("invoice_not_paid", $"A fatura {number} não tem valor pago a reembolsar.");

            var refundAmount = requestedAmount ?? refundable;
            var amountErrors = new ValidationErrors();
            PlatformShared.CheckMoney(amountErrors, "amount", refundAmount, refundable);
            amountErrors.ThrowIfAny();

            string? mpRefundId = null;
            if (!string.IsNullOrEmpty(mpPaymentId) &&
                !string.IsNullOrEmpty(paymentMethod) &&
                paymentMethod is not ("manual" or "credit"))
            {
                if (string.IsNullOrWhiteSpace(settings.MercadoPagoAccessToken))
                    throw ProblemException.Unavailable("payment_unavailable", "Pagamento indisponível", "O Mercado Pago não está configurado.");

                var idempKey = $"refund-{id}-{PlatformShared.FormatMoney(refunded)}-{PlatformShared.FormatMoney(refundAmount)}";
                decimal? partial = refundAmount == paid ? null : refundAmount;
                mpRefundId = await RefundMercadoPagoAsync(httpFactory, settings.MercadoPagoAccessToken, mpPaymentId, partial, idempKey, tok);
            }

            await using var insRef = new NpgsqlCommand("""
                insert into invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """, conn, tx);
            insRef.Parameters.AddWithValue(Guid.CreateVersion7());
            insRef.Parameters.AddWithValue(id);
            insRef.Parameters.AddWithValue(refundAmount);
            insRef.Parameters.AddWithValue(trimmedReason);
            insRef.Parameters.AddWithValue((object?)mpRefundId ?? DBNull.Value);
            insRef.Parameters.AddWithValue(caller.AccountId);
            insRef.Parameters.AddWithValue(now);
            await insRef.ExecuteNonQueryAsync(tok);

            await PlatformBillingLogic.TakeBackCommissionAsync(conn, tx, id, company, refundAmount, now, tok);

            var nextRefunded = refunded + refundAmount;
            var nextStatus = nextRefunded < paid ? "paid" : "refunded";
            await using var updInv = new NpgsqlCommand(
                "update invoice set refunded = $1, status = $2, updated_at = $3 where id = $4",
                conn, tx);
            updInv.Parameters.AddWithValue(nextRefunded);
            updInv.Parameters.AddWithValue(nextStatus);
            updInv.Parameters.AddWithValue(now);
            updInv.Parameters.AddWithValue(id);
            await updInv.ExecuteNonQueryAsync(tok);

            var data = new JsonObject
            {
                ["amount"] = PlatformShared.FormatMoney(refundAmount),
                ["reason"] = trimmedReason,
                ["number"] = number,
                ["company"] = company
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "invoice.refunded", "invoice", id.ToString(), data, now, tok);
            return company;
        }, ct);

        accessCache.InvalidateTenant(companyId);
        var detail = await db.ReadGlobalAsync((conn, tok) => PlatformBillingLogic.LoadInvoiceDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<string?> RefundMercadoPagoAsync(
        IHttpClientFactory httpFactory,
        string accessToken,
        string paymentId,
        decimal? amount,
        string idempotencyKey,
        CancellationToken ct)
    {
        var client = httpFactory.CreateClient("ExternalLookups");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.mercadopago.com/v1/payments/{Uri.EscapeDataString(paymentId)}/refunds");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        var payload = amount.HasValue ? new JsonObject { ["amount"] = amount.Value } : new JsonObject();
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await client.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new ProblemException(502, "payment_provider_error", "Falha no Mercado Pago", "Não foi possível processar o reembolso no Mercado Pago.");

        try
        {
            var node = JsonNode.Parse(text) as JsonObject;
            if (node is not null && node.TryGetPropertyValue("id", out var idNode) && idNode is not null)
                return idNode.ToString();
        }
        catch (JsonException)
        {
            // ignore parse failures
        }
        return null;
    }

    private static async Task<string> LockInvoiceWithSubscriptionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        CancellationToken ct)
    {
        await using var findCompany = new NpgsqlCommand("select company_id from invoice where id = $1", conn, tx);
        findCompany.Parameters.AddWithValue(invoiceId);
        var companyId = await findCompany.ExecuteScalarAsync(ct) as string;
        if (companyId is null)
            throw ProblemException.NotFound("Fatura não encontrada.");

        // Lock subscription before invoice to keep consistent lock ordering
        await using var lockSub = new NpgsqlCommand("select 1 from subscription where company_id = $1 for update", conn, tx);
        lockSub.Parameters.AddWithValue(companyId);
        await lockSub.ExecuteScalarAsync(ct);
        return companyId;
    }

    // ---- Partner Self-Service Portal ----

    private static async Task<IResult> GetMyPartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync((conn, tok) => LoadPartnerViewAsync(conn, partnerId, tok), ct);
        // Operator notes are hidden from the partner portal
        view["notes"] = null;
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> ListMyPartnerCompaniesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerCompaniesCoreAsync(ctx, db, partnerId, ct);
    }

    private static async Task<IResult> ListMyPartnerCommissionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerCommissionsCoreAsync(ctx, db, partnerId, ct);
    }

    private static async Task<IResult> ListMyPartnerPayoutsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var (_, partnerId) = await PlatformShared.RequirePartnerAsync(ctx, db, ct);
        return await ListPartnerPayoutsCoreAsync(ctx, db, partnerId, ct);
    }

    // ---- Partners Operator Management ----

    private static async Task<IResult> ListPartnersAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var q = ctx.Request.Query["q"].ToString().Trim();
        var status = ctx.Request.Query["status"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var p = args.Count;
                where.Add($"(p.name ilike ${p} escape '\\' or p.referral_code ilike ${p} escape '\\' or p.email ilike ${p} escape '\\' or p.document ilike ${p} escape '\\')");
            }
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"p.status = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from platform_partner p {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code,
                       p.commission_percent, p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
                       (select count(*) from subscription s where s.partner_id = p.id),
                       (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id and c.payout_id is null),
                       (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id)
                from platform_partner p
                {whereSql}
                order by p.name, p.id
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadPartnerView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetPartnerAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var view = await LoadPartnerViewAsync(conn, id, tok);
            var accounts = new JsonArray();
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                where partner_id = $1
                order by name
                """, conn);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                accounts.Add((JsonNode)PlatformShared.ReadAccountView(r));

            view["accounts"] = accounts;
            return view;
        }, ct);

        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> CreatePartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var input = ParseAndValidatePartner(body);
        var id = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var code = input.ReferralCode is null
                ? await GenerateReferralCodeAsync(conn, tx, input.Name, tok)
                : await EnsureReferralFreeAsync(conn, tx, input.ReferralCode, id, tok);

            await using var ins = new NpgsqlCommand("""
                insert into platform_partner (
                    id, kind, name, document, email, phone, referral_code,
                    commission_percent, commission_months, pix_key, status, notes, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                """, conn, tx);
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(input.Kind);
            ins.Parameters.AddWithValue(input.Name);
            ins.Parameters.AddWithValue((object?)input.Document ?? DBNull.Value);
            ins.Parameters.AddWithValue((object?)input.Email ?? DBNull.Value);
            ins.Parameters.AddWithValue((object?)input.Phone ?? DBNull.Value);
            ins.Parameters.AddWithValue(code);
            ins.Parameters.AddWithValue(input.CommissionPercent);
            ins.Parameters.AddWithValue(input.CommissionMonths.HasValue ? (object)input.CommissionMonths.Value : DBNull.Value);
            ins.Parameters.AddWithValue((object?)input.PixKey ?? DBNull.Value);
            ins.Parameters.AddWithValue(input.Status);
            ins.Parameters.AddWithValue((object?)input.Notes ?? DBNull.Value);
            ins.Parameters.AddWithValue(now);
            ins.Parameters.AddWithValue(caller.AccountId);
            await ins.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.created", "partner", id.ToString(), BuildPartnerAudit(input, code), now, tok);
            return await LoadPartnerViewInTxAsync(conn, tx, id, tok);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + "/v1/platform/partners/" + id;
        return PlatformShared.JsonCreated(created);
    }

    private static async Task<IResult> UpdatePartnerAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var input = ParseAndValidatePartner(body);

        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand("select referral_code from platform_partner where id = $1 for update", conn, tx);
            sel.Parameters.AddWithValue(id);
            var existingCode = await sel.ExecuteScalarAsync(tok) as string;
            if (existingCode is null)
                throw ProblemException.NotFound("Parceiro não encontrado.");

            var code = input.ReferralCode is null
                ? existingCode
                : await EnsureReferralFreeAsync(conn, tx, input.ReferralCode, id, tok);

            await using var upd = new NpgsqlCommand("""
                update platform_partner
                set kind = $1, name = $2, document = $3, email = $4, phone = $5, referral_code = $6,
                    commission_percent = $7, commission_months = $8, pix_key = $9, status = $10, notes = $11, updated_at = $12
                where id = $13
                """, conn, tx);
            upd.Parameters.AddWithValue(input.Kind);
            upd.Parameters.AddWithValue(input.Name);
            upd.Parameters.AddWithValue((object?)input.Document ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)input.Email ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)input.Phone ?? DBNull.Value);
            upd.Parameters.AddWithValue(code);
            upd.Parameters.AddWithValue(input.CommissionPercent);
            upd.Parameters.AddWithValue(input.CommissionMonths.HasValue ? (object)input.CommissionMonths.Value : DBNull.Value);
            upd.Parameters.AddWithValue((object?)input.PixKey ?? DBNull.Value);
            upd.Parameters.AddWithValue(input.Status);
            upd.Parameters.AddWithValue((object?)input.Notes ?? DBNull.Value);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            await upd.ExecuteNonQueryAsync(tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.updated", "partner", id.ToString(), BuildPartnerAudit(input, code), now, tok);
            return await LoadPartnerViewInTxAsync(conn, tx, id, tok);
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> ListPartnerCompaniesAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerCompaniesCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> ListPartnerCommissionsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerCommissionsCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> ListPartnerPayoutsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerPayoutsCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> CreatePartnerPayoutAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var method = PlatformShared.GetString(body, "method");
        var reference = PlatformShared.GetString(body, "reference");
        var rawPaidAt = PlatformShared.GetString(body, "paidAt");

        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "method", method, 30);
        PlatformShared.CheckText(errors, "reference", reference, 255, required: false);

        var today = PlatformShared.SaoPauloToday();
        var paidAt = today;
        if (!string.IsNullOrWhiteSpace(rawPaidAt))
        {
            if (!DateOnly.TryParseExact(rawPaidAt.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDay))
                errors.Add("paidAt", "Data inválida.");
            else if (parsedDay > today)
                errors.Add("paidAt", "Não pode ser no futuro.");
            else
                paidAt = parsedDay;
        }
        errors.ThrowIfAny();

        var trimmedMethod = method!.Trim();
        var trimmedRef = PlatformShared.BlankNull(reference);
        var payoutId = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var lockPartner = new NpgsqlCommand("select 1 from platform_partner where id = $1 for update", conn, tx);
            lockPartner.Parameters.AddWithValue(id);
            if (await lockPartner.ExecuteScalarAsync(tok) is null)
                throw ProblemException.NotFound("Parceiro não encontrado.");

            await using var balCmd = new NpgsqlCommand(
                "select coalesce(sum(amount), 0) from partner_commission where partner_id = $1 and payout_id is null",
                conn, tx);
            balCmd.Parameters.AddWithValue(id);
            var balance = Convert.ToDecimal(await balCmd.ExecuteScalarAsync(tok) ?? 0m, CultureInfo.InvariantCulture);
            if (balance <= 0m)
                throw ProblemException.Conflict("nothing_to_pay", "O parceiro não tem saldo de comissões a pagar.");

            await using var ins = new NpgsqlCommand("""
                insert into partner_payout (id, partner_id, amount, paid_at, method, reference, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8)
                """, conn, tx);
            ins.Parameters.AddWithValue(payoutId);
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(balance);
            ins.Parameters.AddWithValue(paidAt);
            ins.Parameters.AddWithValue(trimmedMethod);
            ins.Parameters.AddWithValue((object?)trimmedRef ?? DBNull.Value);
            ins.Parameters.AddWithValue(caller.AccountId);
            ins.Parameters.AddWithValue(now);
            await ins.ExecuteNonQueryAsync(tok);

            await using var settleComm = new NpgsqlCommand(
                "update partner_commission set payout_id = $1 where partner_id = $2 and payout_id is null",
                conn, tx);
            settleComm.Parameters.AddWithValue(payoutId);
            settleComm.Parameters.AddWithValue(id);
            await settleComm.ExecuteNonQueryAsync(tok);

            var auditData = new JsonObject
            {
                ["payoutId"] = payoutId.ToString(),
                ["amount"] = PlatformShared.FormatMoney(balance),
                ["method"] = trimmedMethod
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.payout", "partner", id.ToString(), auditData, now, tok);

            await using var sel = new NpgsqlCommand("""
                select o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
                       (select count(*) from partner_commission c where c.payout_id = o.id), a.name
                from partner_payout o
                left join platform_account a on a.id = o.account_id
                where o.id = $1
                """, conn, tx);
            sel.Parameters.AddWithValue(payoutId);
            await using var r = await sel.ExecuteReaderAsync(tok);
            await r.ReadAsync(tok);
            return ReadPayoutView(r);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + $"/v1/platform/partners/{id}/payouts";
        return PlatformShared.JsonCreated(created);
    }

    // ---- Shared Partner Helpers ----

    private sealed record PartnerInput(
        string Kind,
        string Name,
        string? Document,
        string? Email,
        string? Phone,
        string? ReferralCode,
        decimal CommissionPercent,
        int? CommissionMonths,
        string? PixKey,
        string Status,
        string? Notes);

    private static PartnerInput ParseAndValidatePartner(JsonObject body)
    {
        var errors = new ValidationErrors();
        var kind = PlatformShared.GetString(body, "kind") ?? "other";
        var status = PlatformShared.GetString(body, "status") ?? "active";
        var name = PlatformShared.GetString(body, "name");
        var email = PlatformShared.BlankNull(PlatformShared.GetString(body, "email"));
        var pixKey = PlatformShared.BlankNull(PlatformShared.GetString(body, "pixKey"));
        var notes = PlatformShared.BlankNull(PlatformShared.GetString(body, "notes"));
        var doc = PlatformShared.BlankNull(PlatformShared.GetString(body, "document"));
        var phone = PlatformShared.BlankNull(PlatformShared.GetString(body, "phone"));
        var referral = PlatformShared.BlankNull(PlatformShared.GetString(body, "referralCode"));

        if (kind is not ("consultant" or "accountant" or "other"))
            errors.Add("kind", "deve corresponder a \"consultant|accountant|other\"");
        if (status is not ("active" or "inactive"))
            errors.Add("status", "deve corresponder a \"active|inactive\"");

        PlatformShared.CheckText(errors, "name", name, 255);

        if (email is not null)
        {
            if (!DocumentValidator.IsValidEmail(email))
                errors.Add("email", "deve ser um endereço de e-mail bem formado");
            else if (email.Length > 255)
                errors.Add("email", "tamanho deve ser entre 0 e 255");
            else
                email = DocumentValidator.NormalizeEmail(email);
        }

        if (pixKey is { Length: > 255 })
            errors.Add("pixKey", "tamanho deve ser entre 0 e 255");
        if (notes is { Length: > 2000 })
            errors.Add("notes", "tamanho deve ser entre 0 e 2000");

        if (doc is not null)
        {
            var normalized = DocumentValidator.NormalizeCnpj(doc);
            if (!(normalized.Length == 11 && DocumentValidator.IsValidCpf(normalized)) &&
                !(normalized.Length == 14 && DocumentValidator.IsValidCnpj(normalized)))
            {
                errors.Add("document", "CPF ou CNPJ inválido.");
            }
            doc = normalized;
        }

        if (phone is not null)
        {
            var digits = DocumentValidator.DigitsOnly(phone);
            if (digits.Length is < 10 or > 13)
                errors.Add("phone", "Telefone com DDD.");
            phone = digits;
        }

        if (referral is not null)
        {
            referral = referral.Trim().ToUpperInvariant();
            if (!ReferralCodeRegex().IsMatch(referral))
                errors.Add("referralCode", "De 3 a 30 letras, números ou hífens.");
        }

        if (!PlatformShared.TryGetDecimal(body, "commissionPercent", out var pct))
            errors.Add("commissionPercent", "Valor inválido.");
        else
        {
            pct ??= 0m;
            if (pct is < 0m or > 100m)
                errors.Add("commissionPercent", "De 0 a 100.");
            else if (pct != Math.Round(pct.Value, 2))
                errors.Add("commissionPercent", "no máximo 2 casas decimais");
        }

        if (!PlatformShared.TryGetInt(body, "commissionMonths", out var months))
            errors.Add("commissionMonths", "Valor inválido.");
        else if (months is < 1 or > 120)
            errors.Add("commissionMonths", "De 1 a 120 meses, ou vazio (sempre).");

        errors.ThrowIfAny();
        return new PartnerInput(kind, name!.Trim(), doc, email, phone, referral, pct!.Value, months, pixKey, status, notes);
    }

    private static JsonObject BuildPartnerAudit(PartnerInput input, string code) => new()
    {
        ["name"] = input.Name,
        ["kind"] = input.Kind,
        ["status"] = input.Status,
        ["referralCode"] = code,
        ["commissionPercent"] = PlatformShared.FormatMoney(input.CommissionPercent),
        ["commissionMonths"] = input.CommissionMonths
    };

    private static async Task<string> EnsureReferralFreeAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string code,
        Guid excludeId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select exists (select 1 from platform_partner where referral_code = $1 and id <> $2)",
            conn, tx);
        cmd.Parameters.AddWithValue(code);
        cmd.Parameters.AddWithValue(excludeId);
        if ((bool)(await cmd.ExecuteScalarAsync(ct) ?? false))
            throw ProblemException.Conflict("referral_code_taken", "Código de indicação já usado por outro parceiro.");
        return code;
    }

    private static async Task<string> GenerateReferralCodeAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string name,
        CancellationToken ct)
    {
        var first = (name + " PARCEIRO").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        var word = new StringBuilder();
        foreach (var ch in first.Normalize(NormalizationForm.FormD).ToUpperInvariant())
        {
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                word.Append(ch);
        }
        if (word.Length > 12) word.Length = 12;
        if (word.Length == 0) word.Append("PARCEIRO");

        for (var i = 0; i < 20; i++)
        {
            var code = $"{word}-{RandomNumberGenerator.GetInt32(10_000):0000}";
            await using var cmd = new NpgsqlCommand("select exists (select 1 from platform_partner where referral_code = $1)", conn, tx);
            cmd.Parameters.AddWithValue(code);
            if (!(bool)(await cmd.ExecuteScalarAsync(ct) ?? false))
                return code;
        }
        throw ProblemException.Conflict("referral_code_taken", "Não foi possível gerar um código livre: informe um.");
    }

    private static async Task EnsurePartnerExistsAsync(DbSession db, Guid partnerId, CancellationToken ct)
    {
        var exists = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("select exists (select 1 from platform_partner where id = $1)", conn);
            cmd.Parameters.AddWithValue(partnerId);
            return (bool)(await cmd.ExecuteScalarAsync(tok) ?? false);
        }, ct);
        if (!exists)
            throw ProblemException.NotFound("Parceiro não encontrado.");
    }

    private static async Task<JsonObject> LoadPartnerViewAsync(NpgsqlConnection conn, Guid partnerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code,
                   p.commission_percent, p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
                   (select count(*) from subscription s where s.partner_id = p.id),
                   (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id and c.payout_id is null),
                   (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id)
            from platform_partner p
            where p.id = $1
            """, conn);
        cmd.Parameters.AddWithValue(partnerId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound("Parceiro não encontrado.");
        return ReadPartnerView(r);
    }

    private static async Task<JsonObject> LoadPartnerViewInTxAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid partnerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code,
                   p.commission_percent, p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
                   (select count(*) from subscription s where s.partner_id = p.id),
                   (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id and c.payout_id is null),
                   (select coalesce(sum(c.amount), 0) from partner_commission c where c.partner_id = p.id)
            from platform_partner p
            where p.id = $1
            """, conn, tx);
        cmd.Parameters.AddWithValue(partnerId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound("Parceiro não encontrado.");
        return ReadPartnerView(r);
    }

    private static JsonObject ReadPartnerView(NpgsqlDataReader r) => new()
    {
        ["id"] = r.GetGuid(0).ToString(),
        ["kind"] = r.GetString(1),
        ["name"] = r.GetString(2),
        ["document"] = r.IsDBNull(3) ? null : r.GetString(3),
        ["email"] = r.IsDBNull(4) ? null : r.GetString(4),
        ["phone"] = r.IsDBNull(5) ? null : r.GetString(5),
        ["referralCode"] = r.GetString(6),
        ["commissionPercent"] = PlatformShared.FormatMoney(r.GetDecimal(7)),
        ["commissionMonths"] = r.IsDBNull(8) ? (int?)null : r.GetInt32(8),
        ["pixKey"] = r.IsDBNull(9) ? null : r.GetString(9),
        ["status"] = r.GetString(10),
        ["notes"] = r.IsDBNull(11) ? null : r.GetString(11),
        ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(12)),
        ["companies"] = r.GetInt64(13),
        ["balance"] = PlatformShared.FormatMoney(r.GetDecimal(14)),
        ["earned"] = PlatformShared.FormatMoney(r.GetDecimal(15))
    };

    private static async Task<IResult> ListPartnerCompaniesCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cnt = new NpgsqlCommand("select count(*) from subscription where partner_id = $1", conn);
            cnt.Parameters.AddWithValue(partnerId);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            await using var cmd = new NpgsqlCommand("""
                select c.id, c.trade_name, c.status, p.name, s.status, s.partner_since, c.created_at,
                       (select coalesce(sum(pc.amount), 0) from partner_commission pc where pc.partner_id = $1 and pc.company_id = c.id)
                from subscription s
                join company c on c.id = s.company_id
                join plan p on p.id = s.plan_id
                where s.partner_id = $1
                order by s.partner_since is null, s.partner_since desc, c.id
                limit $2 offset $3
                """, conn);
            cmd.Parameters.AddWithValue(partnerId);
            cmd.Parameters.AddWithValue(page.Size);
            cmd.Parameters.AddWithValue(page.Offset);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
            {
                var cid = r.GetString(0);
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = cid,
                    ["cnpj"] = cid,
                    ["tradeName"] = r.GetString(1),
                    ["status"] = r.GetString(2),
                    ["plan"] = r.GetString(3),
                    ["subscriptionStatus"] = r.GetString(4),
                    ["partnerSince"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["createdAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
                    ["earned"] = PlatformShared.FormatMoney(r.GetDecimal(7))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> ListPartnerCommissionsCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var unpaidOnly = string.Equals(ctx.Request.Query["unpaid"].ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var unpaidSql = unpaidOnly ? " and c.payout_id is null" : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from partner_commission c where c.partner_id = $1{unpaidSql}", conn);
            cnt.Parameters.AddWithValue(partnerId);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            await using var cmd = new NpgsqlCommand($"""
                select c.id, c.company_id, c.company_name, c.invoice_id, i.number, i.period_start,
                       c.base, c.percent, c.amount, c.payout_id, c.created_at
                from partner_commission c
                join invoice i on i.id = c.invoice_id
                where c.partner_id = $1{unpaidSql}
                order by c.created_at desc, c.id
                limit $2 offset $3
                """, conn);
            cmd.Parameters.AddWithValue(partnerId);
            cmd.Parameters.AddWithValue(page.Size);
            cmd.Parameters.AddWithValue(page.Offset);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["companyId"] = r.GetString(1),
                    ["companyName"] = r.GetString(2),
                    ["invoiceId"] = r.GetGuid(3).ToString(),
                    ["invoiceNumber"] = r.GetInt64(4),
                    ["periodStart"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["base"] = PlatformShared.FormatMoney(r.GetDecimal(6)),
                    ["percent"] = PlatformShared.FormatMoney(r.GetDecimal(7)),
                    ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(8)),
                    ["payoutId"] = r.IsDBNull(9) ? null : r.GetGuid(9).ToString(),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(10))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> ListPartnerPayoutsCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cnt = new NpgsqlCommand("select count(*) from partner_payout where partner_id = $1", conn);
            cnt.Parameters.AddWithValue(partnerId);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(tok) ?? 0L);

            await using var cmd = new NpgsqlCommand("""
                select o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
                       (select count(*) from partner_commission c where c.payout_id = o.id), a.name
                from partner_payout o
                left join platform_account a on a.id = o.account_id
                where o.partner_id = $1
                order by o.paid_at desc, o.created_at desc
                limit $2 offset $3
                """, conn);
            cmd.Parameters.AddWithValue(partnerId);
            cmd.Parameters.AddWithValue(page.Size);
            cmd.Parameters.AddWithValue(page.Offset);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadPayoutView(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static JsonObject ReadPayoutView(NpgsqlDataReader r) => new()
    {
        ["id"] = r.GetGuid(0).ToString(),
        ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(1)),
        ["paidAt"] = r.GetFieldValue<DateOnly>(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["method"] = r.GetString(3),
        ["reference"] = r.IsDBNull(4) ? null : r.GetString(4),
        ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
        ["commissions"] = r.GetInt64(6),
        ["accountName"] = r.IsDBNull(7) ? null : r.GetString(7)
    };
}

internal static class PlatformBillingLogic
{
    public static JsonObject ReadInvoiceView(NpgsqlDataReader r)
    {
        var status = r.GetString(14);
        var total = r.GetDecimal(11);
        var refunded = r.GetDecimal(12);
        var paidAmount = r.IsDBNull(13) ? (decimal?)null : r.GetDecimal(13);
        var paid = paidAmount ?? total;
        var refundable = status == "paid" ? Math.Max(paid - refunded, 0m) : 0m;

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["number"] = r.GetInt64(1),
            ["companyId"] = r.GetString(2),
            ["companyName"] = r.GetString(3),
            ["plan"] = new JsonObject
            {
                ["id"] = r.GetGuid(4).ToString(),
                ["name"] = r.GetString(5)
            },
            ["periodStart"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
            ["periodEnd"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
            ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(8)),
            ["discount"] = PlatformShared.FormatMoney(r.GetDecimal(9)),
            ["creditApplied"] = PlatformShared.FormatMoney(r.GetDecimal(10)),
            ["total"] = PlatformShared.FormatMoney(total),
            ["refunded"] = PlatformShared.FormatMoney(refunded),
            ["refundable"] = PlatformShared.FormatMoney(refundable),
            ["paidAmount"] = PlatformShared.FormatMoney(paidAmount),
            ["status"] = status,
            ["dueAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(15)),
            ["paidAt"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16)),
            ["paymentMethod"] = r.IsDBNull(17) ? null : r.GetString(17),
            ["paymentId"] = r.IsDBNull(18) ? null : r.GetString(18),
            ["note"] = r.IsDBNull(19) ? null : r.GetString(19),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(20)),
            ["nfse"] = null
        };
    }

    public static async Task AttachNfseSummariesAsync(
        NpgsqlConnection conn,
        List<(Guid Id, JsonObject View)> invoices,
        CancellationToken ct)
    {
        if (invoices.Count == 0)
            return;

        var ids = invoices.Select(x => x.Id).ToArray();
        var latest = new Dictionary<Guid, JsonObject>();
        await using var cmd = new NpgsqlCommand("""
            select invoice_id, id, status, number, environment
            from platform_fiscal_document
            where invoice_id = any($1)
            order by created_at asc
            """, conn);
        cmd.Parameters.AddWithValue(ids);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            latest[r.GetGuid(0)] = new JsonObject
            {
                ["id"] = r.GetGuid(1).ToString(),
                ["status"] = r.GetString(2),
                ["number"] = r.IsDBNull(3) ? null : r.GetString(3),
                ["environment"] = r.GetString(4)
            };
        }

        foreach (var (invId, view) in invoices)
        {
            if (latest.TryGetValue(invId, out var nfse))
                view["nfse"] = nfse.DeepClone();
        }
    }

    public static async Task<JsonArray> LoadCompanyInvoicesAsync(NpgsqlConnection conn, string companyId, int limit, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                   i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                   i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                   i.mp_payment_id, i.note, i.created_at
            from invoice i
            left join plan p on p.id = i.plan_id
            where i.company_id = $1 and i.status <> 'void'
            order by i.period_start desc, i.number desc
            limit $2
            """, conn);
        cmd.Parameters.AddWithValue(companyId);
        cmd.Parameters.AddWithValue(limit);

        var list = new List<(Guid Id, JsonObject View)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                list.Add((r.GetGuid(0), ReadInvoiceView(r)));
        }
        await AttachNfseSummariesAsync(conn, list, ct);

        var arr = new JsonArray();
        foreach (var item in list) arr.Add((JsonNode)item.View);
        return arr;
    }

    public static async Task<JsonObject> LoadInvoiceDetailAsync(NpgsqlConnection conn, Guid invoiceId, CancellationToken ct)
    {
        JsonObject? view = null;
        await using (var cmd = new NpgsqlCommand("""
            select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                   i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                   i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                   i.mp_payment_id, i.note, i.created_at
            from invoice i
            left join plan p on p.id = i.plan_id
            where i.id = $1
            """, conn))
        {
            cmd.Parameters.AddWithValue(invoiceId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                view = ReadInvoiceView(r);
        }

        if (view is null)
            throw ProblemException.NotFound("Fatura não encontrada.");

        await AttachNfseSummariesAsync(conn, [(invoiceId, view)], ct);

        var refunds = new JsonArray();
        await using (var refCmd = new NpgsqlCommand("""
            select r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at
            from invoice_refund r
            left join platform_account a on a.id = r.account_id
            where r.invoice_id = $1
            order by r.created_at, r.id
            """, conn))
        {
            refCmd.Parameters.AddWithValue(invoiceId);
            await using var r = await refCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                refunds.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(1)),
                    ["reason"] = r.GetString(2),
                    ["mercadoPagoRefundId"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["by"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5))
                });
            }
        }

        view["refunds"] = refunds;
        return view;
    }

    public static async Task<JsonObject?> LoadSubscriptionViewAsync(
        NpgsqlConnection conn,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid planId;
        Guid? nextPlanId;
        string status;
        DateTimeOffset? trialEndsAt, periodStart, periodEnd, lastPaidAt, discountUntil;
        decimal? discountPercent;
        DateTimeOffset createdAt;

        await using (var cmd = new NpgsqlCommand("""
            select plan_id, next_plan_id, status, trial_ends_at, period_start, period_end,
                   last_paid_at, discount_percent, discount_until, created_at
            from subscription
            where company_id = $1
            """, conn))
        {
            cmd.Parameters.AddWithValue(companyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return null;
            planId = r.GetGuid(0);
            nextPlanId = r.IsDBNull(1) ? null : r.GetGuid(1);
            status = r.GetString(2);
            trialEndsAt = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            periodStart = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
            periodEnd = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5);
            lastPaidAt = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6);
            discountPercent = r.IsDBNull(7) ? null : r.GetDecimal(7);
            discountUntil = r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8);
            createdAt = r.GetFieldValue<DateTimeOffset>(9);
        }

        var planObj = await LoadPlanJsonAsync(conn, planId, ct);
        var nextPlanObj = nextPlanId.HasValue ? await LoadPlanJsonAsync(conn, nextPlanId.Value, ct) : null;

        long usersCount, storesCount, fiscalCount;
        decimal credit;
        var monthStart = PlatformShared.SaoPauloMonthStart(PlatformShared.SaoPauloLocal(now).Year, PlatformShared.SaoPauloLocal(now).Month);
        await using (var uCmd = new NpgsqlCommand("""
            select
                (select count(*) from membership where tenant_id = public.core_tenant($1) and status = 'active')
                + (select count(*) from invitation where company_id = $1 and status = 'pending' and expires_at > $2),
                (select count(*) from store where tenant_id = public.core_tenant($1) and deleted_at is null),
                (select count(*) from fiscal_document where tenant_id = public.core_tenant($1) and created_at >= $3)
                + (select count(*) from fiscal_event where tenant_id = public.core_tenant($1) and created_at >= $3),
                (select coalesce(sum(amount), 0) from company_credit where company_id = $1)
            """, conn))
        {
            uCmd.Parameters.AddWithValue(companyId);
            uCmd.Parameters.AddWithValue(now);
            uCmd.Parameters.AddWithValue(monthStart);
            await using var r = await uCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            usersCount = r.GetInt64(0);
            storesCount = r.GetInt64(1);
            fiscalCount = r.GetInt64(2);
            credit = r.GetDecimal(3);
        }

        JsonObject? openInvoice = null;
        await using (var oCmd = new NpgsqlCommand("""
            select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                   i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                   i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                   i.mp_payment_id, i.note, i.created_at
            from invoice i
            left join plan p on p.id = i.plan_id
            where i.company_id = $1 and i.status = 'open'
            order by i.due_at asc, i.number asc
            limit 1
            """, conn))
        {
            oCmd.Parameters.AddWithValue(companyId);
            await using var r = await oCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                openInvoice = ReadInvoiceView(r);
        }

        return new JsonObject
        {
            ["status"] = status,
            ["readOnly"] = status == "read_only",
            ["plan"] = planObj,
            ["nextPlan"] = nextPlanObj,
            ["trialEndsAt"] = PlatformShared.FormatInstant(trialEndsAt),
            ["periodStart"] = PlatformShared.FormatInstant(periodStart),
            ["periodEnd"] = PlatformShared.FormatInstant(periodEnd),
            ["lastPaidAt"] = PlatformShared.FormatInstant(lastPaidAt),
            ["usage"] = new JsonObject
            {
                ["users"] = usersCount,
                ["stores"] = storesCount,
                ["fiscalDocuments"] = fiscalCount
            },
            ["discountPercent"] = PlatformShared.FormatMoney(discountPercent),
            ["discountUntil"] = PlatformShared.FormatInstant(discountUntil),
            ["credit"] = PlatformShared.FormatMoney(credit),
            ["openInvoice"] = openInvoice,
            ["createdAt"] = PlatformShared.FormatInstant(createdAt)
        };
    }

    private static async Task<JsonObject?> LoadPlanJsonAsync(NpgsqlConnection conn, Guid planId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1
            """, conn);
        cmd.Parameters.AddWithValue(planId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return null;

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["code"] = r.GetString(1),
            ["name"] = r.GetString(2),
            ["description"] = r.IsDBNull(3) ? null : r.GetString(3),
            ["price"] = PlatformShared.FormatMoney(r.GetDecimal(4)),
            ["maxUsers"] = r.IsDBNull(5) ? (int?)null : r.GetInt32(5),
            ["maxStores"] = r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
            ["maxFiscalDocuments"] = r.IsDBNull(7) ? (int?)null : r.GetInt32(7),
            ["active"] = r.GetBoolean(8),
            ["public"] = r.GetBoolean(9),
            ["isDefault"] = r.GetBoolean(10),
            ["sortOrder"] = r.GetInt32(11)
        };
    }

    public static async Task RepriceOpenInvoicesAndSettleAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid effectivePlanId;
        decimal planPrice;
        decimal? discountPercent;
        DateTimeOffset? discountUntil;

        await using (var subCmd = new NpgsqlCommand("""
            select coalesce(s.next_plan_id, s.plan_id), p.price, s.discount_percent, s.discount_until
            from subscription s
            join plan p on p.id = coalesce(s.next_plan_id, s.plan_id)
            where s.company_id = $1
            """, conn, tx))
        {
            subCmd.Parameters.AddWithValue(companyId);
            await using var r = await subCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return;
            effectivePlanId = r.GetGuid(0);
            planPrice = r.GetDecimal(1);
            discountPercent = r.IsDBNull(2) ? null : r.GetDecimal(2);
            discountUntil = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
        }

        var openInvoices = new List<(Guid Id, DateTimeOffset PeriodStart, decimal OldTotal)>();
        await using (var oCmd = new NpgsqlCommand("""
            select id, period_start, total
            from invoice
            where company_id = $1 and status = 'open'
            order by period_start asc, number asc
            for update
            """, conn, tx))
        {
            oCmd.Parameters.AddWithValue(companyId);
            await using var r = await oCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                openInvoices.Add((r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetDecimal(2)));
        }

        foreach (var (invId, periodStart, oldTotal) in openInvoices)
        {
            var discount = 0m;
            if (discountPercent is { } pct && (!discountUntil.HasValue || periodStart < discountUntil.Value))
                discount = PlatformShared.Round2(planPrice * pct / 100m);

            await using (var delCred = new NpgsqlCommand("delete from company_credit where invoice_id = $1", conn, tx))
            {
                delCred.Parameters.AddWithValue(invId);
                await delCred.ExecuteNonQueryAsync(ct);
            }

            decimal balance;
            await using (var balCmd = new NpgsqlCommand(
                "select coalesce(sum(amount), 0) from company_credit where company_id = $1",
                conn, tx))
            {
                balCmd.Parameters.AddWithValue(companyId);
                balance = Convert.ToDecimal(await balCmd.ExecuteScalarAsync(ct) ?? 0m, CultureInfo.InvariantCulture);
            }

            var rest = planPrice - discount;
            var creditApplied = 0m;
            if (balance > 0m)
            {
                creditApplied = Math.Min(balance, rest);
                await using var insCred = new NpgsqlCommand("""
                    insert into company_credit (id, company_id, amount, invoice_id, reason, created_at)
                    values ($1, $2, $3, $4, 'Abatido na fatura', $5)
                    """, conn, tx);
                insCred.Parameters.AddWithValue(Guid.CreateVersion7());
                insCred.Parameters.AddWithValue(companyId);
                insCred.Parameters.AddWithValue(-creditApplied);
                insCred.Parameters.AddWithValue(invId);
                insCred.Parameters.AddWithValue(now);
                await insCred.ExecuteNonQueryAsync(ct);
            }

            var nextTotal = rest - creditApplied;
            var clearPending = nextTotal != oldTotal;
            await using (var updInv = new NpgsqlCommand($"""
                update invoice
                set plan_id = $1, amount = $2, discount = $3, credit_applied = $4, total = $5,
                    {(clearPending ? "pending_payment_id = null, " : "")}updated_at = $6
                where id = $7
                """, conn, tx))
            {
                updInv.Parameters.AddWithValue(effectivePlanId);
                updInv.Parameters.AddWithValue(planPrice);
                updInv.Parameters.AddWithValue(discount);
                updInv.Parameters.AddWithValue(creditApplied);
                updInv.Parameters.AddWithValue(nextTotal);
                updInv.Parameters.AddWithValue(now);
                updInv.Parameters.AddWithValue(invId);
                await updInv.ExecuteNonQueryAsync(ct);
            }

            if (nextTotal == 0m)
                await MarkInvoicePaidAsync(conn, tx, settings, invId, "credit", 0m, null, null, now, ct);
        }

        await SettleSubscriptionAsync(conn, tx, settings, companyId, now, ct);
    }

    public static async Task VoidOpenInvoicesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var openIds = new List<Guid>();
        await using (var cmd = new NpgsqlCommand(
            "select id from invoice where company_id = $1 and status = 'open' for update",
            conn, tx))
        {
            cmd.Parameters.AddWithValue(companyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                openIds.Add(r.GetGuid(0));
        }

        if (openIds.Count == 0)
            return;

        var idArray = openIds.ToArray();
        await using (var delCred = new NpgsqlCommand("delete from company_credit where invoice_id = any($1)", conn, tx))
        {
            delCred.Parameters.AddWithValue(idArray);
            await delCred.ExecuteNonQueryAsync(ct);
        }

        await using (var upd = new NpgsqlCommand("""
            update invoice
            set status = 'void', pending_payment_id = null, updated_at = $1
            where id = any($2)
            """, conn, tx))
        {
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(idArray);
            await upd.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task SettleSubscriptionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string status;
        Guid planId;
        Guid? nextPlanId;
        DateTimeOffset? periodStart, periodEnd;

        await using (var sel = new NpgsqlCommand("""
            select status, plan_id, next_plan_id, period_start, period_end
            from subscription
            where company_id = $1
            """, conn, tx))
        {
            sel.Parameters.AddWithValue(companyId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return;
            status = r.GetString(0);
            planId = r.GetGuid(1);
            nextPlanId = r.IsDBNull(2) ? null : r.GetGuid(2);
            periodStart = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            periodEnd = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
        }

        if (status == "canceled")
            return;

        var dirty = false;
        await using (var paidCmd = new NpgsqlCommand("""
            select period_start, period_end, plan_id
            from invoice
            where company_id = $1
              and status = 'paid'
              and period_start <= $2
              and ($3::timestamptz is null or period_end > $3)
            order by period_start asc
            """, conn, tx))
        {
            paidCmd.Parameters.AddWithValue(companyId);
            paidCmd.Parameters.AddWithValue(now);
            paidCmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)periodEnd ?? DBNull.Value });
            await using var r = await paidCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                periodStart = r.GetFieldValue<DateTimeOffset>(0);
                periodEnd = r.GetFieldValue<DateTimeOffset>(1);
                planId = r.GetGuid(2);
                if (nextPlanId == planId)
                    nextPlanId = null;
                dirty = true;
            }
        }

        DateTimeOffset? minDue = null;
        await using (var dueCmd = new NpgsqlCommand(
            "select min(due_at) from invoice where company_id = $1 and status = 'open'",
            conn, tx))
        {
            dueCmd.Parameters.AddWithValue(companyId);
            var val = await dueCmd.ExecuteScalarAsync(ct);
            if (val is DateTimeOffset dto) minDue = dto;
            else if (val is DateTime dt) minDue = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        var nextStatus = minDue is { } d && now >= d.AddDays(settings.BillingGraceDays) ? "read_only"
            : minDue is { } d2 && now >= d2 ? "past_due"
            : periodEnd.HasValue ? "active"
            : "trialing";

        if (nextStatus != status)
        {
            status = nextStatus;
            dirty = true;
        }

        if (dirty)
        {
            await using var upd = new NpgsqlCommand("""
                update subscription
                set status = $1, plan_id = $2, next_plan_id = $3, period_start = $4, period_end = $5, updated_at = $6
                where company_id = $7
                """, conn, tx);
            upd.Parameters.AddWithValue(status);
            upd.Parameters.AddWithValue(planId);
            upd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)nextPlanId ?? DBNull.Value });
            upd.Parameters.AddWithValue((object?)periodStart ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)periodEnd ?? DBNull.Value);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(companyId);
            await upd.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task MarkInvoicePaidAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        Guid invoiceId,
        string method,
        decimal paidAmount,
        string? mpPaymentId,
        string? note,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string companyId, companyName;
        long number;
        DateTimeOffset periodStart;

        await using (var upd = new NpgsqlCommand("""
            update invoice
            set status = 'paid',
                paid_at = $1,
                payment_method = $2,
                paid_amount = $3,
                mp_payment_id = coalesce($4, mp_payment_id),
                note = coalesce($5, note),
                pending_payment_id = null,
                updated_at = $1
            where id = $6
            returning company_id, company_name, number, period_start
            """, conn, tx))
        {
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(method);
            upd.Parameters.AddWithValue(paidAmount);
            upd.Parameters.AddWithValue((object?)mpPaymentId ?? DBNull.Value);
            upd.Parameters.AddWithValue((object?)note ?? DBNull.Value);
            upd.Parameters.AddWithValue(invoiceId);
            await using var r = await upd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            companyId = r.GetString(0);
            companyName = r.GetString(1);
            number = r.GetInt64(2);
            periodStart = r.GetFieldValue<DateTimeOffset>(3);
        }

        if (paidAmount > 0m)
        {
            await using var updSub = new NpgsqlCommand(
                "update subscription set last_paid_at = $1, updated_at = $1 where company_id = $2",
                conn, tx);
            updSub.Parameters.AddWithValue(now);
            updSub.Parameters.AddWithValue(companyId);
            await updSub.ExecuteNonQueryAsync(ct);

            await EarnCommissionAsync(conn, tx, invoiceId, companyId, companyName, periodStart, paidAmount, now, ct);
        }

        // Notify owners via email_outbox
        var owners = new List<(string Email, string Name)>();
        await using (var oCmd = new NpgsqlCommand("""
            select u.email, u.name
            from user_company uc
            join custom_user u on u.id = uc.user_id
            where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles)
            """, conn, tx))
        {
            oCmd.Parameters.AddWithValue(companyId);
            await using var r = await oCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                owners.Add((r.GetString(0), r.GetString(1)));
        }

        foreach (var (email, name) in owners)
        {
            await PlatformShared.EnqueueMailAsync(conn, tx, companyId, email, "invoice_paid", new JsonObject
            {
                ["name"] = name,
                ["company"] = companyName,
                ["number"] = number.ToString(CultureInfo.InvariantCulture),
                ["total"] = PlatformShared.FormatMoney(paidAmount),
                ["link"] = settings.WebUrl.TrimEnd('/') + "/settings/billing"
            }, now, ct);
        }
    }

    public static async Task EarnCommissionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        string companyId,
        string companyName,
        DateTimeOffset periodStart,
        decimal paid,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (paid <= 0m)
            return;

        Guid partnerId;
        decimal pct;
        int? months;
        DateTimeOffset? since;

        await using (var cmd = new NpgsqlCommand("""
            select p.id, p.commission_percent, p.commission_months, s.partner_since
            from subscription s
            join platform_partner p on p.id = s.partner_id
            where s.company_id = $1 and p.status = 'active'
            limit 1
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(companyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return;
            partnerId = r.GetGuid(0);
            pct = r.GetDecimal(1);
            months = r.IsDBNull(2) ? null : r.GetInt32(2);
            since = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
        }

        var within = !months.HasValue || (since.HasValue && periodStart < since.Value.AddMonths(months.Value));
        var amount = PlatformShared.Round2(paid * pct / 100m);
        if (!within || amount <= 0m)
            return;

        await using (var chk = new NpgsqlCommand(
            "select exists (select 1 from partner_commission where invoice_id = $1 and amount > 0)",
            conn, tx))
        {
            chk.Parameters.AddWithValue(invoiceId);
            if ((bool)(await chk.ExecuteScalarAsync(ct) ?? false))
                return;
        }

        await using var ins = new NpgsqlCommand("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, conn, tx);
        ins.Parameters.AddWithValue(Guid.CreateVersion7());
        ins.Parameters.AddWithValue(partnerId);
        ins.Parameters.AddWithValue(companyId);
        ins.Parameters.AddWithValue(companyName);
        ins.Parameters.AddWithValue(invoiceId);
        ins.Parameters.AddWithValue(PlatformShared.Round2(paid));
        ins.Parameters.AddWithValue(pct);
        ins.Parameters.AddWithValue(amount);
        ins.Parameters.AddWithValue(now);
        await ins.ExecuteNonQueryAsync(ct);
    }

    public static async Task TakeBackCommissionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        string companyId,
        decimal refunded,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid partnerId;
        decimal pct;
        string companyName;

        await using (var cmd = new NpgsqlCommand("""
            select partner_id, percent, company_name
            from partner_commission
            where invoice_id = $1 and amount > 0
            limit 1
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(invoiceId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return;
            partnerId = r.GetGuid(0);
            pct = r.GetDecimal(1);
            companyName = r.GetString(2);
        }

        decimal left;
        await using (var sumCmd = new NpgsqlCommand(
            "select coalesce(sum(amount), 0) from partner_commission where invoice_id = $1",
            conn, tx))
        {
            sumCmd.Parameters.AddWithValue(invoiceId);
            left = Convert.ToDecimal(await sumCmd.ExecuteScalarAsync(ct) ?? 0m, CultureInfo.InvariantCulture);
        }

        var takeBack = Math.Min(PlatformShared.Round2(refunded * pct / 100m), left);
        if (takeBack <= 0m)
            return;

        await using var ins = new NpgsqlCommand("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, conn, tx);
        ins.Parameters.AddWithValue(Guid.CreateVersion7());
        ins.Parameters.AddWithValue(partnerId);
        ins.Parameters.AddWithValue(companyId);
        ins.Parameters.AddWithValue(companyName);
        ins.Parameters.AddWithValue(invoiceId);
        ins.Parameters.AddWithValue(-PlatformShared.Round2(refunded));
        ins.Parameters.AddWithValue(pct);
        ins.Parameters.AddWithValue(-takeBack);
        ins.Parameters.AddWithValue(now);
        await ins.ExecuteNonQueryAsync(ct);
    }
}
