using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

public static class AuthEndpoints
{
    private const int MaxFailedLogins = 5;
    private const string TermsVersion = "1";
    private static readonly HashSet<string> ValidTaxRegimes = new(StringComparer.Ordinal)
    {
        "mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"
    };

    public static void MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/auth").WithTags("Auth");

        group.MapPost("/signup", SignupAsync).WithSummary("Register a new company and owner user");
        group.MapPost("/signin", SigninAsync).WithSummary("Authenticate with e-mail and password");
        group.MapPost("/refresh", RefreshAsync).WithSummary("Rotate refresh token and issue new access token");
        group.MapPost("/signout", SignoutAsync).WithSummary("Revoke current or specified session");
        group.MapGet("/me", GetMeAsync).WithSummary("Get current authenticated user and company");
        group.MapPut("/me", UpdateMeAsync).WithSummary("Update current user profile");
        group.MapPost("/change-password", ChangePasswordAsync).WithSummary("Change password of authenticated user");
        group.MapPost("/switch-tenant", SwitchTenantAsync).WithSummary("Switch active company and issue new tokens");
        group.MapGet("/sessions", ListSessionsAsync).WithSummary("List active sessions of authenticated user");
        group.MapDelete("/sessions/{familyId:guid}", EndSessionAsync).WithSummary("Revoke a specific session family");

        var company = routes.MapGroup("/v1/companies/current").WithTags("Company");
        company.MapGet("", GetCurrentCompanyAsync).WithSummary("Get current company details");
        company.MapPut("", UpdateCurrentCompanyAsync).WithSummary("Update current company details");
    }

    private static async Task<IResult> SignupAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        SignupRequest? req;
        try
        {
            if (ctx.Request.ContentLength is 0)
                throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");
            using var sr = new StreamReader(ctx.Request.Body, leaveOpen: true);
            var raw = (await sr.ReadToEndAsync(ct)).Trim();
            if (raw.Length == 0)
                throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");
            req = JsonSerializer.Deserialize(raw, AppJsonContext.Default.SignupRequest);
        }
        catch (ProblemException) { throw; }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }
        if (req is null)
            throw ProblemException.Invalid("request", "Corpo da requisição obrigatório.");

        var errors = new ValidationErrors();
        if (req.User is null)
            errors.Add("user", "não deve ser nulo");
        if (req.Company is null)
            errors.Add("company", "não deve ser nulo");
        errors.ThrowIfAny();

        if (string.IsNullOrWhiteSpace(req.User!.Name))
            errors.Add("user.name", "não deve estar em branco");
        if (!DocumentValidator.IsValidEmail(req.User.Email))
            errors.Add("user.email", "E-mail inválido.");
        if (string.IsNullOrEmpty(req.User.Password))
            errors.Add("user.password", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company!.Cnpj))
            errors.Add("company.cnpj", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company.LegalName))
            errors.Add("company.legalName", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(req.Company.TradeName))
            errors.Add("company.tradeName", "não deve estar em branco");
        if (!string.IsNullOrWhiteSpace(req.Company.Email) && !DocumentValidator.IsValidEmail(req.Company.Email))
            errors.Add("company.email", "E-mail inválido.");

        var cnpj = DocumentValidator.NormalizeCnpj(req.Company.Cnpj ?? string.Empty);
        var email = DocumentValidator.NormalizeEmail(req.User.Email ?? string.Empty);
        var taxRegime = string.IsNullOrWhiteSpace(req.Company.TaxRegime) ? "simples_nacional" : req.Company.TaxRegime.Trim();

        if (!string.IsNullOrWhiteSpace(req.Company.Cnpj) && !DocumentValidator.IsValidCnpj(cnpj))
            errors.Add("company.cnpj", "CNPJ inválido.");
        if (!req.User.AcceptTerms)
            errors.Add("user.acceptTerms", "É preciso aceitar os termos de uso.");
        if (!string.IsNullOrEmpty(req.User.Password))
        {
            foreach (var msg in PasswordHasher.PolicyErrors(req.User.Password, email))
                errors.Add("user.password", msg);
        }
        if (!ValidTaxRegimes.Contains(taxRegime))
            errors.Add("company.taxRegime", "Regime tributário inválido.");
        errors.ThrowIfAny();

        await db.GlobalAsync(async (conn, token) =>
        {
            await using (var c1 = new NpgsqlCommand("select exists (select 1 from public.company where id = $1)", conn))
            {
                c1.Parameters.AddWithValue(cnpj);
                if ((bool)(await c1.ExecuteScalarAsync(token))!)
                    throw ProblemException.Conflict("company_already_registered", "Empresa já cadastrada.");
            }
            await using (var c2 = new NpgsqlCommand("select exists (select 1 from public.custom_user where email = $1)", conn))
            {
                c2.Parameters.AddWithValue(email);
                if ((bool)(await c2.ExecuteScalarAsync(token))!)
                    throw ProblemException.Conflict("email_already_registered", "E-mail já cadastrado.");
            }
            return true;
        }, ct);

        var userId = Guid.CreateVersion7();
        var passwordHash = await hasher.HashAsync(req.User.Password, ct);
        var addr = req.Company.Address;
        var companyEmail = string.IsNullOrWhiteSpace(req.Company.Email) ? null : DocumentValidator.NormalizeEmail(req.Company.Email);

        await using (var tx = await db.BeginWriteAsync(cnpj, userId, ct))
        {
            await using (var cmd = tx.CreateCommand("""
                insert into public.company (id, created_at, updated_at, legal_name, trade_name, tax_regime, state_registration, email, phone,
                    zip_code, street, number, complement, district, city, city_ibge_code, state, terms_version, last_access_at)
                values ($1, $2, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $2)
                """))
            {
                cmd.Parameters.AddWithValue(cnpj);
                cmd.Parameters.AddWithValue(tx.Now);
                cmd.Parameters.AddWithValue(req.Company.LegalName.Trim());
                cmd.Parameters.AddWithValue(req.Company.TradeName.Trim());
                cmd.Parameters.AddWithValue(taxRegime);
                cmd.Parameters.AddWithValue((object?)req.Company.StateRegistration ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)companyEmail ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)req.Company.Phone ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.ZipCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.Street ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.Number ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.Complement ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.District ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.City ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.CityIbgeCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue((object?)addr?.State ?? DBNull.Value);
                cmd.Parameters.AddWithValue(TermsVersion);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = tx.CreateCommand("""
                insert into public.custom_user (id, created_at, updated_at, name, email, password_hash, phone, terms_accepted_at)
                values ($1, $2, $2, $3, $4, $5, $6, $2)
                """))
            {
                cmd.Parameters.AddWithValue(userId);
                cmd.Parameters.AddWithValue(tx.Now);
                cmd.Parameters.AddWithValue(req.User.Name.Trim());
                cmd.Parameters.AddWithValue(email);
                cmd.Parameters.AddWithValue(passwordHash);
                cmd.Parameters.AddWithValue((object?)req.User.Phone ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            tx.Auditing = false;
            var ownerRoleId = await CompanySeeder.SeedAsync(tx, cnpj, ct);
            tx.Auditing = true;

            var membershipId = Guid.CreateVersion7();
            await using (var mCmd = tx.CreateCommand("""
                insert into membership (company_uuid, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner, joined_at)
                values (public.core_company($1), $2, $3, null, $3, null, $4, 'active', true, $3)
                """))
            {
                mCmd.Parameters.AddWithValue(cnpj);
                mCmd.Parameters.AddWithValue(membershipId);
                mCmd.Parameters.AddWithValue(tx.Now);
                mCmd.Parameters.AddWithValue(userId);
                await mCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var mrCmd = tx.CreateCommand("insert into membership_role (company_uuid, membership_id, role_id) values (public.core_company($1), $2, $3)"))
            {
                mrCmd.Parameters.AddWithValue(cnpj);
                mrCmd.Parameters.AddWithValue(membershipId);
                mrCmd.Parameters.AddWithValue(ownerRoleId);
                await mrCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var ucCmd = tx.CreateCommand("""
                insert into public.user_company (membership_id, user_id, company_id, status, roles)
                values ($1, $2, $3, 'active', $4)
                """))
            {
                ucCmd.Parameters.AddWithValue(membershipId);
                ucCmd.Parameters.AddWithValue(userId);
                ucCmd.Parameters.AddWithValue(cnpj);
                ucCmd.Parameters.AddWithValue(new[] { PermissionCatalog.OwnerRole });
                await ucCmd.ExecuteNonQueryAsync(ct);
            }

            // Create initial trial subscription from default plan (if present)
            await using (var subCmd = tx.CreateCommand("""
                insert into public.subscription (company_id, plan_id, status, trial_ends_at, created_at, updated_at,
                                                 partner_id, partner_since)
                select $1, p.id, 'trialing', $2, $3, $3, ref.id, case when ref.id is not null then $3::timestamptz end
                from public.plan p
                left join public.platform_partner ref on ref.referral_code = $4 and ref.status = 'active'
                where p.is_default = true
                limit 1
                on conflict (company_id) do nothing
                """))
            {
                subCmd.Parameters.AddWithValue(cnpj);
                subCmd.Parameters.AddWithValue(tx.Now.AddDays(settings.BillingTrialDays));
                subCmd.Parameters.AddWithValue(tx.Now);
                subCmd.Parameters.AddWithValue(req.ReferralCode?.Trim().ToUpperInvariant() ?? string.Empty);
                await subCmd.ExecuteNonQueryAsync(ct);
            }

            // Audit membership creation
            var membershipSnap = new JsonObject
            {
                ["id"] = membershipId.ToString(),
                ["userId"] = userId.ToString(),
                ["status"] = "active",
                ["isOwner"] = true,
                ["joinedAt"] = FormatInstant(tx.Now),
            };
            await tx.AuditAsync("Membership", membershipId, AuditRevType.Create, membershipSnap.ToJsonString(), ct);

            // Enqueue welcome e-mail
            await using (var mailCmd = tx.CreateCommand("""
                insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
                values ($1, $2, $3, 'welcome', $4, 'pending', 0, $5, $5)
                """))
            {
                var payload = new JsonObject
                {
                    ["name"] = req.User.Name.Trim(),
                    ["company"] = req.Company.TradeName.Trim(),
                    ["link"] = settings.WebUrl.TrimEnd('/') + "/",
                };
                mailCmd.Parameters.AddWithValue(Guid.CreateVersion7());
                mailCmd.Parameters.AddWithValue(cnpj);
                mailCmd.Parameters.AddWithValue(email);
                mailCmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = payload.ToJsonString() });
                mailCmd.Parameters.AddWithValue(tx.Now);
                await mailCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, userId, cnpj, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> SigninAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var emailRaw = AuthParitySupport.GetOptionalString(body, "email") ?? string.Empty;
        var password = AuthParitySupport.GetOptionalString(body, "password") ?? string.Empty;
        var reqTenantId = AuthParitySupport.GetOptionalString(body, "tenantId");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(emailRaw))
            errors.Add("email", "não deve estar em branco");
        if (string.IsNullOrEmpty(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(emailRaw);
        var now = DateTimeOffset.UtcNow;

        var user = await db.GlobalAsync(async (conn, token) => await FindUserByEmailAsync(conn, email, token), ct);
        if (user is null)
        {
            await hasher.VerifyDummyAsync(password, ct);
            throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
        }

        if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
            throw ProblemException.Unauthorized("account_locked", "Conta temporariamente bloqueada por excesso de tentativas.");

        var valid = await hasher.VerifyAsync(password, user.PasswordHash, ct);
        if (!valid)
        {
            var nextFailed = user.FailedLoginCount + 1;
            DateTimeOffset? lockedUntil = nextFailed >= MaxFailedLogins ? now.AddMinutes(15) : null;
            if (lockedUntil.HasValue) nextFailed = 0;
            await using var failTx = await db.BeginWriteAsync(string.Empty, user.Id, ct);
            await using var failCmd = failTx.CreateCommand("update public.custom_user set failed_login_count = $1, locked_until = $2 where id = $3");
            failCmd.Parameters.AddWithValue(nextFailed);
            failCmd.Parameters.AddWithValue(lockedUntil.HasValue ? (object)lockedUntil.Value : DBNull.Value);
            failCmd.Parameters.AddWithValue(user.Id);
            await failCmd.ExecuteNonQueryAsync(ct);
            await failTx.CommitAsync(ct);
            throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
        }

        if (user.Blocked)
            throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

        if (user.MfaEnabled)
        {
            var challenge = AuthParityEndpoints.IssueMfaChallengeForSignin(settings, user.Id, reqTenantId, now);
            return Results.Json(challenge, AppJsonContext.Default.JsonObject);
        }

        var newHash = PasswordHasher.NeedsRehash(user.PasswordHash)
            ? await hasher.HashAsync(password, ct)
            : user.PasswordHash;

        string targetTenant;
        await using (var tx = await db.BeginWriteAsync(string.Empty, user.Id, ct))
        {
            await using (var loginCmd = tx.CreateCommand("""
                update public.custom_user
                set password_hash = $1, failed_login_count = 0, locked_until = null, last_login_at = $2
                where id = $3
                """))
            {
                loginCmd.Parameters.AddWithValue(newHash);
                loginCmd.Parameters.AddWithValue(now);
                loginCmd.Parameters.AddWithValue(user.Id);
                await loginCmd.ExecuteNonQueryAsync(ct);
            }

            var companies = await GetActiveCompaniesAsync(tx.Connection, tx.Transaction, user.Id, ct);
            if (companies.Length == 0)
            {
                await using var blocked = tx.CreateCommand("""
                    select exists (select 1 from public.user_company uc
                        join public.company c on c.id = uc.company_id
                        where uc.user_id = $1 and uc.status = 'active' and c.status = 'suspended')
                    """);
                blocked.Parameters.AddWithValue(user.Id);
                if (await blocked.ExecuteScalarAsync(ct) is true)
                    throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado.");
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            }

            if (!string.IsNullOrWhiteSpace(reqTenantId))
            {
                var requested = DocumentValidator.NormalizeCnpj(reqTenantId);
                if (!companies.Any(c => c.TenantId == requested))
                    throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
                targetTenant = requested;
            }
            else if (!string.IsNullOrWhiteSpace(user.LastTenantId) && companies.Any(c => c.TenantId == user.LastTenantId))
            {
                targetTenant = user.LastTenantId;
            }
            else
            {
                targetTenant = companies[0].TenantId;
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, user.Id, targetTenant, null, ct);
        return Results.Ok(response);
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var rawToken = AuthParitySupport.GetOptionalString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(rawToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var hash = PasswordHasher.HashOpaqueToken(rawToken);
        Guid userId;
        string companyId;
        Guid familyId;

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            await using var cmd = tx.CreateCommand("""
                select id, user_id, company_id, family_id, expires_at, revoked_at
                from public.refresh_token
                where token_hash = $1
                for update
                """);
            cmd.Parameters.AddWithValue(hash);

            Guid tokenId = Guid.Empty;
            DateTimeOffset expiresAt = default;
            DateTimeOffset? revokedAt = null;
            var found = false;
            userId = Guid.Empty;
            companyId = string.Empty;
            familyId = Guid.Empty;

            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    found = true;
                    tokenId = reader.GetGuid(0);
                    userId = reader.GetGuid(1);
                    companyId = reader.GetString(2);
                    familyId = reader.GetGuid(3);
                    expiresAt = reader.GetFieldValue<DateTimeOffset>(4);
                    revokedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5);
                }
            }

            if (!found)
                throw ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.");

            if (revokedAt.HasValue)
            {
                // Refresh token reuse detected -> revoke entire family
                await using var revFamily = tx.CreateCommand("update public.refresh_token set revoked_at = now() where family_id = $1 and revoked_at is null");
                revFamily.Parameters.AddWithValue(familyId);
                await revFamily.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                throw ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.");
            }

            if (expiresAt <= DateTimeOffset.UtcNow)
                throw ProblemException.Unauthorized("token_expired", "Sessão expirada. Entre de novo.");

            await using var revokeOne = tx.CreateCommand("update public.refresh_token set revoked_at = now() where id = $1");
            revokeOne.Parameters.AddWithValue(tokenId);
            await revokeOne.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, userId, companyId, familyId, ct);
        return Results.Ok(response);
    }

    private static async Task<IResult> SignoutAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);
        var refreshToken = AuthParitySupport.GetOptionalString(body, "refreshToken");

        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var hash = PasswordHasher.HashOpaqueToken(refreshToken);
            await using var cmd = tx.CreateCommand("""
                update public.refresh_token
                set revoked_at = now()
                where family_id = (select family_id from public.refresh_token where token_hash = $1 and user_id = $2 limit 1)
                  and revoked_at is null
                """);
            cmd.Parameters.AddWithValue(hash);
            cmd.Parameters.AddWithValue(caller.UserId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        else if (caller.SessionId.HasValue)
        {
            await using var cmd = tx.CreateCommand("""
                update public.refresh_token
                set revoked_at = now()
                where family_id = $1 and user_id = $2 and revoked_at is null
                """);
            cmd.Parameters.AddWithValue(caller.SessionId.Value);
            cmd.Parameters.AddWithValue(caller.UserId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetMeAsync(HttpContext ctx, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var result = await BuildMeResponseAsync(db, images, caller, ct);
        return Results.Ok(result);
    }

    private static async Task<MeResponse> BuildMeResponseAsync(DbSession db, ImageService images, CallerContext caller, CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, token) =>
        {
            var user = await FindUserByIdAsync(conn, null, caller.UserId, token) ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");
            var company = await FindCompanyByIdAsync(conn, null, caller.CompanyId, token) ?? throw ProblemException.NotFound();
            var companies = await GetActiveCompaniesAsync(conn, null, caller.UserId, token);
            return new MeResponse(
                AuthMapper.ToSummary(user, images.UrlOf(user.AvatarPath), images.ThumbUrlOf(user.AvatarPath)),
                AuthMapper.ToSummary(company, images.UrlOf(company.LogoPath), images.ThumbUrlOf(company.LogoPath)),
                caller.Access.Roles,
                caller.Access.VisiblePermissions(),
                caller.Access.StoreIds,
                companies);
        }, ct);
    }

    private static async Task<IResult> UpdateMeAsync(HttpContext ctx, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var name = AuthParitySupport.GetOptionalString(body, "name");
        var phone = AuthParitySupport.GetOptionalString(body, "phone");
        var locale = AuthParitySupport.GetOptionalString(body, "locale");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(name))
            errors.Add("name", "não deve estar em branco");
        else if (name.Trim().Length > 255)
            errors.Add("name", "máximo de 255 caracteres");
        if (phone is not null && phone.Length > 30)
            errors.Add("phone", "máximo de 30 caracteres");
        errors.ThrowIfAny();

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using var cmd = tx.CreateCommand("""
                update public.custom_user
                set name = $1, phone = $2, locale = coalesce($3, locale), updated_at = now()
                where id = $4
                """);
            cmd.Parameters.AddWithValue(name!.Trim());
            cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(phone) ? DBNull.Value : phone.Trim());
            cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(locale) ? DBNull.Value : locale.Trim());
            cmd.Parameters.AddWithValue(caller.UserId);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var me = await BuildMeResponseAsync(db, images, caller, ct);
        return Results.Ok(me);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var currentPassword = AuthParitySupport.GetOptionalString(body, "currentPassword") ?? string.Empty;
        var newPassword = AuthParitySupport.GetOptionalString(body, "newPassword") ?? string.Empty;

        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(currentPassword))
            errors.Add("currentPassword", "não deve estar em branco");
        if (string.IsNullOrEmpty(newPassword))
            errors.Add("newPassword", "não deve estar em branco");
        errors.ThrowIfAny();

        var user = await db.GlobalAsync((conn, token) => FindUserByIdAsync(conn, null, caller.UserId, token), ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        if (!await hasher.VerifyAsync(currentPassword, user.PasswordHash, ct))
            throw ProblemException.Invalid("currentPassword", "Senha atual incorreta.");

        var policyErrors = PasswordHasher.PolicyErrors(newPassword, user.Email);
        if (policyErrors.Count > 0)
            throw ProblemException.Validation(new Dictionary<string, List<string>> { ["newPassword"] = policyErrors });

        var newHash = await hasher.HashAsync(newPassword, ct);
        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        await using (var cmd = tx.CreateCommand("update public.custom_user set password_hash = $1, password_changed_at = now(), updated_at = now() where id = $2"))
        {
            cmd.Parameters.AddWithValue(newHash);
            cmd.Parameters.AddWithValue(caller.UserId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var rev = tx.CreateCommand("update public.refresh_token set revoked_at = now() where user_id = $1 and revoked_at is null and family_id is distinct from $2"))
        {
            rev.Parameters.AddWithValue(caller.UserId);
            rev.Parameters.AddWithValue(caller.SessionId.HasValue ? (object)caller.SessionId.Value : DBNull.Value);
            await rev.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SwitchTenantAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var tenantId = AuthParitySupport.GetOptionalString(body, "tenantId");
        if (string.IsNullOrWhiteSpace(tenantId))
            throw ProblemException.Invalid("tenantId", "não deve estar em branco");

        // Ensure current session family has not been revoked (signout / password change / session end)
        if (caller.SessionId.HasValue)
        {
            var alive = await db.GlobalAsync(async (conn, token) =>
            {
                await using var check = new NpgsqlCommand(
                    "select exists (select 1 from public.refresh_token where user_id = $1 and family_id = $2 and revoked_at is null and expires_at > now())",
                    conn);
                check.Parameters.AddWithValue(caller.UserId);
                check.Parameters.AddWithValue(caller.SessionId.Value);
                return (bool)(await check.ExecuteScalarAsync(token))!;
            }, ct);
            if (!alive)
                throw ProblemException.Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.");
        }

        var target = DocumentValidator.NormalizeCnpj(tenantId);
        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, caller.UserId, target, existingFamilyId: null, revokeFamilyId: caller.SessionId, ct);
        return Results.Ok(response);
    }

    private static async Task<IResult> ListSessionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var sessions = await db.GlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select t.family_id, t.company_id, coalesce(c.trade_name, ''),
                       (select min(s.created_at) from public.refresh_token s where s.user_id = t.user_id and s.family_id = t.family_id)::timestamptz as started_at,
                       t.created_at, t.expires_at, coalesce(t.user_agent, ''), coalesce(t.ip, '')
                from public.refresh_token t
                left join public.company c on c.id = t.company_id
                where t.user_id = $1 and t.revoked_at is null and t.expires_at > now()
                order by t.created_at desc
                """, conn);
            cmd.Parameters.AddWithValue(caller.UserId);

            var list = new List<SessionResponse>();
            await using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var familyId = reader.GetGuid(0);
                list.Add(new SessionResponse(
                    familyId,
                    reader.GetString(1),
                    reader.GetString(2),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(3)),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(4)),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(5)),
                    reader.GetString(6),
                    reader.GetString(7),
                    caller.SessionId == familyId));
            }
            return list.ToArray();
        }, ct);

        return Results.Ok(sessions);
    }

    private static async Task<IResult> EndSessionAsync(HttpContext ctx, Guid familyId, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("update public.refresh_token set revoked_at = now() where user_id = $1 and family_id = $2 and revoked_at is null");
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(familyId);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        if (affected == 0)
            throw ProblemException.NotFound();
        return Results.NoContent();
    }

    private static async Task<IResult> GetCurrentCompanyAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.read", ct);
        var detail = await db.GlobalAsync(async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, legal_name, trade_name, tax_regime, state_registration, municipal_registration,
                       email, phone, zip_code, street, number, complement, district, city, city_ibge_code,
                       state, cnae, website, created_at
                from public.company where id = $1
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound();

            var id = r.GetString(0);
            return new CompanyDetailResponse(
                id, id,
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : r.GetString(12),
                r.IsDBNull(13) ? null : r.GetString(13),
                r.IsDBNull(14) ? null : r.GetString(14),
                r.IsDBNull(15) ? null : r.GetString(15),
                r.IsDBNull(16) ? null : r.GetString(16),
                r.IsDBNull(17) ? null : r.GetString(17),
                FormatInstant(r.GetFieldValue<DateTimeOffset>(18)));
        }, ct);

        return Results.Ok(detail);
    }

    private static async Task<IResult> UpdateCurrentCompanyAsync(HttpContext ctx, UpdateCompanyRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.update", ct);
        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(req.LegalName))
            errors.Add("legalName", "Informe a razão social.");
        if (string.IsNullOrWhiteSpace(req.TradeName))
            errors.Add("tradeName", "Informe o nome fantasia.");
        if (!string.IsNullOrWhiteSpace(req.Email) && !DocumentValidator.IsValidEmail(req.Email.Trim()))
            errors.Add("email", "E-mail inválido.");
        if (!string.IsNullOrWhiteSpace(req.State) && (req.State.Trim().Length != 2 || !req.State.Trim().All(char.IsAsciiLetter)))
            errors.Add("state", "Informe a sigla do estado.");
        string? taxRegime = string.IsNullOrWhiteSpace(req.TaxRegime) ? null : req.TaxRegime.Trim();
        if (taxRegime is not null && !ValidTaxRegimes.Contains(taxRegime))
            errors.Add("taxRegime", "Regime tributário inválido.");

        string? normalizedCnae = null;
        if (!string.IsNullOrWhiteSpace(req.Cnae))
        {
            var digits = DocumentValidator.DigitsOnly(req.Cnae);
            if (digits.Length != 7)
                errors.Add("cnae", "Informe o CNAE com 7 dígitos.");
            else
                normalizedCnae = digits;
        }

        string? normalizedWebsite = null;
        if (!string.IsNullOrWhiteSpace(req.Website))
        {
            var rawSite = req.Website.Trim();
            if (!rawSite.Contains("://", StringComparison.Ordinal))
                rawSite = "https://" + rawSite;
            if (!Uri.TryCreate(rawSite, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                !uri.Host.Contains('.', StringComparison.Ordinal) ||
                uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("website", "URL do site inválida.");
            }
            else
            {
                normalizedWebsite = rawSite;
            }
        }
        errors.ThrowIfAny();

        var stateReg = string.IsNullOrWhiteSpace(req.StateRegistration) ? null : req.StateRegistration.Trim();
        var munReg = string.IsNullOrWhiteSpace(req.MunicipalRegistration) ? null : req.MunicipalRegistration.Trim();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            update public.company
            set legal_name = $1, trade_name = $2, tax_regime = coalesce($3, tax_regime), state_registration = $4,
                municipal_registration = $5, email = $6, phone = $7, zip_code = $8, street = $9,
                number = $10, complement = $11, district = $12, city = $13, city_ibge_code = $14,
                state = $15, cnae = $16, website = $17, updated_at = $18, updated_by = $19
            where id = $20
            """);
        cmd.Parameters.AddWithValue(req.LegalName.Trim());
        cmd.Parameters.AddWithValue(req.TradeName.Trim());
        cmd.Parameters.AddWithValue((object?)taxRegime ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)stateReg ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)munReg ?? DBNull.Value);
        cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(req.Email) ? DBNull.Value : DocumentValidator.NormalizeEmail(req.Email));
        cmd.Parameters.AddWithValue((object?)req.Phone ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.ZipCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.Street ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.Number ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.Complement ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.District ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.City ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.CityIbgeCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.State?.Trim().ToUpperInvariant() ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)normalizedCnae ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)normalizedWebsite ?? DBNull.Value);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        return await GetCurrentCompanyAsync(ctx, db, ct);
    }

    private static Task<AuthResponse> IssueTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        CancellationToken ct) =>
        IssueTokensAsync(ctx, db, jwt, settings, images, userId, companyId, existingFamilyId, null, ct);

    private static async Task<AuthResponse> IssueTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        Guid? revokeFamilyId,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(string.Empty, userId, ct);

        var user = await FindUserByIdAsync(tx.Connection, tx.Transaction, userId, ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        Guid membershipId;
        await using (var mCmd = tx.CreateCommand("select membership_id from public.user_company where user_id = $1 and tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and company_id = $2 and status = 'active'"))
        {
            mCmd.Parameters.AddWithValue(userId);
            mCmd.Parameters.AddWithValue(companyId);
            var obj = await mCmd.ExecuteScalarAsync(ct);
            if (obj is not Guid g)
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            membershipId = g;
        }

        var company = await FindCompanyByIdAsync(tx.Connection, tx.Transaction, companyId, ct);
        if (company is null || company.Status == "cancelled")
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
        if (company.Status == "suspended")
            throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.");

        var access = await MembershipReader.ReadAccessAsync(tx.Connection, companyId, membershipId, ct, tx.Transaction);
        if (!access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var now = DateTimeOffset.UtcNow;
        if (revokeFamilyId.HasValue)
        {
            await using var revOld = tx.CreateCommand(
                "update public.refresh_token set revoked_at = $1 where user_id = $2 and family_id = $3 and revoked_at is null");
            revOld.Parameters.AddWithValue(now);
            revOld.Parameters.AddWithValue(userId);
            revOld.Parameters.AddWithValue(revokeFamilyId.Value);
            await revOld.ExecuteNonQueryAsync(ct);
        }
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var refreshId = Guid.CreateVersion7();
        var sessionId = existingFamilyId ?? Guid.CreateVersion7();
        var refreshExpires = now.AddDays(settings.RefreshTokenTtlDays);
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        var ip = ClientAddress.Read(ctx);
        var userAgent = ctx.Request.Headers.UserAgent.FirstOrDefault();
        if (userAgent is not null && userAgent.Length > 500) userAgent = userAgent[..500];

        await using (var rCmd = tx.CreateCommand("""
            insert into public.refresh_token (id, user_id, company_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """))
        {
            rCmd.Parameters.AddWithValue(refreshId);
            rCmd.Parameters.AddWithValue(userId);
            rCmd.Parameters.AddWithValue(companyId);
            rCmd.Parameters.AddWithValue(sessionId);
            rCmd.Parameters.AddWithValue(PasswordHasher.HashOpaqueToken(refreshToken));
            rCmd.Parameters.AddWithValue(refreshExpires);
            rCmd.Parameters.AddWithValue((object?)userAgent ?? DBNull.Value);
            rCmd.Parameters.AddWithValue((object?)ip ?? DBNull.Value);
            rCmd.Parameters.AddWithValue(now);
            await rCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var lastCmd = tx.CreateCommand("update public.custom_user set last_tenant_id = $1 where id = $2"))
        {
            lastCmd.Parameters.AddWithValue(companyId);
            lastCmd.Parameters.AddWithValue(userId);
            await lastCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var touchCmd = tx.CreateCommand("update public.company set last_access_at = $1, inactivity_warnings = 0 where id = $2"))
        {
            touchCmd.Parameters.AddWithValue(now);
            touchCmd.Parameters.AddWithValue(companyId);
            await touchCmd.ExecuteNonQueryAsync(ct);
        }

        var accessToken = jwt.Issue(userId, user.Email, access.Roles, companyId, membershipId, sessionId, now, accessExpires);
        var companies = await GetActiveCompaniesAsync(tx.Connection, tx.Transaction, userId, ct);

        await tx.CommitAsync(ct);

        return new AuthResponse(
            AccessToken: accessToken,
            AccessTokenExpiresAt: FormatInstant(accessExpires),
            RefreshToken: refreshToken,
            RefreshTokenExpiresAt: FormatInstant(refreshExpires),
            User: AuthMapper.ToSummary(user, images.UrlOf(user.AvatarPath), images.ThumbUrlOf(user.AvatarPath)),
            Company: AuthMapper.ToSummary(company, images.UrlOf(company.LogoPath), images.ThumbUrlOf(company.LogoPath)),
            Roles: access.Roles,
            Permissions: access.VisiblePermissions(),
            Companies: companies);
    }

    private static async Task<UserRow?> FindUserByEmailAsync(NpgsqlConnection conn, string email, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
                   failed_login_count, locked_until, (totp_enabled_at is not null)::boolean, blocked_at is not null
            from public.custom_user where email = $1
            """, conn);
        cmd.Parameters.AddWithValue(email);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadUserRow(r) : null;
    }

    private static async Task<UserRow?> FindUserByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
                   failed_login_count, locked_until, (totp_enabled_at is not null)::boolean, blocked_at is not null
            from public.custom_user where id = $1
            """, conn, tx);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadUserRow(r) : null;
    }

    private static UserRow ReadUserRow(NpgsqlDataReader r) => new()
    {
        Id = r.GetGuid(0),
        Name = r.GetString(1),
        Email = r.GetString(2),
        PasswordHash = r.GetString(3),
        Phone = r.IsDBNull(4) ? null : r.GetString(4),
        Locale = r.IsDBNull(5) ? "pt-BR" : r.GetString(5),
        AvatarPath = r.IsDBNull(6) ? null : r.GetString(6),
        LastTenantId = r.IsDBNull(7) ? null : r.GetString(7),
        FailedLoginCount = r.GetInt32(8),
        LockedUntil = r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        MfaEnabled = r.GetBoolean(10),
        Blocked = r.GetBoolean(11)
    };

    private static async Task<CompanyRow?> FindCompanyByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select id, legal_name, trade_name, status, logo_path from public.company where id = $1", conn, tx);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new CompanyRow
        {
            Id = r.GetString(0),
            LegalName = r.GetString(1),
            TradeName = r.GetString(2),
            Status = r.GetString(3),
            LogoPath = r.IsDBNull(4) ? null : r.GetString(4)
        };
    }

    private static async Task<TenantMembershipSummary[]> GetActiveCompaniesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select c.id, c.trade_name, uc.roles
            from public.user_company uc
            join public.company c on c.id = uc.company_id
            where uc.user_id = $1 and uc.status = 'active' and c.status = 'active'
            order by c.trade_name, c.id
            """, conn, tx);
        cmd.Parameters.AddWithValue(userId);
        var list = new List<TenantMembershipSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var cid = r.GetString(0);
            var roles = r.IsDBNull(2) ? [] : r.GetFieldValue<string[]>(2);
            list.Add(new TenantMembershipSummary(cid, cid, r.GetString(1), roles));
        }
        return [.. list];
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
