using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static class PlatformTenantsUsersEndpoints
{
    private static readonly string[] OrderedSocialProviders = ["google", "apple"];

    public static void MapPlatformTenantsUsersEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        // Platform Companies (8 ops)
        group.MapGet("/companies/{id}", GetCompanyAsync)
            .WithSummary("Get detailed company info with subscription, invoices, and members (operator only)");

        group.MapPost("/companies/{id}/block", BlockCompanyAsync)
            .WithSummary("Block/suspend a company with reason and revoke active sessions (operator only)");

        group.MapPost("/companies/{id}/unblock", UnblockCompanyAsync)
            .WithSummary("Unblock a suspended company (operator only)");

        group.MapPost("/companies/{id}/credits", GrantCreditAsync)
            .WithSummary("Grant billing credit to a company and reprice open invoices (operator only)");

        group.MapPut("/companies/{id}/partner", SetCompanyPartnerAsync)
            .WithSummary("Link or unlink a partner on a company subscription (operator only)");

        group.MapPut("/companies/{id}/subscription/discount", SetDiscountAsync)
            .WithSummary("Set or remove subscription percentage discount for a company (operator only)");

        group.MapPost("/companies/{id}/subscription/plan", SetCompanyPlanAsync)
            .WithSummary("Change company subscription plan immediately (operator only)");

        group.MapPost("/companies/{id}/subscription/trial", ExtendTrialAsync)
            .WithSummary("Extend a company's free trial end date (operator only)");

        // Platform Users (8 ops)
        group.MapGet("/users", ListUsersAsync)
            .WithSummary("List all platform users across companies (operator only)");

        group.MapGet("/users/{id:guid}", GetUserAsync)
            .WithSummary("Get user details with active sessions and company memberships (operator only)");

        group.MapPost("/users/{id:guid}/block", BlockUserAsync)
            .WithSummary("Block a user account and revoke all sessions (operator only)");

        group.MapPost("/users/{id:guid}/unblock", UnblockUserAsync)
            .WithSummary("Unblock a user account (operator only)");

        group.MapPost("/users/{id:guid}/reset-mfa", ResetUserMfaAsync)
            .WithSummary("Disable user MFA, revoke sessions, and notify by email (operator only)");

        group.MapPost("/users/{id:guid}/signout", SignOutUserAsync)
            .WithSummary("Revoke all active sessions of a user (operator only)");

        group.MapPost("/users/{id:guid}/enable-social-login", EnableUserSocialLoginAsync)
            .WithSummary("Re-enable social login (Google/Apple) for a user (operator only)");

        group.MapPost("/users/{id:guid}/disable-social-login", DisableUserSocialLoginAsync)
            .WithSummary("Disable social login, unlink identities, and revoke sessions for a user (operator only)");
    }

    // ---- Companies ----

    private static async Task<IResult> GetCompanyAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> BlockCompanyAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = PlatformShared.GetString(body, "reason");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmed = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status from company where id = $1 for update", tx);
            var status = await sel.ExecuteScalarAsync([id], tok) as string;
            if (status is null)
                throw ProblemException.NotFound("Empresa não encontrada.");
            if (status == "cancelled")
                throw ProblemException.Conflict("company_cancelled", "A empresa foi cancelada.");

            var upd = conn.Sql("""
                update company
                set status = 'suspended', blocked_at = $1, blocked_reason = $2, updated_at = $1
                where id = $3
                """, tx);
            await upd.ExecuteAsync([now, trimmed, id], tok);

            await conn.Sql("update refresh_token set revoked_at = $1 where company_id = $2 and revoked_at is null", tx).ExecuteAsync([now, id], tok);

            var data = new JsonObject { ["reason"] = trimmed };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.blocked", "company", id, data, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> UnblockCompanyAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status from company where id = $1 for update", tx);
            var status = await sel.ExecuteScalarAsync([id], tok) as string;
            if (status is null)
                throw ProblemException.NotFound("Empresa não encontrada.");
            if (status == "cancelled")
                throw ProblemException.Conflict("company_cancelled", "A empresa foi cancelada.");

            var upd = conn.Sql("""
                update company
                set status = 'active', blocked_at = null, blocked_reason = null, updated_at = $1
                where id = $2
                """, tx);
            await upd.ExecuteAsync([now, id], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.unblocked", "company", id, null, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> GrantCreditAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "amount", out var amount))
            errors.Add("amount", "Valor inválido.");
        else
            PlatformShared.CheckMoney(errors, "amount", amount, 100_000m);

        var reason = PlatformShared.GetString(body, "reason");
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmedReason = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            var ins = conn.Sql("""
                insert into company_credit (id, company_id, amount, reason, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6)
                """, tx);
            await ins.ExecuteAsync([Guid.CreateVersion7(), id, amount!.Value, trimmedReason, caller.AccountId, now], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject
            {
                ["amount"] = PlatformShared.FormatMoney(amount.Value),
                ["reason"] = trimmedReason
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "credit.granted", "company", id, data, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> SetCompanyPartnerAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);
        if (!PlatformShared.TryGetGuid(body, "partnerId", out var partnerId))
            throw ProblemException.Invalid("partnerId", "Parceiro inválido.");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var sel = conn.Sql("select partner_id from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);

            Guid? existingPartnerId;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
                existingPartnerId = r.IsDBNull(0) ? null : r.GetGuid(0);
            }

            if (partnerId is { } wanted)
            {
                var chk = conn.Sql("select exists (select 1 from platform_partner where id = $1 and status = 'active')", tx);
                if (!(bool)(await chk.ExecuteScalarAsync([wanted], tok) ?? false))
                    throw ProblemException.Invalid("partnerId", "Parceiro não encontrado ou inativo.");
            }

            if (existingPartnerId != partnerId)
            {
                var now = DateTimeOffset.UtcNow;
                var upd = conn.Sql("""
                    update subscription
                    set partner_id = $1, partner_since = $2, updated_at = $3
                    where tenant_id = (select tenant_id from public.company where id = $4 and deleted_at is null)
                    """, tx);
                await upd.ExecuteAsync([
                    PgSql.Typed(NpgsqlDbType.Uuid, partnerId),
                    partnerId.HasValue ? (object)now : DBNull.Value,
                    now,
                    id
                ], tok);

                var data = new JsonObject
                {
                    ["from"] = existingPartnerId?.ToString(),
                    ["to"] = partnerId?.ToString()
                };
                await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.partner", "company", id, data, now, tok);
            }
            return true;
        }, ct);

        return Results.NoContent();
    }

    private static async Task<IResult> SetDiscountAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var errors = new ValidationErrors();
        if (!PlatformShared.TryGetDecimal(body, "percent", out var percent))
            errors.Add("percent", "Percentual inválido.");
        if (!PlatformShared.TryGetInt(body, "months", out var months))
            errors.Add("months", "Meses inválidos.");

        var off = percent is null or 0m;
        if (!off && !errors.Has("percent"))
        {
            PlatformShared.CheckMoney(errors, "percent", percent, 100m);
            if (!errors.Has("months") && months is < 1 or > 120)
                errors.Add("months", "deve estar entre 1 e 120, ou nulo (sempre)");
        }
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            decimal? newPercent = off ? null : percent;
            DateTimeOffset? newUntil = !off && months.HasValue ? now.AddMonths(months.Value) : null;

            var upd = conn.Sql("""
                update subscription
                set discount_percent = $1, discount_until = $2, updated_at = $3
                where tenant_id = (select tenant_id from public.company where id = $4 and deleted_at is null)
                """, tx);
            await upd.ExecuteAsync([newPercent, newUntil, now, id], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject
            {
                ["percent"] = off ? null : PlatformShared.FormatMoney(percent!.Value)
            };
            if (!off)
                data["months"] = months;
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.discount_changed", "company", id, data, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> SetCompanyPlanAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetGuid(body, "planId", out var planId) || planId is null)
            throw ProblemException.Invalid("planId", "não deve ser nulo");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var oldPlanId = await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            var oldCodeCmd = conn.Sql("select code from plan where id = $1", tx);
            var oldCode = await oldCodeCmd.ExecuteScalarAsync([oldPlanId], tok) as string ?? string.Empty;

            var newCodeCmd = conn.Sql("select code from plan where id = $1 and active", tx);
            var newCode = await newCodeCmd.ExecuteScalarAsync([planId.Value], tok) as string;
            if (newCode is null)
                throw ProblemException.InvalidReference("planId");

            var upd = conn.Sql("""
                update subscription
                set plan_id = $1, next_plan_id = null, updated_at = $2
                where tenant_id = (select tenant_id from public.company where id = $3 and deleted_at is null)
                """, tx);
            await upd.ExecuteAsync([planId.Value, now, id], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject { ["from"] = oldCode, ["to"] = newCode };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.plan_changed", "company", id, data, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> ExtendTrialAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetDateTimeOffset(body, "trialEndsAt", out var trialEndsAt) || trialEndsAt is null)
            throw ProblemException.Invalid("trialEndsAt", "não deve ser nulo");
        if (trialEndsAt.Value <= DateTimeOffset.UtcNow)
            throw ProblemException.Invalid("trialEndsAt", "deve ser uma data futura");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status, period_end from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);

            string status;
            DateTimeOffset? periodEnd;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
                status = r.GetString(0);
                periodEnd = r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1);
            }

            if (periodEnd.HasValue || status == "canceled")
                throw ProblemException.Conflict("not_trialing", "A empresa não está no teste grátis.");

            await PlatformBillingLogic.VoidOpenInvoicesAsync(conn, tx, id, now, tok);

            await conn.Sql("update subscription set trial_ends_at = $1, updated_at = $2 where tenant_id = (select tenant_id from public.company where id = $3 and deleted_at is null)", tx).ExecuteAsync([trialEndsAt.Value, now, id], tok);

            await PlatformBillingLogic.SettleSubscriptionAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject { ["trialEndsAt"] = PlatformShared.FormatInstant(trialEndsAt.Value) };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.trial_extended", "company", id, data, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadCompanyDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    // ---- Users ----

    private static async Task<IResult> ListUsersAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var q = ctx.Request.Query["q"].ToString().Trim();
        var blockedOnly = string.Equals(ctx.Request.Query["blocked"].ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var p = args.Count;
                where.Add($"(u.name ilike ${p} escape '\\' or u.email ilike ${p} escape '\\')");
            }
            if (blockedOnly)
                where.Add("u.blocked_at is not null");

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from custom_user u {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select u.id, u.name, u.email, u.created_at, u.last_login_at, u.blocked_at, u.blocked_reason,
                       (select count(*) from user_company uc where uc.user_id = u.id),
                       u.totp_enabled_at is not null,
                       u.social_login_disabled_at, u.social_login_disabled_by
                from custom_user u
                {whereSql}
                order by u.created_at is null, u.created_at desc, u.id
                limit ${lim} offset ${off}
                """);

            var list = new List<(Guid Id, JsonObject View)>();
            await using (var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok))
            {
                while (await r.ReadAsync(tok))
                {
                    var uid = r.GetGuid(0);
                    list.Add((uid, ReadUserView(r)));
                }
            }

            if (list.Count > 0)
                await AttachSocialProvidersAsync(conn, list, tok);

            var arr = new JsonArray();
            foreach (var item in list) arr.Add((JsonNode)item.View);
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetUserAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> BlockUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = PlatformShared.GetString(body, "reason");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmed = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var upd = conn.Sql("""
                update custom_user
                set blocked_at = $1, blocked_reason = $2, updated_at = $1
                where id = $3
                """, tx);
            if (await upd.ExecuteAsync([now, trimmed, id], tok) == 0)
                throw ProblemException.NotFound("Usuário não encontrado.");

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.blocked", "user", id.ToString(), new JsonObject { ["reason"] = trimmed }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> UnblockUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var upd = conn.Sql("""
                update custom_user
                set blocked_at = null, blocked_reason = null, updated_at = $1
                where id = $2
                """, tx);
            if (await upd.ExecuteAsync([now, id], tok) == 0)
                throw ProblemException.NotFound("Usuário não encontrado.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.unblocked", "user", id.ToString(), null, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> SignOutUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var chk = conn.Sql("select exists (select 1 from custom_user where id = $1)", tx);
            if (!(bool)(await chk.ExecuteScalarAsync([id], tok) ?? false))
                throw ProblemException.NotFound("Usuário não encontrado.");

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.signed_out", "user", id.ToString(), null, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static async Task<IResult> ResetUserMfaAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = PlatformShared.GetString(body, "reason");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmed = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select name, email, totp_enabled_at from custom_user where id = $1 for update", tx);

            string userName, userEmail;
            bool mfaEnabled;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Usuário não encontrado.");
                userName = r.GetString(0);
                userEmail = r.GetString(1);
                mfaEnabled = !r.IsDBNull(2);
            }

            if (!mfaEnabled)
                throw ProblemException.Conflict("mfa_disabled", "A verificação em duas etapas não está ativa para este usuário.");

            var upd = conn.Sql("""
                update custom_user
                set totp_secret = null, totp_enabled_at = null, totp_last_step = 0, totp_recovery_codes = '{}', updated_at = $1
                where id = $2
                """, tx);
            await upd.ExecuteAsync([now, id], tok);

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);

            await PlatformShared.EnqueueMailAsync(conn, tx, null, userEmail, "mfa_disabled", new JsonObject
            {
                ["name"] = userName,
                ["by"] = "o suporte da plataforma",
                ["link"] = settings.WebUrl.TrimEnd('/') + "/account/security"
            }, now, tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.mfa_reset", "user", id.ToString(), new JsonObject { ["reason"] = trimmed }, now, tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static Task<IResult> DisableUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetUserSocialLoginAsync(ctx, id, enable: false, db, settings, ct);

    private static Task<IResult> EnableUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetUserSocialLoginAsync(ctx, id, enable: true, db, settings, ct);

    private static async Task<IResult> SetUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        bool enable,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = PlatformShared.GetString(body, "reason");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmed = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select name, email, social_login_disabled_at from custom_user where id = $1 for update", tx);

            string userName, userEmail;
            bool isDisabled;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Usuário não encontrado.");
                userName = r.GetString(0);
                userEmail = r.GetString(1);
                isDisabled = !r.IsDBNull(2);
            }

            if (enable)
            {
                if (!isDisabled)
                    throw ProblemException.Conflict("social_login_enabled", "O login com Google e Apple já está ativo para este usuário.");

                var upd = conn.Sql("""
                    update custom_user
                    set social_login_disabled_at = null, social_login_disabled_by = null, updated_at = $1
                    where id = $2
                    """, tx);
                await upd.ExecuteAsync([now, id], tok);
            }
            else
            {
                if (isDisabled)
                    throw ProblemException.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.");

                var upd = conn.Sql("""
                    update custom_user
                    set social_login_disabled_at = $1, social_login_disabled_by = 'platform', updated_at = $1
                    where id = $2
                    """, tx);
                await upd.ExecuteAsync([now, id], tok);

                await conn.Sql("delete from user_identity where user_id = $1", tx).ExecuteAsync([id], tok);

                await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            }

            await PlatformShared.EnqueueMailAsync(
                conn,
                tx,
                null,
                userEmail,
                enable ? "social_login_enabled" : "social_login_disabled",
                new JsonObject
                {
                    ["name"] = userName,
                    ["by"] = "o suporte da plataforma",
                    ["link"] = settings.WebUrl.TrimEnd('/') + "/account/security"
                },
                now,
                tok);

            await PlatformShared.WriteAuditAsync(
                conn,
                tx,
                caller,
                enable ? "user.social_login_enabled" : "user.social_login_disabled",
                "user",
                id.ToString(),
                new JsonObject { ["reason"] = trimmed },
                now,
                tok);
            return true;
        }, ct);

        var detail = await db.ReadGlobalAsync((conn, tok) => LoadUserDetailAsync(conn, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    // ---- Internal Helpers ----

    private static async Task<Guid> LockSubscriptionOrNotFoundAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        CancellationToken ct)
    {
        var cmd = conn.Sql("select plan_id from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);
        var result = await cmd.ExecuteScalarAsync([companyId], ct);
        if (result is not Guid planId)
            throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
        return planId;
    }

    private static async Task RevokeUserRefreshTokensAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid userId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await conn.Sql("update refresh_token set revoked_at = $1 where user_id = $2 and revoked_at is null", tx).ExecuteAsync([now, userId], ct);
    }

    internal static async Task<JsonObject> LoadCompanyDetailAsync(NpgsqlConnection conn, string id, CancellationToken ct)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select c.id, c.trade_name, c.legal_name, c.status, c.email,
                       c.created_at, c.last_access_at, c.blocked_at, c.blocked_reason,
                       (select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
                       (select string_agg(u.email, ', ' order by u.email)
                        from user_company uc join custom_user u on u.id = uc.user_id
                        where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles)),
                       p.name, s.status, s.trial_ends_at,
                       pp.id, pp.name, s.partner_since
                from company c
                left join subscription s on s.tenant_id = c.tenant_id
                left join plan p on p.id = s.plan_id
                left join platform_partner pp on pp.id = s.partner_id
                where c.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                var companyId = r.GetString(0);
                JsonObject? partnerObj = r.IsDBNull(14) ? null : new JsonObject
                {
                    ["id"] = r.GetGuid(14).ToString(),
                    ["name"] = r.GetString(15),
                    ["since"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16))
                };

                view = new JsonObject
                {
                    ["id"] = companyId,
                    ["cnpj"] = companyId,
                    ["tradeName"] = r.GetString(1),
                    ["legalName"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["email"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["lastAccessAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
                    ["blockedAt"] = r.IsDBNull(7) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
                    ["blockedReason"] = r.IsDBNull(8) ? null : r.GetString(8),
                    ["members"] = r.GetInt64(9),
                    ["owners"] = r.IsDBNull(10) ? null : r.GetString(10),
                    ["plan"] = r.IsDBNull(11) ? null : r.GetString(11),
                    ["subscriptionStatus"] = r.IsDBNull(12) ? null : r.GetString(12),
                    ["trialEndsAt"] = r.IsDBNull(13) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(13)),
                    ["partner"] = partnerObj
                };
            }
        }

        if (view is null)
            throw ProblemException.NotFound("Empresa não encontrada.");

        long stores;
        {
            var sCmd = conn.Sql("select count(*) from active_store where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and deleted_at is null");
            stores = (long)(await sCmd.ExecuteScalarAsync([id], ct) ?? 0L);
        }

        var now = DateTimeOffset.UtcNow;
        var subscription = await PlatformBillingLogic.LoadSubscriptionViewAsync(conn, id, now, ct);
        var invoices = await PlatformBillingLogic.LoadCompanyInvoicesAsync(conn, id, 12, ct);

        var rawMembers = new List<(bool IsOwner, string Name, JsonObject Obj)>();
        {
            var mCmd = conn.Sql("""
                select u.id, u.name, u.email, uc.status, uc.roles, u.blocked_at, u.last_login_at
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where uc.company_id = $1
                """);
            await using var r = await mCmd.ExecuteReaderAsync([id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var roles = r.IsDBNull(4) ? [] : r.GetFieldValue<string[]>(4);
                var rolesArr = new JsonArray();
                var isOwner = false;
                foreach (var role in roles)
                {
                    rolesArr.Add((JsonNode?)JsonValue.Create(role));
                    if (string.Equals(role, "owner", StringComparison.Ordinal))
                        isOwner = true;
                }
                var memberName = r.GetString(1);
                rawMembers.Add((isOwner, memberName, new JsonObject
                {
                    ["userId"] = r.GetGuid(0).ToString(),
                    ["name"] = memberName,
                    ["email"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["roles"] = rolesArr,
                    ["blockedAt"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["lastLoginAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6))
                }));
            }
        }

        rawMembers.Sort((a, b) =>
        {
            var cmp = (a.IsOwner ? 0 : 1).CompareTo(b.IsOwner ? 0 : 1);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });

        var usersArr = new JsonArray();
        foreach (var m in rawMembers) usersArr.Add((JsonNode)m.Obj);

        view["stores"] = stores;
        view["subscription"] = subscription;
        view["invoices"] = invoices;
        view["users"] = usersArr;
        return view;
    }

    private static JsonObject ReadUserView(DbDataReader r)
    {
        var disabledAt = r.IsDBNull(9) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(9);
        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["name"] = r.GetString(1),
            ["email"] = r.GetString(2),
            ["createdAt"] = r.IsDBNull(3) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(3)),
            ["lastLoginAt"] = r.IsDBNull(4) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(4)),
            ["blockedAt"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
            ["blockedReason"] = r.IsDBNull(6) ? null : r.GetString(6),
            ["companies"] = r.GetInt64(7),
            ["mfaEnabled"] = r.GetBoolean(8),
            ["socialLoginEnabled"] = !disabledAt.HasValue,
            ["socialLoginDisabledAt"] = PlatformShared.FormatInstant(disabledAt),
            ["socialLoginDisabledBy"] = r.IsDBNull(10) ? null : r.GetString(10),
            ["socialProviders"] = new JsonArray()
        };
    }

    private static async Task AttachSocialProvidersAsync(
        NpgsqlConnection conn,
        List<(Guid Id, JsonObject View)> users,
        CancellationToken ct)
    {
        var ids = users.Select(u => u.Id).ToArray();
        var map = new Dictionary<Guid, HashSet<string>>();
        var cmd = conn.Sql("select user_id, provider from user_identity where user_id = any($1)");
        await using var r = await cmd.ExecuteReaderAsync([ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var uid = r.GetGuid(0);
            if (!map.TryGetValue(uid, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                map[uid] = set;
            }
            set.Add(r.GetString(1));
        }

        foreach (var (uid, view) in users)
        {
            var arr = new JsonArray();
            if (map.TryGetValue(uid, out var set))
            {
                foreach (var p in OrderedSocialProviders)
                {
                    if (set.Contains(p))
                        arr.Add((JsonNode)p);
                }
            }
            view["socialProviders"] = arr;
        }
    }

    private static async Task<JsonObject> LoadUserDetailAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select u.id, u.name, u.email, u.created_at, u.last_login_at, u.blocked_at, u.blocked_reason,
                       (select count(*) from user_company uc where uc.user_id = u.id),
                       u.totp_enabled_at is not null,
                       u.social_login_disabled_at, u.social_login_disabled_by
                from custom_user u
                where u.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
            if (await r.ReadAsync(ct))
                view = ReadUserView(r);
        }

        if (view is null)
            throw ProblemException.NotFound("Usuário não encontrado.");

        await AttachSocialProvidersAsync(conn, [(id, view)], ct);

        long sessions;
        {
            var sCmd = conn.Sql("""
                select count(distinct family_id)
                from refresh_token
                where user_id = $1 and revoked_at is null and expires_at > $2
                """);
            sessions = (long)(await sCmd.ExecuteScalarAsync([id, DateTimeOffset.UtcNow], ct) ?? 0L);
        }

        var memberships = new JsonArray();
        {
            var mCmd = conn.Sql("""
                select c.id, c.trade_name, c.status, uc.status, uc.roles
                from user_company uc
                join company c on c.id = uc.company_id
                where uc.user_id = $1
                order by c.trade_name
                """);
            await using var r = await mCmd.ExecuteReaderAsync([id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var rolesArr = new JsonArray();
                if (!r.IsDBNull(4))
                {
                    foreach (var role in r.GetFieldValue<string[]>(4))
                        rolesArr.Add((JsonNode?)JsonValue.Create(role));
                }
                memberships.Add((JsonNode)new JsonObject
                {
                    ["companyId"] = r.GetString(0),
                    ["tradeName"] = r.GetString(1),
                    ["companyStatus"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["roles"] = rolesArr
                });
            }
        }

        view["sessions"] = sessions;
        view["memberships"] = memberships;
        return view;
    }
}
