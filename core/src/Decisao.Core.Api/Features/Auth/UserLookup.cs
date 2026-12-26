using System.Data.Common;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private const int MaxFailedLogins = 5;

    // Commit the failure counter before returning an error so a rejected sign-in still counts toward lockout.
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

        await tx.Sql("""
            update public.custom_user
            set failed_login_count = $1, locked_until = $2, updated_at = $3
            where id = $4
            """).ExecuteAsync([nextCount, lockedUntil.HasValue ? (object)lockedUntil.Value : DBNull.Value, now, user.Id], ct);
        await tx.CommitAsync(ct);
        return errorToThrow;
    }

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
        var cmd = conn.Sql($"select {FullUserColumns} from public.custom_user where email = $1", tx);
        await using var r = await cmd.ExecuteReaderAsync([email], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static async Task<FullUserRow?> FindFullUserByIdAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        var cmd = conn.Sql($"select {FullUserColumns} from public.custom_user where id = $1", tx);
        await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static async Task<FullUserRow?> LockFullUserAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        var cmd = conn.Sql($"select {FullUserColumns} from public.custom_user where id = $1 for update", tx);
        await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadFullUserRow(r) : null;
    }

    private static FullUserRow ReadFullUserRow(DbDataReader r) => new()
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
        var cmd = conn.Sql("select id, legal_name, trade_name, status, logo_path from public.company where id = $1", tx);
        await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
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
        var cmd = conn.Sql("""
            select c.id, c.trade_name, uc.roles
            from public.user_company uc
            join public.company c on c.id = uc.company_id
            where uc.user_id = $1 and uc.status = 'active' and c.status = 'active'
            order by c.trade_name, c.id
            """, tx);
        var list = new List<TenantMembershipSummary>();
        await using var r = await cmd.ExecuteReaderAsync([userId], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var cid = r.GetString(0);
            var roles = r.IsDBNull(2) ? [] : r.GetFieldValue<string[]>(2);
            list.Add(new TenantMembershipSummary(cid, cid, r.GetString(1), roles));
        }
        return [.. list];
    }
}
