using Decisao.Core.Api.Features.Auth;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static class PlatformParityEndpoints
{
    public static void MapPlatformParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPlatformAuthAccountsEndpoints();
        routes.MapPlatformTenantsUsersEndpoints();
        routes.MapPlatformBillingPartnersEndpoints();
        routes.MapPlatformSupportFiscalEndpoints();
    }
}

internal sealed record PlatformCaller(
    Guid AccountId,
    string Email,
    string Role,
    Guid? PartnerId,
    Guid? SessionId,
    string? Ip);

internal static class PlatformShared
{
    public const string PlatformTenantMarker = "__platform__";
    public const string PlatformChallengeMarker = "__platform_challenge__";
    public const string OperatorRole = "operator";
    public const string PartnerRole = "partner";
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan RefreshTtl = TimeSpan.FromHours(12);
    public static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);

    public static readonly HashSet<string> ValidStates = new(StringComparer.Ordinal)
    {
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG",
        "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO"
    };

    public static async Task<PlatformCaller> AuthenticateAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw ProblemException.Unauthorized("unauthorized", "Autenticação necessária.");

        var token = auth[7..].Trim();
        if (token.Length == 0)
            throw ProblemException.Unauthorized("unauthorized", "Autenticação necessária.");

        var jwt = ctx.RequestServices.GetRequiredService<JwtService>();
        var (claims, errCode) = jwt.Validate(token);
        if (claims is null || !string.Equals(claims.CompanyId, PlatformTenantMarker, StringComparison.Ordinal))
            throw ProblemException.Unauthorized(errCode ?? "token_invalid", "Token de acesso inválido ou expirado.");

        var now = DateTimeOffset.UtcNow;
        var state = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select a.email, a.role, a.partner_id, a.status,
                       exists (
                           select 1 from platform_session s
                           where s.account_id = a.id
                             and ($2::uuid is null or s.id = $2 or s.family_id = $2)
                             and s.revoked_at is null
                             and s.expires_at > $3
                       )
                from platform_account a
                where a.id = $1
                """, conn);
            cmd.Parameters.AddWithValue(claims.UserId);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)claims.SessionId ?? DBNull.Value });
            cmd.Parameters.AddWithValue(now);

            await using var r = await cmd.ExecuteReaderAsync(tok);
            if (!await r.ReadAsync(tok))
                return (Found: false, Email: string.Empty, Role: string.Empty, PartnerId: (Guid?)null, Status: string.Empty, Live: false);

            return (
                Found: true,
                Email: r.GetString(0),
                Role: r.GetString(1),
                PartnerId: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2),
                Status: r.GetString(3),
                Live: r.GetBoolean(4));
        }, ct);

        if (!state.Found || !state.Live)
            throw ProblemException.Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.");

        if (!string.Equals(state.Status, "active", StringComparison.Ordinal))
            throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

        ctx.Items["Decisao.PlatformActor"] = claims.UserId;
        return new PlatformCaller(
            claims.UserId,
            state.Email,
            state.Role,
            state.PartnerId,
            claims.SessionId,
            ClientIp(ctx));
    }

    public static async Task<PlatformCaller> RequireOperatorAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthenticateAsync(ctx, db, ct);
        if (!string.Equals(caller.Role, OperatorRole, StringComparison.Ordinal))
            throw ProblemException.Forbidden("forbidden", "Só para operadores da plataforma.");
        return caller;
    }

    public static async Task<(PlatformCaller Caller, Guid PartnerId)> RequirePartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthenticateAsync(ctx, db, ct);
        if (!string.Equals(caller.Role, PartnerRole, StringComparison.Ordinal) || caller.PartnerId is not { } partnerId)
            throw ProblemException.Forbidden("forbidden", "Só para parceiros da plataforma.");
        return (caller, partnerId);
    }

    public static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PlatformCaller? caller,
        string action,
        string targetType,
        string targetId,
        JsonObject? data,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            insert into platform_audit (id, account_id, action, target_type, target_id, data, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, conn, tx);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)caller?.AccountId ?? DBNull.Value });
        cmd.Parameters.AddWithValue(action);
        cmd.Parameters.AddWithValue(string.IsNullOrEmpty(targetType) ? DBNull.Value : targetType);
        cmd.Parameters.AddWithValue(string.IsNullOrEmpty(targetId) ? DBNull.Value : targetId);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = (data ?? new JsonObject()).ToJsonString() });
        cmd.Parameters.AddWithValue((object?)caller?.Ip ?? DBNull.Value);
        cmd.Parameters.AddWithValue(now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task EnqueueMailAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string? companyId,
        string toEmail,
        string template,
        JsonObject payload,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
            return;

        await using var cmd = new NpgsqlCommand("""
            insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, $2, $3, $4, $5, 'pending', 0, $6, $6)
            """, conn, tx);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(string.IsNullOrEmpty(companyId) ? DBNull.Value : companyId);
        cmd.Parameters.AddWithValue(toEmail);
        cmd.Parameters.AddWithValue(template);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = payload.ToJsonString() });
        cmd.Parameters.AddWithValue(now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task EndAccountSessionsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "update platform_session set revoked_at = $1 where account_id = $2 and revoked_at is null",
            conn, tx);
        cmd.Parameters.AddWithValue(now);
        cmd.Parameters.AddWithValue(accountId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct, bool allowEmpty = false)
    {
        string raw;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true))
            raw = (await reader.ReadToEndAsync(ct)).Trim();

        if (raw.Length == 0)
        {
            if (allowEmpty) return new JsonObject();
            throw ProblemException.BadRequest("Corpo JSON obrigatório.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(raw);
        }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }

        if (node is not JsonObject obj)
        {
            if (allowEmpty && node is null) return new JsonObject();
            throw ProblemException.BadRequest("Objeto JSON esperado.");
        }

        return obj;
    }

    public static string? GetString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue val && val.TryGetValue<string>(out var s))
            return s;
        return node.ToString();
    }

    public static bool HasProperty(JsonObject obj, string key) => obj.ContainsKey(key);

    public static bool TryGetDecimal(JsonObject obj, string key, out decimal? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d))
            {
                value = d;
                return true;
            }
            if (v.TryGetValue<double>(out var dbl))
            {
                value = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
                return true;
            }
            if (v.TryGetValue<string>(out var str))
            {
                if (string.IsNullOrWhiteSpace(str))
                    return true;
                if (decimal.TryParse(str.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }
        return false;
    }

    public static bool TryGetInt(JsonObject obj, string key, out int? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i))
            {
                value = i;
                return true;
            }
            if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            if (v.TryGetValue<string>(out var str))
            {
                if (string.IsNullOrWhiteSpace(str))
                    return true;
                if (int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }
        return false;
    }

    public static bool TryGetBool(JsonObject obj, string key, out bool? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<bool>(out var b))
            {
                value = b;
                return true;
            }
            if (v.TryGetValue<string>(out var str) && bool.TryParse(str.Trim(), out var parsed))
            {
                value = parsed;
                return true;
            }
        }
        return false;
    }

    public static bool TryGetGuid(JsonObject obj, string key, out Guid? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v && v.TryGetValue<string>(out var str))
        {
            if (string.IsNullOrWhiteSpace(str))
                return true;
            if (Guid.TryParse(str.Trim(), out var g))
            {
                value = g;
                return true;
            }
        }
        return false;
    }

    public static bool TryGetDateTimeOffset(JsonObject obj, string key, out DateTimeOffset? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v && v.TryGetValue<string>(out var str))
        {
            if (string.IsNullOrWhiteSpace(str))
                return true;
            if (DateTimeOffset.TryParse(str.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out var dt))
            {
                value = dt.ToUniversalTime();
                return true;
            }
        }
        return false;
    }

    public static void CheckText(ValidationErrors errors, string field, string? value, int max, bool required = true)
    {
        if (required && string.IsNullOrWhiteSpace(value))
            errors.Add(field, value is null ? "não deve ser nulo" : "não deve estar em branco");
        else if (value is not null && value.EnumerateRunes().Count() > max)
            errors.Add(field, $"tamanho deve ser entre 0 e {max}");
    }

    public static void CheckMoney(ValidationErrors errors, string field, decimal? value, decimal max)
    {
        if (value is null)
            errors.Add(field, "não deve ser nulo");
        else if (value <= 0m)
            errors.Add(field, "deve ser maior que 0");
        else if (value != Math.Round(value.Value, 2))
            errors.Add(field, "no máximo 2 casas decimais");
        else if (value > max)
            errors.Add(field, "deve ser menor que ou igual à " + FormatMoney(max));
    }

    public static string? BlankNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static string? FormatInstant(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;

    public static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    public static string FormatMoney(decimal d) => Round2(d).ToString("F2", CultureInfo.InvariantCulture);

    public static string? FormatMoney(decimal? d) => d.HasValue ? FormatMoney(d.Value) : null;

    public static string EscapeLike(string text) =>
        "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public static string? ClientIp(HttpContext ctx)
    {
        var ip = ClientAddress.Read(ctx);
        return string.IsNullOrEmpty(ip) ? null : ip;
    }

    public static string? ClientUserAgent(HttpContext ctx)
    {
        var ua = ctx.Request.Headers.UserAgent.ToString();
        if (ua.Length == 0) return null;
        return ua.Length > 500 ? ua[..500] : ua;
    }

    public static string OriginBase(HttpContext ctx) => $"{ctx.Request.Scheme}://{ctx.Request.Host}";

    public static DateTime SaoPauloLocal(DateTimeOffset utc) => utc.UtcDateTime + SaoPauloOffset;

    public static DateTimeOffset SaoPauloMonthStart(int year, int month) =>
        new(new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc) - SaoPauloOffset, TimeSpan.Zero);

    public static DateTimeOffset SaoPauloThisMonth()
    {
        var local = SaoPauloLocal(DateTimeOffset.UtcNow);
        return SaoPauloMonthStart(local.Year, local.Month);
    }

    public static DateTimeOffset AddSaoPauloMonths(DateTimeOffset start, int months)
    {
        var local = SaoPauloLocal(start).AddMonths(months);
        return SaoPauloMonthStart(local.Year, local.Month);
    }

    public static DateTimeOffset AddSaoPauloMonthExact(DateTimeOffset t) =>
        new((t.UtcDateTime + SaoPauloOffset).AddMonths(1) - SaoPauloOffset, TimeSpan.Zero);

    public static string MonthText(DateTimeOffset start) =>
        SaoPauloLocal(start).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static bool TryParseMonth(string text, out DateTimeOffset start)
    {
        start = default;
        if (!DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            return false;
        start = SaoPauloMonthStart(month.Year, month.Month);
        return true;
    }

    public static DateOnly SaoPauloToday() => DateOnly.FromDateTime(SaoPauloLocal(DateTimeOffset.UtcNow));

    public static JsonObject BuildAccountView(
        Guid id,
        string email,
        string name,
        string role,
        string status,
        Guid? partnerId,
        bool mfaEnabled,
        DateTimeOffset? lastLoginAt,
        DateTimeOffset createdAt) => new()
        {
            ["id"] = id.ToString(),
            ["email"] = email,
            ["name"] = name,
            ["role"] = role,
            ["status"] = status,
            ["partnerId"] = partnerId?.ToString(),
            ["mfaEnabled"] = mfaEnabled,
            ["lastLoginAt"] = FormatInstant(lastLoginAt),
            ["createdAt"] = FormatInstant(createdAt),
        };

    public static JsonObject ReadAccountView(NpgsqlDataReader r, int o = 0) => BuildAccountView(
        id: r.GetGuid(o),
        email: r.GetString(o + 1),
        name: r.GetString(o + 2),
        role: r.GetString(o + 3),
        status: r.GetString(o + 4),
        partnerId: r.IsDBNull(o + 5) ? null : r.GetGuid(o + 5),
        mfaEnabled: !r.IsDBNull(o + 6),
        lastLoginAt: r.IsDBNull(o + 7) ? null : r.GetFieldValue<DateTimeOffset>(o + 7),
        createdAt: r.GetFieldValue<DateTimeOffset>(o + 8));

    public static IResult JsonOk(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject);
    public static IResult JsonOk(JsonArray arr) => Results.Json(arr, AppJsonContext.Default.JsonArray);
    public static IResult JsonCreated(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    public static IResult JsonAccepted(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status202Accepted);
}

public static partial class PlatformAuthAccountsEndpoints
{
    public static void MapPlatformAuthAccountsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        group.MapPost("/auth/recover", RecoverAsync)
            .WithSummary("Usar um código de recuperação e configurar outro autenticador")
            .Produces<JsonObject>();
        group.MapGet("/auth/me", GetMeAsync)
            .WithSummary("Get current authenticated platform account");

        group.MapPut("/auth/password", ChangePasswordAsync)
            .WithSummary("Change password of the current platform account and revoke other sessions");

        group.MapPost("/auth/refresh", RefreshAsync)
            .WithSummary("Rotate platform refresh token and issue a new access token");

        group.MapPost("/auth/signout", SignoutAsync)
            .WithSummary("Revoke platform session family by refresh token");

        group.MapPost("/auth/verify", VerifyTotpAsync)
            .WithSummary("Verify platform MFA TOTP code and issue session tokens");

        // Platform Accounts (6 ops)
        group.MapGet("/accounts", ListAccountsAsync)
            .WithSummary("List all platform accounts (operator only)");

        group.MapPost("/accounts", CreateAccountAsync)
            .WithSummary("Create a new operator or partner platform account (operator only)");

        group.MapPut("/accounts/{id:guid}", UpdateAccountAsync)
            .WithSummary("Update platform account name (operator only)");

        group.MapPost("/accounts/{id:guid}/block", BlockAccountAsync)
            .WithSummary("Block a platform account and revoke its sessions (operator only)");

        group.MapPost("/accounts/{id:guid}/unblock", UnblockAccountAsync)
            .WithSummary("Unblock a platform account (operator only)");

        group.MapPost("/accounts/{id:guid}/reset-mfa", ResetAccountMfaAsync)
            .WithSummary("Reset MFA for a platform account and revoke its sessions (operator only)");
    }

    private static async Task<IResult> GetMeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.AuthenticateAsync(ctx, db, ct);
        var account = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                where id = $1
                """, conn);
            cmd.Parameters.AddWithValue(caller.AccountId);
            await using var r = await cmd.ExecuteReaderAsync(tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            return PlatformShared.ReadAccountView(r);
        }, ct);

        return PlatformShared.JsonOk(account);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await PlatformShared.AuthenticateAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var currentPassword = PlatformShared.GetString(body, "currentPassword");
        var newPassword = PlatformShared.GetString(body, "newPassword");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(currentPassword))
            errors.Add("currentPassword", "não deve estar em branco");
        if (newPassword is null)
            errors.Add("newPassword", "não deve ser nulo");
        else
        {
            foreach (var msg in PasswordHasher.PolicyErrors(newPassword, caller.Email))
                errors.Add("newPassword", msg);
        }
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select password_hash from platform_account where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(caller.AccountId);
            var existingHash = await sel.ExecuteScalarAsync(tok) as string;
            if (existingHash is null || !await hasher.VerifyAsync(currentPassword!, existingHash, tok))
                throw ProblemException.Invalid("currentPassword", "Senha atual incorreta.");

            var nextHash = await hasher.HashAsync(newPassword!, tok);
            await using var upd = new NpgsqlCommand(
                "update platform_account set password_hash = $1, updated_at = $2, mfa_challenge = null, pending_totp_secret = null where id = $3",
                conn, tx);
            upd.Parameters.AddWithValue(nextHash);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(caller.AccountId);
            await upd.ExecuteNonQueryAsync(tok);

            if (caller.SessionId is { } sid)
            {
                await using var rev = new NpgsqlCommand("""
                    update platform_session
                    set revoked_at = $1
                    where account_id = $2
                      and revoked_at is null
                      and family_id <> coalesce(
                          (select family_id from platform_session where id = $3 or family_id = $3 limit 1),
                          $3)
                    """, conn, tx);
                rev.Parameters.AddWithValue(now);
                rev.Parameters.AddWithValue(caller.AccountId);
                rev.Parameters.AddWithValue(sid);
                await rev.ExecuteNonQueryAsync(tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "password.changed", "account", caller.AccountId.ToString(), null, now, tok);
            return true;
        }, ct);

        return Results.NoContent();
    }

    private static async Task<IResult> VerifyTotpAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        JwtService jwt,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var challenge = PlatformShared.GetString(body, "challenge");
        var code = PlatformShared.GetString(body, "code");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(challenge))
            errors.Add("challenge", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(code))
            errors.Add("code", "não deve estar em branco");
        errors.ThrowIfAny();

        var (claims, errCode) = jwt.Validate(challenge!.Trim());
        if (claims is null || claims.CompanyId != PlatformShared.PlatformChallengeMarker ||
            claims.SessionId is not Guid challengeId || claims.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw ProblemException.Unauthorized(errCode ?? "token_invalid", "O tempo para o código acabou. Entre de novo.");
        }

        var ip = PlatformShared.ClientIp(ctx);
        var ua = PlatformShared.ClientUserAgent(ctx);

        var (response, failureError) = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, role, status, partner_id, totp_secret, totp_enabled_at, totp_last_step,
                       failed_login_count, locked_until, last_login_at, created_at, pending_totp_secret
                from platform_account
                where id = $1 and mfa_challenge = $2
                for update
                """, conn, tx);
            cmd.Parameters.AddWithValue(claims.UserId);
            cmd.Parameters.AddWithValue(challengeId);

            bool recovering;
            Guid id;
            string email, name, role, status;
            Guid? partnerId;
            string? sealedSecret;
            DateTimeOffset? totpEnabledAt, lockedUntil, lastLoginAt;
            long totpLastStep;
            int failedCount;
            DateTimeOffset createdAt;

            await using (var r = await cmd.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
                id = r.GetGuid(0);
                email = r.GetString(1);
                name = r.GetString(2);
                role = r.GetString(3);
                status = r.GetString(4);
                partnerId = r.IsDBNull(5) ? null : r.GetGuid(5);
                sealedSecret = r.IsDBNull(6) ? null : r.GetString(6);
                totpEnabledAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
                totpLastStep = r.GetInt64(8);
                failedCount = r.GetInt32(9);
                lockedUntil = r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10);
                lastLoginAt = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11);
                createdAt = r.GetFieldValue<DateTimeOffset>(12);
                recovering = !r.IsDBNull(13);
                if (recovering)
                {
                    sealedSecret = r.GetString(13);
                    totpLastStep = 0;
                }
            }

            if (string.IsNullOrEmpty(sealedSecret))
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            if (lockedUntil.HasValue && lockedUntil.Value > now)
                throw ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");
            if (!string.Equals(status, "active", StringComparison.Ordinal))
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

            string plainSecret;
            try
            {
                plainSecret = sealer.UnsealString(sealedSecret);
            }
            catch
            {
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            }

            var matchedStep = VerifyTotpWithReplayGuard(plainSecret, code!, now, totpLastStep);
            if (!matchedStep.HasValue)
            {
                var nextFailed = failedCount + 1;
                DateTimeOffset? nextLocked = null;
                if (nextFailed >= PlatformShared.MaxFailedLogins)
                {
                    nextFailed = 0;
                    nextLocked = now.AddMinutes(15);
                }
                await using var failCmd = new NpgsqlCommand(
                    "update platform_account set failed_login_count = $1, locked_until = $2, updated_at = $3 where id = $4",
                    conn, tx);
                failCmd.Parameters.AddWithValue(nextFailed);
                failCmd.Parameters.AddWithValue((object?)nextLocked ?? DBNull.Value);
                failCmd.Parameters.AddWithValue(now);
                failCmd.Parameters.AddWithValue(id);
                await failCmd.ExecuteNonQueryAsync(tok);

                // Commit failure counter before returning 401
                return (
                    Response: (JsonObject?)null,
                    Error: ProblemException.Unauthorized("invalid_code", "Código inválido. Confira o horário do celular e tente o próximo."));
            }

            var isSetup = recovering || !totpEnabledAt.HasValue;
            var effectiveEnabledAt = recovering ? now : totpEnabledAt ?? now;
            var (codes, hashes) = isSetup ? AuthParityEndpoints.GenerateRecoveryCodes() : (Array.Empty<string>(), Array.Empty<string>());

            await using var upd = new NpgsqlCommand("""
                update platform_account
                set totp_last_step = $1, totp_enabled_at = $2, failed_login_count = 0,
                    locked_until = null, last_login_at = $3, updated_at = $3,
                    mfa_challenge = null, totp_secret = coalesce(pending_totp_secret, totp_secret),
                    pending_totp_secret = null,
                    totp_recovery_codes = case when cardinality($5::text[]) > 0 then $5 else totp_recovery_codes end
                where id = $4
                """, conn, tx);
            upd.Parameters.AddWithValue(matchedStep.Value);
            upd.Parameters.AddWithValue(effectiveEnabledAt);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);
            upd.Parameters.AddWithValue(hashes);
            await upd.ExecuteNonQueryAsync(tok);
            if (recovering)
                await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);

            var caller = new PlatformCaller(id, email, role, partnerId, null, ip);
            if (isSetup)
                await PlatformShared.WriteAuditAsync(conn, tx, caller, "mfa.enabled", "account", id.ToString(), null, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "signin", "account", id.ToString(), null, now, tok);

            var accountView = PlatformShared.BuildAccountView(id, email, name, role, status, partnerId, true, now, createdAt);
            var tokens = await IssueSessionTokensAsync(conn, tx, jwt, settings, id, email, role, Guid.CreateVersion7(), ip, ua, now, accountView, tok);
            if (isSetup)
                tokens["recoveryCodes"] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
            return (Response: tokens, Error: (ProblemException?)null);
        }, ct);

        if (failureError is not null)
            throw failureError;

        return PlatformShared.JsonOk(response!);
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var refreshToken = PlatformShared.GetString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken.Trim());
        var ip = PlatformShared.ClientIp(ctx);
        var ua = PlatformShared.ClientUserAgent(ctx);

        var (response, error) = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                select s.id, s.account_id, s.family_id, s.expires_at, s.revoked_at,
                       a.email, a.name, a.role, a.status, a.partner_id, a.totp_enabled_at, a.last_login_at, a.created_at
                from platform_session s
                join platform_account a on a.id = s.account_id
                where s.token_hash = $1
                for update of s
                """, conn, tx);
            cmd.Parameters.AddWithValue(tokenHash);

            Guid sessionId, accountId, familyId;
            DateTimeOffset expiresAt;
            DateTimeOffset? revokedAt;
            string email, name, role, status;
            Guid? partnerId;
            bool mfaEnabled;
            DateTimeOffset? lastLoginAt;
            DateTimeOffset createdAt;

            await using (var r = await cmd.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));

                sessionId = r.GetGuid(0);
                accountId = r.GetGuid(1);
                familyId = r.GetGuid(2);
                expiresAt = r.GetFieldValue<DateTimeOffset>(3);
                revokedAt = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
                email = r.GetString(5);
                name = r.GetString(6);
                role = r.GetString(7);
                status = r.GetString(8);
                partnerId = r.IsDBNull(9) ? null : r.GetGuid(9);
                mfaEnabled = !r.IsDBNull(10);
                lastLoginAt = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11);
                createdAt = r.GetFieldValue<DateTimeOffset>(12);
            }

            if (revokedAt.HasValue)
            {
                // Refresh token reuse: revoke whole session family
                await using var revFam = new NpgsqlCommand(
                    "update platform_session set revoked_at = $1 where family_id = $2 and revoked_at is null",
                    conn, tx);
                revFam.Parameters.AddWithValue(now);
                revFam.Parameters.AddWithValue(familyId);
                await revFam.ExecuteNonQueryAsync(tok);
                return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));
            }

            if (expiresAt <= now || !string.Equals(status, "active", StringComparison.Ordinal))
                return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));

            await using var revOne = new NpgsqlCommand(
                "update platform_session set revoked_at = $1 where id = $2",
                conn, tx);
            revOne.Parameters.AddWithValue(now);
            revOne.Parameters.AddWithValue(sessionId);
            await revOne.ExecuteNonQueryAsync(tok);

            var accountView = PlatformShared.BuildAccountView(accountId, email, name, role, status, partnerId, mfaEnabled, lastLoginAt, createdAt);
            var tokens = await IssueSessionTokensAsync(conn, tx, jwt, settings, accountId, email, role, familyId, ip, ua, now, accountView, tok);
            return (tokens, (ProblemException?)null);
        }, ct);

        if (error is not null)
            throw error;

        return PlatformShared.JsonOk(response!);
    }

    private static async Task<IResult> SignoutAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var refreshToken = PlatformShared.GetString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken.Trim());
        var now = DateTimeOffset.UtcNow;

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                update platform_session
                set revoked_at = $1
                where revoked_at is null
                  and family_id in (select family_id from platform_session where token_hash = $2)
                """, conn, tx);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(tokenHash);
            await cmd.ExecuteNonQueryAsync(tok);
            return true;
        }, ct);

        return Results.NoContent();
    }

    private static async Task<IResult> ListAccountsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var arr = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                order by status, name
                """, conn);
            var list = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(tok);
            while (await r.ReadAsync(tok))
                list.Add((JsonNode)PlatformShared.ReadAccountView(r));
            return list;
        }, ct);

        return PlatformShared.JsonOk(arr);
    }

    private static async Task<IResult> CreateAccountAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var rawEmail = PlatformShared.GetString(body, "email");
        var rawName = PlatformShared.GetString(body, "name");
        var rawPassword = PlatformShared.GetString(body, "password");
        var rawRole = PlatformShared.GetString(body, "role");
        var rawPartnerId = PlatformShared.GetString(body, "partnerId");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(rawEmail))
            errors.Add("email", "não deve estar em branco");
        else if (!DocumentValidator.IsValidEmail(rawEmail))
            errors.Add("email", "deve ser um endereço de e-mail bem formado");
        else if (rawEmail.Length > 255)
            errors.Add("email", "tamanho deve ser entre 0 e 255");

        PlatformShared.CheckText(errors, "name", rawName, 255);
        if (rawPassword is null)
            errors.Add("password", "não deve ser nulo");

        var role = PlatformShared.OperatorRole;
        Guid? partnerId = null;
        if (string.Equals(rawRole, PlatformShared.PartnerRole, StringComparison.Ordinal))
        {
            role = PlatformShared.PartnerRole;
            if (Guid.TryParse(rawPartnerId, out var parsedPartner))
                partnerId = parsedPartner;
            else
                errors.Add("partnerId", "Informe o parceiro da conta.");
        }
        else if (rawRole is not null && !string.Equals(rawRole, PlatformShared.OperatorRole, StringComparison.Ordinal))
        {
            errors.Add("role", "operator ou partner");
        }
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(rawEmail!);
        foreach (var msg in PasswordHasher.PolicyErrors(rawPassword, email))
            errors.Add("password", msg);
        errors.ThrowIfAny();

        var name = rawName!.Trim();
        var passwordHash = await hasher.HashAsync(rawPassword!, ct);
        var accountId = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            if (partnerId is { } pid)
            {
                await using var chkPartner = new NpgsqlCommand("select exists (select 1 from platform_partner where id = $1)", conn, tx);
                chkPartner.Parameters.AddWithValue(pid);
                if (!(bool)(await chkPartner.ExecuteScalarAsync(tok) ?? false))
                    throw ProblemException.Invalid("partnerId", "Parceiro não encontrado.");
            }

            await using var chkEmail = new NpgsqlCommand("select exists (select 1 from platform_account where lower(email) = $1)", conn, tx);
            chkEmail.Parameters.AddWithValue(email);
            if ((bool)(await chkEmail.ExecuteScalarAsync(tok) ?? false))
                throw ProblemException.Conflict("email_already_registered", "E-mail já cadastrado.");

            await using var ins = new NpgsqlCommand("""
                insert into platform_account (id, email, name, password_hash, role, partner_id, status, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, 'active', $7, $8)
                """, conn, tx);
            ins.Parameters.AddWithValue(accountId);
            ins.Parameters.AddWithValue(email);
            ins.Parameters.AddWithValue(name);
            ins.Parameters.AddWithValue(passwordHash);
            ins.Parameters.AddWithValue(role);
            ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)partnerId ?? DBNull.Value });
            ins.Parameters.AddWithValue(now);
            ins.Parameters.AddWithValue(caller.AccountId);
            await ins.ExecuteNonQueryAsync(tok);

            var auditData = new JsonObject
            {
                ["email"] = email,
                ["role"] = role,
                ["partnerId"] = partnerId?.ToString()
            };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.created", "account", accountId.ToString(), auditData, now, tok);

            return PlatformShared.BuildAccountView(accountId, email, name, role, "active", partnerId, false, null, now);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + "/v1/platform/accounts/" + accountId;
        return PlatformShared.JsonCreated(created);
    }

    private static async Task<IResult> UpdateAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var name = PlatformShared.GetString(body, "name");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "name", name, 255);
        errors.ThrowIfAny();

        var trimmed = name!.Trim();
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var cmd = new NpgsqlCommand("""
                update platform_account
                set name = $1, updated_at = $2
                where id = $3
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, conn, tx);
            cmd.Parameters.AddWithValue(trimmed);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(id);

            JsonObject? view = null;
            await using (var r = await cmd.ExecuteReaderAsync(tok))
            {
                if (await r.ReadAsync(tok))
                    view = PlatformShared.ReadAccountView(r);
            }
            if (view is null)
                throw ProblemException.NotFound("Conta de plataforma não encontrada.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.updated", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> BlockAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var sel = new NpgsqlCommand(
                "select role, status from platform_account where id = $1 for update",
                conn, tx);
            sel.Parameters.AddWithValue(id);

            string role, status;
            await using (var r = await sel.ExecuteReaderAsync(tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Conta de plataforma não encontrada.");
                role = r.GetString(0);
                status = r.GetString(1);
            }

            if (id == caller.AccountId)
                throw ProblemException.Conflict("self", "Você não pode bloquear a própria conta.");

            if (role == PlatformShared.OperatorRole && status == "active")
            {
                await using var chkOther = new NpgsqlCommand(
                    "select exists (select 1 from platform_account where role = 'operator' and status = 'active' and id <> $1)",
                    conn, tx);
                chkOther.Parameters.AddWithValue(id);
                if (!(bool)(await chkOther.ExecuteScalarAsync(tok) ?? false))
                    throw ProblemException.Conflict("last_operator", "A plataforma precisa de ao menos um operador ativo.");
            }

            await using var upd = new NpgsqlCommand("""
                update platform_account
                set status = 'blocked', updated_at = $1
                where id = $2
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);

            JsonObject view;
            await using (var r = await upd.ExecuteReaderAsync(tok))
            {
                await r.ReadAsync(tok);
                view = PlatformShared.ReadAccountView(r);
            }

            await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.blocked", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> UnblockAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var upd = new NpgsqlCommand("""
                update platform_account
                set status = 'active', failed_login_count = 0, locked_until = null, updated_at = $1
                where id = $2
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);

            JsonObject? view = null;
            await using (var r = await upd.ExecuteReaderAsync(tok))
            {
                if (await r.ReadAsync(tok))
                    view = PlatformShared.ReadAccountView(r);
            }
            if (view is null)
                throw ProblemException.NotFound("Conta de plataforma não encontrada.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.unblocked", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> ResetAccountMfaAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var upd = new NpgsqlCommand("""
                update platform_account
                set totp_secret = null, totp_enabled_at = null, totp_last_step = 0, updated_at = $1,
                    totp_recovery_codes = '{}', pending_totp_secret = null, mfa_challenge = null
                where id = $2
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, conn, tx);
            upd.Parameters.AddWithValue(now);
            upd.Parameters.AddWithValue(id);

            JsonObject? view = null;
            await using (var r = await upd.ExecuteReaderAsync(tok))
            {
                if (await r.ReadAsync(tok))
                    view = PlatformShared.ReadAccountView(r);
            }
            if (view is null)
                throw ProblemException.NotFound("Conta de plataforma não encontrada.");

            await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "mfa.reset", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static long? VerifyTotpWithReplayGuard(string secretBase32, string rawCode, DateTimeOffset now, long lastStep)
    {
        var cleaned = new string(rawCode.Where(char.IsDigit).ToArray());
        if (cleaned.Length != TotpHelper.Digits)
            return null;
        if (!TotpHelper.TryDecodeBase32(secretBase32, out var key) || key.Length == 0)
            return null;

        var currentStep = now.ToUnixTimeSeconds() / TotpHelper.StepSeconds;
        var expectedBytes = Encoding.ASCII.GetBytes(cleaned);

        for (var offset = -1; offset <= 1; offset++)
        {
            var step = currentStep + offset;
            if (step <= lastStep)
                continue;
            var candidate = TotpHelper.ComputeTotp(key, step);
            var candidateBytes = Encoding.ASCII.GetBytes(candidate);
            if (CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
                return step;
        }

        return null;
    }

    private static async Task<JsonObject> IssueSessionTokensAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        JwtService jwt,
        AppSettings settings,
        Guid accountId,
        string email,
        string role,
        Guid familyId,
        string? ip,
        string? userAgent,
        DateTimeOffset now,
        JsonObject accountView,
        CancellationToken ct)
    {
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken);
        var refreshExpires = now + PlatformShared.RefreshTtl;
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        await using var ins = new NpgsqlCommand("""
            insert into platform_session (id, account_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, conn, tx);
        ins.Parameters.AddWithValue(Guid.CreateVersion7());
        ins.Parameters.AddWithValue(accountId);
        ins.Parameters.AddWithValue(familyId);
        ins.Parameters.AddWithValue(tokenHash);
        ins.Parameters.AddWithValue(refreshExpires);
        ins.Parameters.AddWithValue((object?)userAgent ?? DBNull.Value);
        ins.Parameters.AddWithValue((object?)ip ?? DBNull.Value);
        ins.Parameters.AddWithValue(now);
        await ins.ExecuteNonQueryAsync(ct);

        var accessToken = jwt.Issue(
            userId: accountId,
            email: email,
            roles: [$"platform:{role}"],
            companyId: PlatformShared.PlatformTenantMarker,
            membershipId: accountId,
            sessionId: familyId,
            issuedAt: now,
            expiresAt: accessExpires);

        return new JsonObject
        {
            ["accessToken"] = accessToken,
            ["accessTokenExpiresAt"] = PlatformShared.FormatInstant(accessExpires),
            ["refreshToken"] = refreshToken,
            ["refreshTokenExpiresAt"] = PlatformShared.FormatInstant(refreshExpires),
            ["account"] = accountView,
        };
    }
}
