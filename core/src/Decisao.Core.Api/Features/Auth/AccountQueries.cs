using System.Data.Common;
using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<UserRow?> FindUserByEmailAsync(NpgsqlConnection conn, string email, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
                   failed_login_count, locked_until, (totp_enabled_at is not null)::boolean, blocked_at is not null
            from public.custom_user where email = $1
            """);
        await using var r = await cmd.ExecuteReaderAsync([email], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadUserRow(r) : null;
    }

    private static async Task<UserRow?> FindUserByIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
                   failed_login_count, locked_until, (totp_enabled_at is not null)::boolean, blocked_at is not null
            from public.custom_user where id = $1
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadUserRow(r) : null;
    }

    private static UserRow ReadUserRow(DbDataReader r) => new()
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

    private static async Task<TenantMembershipSummary[]> GetActiveCompaniesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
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

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
