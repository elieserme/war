using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public sealed record PlatformSigninRequest(
    [property: Required, EmailAddress] string Email,
    [property: Required] string Password);

public sealed record PlatformAccountDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("role")] string Role);

public sealed record PlatformAuthResponse(
    [property: JsonPropertyName("accessToken")] string AccessToken,
    [property: JsonPropertyName("expiresAt")] string ExpiresAt,
    [property: JsonPropertyName("account")] PlatformAccountDto Account);

public sealed record PlatformCompanyItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("legalName")] string LegalName,
    [property: JsonPropertyName("tradeName")] string TradeName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("blockedReason")] string? BlockedReason,
    [property: JsonPropertyName("subscriptionStatus")] string? SubscriptionStatus,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("members")] long Members,
    [property: JsonPropertyName("owners")] string? Owners,
    [property: JsonPropertyName("plan")] string? Plan,
    [property: JsonPropertyName("lastAccessAt")] string? LastAccessAt,
    [property: JsonPropertyName("createdAt")] string? CreatedAt);

public sealed record SuspendCompanyRequest(
    [property: Required, StringLength(500, MinimumLength = 3)] string Reason);

public sealed record UpsertPlanRequest(
    [property: Required, StringLength(50)] string Code,
    [property: Required, StringLength(100)] string Name,
    [property: StringLength(500)] string? Description,
    [property: Range(0, 9999999)] decimal Price,
    int? MaxUsers,
    int? MaxStores,
    int? MaxFiscalDocuments,
    bool Active = true,
    bool Public = true,
    bool IsDefault = false,
    int SortOrder = 0);

public static class PlatformEndpoints
{

    public static void MapPlatformEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        group.MapPost("/auth/signin", SigninAsync)
            .WithSummary("Authenticate a platform operator or partner");

        group.MapGet("/companies", ListCompaniesAsync)
            .WithSummary("List all tenant companies across the platform (operator only)");

        group.MapGet("/plans", ListAllPlansAsync)
            .WithSummary("List all billing plans including private/inactive (operator only)");

        group.MapPost("/plans", CreatePlanAsync)
            .WithSummary("Create a new billing plan (operator only)");

        group.MapPut("/plans/{id:guid}", UpdatePlanAsync)
            .WithSummary("Update an existing billing plan (operator only)");
    }

    private static async Task<IResult> SigninAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var emailRaw = PlatformShared.GetString(body, "email")?.Trim() ?? string.Empty;
        var password = PlatformShared.GetString(body, "password") ?? string.Empty;

        var errors = new ValidationErrors();
        if (!DocumentValidator.IsValidEmail(emailRaw))
            errors.Add("email", "E-mail inválido.");
        if (string.IsNullOrWhiteSpace(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(emailRaw);

        var (response, failureError) = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, password_hash, role, status, failed_login_count, locked_until,
                       totp_secret, totp_enabled_at
                from platform_account
                where lower(email) = $1
                for update
                """, conn, tx);
            cmd.Parameters.AddWithValue(email);

            Guid id;
            string accEmail, name, passwordHash, role, status;
            int failedCount;
            DateTimeOffset? lockedUntil, totpEnabledAt;
            string? sealedSecret;

            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                if (!await r.ReadAsync(token))
                    return ((System.Text.Json.Nodes.JsonObject?)null, ProblemException.Unauthorized("invalid_credentials", "Credenciais inválidas."));
                id = r.GetGuid(0);
                accEmail = r.GetString(1);
                name = r.GetString(2);
                passwordHash = r.GetString(3);
                role = r.GetString(4);
                status = r.GetString(5);
                failedCount = r.GetInt32(6);
                lockedUntil = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
                sealedSecret = r.IsDBNull(8) ? null : r.GetString(8);
                totpEnabledAt = r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9);
            }

            var now = DateTimeOffset.UtcNow;
            if (lockedUntil.HasValue && lockedUntil.Value > now)
                return ((System.Text.Json.Nodes.JsonObject?)null, ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."));
            if (status != "active")
                return ((System.Text.Json.Nodes.JsonObject?)null, ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada."));

            var valid = await hasher.VerifyAsync(password, passwordHash, token);
            if (!valid)
            {
                var nextFailed = failedCount + 1;
                DateTimeOffset? nextLock = null;
                if (nextFailed >= PlatformShared.MaxFailedLogins)
                {
                    nextFailed = 0;
                    nextLock = now.AddMinutes(15);
                }
                await using var failCmd = new NpgsqlCommand(
                    "update platform_account set failed_login_count = $1, locked_until = $2, updated_at = $3 where id = $4",
                    conn, tx);
                failCmd.Parameters.AddWithValue(nextFailed);
                failCmd.Parameters.AddWithValue((object?)nextLock ?? DBNull.Value);
                failCmd.Parameters.AddWithValue(now);
                failCmd.Parameters.AddWithValue(id);
                await failCmd.ExecuteNonQueryAsync(token);
                return ((System.Text.Json.Nodes.JsonObject?)null, ProblemException.Unauthorized("invalid_credentials", "Credenciais inválidas."));
            }

            var challengeExp = now.AddMinutes(5);
            var challengeId = Guid.CreateVersion7();
            await using var start = new NpgsqlCommand("""
                update platform_account set mfa_challenge = $1, pending_totp_secret = null where id = $2
                """, conn, tx);
            start.Parameters.AddWithValue(challengeId);
            start.Parameters.AddWithValue(id);
            await start.ExecuteNonQueryAsync(token);
            var challenge = jwt.Issue(
                userId: id,
                email: accEmail,
                roles: [$"platform:{role}"],
                companyId: PlatformShared.PlatformChallengeMarker,
                membershipId: id,
                sessionId: challengeId,
                issuedAt: now,
                expiresAt: challengeExp);

            var payload = new System.Text.Json.Nodes.JsonObject
            {
                ["step"] = totpEnabledAt.HasValue ? "totp" : "setup",
                ["challenge"] = challenge,
                ["challengeExpiresAt"] = FormatInstant(challengeExp),
            };

            if (!totpEnabledAt.HasValue)
            {
                string plainSecret;
                if (!string.IsNullOrEmpty(sealedSecret))
                {
                    try { plainSecret = sealer.UnsealString(sealedSecret); }
                    catch { plainSecret = TotpHelper.GenerateSecretBase32(); }
                }
                else
                {
                    plainSecret = TotpHelper.GenerateSecretBase32();
                }

                var newSealed = sealer.SealString(plainSecret);
                await using var saveSecret = new NpgsqlCommand(
                    "update platform_account set totp_secret = $1, updated_at = $2 where id = $3",
                    conn, tx);
                saveSecret.Parameters.AddWithValue(newSealed);
                saveSecret.Parameters.AddWithValue(now);
                saveSecret.Parameters.AddWithValue(id);
                await saveSecret.ExecuteNonQueryAsync(token);

                payload["secret"] = plainSecret;
                payload["otpauthUrl"] = TotpHelper.BuildOtpAuthUri("decisao.net admin", accEmail, plainSecret);
            }

            return (payload, (ProblemException?)null);
        }, ct);

        if (failureError is not null)
            throw failureError;

        return PlatformShared.JsonOk(response!);
    }

    private static async Task<IResult> ListCompaniesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await RequirePlatformOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var q = ctx.Request.Query["q"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (ctx.Request.Query.TryGetValue("partnerId", out var rawPartner))
            {
                if (!Guid.TryParse(rawPartner.ToString(), out var partnerId))
                    throw ProblemException.Invalid("partnerId", "Parceiro inválido.");
                args.Add(partnerId);
                where.Add($"exists (select 1 from subscription sub where sub.company_id = c.id and sub.partner_id = ${args.Count})");
            }
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"c.status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(q))
            {
                args.Add($"%{q}%");
                var p = args.Count;
                where.Add($"(c.id ilike ${p} or c.legal_name ilike ${p} or c.trade_name ilike ${p})");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            await using var cnt = new NpgsqlCommand($"select count(*) from company c {whereSql}", conn);
            foreach (var a in args) cnt.Parameters.AddWithValue(a);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(token) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select c.id, c.legal_name, c.trade_name, c.status, c.blocked_reason,
                       s.status, p.name, c.last_access_at, c.created_at,
                       (select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
                       (select string_agg(u.email, ', ' order by u.email)
                        from user_company uc join custom_user u on u.id = uc.user_id
                        where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles))
                from company c
                left join subscription s on s.company_id = c.id
                left join plan p on p.id = s.plan_id
                {whereSql}
                order by c.created_at desc nulls last
                limit ${lim} offset ${off}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var list = new List<PlatformCompanyItem>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                list.Add(new PlatformCompanyItem(
                    Id: r.GetString(0),
                    LegalName: r.GetString(1),
                    TradeName: r.GetString(2),
                    Status: r.GetString(3),
                    BlockedReason: r.IsDBNull(4) ? null : r.GetString(4),
                    SubscriptionStatus: r.IsDBNull(5) ? null : r.GetString(5),
                    Cnpj: r.GetString(0),
                    Members: r.GetInt64(9),
                    Owners: r.IsDBNull(10) ? null : r.GetString(10),
                    Plan: r.IsDBNull(6) ? null : r.GetString(6),
                    LastAccessAt: r.IsDBNull(7) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
                    CreatedAt: r.IsDBNull(8) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(8))));
            }
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.PlatformCompanyItemArray);
    }

    private static async Task<IResult> SuspendCompanyAsync(
        HttpContext ctx,
        string id,
        SuspendCompanyRequest req,
        DbSession db,
        AccessCache accessCache,
        CancellationToken ct)
    {
        var operatorId = await RequirePlatformOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                update company
                set status = 'suspended', blocked_reason = $1, blocked_at = $2, updated_at = $2
                where id = $3
                """, conn, tx);
            cmd.Parameters.AddWithValue(req.Reason.Trim());
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(id);
            if (await cmd.ExecuteNonQueryAsync(token) == 0)
                throw ProblemException.NotFound("Empresa");

            await WriteAuditAsync(conn, tx, operatorId, "company.suspend", "company", id, ctx, now, token);
            return true;
        }, ct);

        accessCache.InvalidateTenant(id);
        return Results.NoContent();
    }

    private static async Task<IResult> ActivateCompanyAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AccessCache accessCache,
        CancellationToken ct)
    {
        var operatorId = await RequirePlatformOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                update company
                set status = 'active', blocked_reason = null, blocked_at = null, updated_at = $1
                where id = $2
                """, conn, tx);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(id);
            if (await cmd.ExecuteNonQueryAsync(token) == 0)
                throw ProblemException.NotFound("Empresa");

            await WriteAuditAsync(conn, tx, operatorId, "company.activate", "company", id, ctx, now, token);
            return true;
        }, ct);

        accessCache.InvalidateTenant(id);
        return Results.NoContent();
    }

    private static async Task<IResult> ListAllPlansAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await RequirePlatformOperatorAsync(ctx, db, ct);
        var plans = await db.ReadGlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                       active, public, is_default, sort_order, (select count(*) from subscription s where s.plan_id = plan.id)
                from plan
                order by sort_order asc, price asc
                """, conn);
            var list = new List<BillingPlanResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(BillingEndpoints.ReadPlan(r) with { Companies = r.GetInt64(12) });
            return list.ToArray();
        }, ct);

        return Results.Json(plans, AppJsonContext.Default.BillingPlanResponseArray);
    }

    private static async Task ValidatePlanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id,
        UpsertPlanRequest req, CancellationToken ct)
    {
        var code = req.Code?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(code) || code.Length > 50 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw ProblemException.Invalid("code", "Código de plano inválido.");
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 100)
            throw ProblemException.Invalid("name", "Informe o nome do plano.");
        if (req.Price is < 0 or > 9999999 || decimal.Round(req.Price, 2) != req.Price)
            throw ProblemException.Invalid("price", "Preço inválido.");
        if (req.MaxUsers is < 1) throw ProblemException.Invalid("maxUsers", "Informe um limite positivo.");
        if (req.MaxStores is < 1) throw ProblemException.Invalid("maxStores", "Informe um limite positivo.");
        if (req.MaxFiscalDocuments is < 1) throw ProblemException.Invalid("maxFiscalDocuments", "Informe um limite positivo.");
        if (req.IsDefault && (!req.Active || !req.Public))
            throw ProblemException.Invalid("isDefault", "O plano padrão precisa estar ativo e público.");

        // Serializa trocas de plano padrão sem bloquear consultas ao catálogo.
        await using var catalog = new NpgsqlCommand("lock table public.plan in share row exclusive mode", conn, tx);
        await catalog.ExecuteNonQueryAsync(ct);
        await using var check = new NpgsqlCommand("""
            select exists(select 1 from public.plan where code = $1 and id <> $2),
                   exists(select 1 from public.plan where id = $2 and is_default)
            """, conn, tx);
        check.Parameters.AddWithValue(code);
        check.Parameters.AddWithValue(id);
        await using (var row = await check.ExecuteReaderAsync(ct))
        {
            await row.ReadAsync(ct);
            if (row.GetBoolean(0)) throw ProblemException.Conflict("duplicate", "Código de plano já cadastrado.");
            if (row.GetBoolean(1) && !req.IsDefault)
                throw ProblemException.Invalid("isDefault", "Defina outro plano como padrão primeiro.");
        }
        if (!req.IsDefault) return;
        await using var reset = new NpgsqlCommand("""
            update public.plan set is_default = false, updated_at = now() where is_default and id <> $1
            """, conn, tx);
        reset.Parameters.AddWithValue(id);
        await reset.ExecuteNonQueryAsync(ct);
    }

    private static async Task<IResult> CreatePlanAsync(
        HttpContext ctx,
        UpsertPlanRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var operatorId = await RequirePlatformOperatorAsync(ctx, db, ct);
        var id = Guid.CreateVersion7();

        var plan = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await ValidatePlanAsync(conn, tx, id, req, token);
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                insert into plan (
                    id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                    active, public, is_default, sort_order, created_at, updated_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $13)
                returning id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                          active, public, is_default, sort_order
                """, conn, tx);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(req.Code.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue(req.Name.Trim());
            cmd.Parameters.AddWithValue((object?)req.Description?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue(req.Price);
            cmd.Parameters.AddWithValue(req.MaxUsers.HasValue ? (object)req.MaxUsers.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.MaxStores.HasValue ? (object)req.MaxStores.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.MaxFiscalDocuments.HasValue ? (object)req.MaxFiscalDocuments.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.Active);
            cmd.Parameters.AddWithValue(req.Public);
            cmd.Parameters.AddWithValue(req.IsDefault);
            cmd.Parameters.AddWithValue(req.SortOrder);
            cmd.Parameters.AddWithValue(now);

            BillingPlanResponse created;
            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                await r.ReadAsync(token);
                created = BillingEndpoints.ReadPlan(r);
            }

            await WriteAuditAsync(conn, tx, operatorId, "plan.create", "plan", id.ToString(), ctx, now, token);
            return created;
        }, ct);

        return Results.Json(plan, AppJsonContext.Default.BillingPlanResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdatePlanAsync(
        HttpContext ctx,
        Guid id,
        UpsertPlanRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var operatorId = await RequirePlatformOperatorAsync(ctx, db, ct);
        var plan = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await ValidatePlanAsync(conn, tx, id, req, token);
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                update plan
                set code = $1, name = $2, description = $3, price = $4,
                    max_users = $5, max_stores = $6, max_fiscal_documents = $7,
                    active = $8, public = $9, is_default = $10, sort_order = $11, updated_at = $12
                where id = $13
                returning id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                          active, public, is_default, sort_order
                """, conn, tx);
            cmd.Parameters.AddWithValue(req.Code.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue(req.Name.Trim());
            cmd.Parameters.AddWithValue((object?)req.Description?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue(req.Price);
            cmd.Parameters.AddWithValue(req.MaxUsers.HasValue ? (object)req.MaxUsers.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.MaxStores.HasValue ? (object)req.MaxStores.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.MaxFiscalDocuments.HasValue ? (object)req.MaxFiscalDocuments.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(req.Active);
            cmd.Parameters.AddWithValue(req.Public);
            cmd.Parameters.AddWithValue(req.IsDefault);
            cmd.Parameters.AddWithValue(req.SortOrder);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(id);

            BillingPlanResponse? updated = null;
            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                if (await r.ReadAsync(token))
                    updated = BillingEndpoints.ReadPlan(r);
            }

            if (updated is null)
                throw ProblemException.NotFound("Plano");

            await WriteAuditAsync(conn, tx, operatorId, "plan.update", "plan", id.ToString(), ctx, now, token);
            return updated;
        }, ct);

        return Results.Json(plan, AppJsonContext.Default.BillingPlanResponse);
    }

    private static async Task<Guid> RequirePlatformOperatorAsync(HttpContext ctx, DbSession db, CancellationToken ct)
        => (await PlatformShared.RequireOperatorAsync(ctx, db, ct)).AccountId;

    private static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        string action,
        string targetType,
        string targetId,
        HttpContext ctx,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            insert into platform_audit (id, account_id, action, target_type, target_id, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7)
            """, conn, tx);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(accountId);
        cmd.Parameters.AddWithValue(action);
        cmd.Parameters.AddWithValue(targetType);
        cmd.Parameters.AddWithValue(targetId);
        cmd.Parameters.AddWithValue((object?)ClientAddress.Read(ctx) ?? DBNull.Value);
        cmd.Parameters.AddWithValue(now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
