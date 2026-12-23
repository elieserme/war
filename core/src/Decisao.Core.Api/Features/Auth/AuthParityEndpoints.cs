using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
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

/// <summary>
/// Parity endpoints for /v1/auth/* (invitations, avatar, MFA, password recovery/reset, social OAuth, manager approval).
/// 100% Native AOT compatible (zero reflection, pure Npgsql + JsonObject/JsonArray + existing AppJsonContext DTOs).
/// </summary>
public static class AuthParityEndpoints
{
    private const int MaxFailedLogins = 5;
    private const string MfaIssuer = "Decisão";
    private const int RecoveryCodeCount = 10;
    private const int RecoveryCodeLength = 10;
    private const string RecoveryCodeChars = "abcdefghjkmnpqrstuvwxyz23456789";
    private static readonly TimeSpan RecoverCooldown = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MfaChallengeTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DiscountApprovalTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TokenLeeway = TimeSpan.FromSeconds(60);

    internal static JsonObject IssueMfaChallengeForSignin(AppSettings settings, Guid userId, string? tenant, DateTimeOffset now) =>
        SpecialJwtHelper.IssueMfaChallenge(settings, userId, tenant, now);

    public static void MapAuthParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/auth").WithTags("Auth");

        group.MapGet("/invitations/{token}", GetInvitationAsync)
            .WithSummary("Get pending invitation details by token");
        group.MapPost("/invitations/{token}/accept", AcceptInvitationAsync)
            .WithSummary("Accept a company invitation and issue tokens");

        group.MapPut("/me/avatar", PutAvatarAsync)
            .WithSummary("Upload or replace current user avatar");
        group.MapDelete("/me/avatar", DeleteAvatarAsync)
            .WithSummary("Remove current user avatar");

        group.MapGet("/mfa", GetMfaStatusAsync)
            .WithSummary("Get TOTP MFA status for current user");
        group.MapPost("/mfa/setup", SetupMfaAsync)
            .WithSummary("Generate a new TOTP secret and otpauth URI");
        group.MapPost("/mfa/enable", EnableMfaAsync)
            .WithSummary("Verify TOTP code to enable MFA and generate recovery codes");
        group.MapPost("/mfa/disable", DisableMfaAsync)
            .WithSummary("Disable MFA using a TOTP or recovery code");
        group.MapPost("/mfa/verify", VerifyMfaAsync)
            .WithSummary("Verify MFA challenge and code to issue session tokens");
        group.MapPost("/mfa/recovery-codes", RegenerateRecoveryCodesAsync)
            .WithSummary("Generate new MFA recovery codes");

        group.MapPost("/recover-password", RecoverPasswordAsync)
            .WithSummary("Send password recovery email");
        group.MapPost("/reset-password", ResetPasswordAsync)
            .WithSummary("Reset password using recovery token");

        group.MapGet("/social", GetSocialStatusAsync)
            .WithSummary("Get linked social login providers for current user");
        group.MapPost("/social", SocialSignInAsync)
            .WithSummary("Sign in using a Google or Apple ID token");
        group.MapPost("/social/link", LinkSocialAsync)
            .WithSummary("Link a Google or Apple account to current user");
        group.MapDelete("/social/{provider}", UnlinkSocialAsync)
            .WithSummary("Unlink a social login provider from current user");

        group.MapPost("/verify-approval", VerifyApprovalAsync)
            .WithSummary("Verify manager credentials and issue short-lived discount approval token");
    }

    // -------------------------------------------------------------------------
    // Invitations (public / optional auth)
    // -------------------------------------------------------------------------

    private static async Task<IResult> GetInvitationAsync(string token, DbSession db, CancellationToken ct)
    {
        var tokenHash = PasswordHasher.HashOpaqueToken(token ?? string.Empty);
        var now = DateTimeOffset.UtcNow;

        var payload = await db.GlobalAsync(async (conn, ct2) =>
        {
            string companyId;
            string email;
            DateTimeOffset expiresAt;
            await using (var cmd = new NpgsqlCommand("""
                select company_id, email, expires_at
                from public.invitation
                where token_hash = $1 and status = 'pending' and expires_at > $2
                limit 1
                """, conn))
            {
                cmd.Parameters.AddWithValue(tokenHash);
                cmd.Parameters.AddWithValue(now);
                await using var r = await cmd.ExecuteReaderAsync(ct2);
                if (!await r.ReadAsync(ct2))
                    throw ProblemException.NotFound();
                companyId = r.GetString(0);
                email = r.GetString(1);
                expiresAt = r.GetFieldValue<DateTimeOffset>(2);
            }

            string? tradeName;
            await using (var cCmd = new NpgsqlCommand("select trade_name from public.company where id = $1", conn))
            {
                cCmd.Parameters.AddWithValue(companyId);
                tradeName = await cCmd.ExecuteScalarAsync(ct2) as string;
            }
            if (tradeName is null)
                throw ProblemException.NotFound();

            bool hasAccount;
            await using (var uCmd = new NpgsqlCommand("select exists (select 1 from public.custom_user where email = $1)", conn))
            {
                uCmd.Parameters.AddWithValue(email);
                hasAccount = (bool)(await uCmd.ExecuteScalarAsync(ct2))!;
            }

            return new JsonObject
            {
                ["companyName"] = tradeName,
                ["email"] = email,
                ["hasAccount"] = hasAccount,
                ["expiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
            };
        }, ct);

        return AuthParitySupport.JsonResult(payload);
    }

    private static async Task<IResult> AcceptInvitationAsync(
        HttpContext ctx,
        string token,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await MaybeAuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);
        var name = AuthParitySupport.GetOptionalString(body, "name");
        var password = AuthParitySupport.GetOptionalString(body, "password");

        var tokenHash = PasswordHasher.HashOpaqueToken(token ?? string.Empty);
        var now = DateTimeOffset.UtcNow;

        var invitation = await db.GlobalAsync(async (conn, ct2) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, company_id, email, role_ids, store_ids
                from public.invitation
                where token_hash = $1 and status = 'pending' and expires_at > $2
                limit 1
                """, conn);
            cmd.Parameters.AddWithValue(tokenHash);
            cmd.Parameters.AddWithValue(now);
            await using var r = await cmd.ExecuteReaderAsync(ct2);
            if (!await r.ReadAsync(ct2))
                throw ProblemException.NotFound();

            return (
                Id: r.GetGuid(0),
                CompanyId: r.GetString(1),
                Email: r.GetString(2),
                RoleIds: r.IsDBNull(3) ? Array.Empty<Guid>() : r.GetFieldValue<Guid[]>(3),
                StoreIds: r.IsDBNull(4) ? Array.Empty<Guid>() : r.GetFieldValue<Guid[]>(4)
            );
        }, ct);

        var existing = await db.GlobalAsync((conn, ct2) => FindFullUserByEmailAsync(conn, null, invitation.Email, ct2), ct);

        Guid userId;
        string? newPasswordHash = null;

        if (existing is null)
        {
            var errors = new ValidationErrors();
            if (string.IsNullOrWhiteSpace(name))
                errors.Add("name", "Informe o nome.");
            foreach (var msg in PasswordHasher.PolicyErrors(password, invitation.Email))
                errors.Add("password", msg);
            errors.ThrowIfAny();

            userId = Guid.CreateVersion7();
            newPasswordHash = await hasher.HashAsync(password!, ct);
        }
        else
        {
            if (caller?.UserId != existing.Id)
            {
                if (string.IsNullOrEmpty(password) || !await hasher.VerifyAsync(password, existing.PasswordHash, ct))
                    throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
            }

            var alreadyMember = await db.GlobalAsync(async (conn, ct2) =>
            {
                await using var cmd = new NpgsqlCommand(
                    "select exists (select 1 from public.user_company where user_id = $1 and tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and company_id = $2)", conn);
                cmd.Parameters.AddWithValue(existing.Id);
                cmd.Parameters.AddWithValue(invitation.CompanyId);
                return (bool)(await cmd.ExecuteScalarAsync(ct2))!;
            }, ct);

            if (alreadyMember)
                throw ProblemException.Conflict("duplicate", "Você já faz parte desta empresa.");

            userId = existing.Id;
        }

        await using (var tx = await db.BeginWriteAsync(invitation.CompanyId, caller?.UserId ?? userId, ct))
        {
            if (newPasswordHash is not null)
            {
                await using var uCmd = tx.CreateCommand("""
                    insert into public.custom_user (id, created_at, updated_at, name, email, password_hash, locale)
                    values ($1, $2, $2, $3, $4, $5, 'pt-BR')
                    """);
                uCmd.Parameters.AddWithValue(userId);
                uCmd.Parameters.AddWithValue(tx.Now);
                uCmd.Parameters.AddWithValue(name!.Trim());
                uCmd.Parameters.AddWithValue(invitation.Email);
                uCmd.Parameters.AddWithValue(newPasswordHash);
                await uCmd.ExecuteNonQueryAsync(ct);
            }

            string? currentStatus;
            await using (var lockInv = tx.CreateCommand("select status from public.invitation where id = $1 for update"))
            {
                lockInv.Parameters.AddWithValue(invitation.Id);
                currentStatus = await lockInv.ExecuteScalarAsync(ct) as string;
            }
            if (!string.Equals(currentStatus, "pending", StringComparison.Ordinal))
                throw ProblemException.NotFound();

            await using (var updInv = tx.CreateCommand("""
                update public.invitation
                set status = 'accepted', accepted_at = $1, accepted_user_id = $2
                where id = $3
                """))
            {
                updInv.Parameters.AddWithValue(tx.Now);
                updInv.Parameters.AddWithValue(userId);
                updInv.Parameters.AddWithValue(invitation.Id);
                await updInv.ExecuteNonQueryAsync(ct);
            }

            var roles = new List<(Guid Id, string Code, string Name)>();
            if (invitation.RoleIds.Length > 0)
            {
                await using var rCmd = tx.CreateCommand("""
                    select id, code, name
                    from active_role
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
                    order by code
                    """);
                rCmd.Parameters.AddWithValue(invitation.CompanyId);
                rCmd.Parameters.AddWithValue(invitation.RoleIds.Distinct().ToArray());
                await using var rr = await rCmd.ExecuteReaderAsync(ct);
                while (await rr.ReadAsync(ct))
                    roles.Add((rr.GetGuid(0), rr.GetString(1), rr.GetString(2)));
            }

            var stores = new List<Guid>();
            if (invitation.StoreIds.Length > 0)
            {
                await using var sCmd = tx.CreateCommand("""
                    select id
                    from active_store
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
                    order by id
                    """);
                sCmd.Parameters.AddWithValue(invitation.CompanyId);
                sCmd.Parameters.AddWithValue(invitation.StoreIds.Distinct().ToArray());
                await using var sr = await sCmd.ExecuteReaderAsync(ct);
                while (await sr.ReadAsync(ct))
                    stores.Add(sr.GetGuid(0));
            }

            var membershipId = Guid.CreateVersion7();
            await using (var mCmd = tx.CreateCommand("""
                insert into membership (company_uuid, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner, commission_percent, joined_at)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, 'active', false, 0, $3)
                """))
            {
                mCmd.Parameters.AddWithValue(invitation.CompanyId);
                mCmd.Parameters.AddWithValue(membershipId);
                mCmd.Parameters.AddWithValue(tx.Now);
                mCmd.Parameters.AddWithValue(caller is not null ? (object)caller.UserId : DBNull.Value);
                mCmd.Parameters.AddWithValue(userId);
                await mCmd.ExecuteNonQueryAsync(ct);
            }

            if (roles.Count > 0)
            {
                await using var mrCmd = tx.CreateCommand("""
                    insert into membership_role (company_uuid, membership_id, role_id)
                    select public.core_company($1), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """);
                mrCmd.Parameters.AddWithValue(invitation.CompanyId);
                mrCmd.Parameters.AddWithValue(membershipId);
                mrCmd.Parameters.AddWithValue(roles.Select(x => x.Id).ToArray());
                await mrCmd.ExecuteNonQueryAsync(ct);
            }

            if (stores.Count > 0)
            {
                await using var msCmd = tx.CreateCommand("""
                    insert into membership_store (company_uuid, membership_id, store_id)
                    select public.core_company($1), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """);
                msCmd.Parameters.AddWithValue(invitation.CompanyId);
                msCmd.Parameters.AddWithValue(membershipId);
                msCmd.Parameters.AddWithValue(stores.ToArray());
                await msCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var ucCmd = tx.CreateCommand("""
                insert into public.user_company (membership_id, user_id, company_id, status, roles)
                values ($1, $2, $3, 'active', $4)
                on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles
                """))
            {
                ucCmd.Parameters.AddWithValue(membershipId);
                ucCmd.Parameters.AddWithValue(userId);
                ucCmd.Parameters.AddWithValue(invitation.CompanyId);
                ucCmd.Parameters.AddWithValue(roles.Select(x => x.Code).ToArray());
                await ucCmd.ExecuteNonQueryAsync(ct);
            }

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                membershipId, userId, "active", isOwner: false, jobTitle: null,
                commissionPercent: 0m, defaultStoreId: null, tx.Now, roles, stores);
            await tx.AuditAsync("Membership", membershipId, AuditRevType.Create, snapshot, ct);

            await AuthParitySupport.CheckSubscriptionUsersAsync(tx, invitation.CompanyId, ct);
            await tx.CommitAsync(ct);
        }


        // If accepted with password by an existing user who has MFA enabled, return challenge
        if (existing is not null && caller?.UserId != existing.Id && existing.TotpEnabledAt.HasValue)
        {
            var challenge = SpecialJwtHelper.IssueMfaChallenge(settings, userId, invitation.CompanyId, DateTimeOffset.UtcNow);
            return AuthParitySupport.JsonResult(challenge);
        }

        var authResponse = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, userId, invitation.CompanyId, null, ct);
        return Results.Json(authResponse, AppJsonContext.Default.AuthResponse);
    }

    // -------------------------------------------------------------------------
    // Avatar
    // -------------------------------------------------------------------------

    private static async Task<IResult> PutAvatarAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var bytes = await AuthParitySupport.ReadUploadBytesAsync(ctx.Request, settings.MaxUploadBytes, ct);
        var processed = ImageProcessor.Process(bytes);

        var key = $"users/{caller.UserId}/avatar/{Guid.CreateVersion7()}.{processed.Extension}";
        await AuthParitySupport.UploadProcessedAsync(images, key, processed, ct);

        string? previousPath;
        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using (var lockCmd = tx.CreateCommand("select avatar_path from public.custom_user where id = $1 for update"))
            {
                lockCmd.Parameters.AddWithValue(caller.UserId);
                var obj = await lockCmd.ExecuteScalarAsync(ct);
                previousPath = obj is string s ? s : null;
            }

            await using (var updCmd = tx.CreateCommand("update public.custom_user set avatar_path = $1, updated_at = $2 where id = $3"))
            {
                updCmd.Parameters.AddWithValue(key);
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.UserId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath) && previousPath != key)
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        var meJson = await BuildMeResponseJsonAsync(db, images, caller, ct);
        return AuthParitySupport.JsonResult(meJson);
    }

    private static async Task<IResult> DeleteAvatarAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        string? previousPath;

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using (var lockCmd = tx.CreateCommand("select avatar_path from public.custom_user where id = $1 for update"))
            {
                lockCmd.Parameters.AddWithValue(caller.UserId);
                var obj = await lockCmd.ExecuteScalarAsync(ct);
                previousPath = obj is string s ? s : null;
            }

            await using (var updCmd = tx.CreateCommand("update public.custom_user set avatar_path = null, updated_at = $1 where id = $2"))
            {
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.UserId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath))
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        return Results.NoContent();
    }

    // -------------------------------------------------------------------------
    // MFA (TOTP + Recovery Codes)
    // -------------------------------------------------------------------------

    private static async Task<IResult> GetMfaStatusAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var json = await db.GlobalAsync(async (conn, ct2) =>
        {
            await using var cmd = new NpgsqlCommand(
                "select totp_enabled_at, totp_recovery_codes from public.custom_user where id = $1", conn);
            cmd.Parameters.AddWithValue(caller.UserId);
            await using var r = await cmd.ExecuteReaderAsync(ct2);
            if (!await r.ReadAsync(ct2))
                throw ProblemException.NotFound();

            var enabledAt = r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0);
            var codes = r.IsDBNull(1) ? Array.Empty<string>() : r.GetFieldValue<string[]>(1);
            var enabled = enabledAt.HasValue;

            return new JsonObject
            {
                ["enabled"] = enabled,
                ["enabledAt"] = enabled ? AuthParitySupport.FormatInstant(enabledAt!.Value) : null,
                ["recoveryCodesLeft"] = enabled ? codes.Length : 0
            };
        }, ct);

        return AuthParitySupport.JsonResult(json);
    }

    private static async Task<IResult> SetupMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var secret = TotpHelper.GenerateSecretBase32();
        var sealedSecret = sealer.SealString(secret);

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_enabled", "O segundo fator já está ativo.");

            await using var upd = tx.CreateCommand("""
                update public.custom_user
                set totp_secret = $1, totp_last_step = 0, updated_at = $2
                where id = $3
                """);
            upd.Parameters.AddWithValue(sealedSecret);
            upd.Parameters.AddWithValue(tx.Now);
            upd.Parameters.AddWithValue(caller.UserId);
            await upd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var otpauthUrl = TotpHelper.BuildOtpAuthUri(MfaIssuer, caller.Email, secret);
        var response = new JsonObject
        {
            ["secret"] = secret,
            ["otpauthUrl"] = otpauthUrl
        };
        return AuthParitySupport.JsonResult(response);
    }

    private static async Task<IResult> EnableMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var code = AuthParitySupport.RequireNonBlankString(body, "code");

        string[] plainCodes;
        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_enabled", "O segundo fator já está ativo.");
            if (string.IsNullOrEmpty(user.TotpSecret))
                throw ProblemException.Conflict("mfa_setup_required", "Comece pela leitura do QR code (setup).");
            if (IsRecoveryCodeShape(code))
                throw InvalidMfaCodeException();

            var matchedStep = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
            if (!matchedStep.HasValue)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            var (shown, hashes) = GenerateRecoveryCodes();
            plainCodes = shown;

            await using (var upd = tx.CreateCommand("""
                update public.custom_user
                set totp_enabled_at = $1,
                    totp_last_step = $2,
                    totp_recovery_codes = $3,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $1
                where id = $4
                """))
            {
                upd.Parameters.AddWithValue(now);
                upd.Parameters.AddWithValue(matchedStep.Value);
                upd.Parameters.AddWithValue(hashes);
                upd.Parameters.AddWithValue(user.Id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await using (var rev = tx.CreateCommand("""
                update public.refresh_token
                set revoked_at = $1
                where user_id = $2 and revoked_at is null and family_id is distinct from $3
                """))
            {
                rev.Parameters.AddWithValue(now);
                rev.Parameters.AddWithValue(user.Id);
                rev.Parameters.AddWithValue(caller.SessionId.HasValue ? (object)caller.SessionId.Value : DBNull.Value);
                await rev.ExecuteNonQueryAsync(ct);
            }

            await AuthParitySupport.EnqueueEmailAsync(tx, caller.CompanyId, user.Email, "mfa_enabled", new JsonObject
            {
                ["name"] = user.Name,
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["recoveryCodes"] = AuthParitySupport.ToJsonArray(plainCodes)
        });
    }

    private static async Task<IResult> DisableMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var code = AuthParitySupport.RequireNonBlankString(body, "code");

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator não está ativo.");

            var check = VerifyTotpOrRecoveryCode(sealer, user, code, now);
            if (!check.Ok)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            await using (var upd = tx.CreateCommand("""
                update public.custom_user
                set totp_secret = null,
                    totp_enabled_at = null,
                    totp_last_step = 0,
                    totp_recovery_codes = '{}',
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $1
                where id = $2
                """))
            {
                upd.Parameters.AddWithValue(now);
                upd.Parameters.AddWithValue(user.Id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await AuthParitySupport.EnqueueEmailAsync(tx, caller.CompanyId, user.Email, "mfa_disabled", new JsonObject
            {
                ["name"] = user.Name,
                ["by"] = "você mesmo",
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> VerifyMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var challenge = AuthParitySupport.GetOptionalString(body, "challenge");
        var code = AuthParitySupport.GetOptionalString(body, "code");
        if (string.IsNullOrWhiteSpace(challenge))
            errors.Add("challenge", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(code))
            errors.Add("code", "não deve estar em branco");
        errors.ThrowIfAny();

        var (userId, requestedTenant, errorCode) = SpecialJwtHelper.ValidateMfaChallenge(settings, challenge!);
        if (!userId.HasValue)
            throw ProblemException.Unauthorized(errorCode ?? "token_invalid", "O desafio expirou. Entre de novo com a senha.");

        string chosenCompany;
        await using (var tx = await db.BeginWriteAsync(string.Empty, userId.Value, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, userId.Value, ct)
                ?? throw ProblemException.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();

            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.");

            var check = VerifyTotpOrRecoveryCode(sealer, user, code!, now);
            if (!check.Ok)
            {
                throw await RecordFailedAttemptAndThrowAsync(
                    tx, user, now,
                    ProblemException.Unauthorized("invalid_code", "Código inválido ou já usado."), ct);
            }

            if (user.BlockedAt.HasValue)
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.");

            chosenCompany = await ChooseCompanyAsync(
                tx.Connection, tx.Transaction, user.Id, user.LastTenantId,
                string.IsNullOrWhiteSpace(requestedTenant) ? null : requestedTenant, ct);

            await using (var upd = tx.CreateCommand("""
                update public.custom_user
                set failed_login_count = 0,
                    locked_until = null,
                    last_login_at = $1,
                    totp_last_step = $2,
                    totp_recovery_codes = $3,
                    updated_at = $1
                where id = $4
                """))
            {
                upd.Parameters.AddWithValue(now);
                upd.Parameters.AddWithValue(check.NewLastStep);
                upd.Parameters.AddWithValue(check.RemainingRecoveryHashes);
                upd.Parameters.AddWithValue(user.Id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            if (check.UsedRecovery)
            {
                await AuthParitySupport.EnqueueEmailAsync(tx, chosenCompany, user.Email, "mfa_recovery_used", new JsonObject
                {
                    ["name"] = user.Name,
                    ["left"] = check.RemainingRecoveryHashes.Length.ToString(CultureInfo.InvariantCulture),
                    ["link"] = settings.WebUrl + "/account/security"
                }, ct);
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, userId.Value, chosenCompany, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse);
    }

    private static async Task<IResult> RegenerateRecoveryCodesAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var code = AuthParitySupport.RequireNonBlankString(body, "code");

        string[] plainCodes;
        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator não está ativo.");
            if (IsRecoveryCodeShape(code))
                throw InvalidMfaCodeException();

            var matchedStep = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
            if (!matchedStep.HasValue)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            var (shown, hashes) = GenerateRecoveryCodes();
            plainCodes = shown;

            await using var upd = tx.CreateCommand("""
                update public.custom_user
                set totp_recovery_codes = $1,
                    totp_last_step = $2,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $3
                where id = $4
                """);
            upd.Parameters.AddWithValue(hashes);
            upd.Parameters.AddWithValue(matchedStep.Value);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(user.Id);
            await upd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["recoveryCodes"] = AuthParitySupport.ToJsonArray(plainCodes)
        });
    }

    // -------------------------------------------------------------------------
    // Password Recovery & Reset
    // -------------------------------------------------------------------------

    private static async Task<IResult> RecoverPasswordAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var rawEmail = AuthParitySupport.GetOptionalString(body, "email");
        if (string.IsNullOrWhiteSpace(rawEmail) || !DocumentValidator.IsValidEmail(rawEmail))
            throw ProblemException.Invalid("email", "Informe um e-mail válido.");

        var email = DocumentValidator.NormalizeEmail(rawEmail);

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            var user = await FindFullUserByEmailAsync(tx.Connection, tx.Transaction, email, ct);
            if (user is not null)
            {
                var cutoff = tx.Now - RecoverCooldown;
                bool recentExists;
                await using (var checkCmd = tx.CreateCommand("""
                    select exists (
                        select 1 from public.password_reset_token
                        where user_id = $1 and used_at is null and created_at > $2
                    )
                    """))
                {
                    checkCmd.Parameters.AddWithValue(user.Id);
                    checkCmd.Parameters.AddWithValue(cutoff);
                    recentExists = (bool)(await checkCmd.ExecuteScalarAsync(ct))!;
                }

                if (!recentExists)
                {
                    var plainToken = PasswordHasher.GenerateOpaqueToken();
                    var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
                    var minutes = settings.PasswordResetTtlMinutes;
                    var ip = ExtractClientIp(ctx);

                    await using (var ins = tx.CreateCommand("""
                        insert into public.password_reset_token (id, user_id, token_hash, expires_at, ip, created_at)
                        values ($1, $2, $3, $4, $5, $6)
                        """))
                    {
                        ins.Parameters.AddWithValue(Guid.CreateVersion7());
                        ins.Parameters.AddWithValue(user.Id);
                        ins.Parameters.AddWithValue(tokenHash);
                        ins.Parameters.AddWithValue(tx.Now.AddMinutes(minutes));
                        ins.Parameters.AddWithValue((object?)ip ?? DBNull.Value);
                        ins.Parameters.AddWithValue(tx.Now);
                        await ins.ExecuteNonQueryAsync(ct);
                    }

                    await AuthParitySupport.EnqueueEmailAsync(tx, null, user.Email, "reset_password", new JsonObject
                    {
                        ["name"] = user.Name,
                        ["link"] = settings.WebUrl + "/auth/change-password?token=" + plainToken,
                        ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture)
                    }, ct);
                }
            }

            await tx.CommitAsync(ct);
        }

        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ResetPasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var rawToken = AuthParitySupport.GetOptionalString(body, "token");
        var newPassword = AuthParitySupport.GetOptionalString(body, "newPassword");
        if (string.IsNullOrWhiteSpace(rawToken))
            errors.Add("token", "não deve estar em branco");
        if (newPassword is null)
            errors.Add("newPassword", "não deve ser nulo");
        errors.ThrowIfAny();

        var tokenHash = PasswordHasher.HashOpaqueToken(rawToken!);

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            Guid resetId;
            Guid userId;
            await using (var cmd = tx.CreateCommand("""
                select id, user_id
                from public.password_reset_token
                where token_hash = $1 and used_at is null and expires_at > $2
                for update
                """))
            {
                cmd.Parameters.AddWithValue(tokenHash);
                cmd.Parameters.AddWithValue(tx.Now);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.Invalid("token", "Link inválido ou expirado.");
                resetId = r.GetGuid(0);
                userId = r.GetGuid(1);
            }

            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, userId, ct)
                ?? throw ProblemException.Invalid("token", "Link inválido ou expirado.");

            var policyErrors = PasswordHasher.PolicyErrors(newPassword, user.Email);
            if (policyErrors.Count > 0)
                throw ProblemException.Validation(new Dictionary<string, List<string>> { ["newPassword"] = policyErrors });

            var newHash = await hasher.HashAsync(newPassword!, ct);

            await using (var updUser = tx.CreateCommand("""
                update public.custom_user
                set password_hash = $1,
                    password_changed_at = $2,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $2
                where id = $3
                """))
            {
                updUser.Parameters.AddWithValue(newHash);
                updUser.Parameters.AddWithValue(tx.Now);
                updUser.Parameters.AddWithValue(user.Id);
                await updUser.ExecuteNonQueryAsync(ct);
            }

            await using (var updReset = tx.CreateCommand("update public.password_reset_token set used_at = $1 where id = $2"))
            {
                updReset.Parameters.AddWithValue(tx.Now);
                updReset.Parameters.AddWithValue(resetId);
                await updReset.ExecuteNonQueryAsync(ct);
            }

            await using (var rev = tx.CreateCommand("update public.refresh_token set revoked_at = $1 where user_id = $2 and revoked_at is null"))
            {
                rev.Parameters.AddWithValue(tx.Now);
                rev.Parameters.AddWithValue(user.Id);
                await rev.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }

    // -------------------------------------------------------------------------
    // Social Login (Google / Apple OIDC)
    // -------------------------------------------------------------------------

    private static async Task<IResult> GetSocialStatusAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    private static async Task<IResult> SocialSignInAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        ImageService images,
        IHttpClientFactory httpClientFactory,
        AppSettings settings,
        CancellationToken ct)
    {
        var req = await ParseSocialRequestAsync(ctx, ct);
        var identity = await SocialOidcVerifier.VerifyAsync(settings, httpClientFactory, req.Provider, req.IdToken, req.Nonce, ct);
        var displayName = SocialOidcVerifier.DisplayName(identity.Provider);

        var (foundUserId, alreadyLinked) = await db.GlobalAsync(async (conn, ct2) =>
        {
            await using (var idCmd = new NpgsqlCommand(
                "select user_id from public.user_identity where provider = $1 and subject = $2 limit 1", conn))
            {
                idCmd.Parameters.AddWithValue(identity.Provider);
                idCmd.Parameters.AddWithValue(identity.Subject);
                var obj = await idCmd.ExecuteScalarAsync(ct2);
                if (obj is Guid g)
                    return ((Guid?)g, true);
            }

            if (identity.Email.Length > 0 && identity.EmailVerified)
            {
                await using var uCmd = new NpgsqlCommand("select id from public.custom_user where email = $1 limit 1", conn);
                uCmd.Parameters.AddWithValue(identity.Email);
                var obj = await uCmd.ExecuteScalarAsync(ct2);
                if (obj is Guid g)
                    return ((Guid?)g, false);
            }

            return ((Guid?)null, false);
        }, ct);

        if (!foundUserId.HasValue)
        {
            throw ProblemException.Unauthorized(
                "social_account_not_found",
                $"Não há conta com este e-mail {displayName}. Entre com o e-mail e a senha, ou crie a sua conta.");
        }

        string? chosenCompany = null;
        bool requireMfa = false;

        await using (var tx = await db.BeginWriteAsync(string.Empty, foundUserId.Value, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, foundUserId.Value, ct)
                ?? throw ProblemException.Unauthorized("social_account_not_found",
                    $"Não há conta com este e-mail {displayName}. Entre com o e-mail e a senha, ou crie a sua conta.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (user.SocialLoginDisabledAt.HasValue)
                throw SocialDisabledException();
            if (user.BlockedAt.HasValue)
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.");

            if (alreadyLinked)
            {
                await using var touch = tx.CreateCommand(
                    "update public.user_identity set last_used_at = $1 where provider = $2 and subject = $3");
                touch.Parameters.AddWithValue(now);
                touch.Parameters.AddWithValue(identity.Provider);
                touch.Parameters.AddWithValue(identity.Subject);
                await touch.ExecuteNonQueryAsync(ct);
            }
            else
            {
                bool hasProvider;
                await using (var pCmd = tx.CreateCommand(
                    "select exists (select 1 from public.user_identity where user_id = $1 and provider = $2)"))
                {
                    pCmd.Parameters.AddWithValue(user.Id);
                    pCmd.Parameters.AddWithValue(identity.Provider);
                    hasProvider = (bool)(await pCmd.ExecuteScalarAsync(ct))!;
                }

                if (hasProvider)
                {
                    throw ProblemException.Unauthorized(
                        "social_account_not_found",
                        $"Esta conta {displayName} não está conectada à sua conta. Entre com o e-mail e a senha, ou com a conta {displayName} conectada.");
                }

                string? mailCompany = null;
                try
                {
                    mailCompany = await ChooseCompanyAsync(tx.Connection, tx.Transaction, user.Id, user.LastTenantId, null, ct);
                }
                catch (ProblemException)
                {
                    // No active company: notification email goes without company_id
                }

                await InsertSocialIdentityAndNotifyAsync(tx, settings, mailCompany, user, identity, now, ct);
            }

            if (user.TotpEnabledAt.HasValue)
            {
                requireMfa = true;
                await tx.CommitAsync(ct);
            }
            else
            {
                chosenCompany = await ChooseCompanyAsync(tx.Connection, tx.Transaction, user.Id, user.LastTenantId, req.TenantId, ct);

                await using (var upd = tx.CreateCommand("""
                    update public.custom_user
                    set failed_login_count = 0, locked_until = null, last_login_at = $1, updated_at = $1
                    where id = $2
                    """))
                {
                    upd.Parameters.AddWithValue(now);
                    upd.Parameters.AddWithValue(user.Id);
                    await upd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
            }
        }

        if (requireMfa)
        {
            var challenge = SpecialJwtHelper.IssueMfaChallenge(settings, foundUserId.Value, req.TenantId, DateTimeOffset.UtcNow);
            return AuthParitySupport.JsonResult(challenge);
        }

        var response = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, foundUserId.Value, chosenCompany!, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse);
    }

    private static async Task<IResult> LinkSocialAsync(
        HttpContext ctx,
        DbSession db,
        IHttpClientFactory httpClientFactory,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var req = await ParseSocialRequestAsync(ctx, ct);
        var identity = await SocialOidcVerifier.VerifyAsync(settings, httpClientFactory, req.Provider, req.IdToken, req.Nonce, ct);
        var displayName = SocialOidcVerifier.DisplayName(identity.Provider);

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.SocialLoginDisabledAt.HasValue)
                throw SocialDisabledException();

            Guid? existingOwner = null;
            await using (var oCmd = tx.CreateCommand(
                "select user_id from public.user_identity where provider = $1 and subject = $2 limit 1"))
            {
                oCmd.Parameters.AddWithValue(identity.Provider);
                oCmd.Parameters.AddWithValue(identity.Subject);
                var obj = await oCmd.ExecuteScalarAsync(ct);
                if (obj is Guid g) existingOwner = g;
            }

            if (existingOwner.HasValue && existingOwner.Value != caller.UserId)
            {
                throw ProblemException.Conflict(
                    "social_identity_taken",
                    $"Esta conta {displayName} já está conectada a outro usuário.");
            }

            if (!existingOwner.HasValue)
            {
                bool alreadyHasProvider;
                await using (var pCmd = tx.CreateCommand(
                    "select exists (select 1 from public.user_identity where user_id = $1 and provider = $2)"))
                {
                    pCmd.Parameters.AddWithValue(caller.UserId);
                    pCmd.Parameters.AddWithValue(identity.Provider);
                    alreadyHasProvider = (bool)(await pCmd.ExecuteScalarAsync(ct))!;
                }

                if (alreadyHasProvider)
                {
                    throw ProblemException.Conflict(
                        "social_identity_exists",
                        $"Já há uma conta {displayName} conectada. Desconecte-a antes de conectar outra.");
                }

                await InsertSocialIdentityAndNotifyAsync(tx, settings, caller.CompanyId, user, identity, tx.Now, ct);
            }

            await tx.CommitAsync(ct);
        }

        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    private static async Task<IResult> UnlinkSocialAsync(
        HttpContext ctx,
        string provider,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (!SocialOidcVerifier.IsKnownProvider(provider))
            throw ProblemException.NotFound();

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using var cmd = tx.CreateCommand(
                "delete from public.user_identity where user_id = $1 and provider = $2");
            cmd.Parameters.AddWithValue(caller.UserId);
            cmd.Parameters.AddWithValue(provider);
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            if (affected == 0)
                throw ProblemException.NotFound();
            await tx.CommitAsync(ct);
        }

        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    // -------------------------------------------------------------------------
    // Discount Approval Verification
    // -------------------------------------------------------------------------

    private static async Task<IResult> VerifyApprovalAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (!caller.Access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var rawEmail = AuthParitySupport.GetOptionalString(body, "email");
        var password = AuthParitySupport.GetOptionalString(body, "password");
        if (string.IsNullOrWhiteSpace(rawEmail))
            errors.Add("email", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(rawEmail!);
        var now = DateTimeOffset.UtcNow;

        var found = await db.GlobalAsync((conn, ct2) => FindFullUserByEmailAsync(conn, null, email, ct2), ct);
        if (found is null || (found.LockedUntil.HasValue && found.LockedUntil.Value > now))
        {
            await hasher.VerifyDummyAsync(password!, ct);
            throw ApprovalDeniedException();
        }

        var matches = await hasher.VerifyAsync(password!, found.PasswordHash, ct);
        string approverName;

        await using (var tx = await db.BeginWriteAsync(string.Empty, found.Id, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, found.Id, ct)
                ?? throw ApprovalDeniedException();

            if (!matches)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, ApprovalDeniedException(), ct);

            if (user.BlockedAt.HasValue)
                throw ApprovalDeniedException();

            Guid? membershipId;
            await using (var mCmd = tx.CreateCommand(
                "select id from membership where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and user_id = $2 limit 1"))
            {
                mCmd.Parameters.AddWithValue(caller.CompanyId);
                mCmd.Parameters.AddWithValue(user.Id);
                var obj = await mCmd.ExecuteScalarAsync(ct);
                membershipId = obj is Guid g ? g : null;
            }

            if (!membershipId.HasValue)
                throw ApprovalDeniedException();

            var access = await MembershipReader.ReadAccessAsync(tx.Connection, caller.CompanyId, membershipId.Value, ct, tx.Transaction);
            if (!access.Active || !(access.Owner || access.Permissions.Contains("sales.discount_override")))
                throw ApprovalDeniedException();

            approverName = user.Name;
            await tx.CommitAsync(ct);
        }

        var (approvalToken, expiresAt) = SpecialJwtHelper.IssueApprovalToken(
            settings, found.Id, caller.UserId, caller.CompanyId, now);

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["approvalToken"] = approvalToken,
            ["approvedBy"] = found.Id.ToString(),
            ["approverName"] = approverName,
            ["expiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
        });
    }

    internal static Guid VerifyApprovalToken(AppSettings settings, string token, Guid sellerId, string tenantId) =>
        SpecialJwtHelper.VerifyApprovalToken(settings, token, sellerId, tenantId);

    // -------------------------------------------------------------------------
    // Internal Helpers (User, Session, MFA, Social, Special JWTs)
    // -------------------------------------------------------------------------

    private static ProblemException MfaLockedException() =>
        ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");

    private static ProblemException InvalidMfaCodeException() =>
        ProblemException.Invalid("code", "Código inválido ou já usado.");

    private static ProblemException SocialDisabledException() =>
        ProblemException.Forbidden("social_login_disabled",
            "O login com Google e Apple está desativado nesta conta. Entre com o e-mail e a senha.");

    private static ProblemException ApprovalDeniedException() =>
        ProblemException.Forbidden("approval_denied",
            "E-mail ou senha do aprovador inválidos, ou ele não pode aprovar descontos nesta empresa.");

    private static async Task<CallerContext?> MaybeAuthenticateAsync(HttpContext ctx, CancellationToken ct)
    {
        var authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return await AuthHelpers.AuthenticateAsync(ctx, ct);
        }
        catch (ProblemException ex) when (ex.Status == StatusCodes.Status401Unauthorized)
        {
            return null;
        }
    }

    private static async Task<ProblemException> RecordFailedAttemptAndThrowAsync(
        DbWriteTx tx,
        FullUserRow user,
        DateTimeOffset now,
        ProblemException errorToThrow,
        CancellationToken ct)
    {
        var nextCount = user.FailedLoginCount + 1;
        DateTimeOffset? lockedUntil = user.LockedUntil;
        if (nextCount >= MaxFailedLogins)
        {
            nextCount = 0;
            lockedUntil = now.AddMinutes(15);
        }

        await using var cmd = tx.CreateCommand("""
            update public.custom_user
            set failed_login_count = $1, locked_until = $2, updated_at = $3
            where id = $4
            """);
        cmd.Parameters.AddWithValue(nextCount);
        cmd.Parameters.AddWithValue(lockedUntil.HasValue ? (object)lockedUntil.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(now);
        cmd.Parameters.AddWithValue(user.Id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return errorToThrow;
    }

    private static async Task<string> ChooseCompanyAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        Guid userId,
        string? lastTenantId,
        string? requestedTenantId,
        CancellationToken ct)
    {
        var companies = await GetActiveCompaniesAsync(conn, tx, userId, ct);
        if (companies.Length == 0)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        if (!string.IsNullOrWhiteSpace(requestedTenantId))
        {
            var normalized = DocumentValidator.NormalizeCnpj(requestedTenantId);
            if (!companies.Any(c => c.TenantId == normalized))
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            return normalized;
        }

        if (!string.IsNullOrWhiteSpace(lastTenantId) && companies.Any(c => c.TenantId == lastTenantId))
            return lastTenantId;

        return companies[0].TenantId;
    }

    private static async Task<AuthResponse> IssueSessionTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(string.Empty, userId, ct);

        var user = await FindFullUserByIdAsync(tx.Connection, tx.Transaction, userId, ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        Guid membershipId;
        await using (var mCmd = tx.CreateCommand(
            "select membership_id from public.user_company where user_id = $1 and tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and company_id = $2 and status = 'active'"))
        {
            mCmd.Parameters.AddWithValue(userId);
            mCmd.Parameters.AddWithValue(companyId);
            var obj = await mCmd.ExecuteScalarAsync(ct);
            if (obj is not Guid g)
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            membershipId = g;
        }

        var company = await FindCompanyRowAsync(tx.Connection, tx.Transaction, companyId, ct);
        if (company is null || company.Status == "cancelled")
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
        if (company.Status == "suspended")
            throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.");

        var access = await MembershipReader.ReadAccessAsync(tx.Connection, companyId, membershipId, ct, tx.Transaction);
        if (!access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var now = DateTimeOffset.UtcNow;
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var refreshId = Guid.CreateVersion7();
        var sessionId = existingFamilyId ?? Guid.CreateVersion7();
        var refreshExpires = now.AddDays(settings.RefreshTokenTtlDays);
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        var ip = ExtractClientIp(ctx);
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
        var stores = await access.SessionStoresAsync(tx.Connection, tx.Transaction, ct);

        await tx.CommitAsync(ct);

        var userSummary = new UserSummaryResponse
        {
            Id = user.Id,
            Name = user.Name,
            Email = user.Email,
            Phone = user.Phone,
            Locale = user.Locale,
            MfaEnabled = user.TotpEnabledAt.HasValue,
            AvatarUrl = images.UrlOf(user.AvatarPath),
            AvatarThumbUrl = images.ThumbUrlOf(user.AvatarPath)
        };

        var companySummary = AuthMapper.ToSummary(
            company,
            images.UrlOf(company.LogoPath),
            images.ThumbUrlOf(company.LogoPath));

        return new AuthResponse(
            AccessToken: accessToken,
            AccessTokenExpiresAt: AuthParitySupport.FormatInstant(accessExpires),
            RefreshToken: refreshToken,
            RefreshTokenExpiresAt: AuthParitySupport.FormatInstant(refreshExpires),
            User: userSummary,
            Company: companySummary,
            Roles: access.Roles,
            Permissions: access.VisiblePermissions(),
            Stores: stores,
            Companies: companies);
    }

    private static async Task<JsonObject> BuildMeResponseJsonAsync(
        DbSession db,
        ImageService images,
        CallerContext caller,
        CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, ct2) =>
        {
            var user = await FindFullUserByIdAsync(conn, null, caller.UserId, ct2)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");
            var company = await FindCompanyRowAsync(conn, null, caller.CompanyId, ct2)
                ?? throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            var companies = await GetActiveCompaniesAsync(conn, null, caller.UserId, ct2);

            var companiesArr = new JsonArray();
            foreach (var c in companies)
            {
                companiesArr.Add((JsonNode)new JsonObject
                {
                    ["tenantId"] = c.TenantId,
                    ["cnpj"] = c.Cnpj,
                    ["tradeName"] = c.TradeName,
                    ["roles"] = AuthParitySupport.ToJsonArray(c.Roles)
                });
            }

            var storesArr = new JsonArray();
            foreach (var s in await caller.Access.SessionStoresAsync(conn, null, ct2))
                storesArr.Add((JsonNode)JsonValue.Create(s.ToString())!);

            return new JsonObject
            {
                ["user"] = new JsonObject
                {
                    ["id"] = user.Id.ToString(),
                    ["name"] = user.Name,
                    ["email"] = user.Email,
                    ["phone"] = user.Phone,
                    ["locale"] = user.Locale,
                    ["mfaEnabled"] = user.TotpEnabledAt.HasValue,
                    ["avatarUrl"] = images.UrlOf(user.AvatarPath),
                    ["avatarThumbUrl"] = images.ThumbUrlOf(user.AvatarPath)
                },
                ["company"] = new JsonObject
                {
                    ["id"] = company.Id,
                    ["cnpj"] = company.Id,
                    ["legalName"] = company.LegalName,
                    ["tradeName"] = company.TradeName,
                    ["logoUrl"] = images.UrlOf(company.LogoPath),
                    ["logoThumbUrl"] = images.ThumbUrlOf(company.LogoPath)
                },
                ["roles"] = AuthParitySupport.ToJsonArray(caller.Access.Roles),
                ["permissions"] = AuthParitySupport.ToJsonArray(caller.Access.VisiblePermissions()),
                ["stores"] = storesArr,
                ["companies"] = companiesArr
            };
        }, ct);
    }

    private static async Task<JsonObject> BuildSocialStatusJsonAsync(
        DbSession db,
        AppSettings settings,
        Guid userId,
        CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, ct2) =>
        {
            DateTimeOffset? disabledAt;
            string? disabledBy;
            await using (var uCmd = new NpgsqlCommand(
                "select social_login_disabled_at, social_login_disabled_by from public.custom_user where id = $1", conn))
            {
                uCmd.Parameters.AddWithValue(userId);
                await using var r = await uCmd.ExecuteReaderAsync(ct2);
                if (!await r.ReadAsync(ct2))
                    throw ProblemException.NotFound();
                disabledAt = r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0);
                disabledBy = r.IsDBNull(1) ? null : r.GetString(1);
            }

            var identities = new List<(string Provider, string? Email, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt)>();
            await using (var iCmd = new NpgsqlCommand("""
                select provider, email, created_at, last_used_at
                from public.user_identity
                where user_id = $1
                """, conn))
            {
                iCmd.Parameters.AddWithValue(userId);
                await using var r = await iCmd.ExecuteReaderAsync(ct2);
                while (await r.ReadAsync(ct2))
                {
                    identities.Add((
                        r.GetString(0),
                        r.IsDBNull(1) ? null : r.GetString(1),
                        r.GetFieldValue<DateTimeOffset>(2),
                        r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3)));
                }
            }

            identities.Sort((a, b) => SocialOidcVerifier.ProviderOrder(a.Provider).CompareTo(SocialOidcVerifier.ProviderOrder(b.Provider)));

            var idArr = new JsonArray();
            foreach (var item in identities)
            {
                idArr.Add((JsonNode)new JsonObject
                {
                    ["provider"] = item.Provider,
                    ["email"] = item.Email,
                    ["createdAt"] = AuthParitySupport.FormatInstant(item.CreatedAt),
                    ["lastUsedAt"] = item.LastUsedAt.HasValue ? AuthParitySupport.FormatInstant(item.LastUsedAt.Value) : null
                });
            }

            return new JsonObject
            {
                ["enabled"] = !disabledAt.HasValue,
                ["disabledAt"] = disabledAt.HasValue ? AuthParitySupport.FormatInstant(disabledAt.Value) : null,
                ["disabledBy"] = disabledBy,
                ["providers"] = AuthParitySupport.ToJsonArray(SocialOidcVerifier.EnabledProviders(settings)),
                ["identities"] = idArr
            };
        }, ct);
    }

    private static async Task InsertSocialIdentityAndNotifyAsync(
        DbWriteTx tx,
        AppSettings settings,
        string? companyId,
        FullUserRow user,
        SocialIdentity identity,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using (var ins = tx.CreateCommand("""
            insert into public.user_identity (id, user_id, provider, subject, email, created_at, last_used_at)
            values ($1, $2, $3, $4, $5, $6, $6)
            """))
        {
            ins.Parameters.AddWithValue(Guid.CreateVersion7());
            ins.Parameters.AddWithValue(user.Id);
            ins.Parameters.AddWithValue(identity.Provider);
            ins.Parameters.AddWithValue(identity.Subject);
            ins.Parameters.AddWithValue(identity.Email.Length > 0 ? (object)identity.Email : DBNull.Value);
            ins.Parameters.AddWithValue(now);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await AuthParitySupport.EnqueueEmailAsync(tx, companyId, user.Email, "social_login_linked", new JsonObject
        {
            ["name"] = user.Name,
            ["provider"] = SocialOidcVerifier.DisplayName(identity.Provider),
            ["link"] = settings.WebUrl + "/account/security"
        }, ct);
    }

    private static async Task<(string Provider, string IdToken, string? Nonce, string? TenantId)> ParseSocialRequestAsync(
        HttpContext ctx,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var provider = AuthParitySupport.GetOptionalString(body, "provider");
        var idToken = AuthParitySupport.GetOptionalString(body, "idToken");
        var nonce = AuthParitySupport.GetOptionalString(body, "nonce");
        var tenantId = AuthParitySupport.GetOptionalString(body, "tenantId");

        if (string.IsNullOrWhiteSpace(provider))
            errors.Add("provider", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(idToken))
            errors.Add("idToken", "não deve estar em branco");
        else if (idToken.Length > 8192)
            errors.Add("idToken", "deve ter no máximo 8192 caracteres");
        if (nonce is not null && nonce.Length > 255)
            errors.Add("nonce", "deve ter no máximo 255 caracteres");

        errors.ThrowIfAny();
        return (provider!.Trim(), idToken!.Trim(), nonce, tenantId);
    }

    private static string? ExtractClientIp(HttpContext ctx) =>
        ClientAddress.Read(ctx);

    // -------------------------------------------------------------------------
    // TOTP & Recovery Code Helpers
    // -------------------------------------------------------------------------

    private static long? VerifyTotpWithReplayGuard(
        SecretSealer sealer,
        string? sealedSecret,
        string code,
        DateTimeOffset now,
        long lastStep)
    {
        if (string.IsNullOrWhiteSpace(sealedSecret) || string.IsNullOrWhiteSpace(code))
            return null;

        var trimmed = code.Trim();
        if (trimmed.Length != TotpHelper.Digits || !trimmed.All(char.IsAsciiDigit))
            return null;

        string plainSecret;
        try
        {
            plainSecret = sealer.UnsealString(sealedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }

        if (!TotpHelper.TryDecodeBase32(plainSecret, out var key) || key.Length == 0)
            return null;

        var current = now.ToUnixTimeSeconds() / TotpHelper.StepSeconds;
        var expectedBytes = Encoding.ASCII.GetBytes(trimmed);

        ReadOnlySpan<long> steps = [current, current - 1, current + 1];
        foreach (var step in steps)
        {
            if (step <= lastStep)
                continue;
            var candidate = TotpHelper.ComputeTotp(key, step);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), expectedBytes))
                return step;
        }

        return null;
    }

    private static (bool Ok, bool UsedRecovery, long NewLastStep, string[] RemainingRecoveryHashes) VerifyTotpOrRecoveryCode(
        SecretSealer sealer,
        FullUserRow user,
        string code,
        DateTimeOffset now)
    {
        if (IsRecoveryCodeShape(code))
        {
            var remaining = user.TotpRecoveryCodes.ToList();
            var primaryHash = HashRecoveryCode(code);
            var legacyHash = TotpHelper.HashRecoveryCode(code);

            if (remaining.Remove(primaryHash) || remaining.Remove(legacyHash))
                return (true, true, user.TotpLastStep, [.. remaining]);

            return (false, true, user.TotpLastStep, user.TotpRecoveryCodes);
        }

        var step = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
        return step.HasValue
            ? (true, false, step.Value, user.TotpRecoveryCodes)
            : (false, false, user.TotpLastStep, user.TotpRecoveryCodes);
    }

    private static bool IsRecoveryCodeShape(string code)
    {
        var stripped = code.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        return stripped.Length is RecoveryCodeLength or 8;
    }

    internal static (string[] PlainCodes, string[] HashedCodes) GenerateRecoveryCodes()
    {
        var plain = new string[RecoveryCodeCount];
        var hashes = new string[RecoveryCodeCount];
        Span<char> buf = stackalloc char[RecoveryCodeLength + 1];

        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var pos = 0;
            for (var j = 0; j < RecoveryCodeLength; j++)
            {
                if (j == RecoveryCodeLength / 2)
                    buf[pos++] = '-';
                buf[pos++] = RecoveryCodeChars[RandomNumberGenerator.GetInt32(RecoveryCodeChars.Length)];
            }
            var c = new string(buf);
            plain[i] = c;
            hashes[i] = HashRecoveryCode(c);
        }

        return (plain, hashes);
    }

    internal static string HashRecoveryCode(string code)
    {
        var normalized = code.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("decisao/recovery/" + normalized)));
    }

    // -------------------------------------------------------------------------
    // DB Readers
    // -------------------------------------------------------------------------

    private sealed class FullUserRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Email { get; init; } = string.Empty;
        public string PasswordHash { get; init; } = string.Empty;
        public string? Phone { get; init; }
        public string Locale { get; init; } = "pt-BR";
        public string? AvatarPath { get; init; }
        public string? LastTenantId { get; init; }
        public int FailedLoginCount { get; init; }
        public DateTimeOffset? LockedUntil { get; init; }
        public DateTimeOffset? BlockedAt { get; init; }
        public string? TotpSecret { get; init; }
        public DateTimeOffset? TotpEnabledAt { get; init; }
        public long TotpLastStep { get; init; }
        public string[] TotpRecoveryCodes { get; init; } = [];
        public DateTimeOffset? SocialLoginDisabledAt { get; init; }
        public string? SocialLoginDisabledBy { get; init; }
    }

    private const string FullUserColumns = """
        id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
        failed_login_count, locked_until, blocked_at,
        totp_secret, totp_enabled_at, totp_last_step, totp_recovery_codes,
        social_login_disabled_at, social_login_disabled_by
        """;

    private static async Task<FullUserRow?> FindFullUserByEmailAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string email, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"select {FullUserColumns} from public.custom_user where email = $1", conn, tx);
        cmd.Parameters.AddWithValue(email);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static async Task<FullUserRow?> FindFullUserByIdAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"select {FullUserColumns} from public.custom_user where id = $1", conn, tx);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static async Task<FullUserRow?> LockFullUserAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"select {FullUserColumns} from public.custom_user where id = $1 for update", conn, tx);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static FullUserRow ReadFullUserRow(NpgsqlDataReader r) => new()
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
        BlockedAt = r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10),
        TotpSecret = r.IsDBNull(11) ? null : r.GetString(11),
        TotpEnabledAt = r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12),
        TotpLastStep = r.GetInt64(13),
        TotpRecoveryCodes = r.IsDBNull(14) ? [] : r.GetFieldValue<string[]>(14),
        SocialLoginDisabledAt = r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
        SocialLoginDisabledBy = r.IsDBNull(16) ? null : r.GetString(16)
    };

    private static async Task<CompanyRow?> FindCompanyRowAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select id, legal_name, trade_name, status, logo_path from public.company where id = $1", conn, tx);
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

    private static async Task<TenantMembershipSummary[]> GetActiveCompaniesAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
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

    // -------------------------------------------------------------------------
    // Special RS256 JWTs for /mfa challenge and /approval discount tokens
    // -------------------------------------------------------------------------

    private static class SpecialJwtHelper
    {
        private static readonly string EncodedHeader = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        private static readonly ConcurrentDictionary<string, (RSA Public, RSA? Private)> KeyCache = new(StringComparer.Ordinal);
        private static readonly Lazy<(RSA Public, RSA Private)> EphemeralKey = new(() =>
        {
            var priv = RSA.Create(2048);
            var pub = RSA.Create();
            pub.ImportRSAPublicKey(priv.ExportRSAPublicKey(), out _);
            return (pub, priv);
        });

        private static (RSA Public, RSA? Private) ResolveKeys(AppSettings settings)
        {
            var cacheKey = $"{settings.JwtPublicKeyLocation}|{settings.JwtPrivateKeyLocation}";
            if (File.Exists(settings.JwtPublicKeyLocation))
            {
                return KeyCache.GetOrAdd(cacheKey, _ =>
                {
                    var pub = RSA.Create();
                    pub.ImportFromPem(File.ReadAllText(settings.JwtPublicKeyLocation));
                    RSA? priv = null;
                    if (File.Exists(settings.JwtPrivateKeyLocation))
                    {
                        priv = RSA.Create();
                        priv.ImportFromPem(File.ReadAllText(settings.JwtPrivateKeyLocation));
                    }
                    return (pub, priv);
                });
            }

            var eph = EphemeralKey.Value;
            return (eph.Public, eph.Private);
        }

        public static JsonObject IssueMfaChallenge(AppSettings settings, Guid userId, string? tenant, DateTimeOffset issuedAt)
        {
            var expiresAt = issuedAt + MfaChallengeTtl;
            var payload = new JsonObject
            {
                ["iss"] = settings.JwtIssuer,
                ["aud"] = settings.JwtAudience + "/mfa",
                ["sub"] = userId.ToString(),
                ["tid"] = tenant ?? string.Empty,
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["iat"] = issuedAt.ToUnixTimeSeconds(),
                ["nbf"] = issuedAt.ToUnixTimeSeconds(),
                ["exp"] = expiresAt.ToUnixTimeSeconds()
            };

            var token = Sign(settings, payload);
            return new JsonObject
            {
                ["mfaRequired"] = true,
                ["challenge"] = token,
                ["challengeExpiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
            };
        }

        public static (Guid? UserId, string Tenant, string? ErrorCode) ValidateMfaChallenge(AppSettings settings, string token)
        {
            var (payload, errorCode) = Verify(settings, token, settings.JwtAudience + "/mfa");
            if (payload is null)
                return (null, string.Empty, errorCode);

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            if (!Guid.TryParse(sub, out var userId))
                return (null, string.Empty, "token_invalid");

            var tenant = AuthParitySupport.GetOptionalString(payload, "tid") ?? string.Empty;
            return (userId, tenant, null);
        }

        public static (string Token, DateTimeOffset ExpiresAt) IssueApprovalToken(
            AppSettings settings, Guid managerId, Guid sellerId, string tenantId, DateTimeOffset issuedAt)
        {
            var expiresAt = issuedAt + DiscountApprovalTtl;
            var payload = new JsonObject
            {
                ["iss"] = settings.JwtIssuer,
                ["aud"] = settings.JwtAudience + "/approval",
                ["sub"] = managerId.ToString(),
                ["for"] = sellerId.ToString(),
                ["tid"] = tenantId,
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["iat"] = issuedAt.ToUnixTimeSeconds(),
                ["nbf"] = issuedAt.ToUnixTimeSeconds(),
                ["exp"] = expiresAt.ToUnixTimeSeconds()
            };

            return (Sign(settings, payload), expiresAt);
        }

        public static Guid VerifyApprovalToken(AppSettings settings, string token, Guid sellerId, string tenantId)
        {
            var (payload, err) = Verify(settings, token, settings.JwtAudience + "/approval");
            if (err is not null || payload is null)
                throw ProblemException.Forbidden("approval_invalid", "Aprovação de desconto inválida ou expirada.");

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            var forSeller = AuthParitySupport.GetOptionalString(payload, "for");
            var tid = AuthParitySupport.GetOptionalString(payload, "tid");
            if (!Guid.TryParse(sub, out var managerId) ||
                !Guid.TryParse(forSeller, out var targetSeller) ||
                targetSeller != sellerId ||
                !string.Equals(tid, tenantId, StringComparison.Ordinal))
            {
                throw ProblemException.Forbidden("approval_invalid", "Aprovação de desconto inválida ou expirada.");
            }

            return managerId;
        }

        private static string Sign(AppSettings settings, JsonObject payload)
        {
            var (_, priv) = ResolveKeys(settings);
            if (priv is null)
                throw new InvalidOperationException("No JWT private key configured for signing.");

            var payloadBytes = AuthParitySupport.SerializeToUtf8Bytes(payload);
            var signingInput = $"{EncodedHeader}.{Base64UrlEncode(payloadBytes)}";
            var sig = priv.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return $"{signingInput}.{Base64UrlEncode(sig)}";
        }

        private static (JsonObject? Payload, string? ErrorCode) Verify(AppSettings settings, string token, string expectedAudience)
        {
            var dot1 = token.IndexOf('.');
            if (dot1 <= 0) return (null, "token_invalid");
            var dot2 = token.IndexOf('.', dot1 + 1);
            if (dot2 <= dot1 + 1 || token.IndexOf('.', dot2 + 1) >= 0) return (null, "token_invalid");

            if (!TryBase64UrlDecode(token[..dot1], out var headerBytes) ||
                !TryBase64UrlDecode(token[(dot1 + 1)..dot2], out var payloadBytes) ||
                !TryBase64UrlDecode(token[(dot2 + 1)..], out var sigBytes))
            {
                return (null, "token_invalid");
            }

            JsonObject? header;
            JsonObject? payload;
            try
            {
                header = JsonNode.Parse(headerBytes) as JsonObject;
                payload = JsonNode.Parse(payloadBytes) as JsonObject;
            }
            catch (JsonException)
            {
                return (null, "token_invalid");
            }

            if (header is null || payload is null ||
                !string.Equals(AuthParitySupport.GetOptionalString(header, "alg"), "RS256", StringComparison.Ordinal))
            {
                return (null, "token_invalid");
            }

            var (pub, _) = ResolveKeys(settings);
            if (!pub.VerifyData(Encoding.ASCII.GetBytes(token[..dot2]), sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return (null, "token_invalid");

            if (!string.Equals(AuthParitySupport.GetOptionalString(payload, "iss"), settings.JwtIssuer, StringComparison.Ordinal) ||
                !string.Equals(AuthParitySupport.GetOptionalString(payload, "aud"), expectedAudience, StringComparison.Ordinal))
            {
                return (null, "token_invalid");
            }

            var exp = AuthParitySupport.GetOptionalInt64(payload, "exp");
            if (!exp.HasValue || exp.Value <= 0)
                return (null, "token_invalid");

            var now = DateTimeOffset.UtcNow;
            var expTime = DateTimeOffset.FromUnixTimeSeconds(exp.Value);
            if (now > expTime + TokenLeeway)
                return (null, "token_expired");

            var nbf = AuthParitySupport.GetOptionalInt64(payload, "nbf");
            if (nbf.HasValue && nbf.Value > 0 && now + TokenLeeway < DateTimeOffset.FromUnixTimeSeconds(nbf.Value))
                return (null, "token_invalid");

            return (payload, null);
        }

        internal static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        internal static bool TryBase64UrlDecode(string input, out byte[] bytes)
        {
            var s = input.Replace('-', '+').Replace('_', '/');
            s = (s.Length % 4) switch
            {
                2 => s + "==",
                3 => s + "=",
                0 => s,
                _ => string.Empty
            };
            if (s.Length == 0)
            {
                bytes = [];
                return false;
            }
            try
            {
                bytes = Convert.FromBase64String(s);
                return true;
            }
            catch (FormatException)
            {
                bytes = [];
                return false;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Native AOT Google & Apple OIDC ID Token Verifier (pure RSA + JWKS cache)
    // -------------------------------------------------------------------------

    private sealed record SocialIdentity(string Provider, string Subject, string Email, bool EmailVerified);

    private static class SocialOidcVerifier
    {
        private static readonly string[] KnownProviders = ["google", "apple"];
        private static readonly ConcurrentDictionary<string, JwksCacheEntry> JwksCache = new(StringComparer.Ordinal);

        private sealed class JwksCacheEntry
        {
            public SemaphoreSlim Gate { get; } = new(1, 1);
            public Dictionary<string, RSAParameters> Keys { get; set; } = new(StringComparer.Ordinal);
            public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.MinValue;
            public DateTimeOffset AttemptedAt { get; set; } = DateTimeOffset.MinValue;
        }

        public static bool IsKnownProvider(string? provider) =>
            provider is "google" or "apple";

        public static int ProviderOrder(string provider) => provider switch
        {
            "google" => 0,
            "apple" => 1,
            _ => 99
        };

        public static string DisplayName(string provider) => provider switch
        {
            "google" => "Google",
            "apple" => "Apple",
            _ => provider
        };

        public static string[] EnabledProviders(AppSettings settings) =>
            KnownProviders.Where(p => ClientIdsFor(settings, p).Length > 0).ToArray();

        private static string[] ClientIdsFor(AppSettings settings, string provider)
        {
            var list = new List<string>();
            void AddCsv(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.Length > 0 && !list.Contains(part, StringComparer.Ordinal))
                        list.Add(part);
                }
            }

            if (provider == "google")
            {
                foreach (var id in settings.GoogleClientIds)
                    AddCsv(id);
            }
            else if (provider == "apple")
            {
                foreach (var id in settings.AppleClientIds)
                    AddCsv(id);
            }

            return [.. list];
        }

        private static string JwksUrlFor(AppSettings settings, string provider) => provider switch
        {
            "google" => settings.GoogleJwksUrl,
            "apple" => settings.AppleJwksUrl,
            _ => string.Empty
        };

        private static string[] ValidIssuersFor(string provider) => provider switch
        {
            "google" => ["https://accounts.google.com", "accounts.google.com"],
            "apple" => ["https://appleid.apple.com"],
            _ => []
        };

        public static async Task<SocialIdentity> VerifyAsync(
            AppSettings settings,
            IHttpClientFactory httpClientFactory,
            string provider,
            string idToken,
            string? nonce,
            CancellationToken ct)
        {
            if (!IsKnownProvider(provider))
                throw ProblemException.Invalid("provider", "Use google ou apple.");

            var clientIds = ClientIdsFor(settings, provider);
            if (clientIds.Length == 0)
            {
                throw new ProblemException(
                    StatusCodes.Status503ServiceUnavailable,
                    "social_login_unavailable",
                    "Indisponível",
                    $"O login com {DisplayName(provider)} não está disponível.");
            }

            var verified = await VerifyTokenCoreAsync(settings, httpClientFactory, provider, clientIds, idToken, nonce, ct);
            if (verified is null)
            {
                throw ProblemException.Unauthorized(
                    "invalid_social_token",
                    $"Não foi possível confirmar a sua conta {DisplayName(provider)}. Tente de novo.");
            }

            return verified;
        }

        private static async Task<SocialIdentity?> VerifyTokenCoreAsync(
            AppSettings settings,
            IHttpClientFactory httpClientFactory,
            string provider,
            string[] clientIds,
            string token,
            string? nonce,
            CancellationToken ct)
        {
            var dot1 = token.IndexOf('.');
            if (dot1 <= 0) return null;
            var dot2 = token.IndexOf('.', dot1 + 1);
            if (dot2 <= dot1 + 1 || token.IndexOf('.', dot2 + 1) >= 0) return null;

            if (!SpecialJwtHelper.TryBase64UrlDecode(token[..dot1], out var headerBytes) ||
                !SpecialJwtHelper.TryBase64UrlDecode(token[(dot1 + 1)..dot2], out var payloadBytes) ||
                !SpecialJwtHelper.TryBase64UrlDecode(token[(dot2 + 1)..], out var sigBytes))
            {
                return null;
            }

            JsonObject? header;
            JsonObject? payload;
            try
            {
                header = JsonNode.Parse(headerBytes) as JsonObject;
                payload = JsonNode.Parse(payloadBytes) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }

            if (header is null || payload is null)
                return null;

            if (!string.Equals(AuthParitySupport.GetOptionalString(header, "alg"), "RS256", StringComparison.Ordinal))
                return null;

            var kid = AuthParitySupport.GetOptionalString(header, "kid");
            if (string.IsNullOrEmpty(kid))
                return null;

            var rsaParams = await ResolveKeyAsync(httpClientFactory, JwksUrlFor(settings, provider), kid, ct);
            if (!rsaParams.HasValue)
                return null;

            using (var rsa = RSA.Create())
            {
                rsa.ImportParameters(rsaParams.Value);
                if (!rsa.VerifyData(Encoding.ASCII.GetBytes(token[..dot2]), sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    return null;
            }

            var iss = AuthParitySupport.GetOptionalString(payload, "iss");
            if (iss is null || !ValidIssuersFor(provider).Contains(iss, StringComparer.Ordinal))
                return null;

            if (!MatchesAudience(payload["aud"], clientIds))
                return null;

            var exp = AuthParitySupport.GetOptionalInt64(payload, "exp");
            if (!exp.HasValue || exp.Value <= 0)
                return null;

            var now = DateTimeOffset.UtcNow;
            if (now > DateTimeOffset.FromUnixTimeSeconds(exp.Value) + TokenLeeway)
                return null;

            var nbf = AuthParitySupport.GetOptionalInt64(payload, "nbf");
            if (nbf.HasValue && nbf.Value > 0 && now + TokenLeeway < DateTimeOffset.FromUnixTimeSeconds(nbf.Value))
                return null;

            if (!string.IsNullOrEmpty(nonce))
            {
                var tokenNonce = AuthParitySupport.GetOptionalString(payload, "nonce");
                var hashedNonce = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)));
                if (string.IsNullOrEmpty(tokenNonce) || (tokenNonce != nonce && tokenNonce != hashedNonce))
                    return null;
            }

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            if (string.IsNullOrEmpty(sub) || sub.Length > 255)
                return null;

            var rawEmail = AuthParitySupport.GetOptionalString(payload, "email");
            var email = string.IsNullOrWhiteSpace(rawEmail) ? string.Empty : DocumentValidator.NormalizeEmail(rawEmail);

            var emailVerified = false;
            if (payload["email_verified"] is JsonValue ev)
            {
                if (ev.TryGetValue<bool>(out var b))
                    emailVerified = b;
                else if (ev.TryGetValue<string>(out var s))
                    emailVerified = string.Equals(s, "true", StringComparison.Ordinal);
            }

            if (email.Length is 0 or > 255)
            {
                email = string.Empty;
                emailVerified = false;
            }

            return new SocialIdentity(provider, sub, email, emailVerified);
        }

        private static bool MatchesAudience(JsonNode? audNode, string[] allowedClientIds)
        {
            if (audNode is JsonValue v && v.TryGetValue<string>(out var single))
                return allowedClientIds.Contains(single, StringComparer.Ordinal);

            if (audNode is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonValue av && av.TryGetValue<string>(out var s) && allowedClientIds.Contains(s, StringComparer.Ordinal))
                        return true;
                }
            }

            return false;
        }

        private static async Task<RSAParameters?> ResolveKeyAsync(
            IHttpClientFactory httpClientFactory,
            string jwksUrl,
            string kid,
            CancellationToken ct)
        {
            var entry = JwksCache.GetOrAdd(jwksUrl, _ => new JwksCacheEntry());
            await entry.Gate.WaitAsync(ct);
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (entry.Keys.TryGetValue(kid, out var cached) && now - entry.FetchedAt < TimeSpan.FromHours(1))
                    return cached;

                if (now - entry.AttemptedAt >= TimeSpan.FromMinutes(1) || now - entry.FetchedAt >= TimeSpan.FromHours(1))
                {
                    entry.AttemptedAt = now;
                    try
                    {
                        var http = httpClientFactory.CreateClient("ExternalLookups");
                        var json = await http.GetStringAsync(jwksUrl, ct);
                        var doc = JsonNode.Parse(json) as JsonObject;
                        if (doc?["keys"] is JsonArray keysArr)
                        {
                            var map = new Dictionary<string, RSAParameters>(StringComparer.Ordinal);
                            foreach (var node in keysArr)
                            {
                                if (node is not JsonObject kObj) continue;
                                if (!string.Equals(AuthParitySupport.GetOptionalString(kObj, "kty"), "RSA", StringComparison.Ordinal))
                                    continue;
                                var id = AuthParitySupport.GetOptionalString(kObj, "kid");
                                var n = AuthParitySupport.GetOptionalString(kObj, "n");
                                var e = AuthParitySupport.GetOptionalString(kObj, "e");
                                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(n) || string.IsNullOrEmpty(e))
                                    continue;
                                if (SpecialJwtHelper.TryBase64UrlDecode(n, out var mod) &&
                                    SpecialJwtHelper.TryBase64UrlDecode(e, out var exp))
                                {
                                    map.TryAdd(id, new RSAParameters { Modulus = mod, Exponent = exp });
                                }
                            }
                            entry.Keys = map;
                            entry.FetchedAt = now;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException)
                    {
                        // Keep any previously cached keys
                    }
                }

                return entry.Keys.TryGetValue(kid, out var found) ? found : null;
            }
            finally
            {
                entry.Gate.Release();
            }
        }
    }
}

/// <summary>
/// Shared zero-reflection helpers used by AuthParityEndpoints, CompanyParityEndpoints, and UsersParityEndpoints.
/// </summary>
internal static class AuthParitySupport
{
    private static readonly JsonWriterOptions RelaxedWriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false
    };

    public static string SerializeJson(JsonNode node)
    {
        using var ms = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(ms, RelaxedWriterOptions))
        {
            node.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public static byte[] SerializeToUtf8Bytes(JsonNode node)
    {
        using var ms = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(ms, RelaxedWriterOptions))
        {
            node.WriteTo(writer);
        }
        return ms.ToArray();
    }

    public static IResult JsonResult(JsonNode node, int statusCode = StatusCodes.Status200OK) =>
        Results.Text(SerializeJson(node), "application/json", Encoding.UTF8, statusCode);

    public static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
            arr.Add((JsonNode)JsonValue.Create(v)!);
        return arr;
    }

    public static JsonArray ToJsonArray(IEnumerable<Guid> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
            arr.Add((JsonNode)JsonValue.Create(v.ToString())!);
        return arr;
    }

    public static Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct) =>
        ReadJsonObjectAsync(ctx, allowEmpty: true, ct);

    public static string? OptionalString(JsonObject obj, string property)
    {
        if (!obj.TryGetPropertyValue(property, out var node) || node is null)
            return null;
        if (node is JsonValue jv && jv.TryGetValue<string>(out var s))
            return s;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{property}' deve ser um texto.");
    }

    public static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, bool allowEmpty, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 &&
            !contentType.StartsWith("application/json", StringComparison.Ordinal) &&
            !contentType.Contains("+json", StringComparison.Ordinal))
        {
            throw ProblemException.UnsupportedMediaType();
        }

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (allowEmpty)
                return new JsonObject();
            throw ProblemException.Invalid("request", "não deve ser nulo");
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

        if (parsed is null)
        {
            if (allowEmpty)
                return new JsonObject();
            throw ProblemException.Invalid("request", "não deve ser nulo");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }

    public static string? GetOptionalString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
            return s;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um texto.");
    }

    public static string RequireNonBlankString(JsonObject obj, string key)
    {
        var val = GetOptionalString(obj, key);
        if (string.IsNullOrWhiteSpace(val))
            throw ProblemException.Invalid(key, "não deve estar em branco");
        return val;
    }

    public static bool? GetOptionalBool(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<bool>(out var b))
            return b;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser true ou false.");
    }

    public static long? GetOptionalInt64(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<string>(out var s) && long.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um número inteiro.");
    }

    public static decimal? GetOptionalDecimal(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d)) return d;
            if (v.TryGetValue<string>(out var s) &&
                !string.IsNullOrWhiteSpace(s) &&
                decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um número.");
    }

    public static Guid? GetOptionalGuid(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g))
            return g;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um UUID.");
    }

    public static List<Guid>? GetOptionalGuidList(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is not JsonArray arr)
            throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser uma lista.");

        var list = new List<Guid>(arr.Count);
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonValue v || !v.TryGetValue<string>(out var s) || !Guid.TryParse(s, out var g))
                throw ProblemException.BadRequest($"JSON inválido: '{key}[{i}]' deve ser um UUID.");
            list.Add(g);
        }
        return list;
    }

    public static async Task<byte[]> ReadUploadBytesAsync(HttpRequest request, long maxUploadBytes, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw ProblemException.UnsupportedMediaType();

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file")
            ?? throw ProblemException.Invalid("file", "Envie uma imagem.");
        if (file.Length <= 0)
            throw ProblemException.Invalid("file", "Arquivo vazio.");
        if (file.Length > maxUploadBytes)
            throw new ProblemException(StatusCodes.Status413PayloadTooLarge, "payload_too_large", "Arquivo muito grande", "A imagem passa do limite de 10 MB.");
        await using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        return ms.ToArray();
    }

    public static string ThumbKeyOf(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > 0 ? $"{path[..dot]}_thumb{path[dot..]}" : $"{path}_thumb";
    }

    public static async Task UploadWithThumbAsync(
        ImageService images, string key, byte[] bytes, string contentType, CancellationToken ct)
    {
        const string cacheControl = "public, max-age=31536000, immutable";
        await images.Storage.PutAsync(key, bytes, contentType, cacheControl, ct);
        await images.Storage.PutAsync(ThumbKeyOf(key), bytes, contentType, cacheControl, ct);
    }

    public static async Task UploadProcessedAsync(
        ImageService images, string key, ProcessedImage processed, CancellationToken ct)
    {
        const string cacheControl = "public, max-age=31536000, immutable";
        await images.Storage.PutAsync(key, processed.Image, processed.ContentType, cacheControl, ct);
        await images.Storage.PutAsync(ThumbKeyOf(key), processed.Thumbnail, processed.ContentType, cacheControl, ct);
    }

    public static async Task DeleteWithThumbSafeAsync(ImageService images, string key, CancellationToken ct)
    {
        try { await images.Storage.DeleteAsync(key, ct); } catch { /* best-effort cleanup */ }
        try { await images.Storage.DeleteAsync(ThumbKeyOf(key), ct); } catch { /* best-effort cleanup */ }
    }

    public static async Task EnqueueEmailAsync(
        DbWriteTx tx,
        string? companyId,
        string toEmail,
        string template,
        JsonObject payload,
        CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, $2, $3, $4, $5, 'pending', 0, $6, $6)
            """);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(string.IsNullOrEmpty(companyId) ? (object)DBNull.Value : companyId);
        cmd.Parameters.AddWithValue(toEmail);
        cmd.Parameters.AddWithValue(template);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = SerializeJson(payload) });
        cmd.Parameters.AddWithValue(tx.Now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task CheckSubscriptionUsersAsync(DbWriteTx tx, string companyId, CancellationToken ct)
    {
        string? planName = null;
        int? maxUsers = null;

        await using (var subCmd = tx.CreateCommand("""
            select p.name, case when p.max_users is null then null else least(2147483647, p.max_users + coalesce((select sum(a.quantity) from seat_addon a
                join annual_seat_cycle c on (c.tenant_id,c.company_uuid,c.id)=(a.tenant_id,a.company_uuid,a.cycle_id)
                where a.tenant_id=s.tenant_id and a.company_uuid=s.company_uuid and a.deleted_at is null and c.deleted_at is null
                    and not exists (
                        select 1 from invoice i where i.tenant_id=a.tenant_id and i.company_uuid=a.company_uuid
                            and i.id=a.invoice_id and i.status in ('refunded','void'))
                    and (now() at time zone 'America/Sao_Paulo')::date >= c.starts_on
                    and (now() at time zone 'America/Sao_Paulo')::date < c.ends_on),0))::int end
            from public.subscription s
            join public.plan p on p.id = s.plan_id
            where s.tenant_id = public.core_tenant($1)
            for update of s
            """))
        {
            subCmd.Parameters.AddWithValue(companyId);
            await using var r = await subCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                return;
            planName = r.GetString(0);
            maxUsers = r.IsDBNull(1) ? null : r.GetInt32(1);
        }

        if (!maxUsers.HasValue)
            return;

        long usersCount;
        await using (var countCmd = tx.CreateCommand("""
            select public.core_used_seats(public.core_tenant($1), $2)
            """))
        {
            countCmd.Parameters.AddWithValue(companyId);
            countCmd.Parameters.AddWithValue(tx.Now);
            usersCount = (long)(await countCmd.ExecuteScalarAsync(ct))!;
        }

        if (usersCount > maxUsers.Value)
        {
            var plural = maxUsers.Value == 1 ? "1 usuário" : $"{maxUsers.Value} usuários";
            throw ProblemException.Conflict(
                "plan_limit",
                $"O plano {planName} permite até {plural}, contando os convites pendentes. Troque de plano em Configurações > Assinatura.");
        }
    }

    public static string BuildMembershipSnapshot(
        Guid id,
        Guid userId,
        string status,
        bool isOwner,
        string? jobTitle,
        decimal commissionPercent,
        Guid? defaultStoreId,
        DateTimeOffset joinedAt,
        IReadOnlyList<(Guid Id, string Code, string Name)> roles,
        IReadOnlyList<Guid> stores,
        string? extraTimestampField = null,
        DateTimeOffset? extraTimestampValue = null)
    {
        var rolesArr = new JsonArray();
        foreach (var r in roles)
        {
            rolesArr.Add((JsonNode)new JsonObject
            {
                ["id"] = r.Id.ToString(),
                ["code"] = r.Code,
                ["name"] = r.Name
            });
        }

        var storesArr = new JsonArray();
        foreach (var s in stores)
        {
            storesArr.Add((JsonNode)new JsonObject
            {
                ["id"] = s.ToString()
            });
        }

        var obj = new JsonObject
        {
            ["id"] = id.ToString(),
            ["userId"] = userId.ToString(),
            ["status"] = status,
            ["isOwner"] = isOwner,
            ["jobTitle"] = jobTitle,
            ["commissionPercent"] = Math.Round(commissionPercent, 4, MidpointRounding.ToEven).ToString("F4", CultureInfo.InvariantCulture),
            ["defaultStoreId"] = defaultStoreId?.ToString(),
            ["joinedAt"] = FormatInstant(joinedAt),
            ["roles"] = rolesArr,
            ["stores"] = storesArr
        };

        if (extraTimestampField is not null && extraTimestampValue.HasValue)
            obj[extraTimestampField] = FormatInstant(extraTimestampValue.Value);

        return SerializeJson(obj);
    }
}
