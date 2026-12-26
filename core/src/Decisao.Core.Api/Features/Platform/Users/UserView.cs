using System.Data.Common;
using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    // Keep the provider order stable for both Admin screens regardless of insertion order.
    private const string UserColumns = """
        u.id, u.name, u.email, u.created_at, u.last_login_at, u.blocked_at, u.blocked_reason,
        (select count(*) from user_company uc where uc.user_id = u.id),
        u.totp_enabled_at is not null, u.social_login_disabled_at, u.social_login_disabled_by,
        array(select i.provider from user_identity i
              where i.user_id = u.id and i.provider in ('google', 'apple')
              order by case i.provider when 'google' then 1 else 2 end)
        """;

    private static JsonObject ReadUserView(DbDataReader r)
    {
        var disabledAt = r.IsDBNull(9) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(9);
        var providers = new JsonArray();
        foreach (var provider in r.GetFieldValue<string[]>(11))
            providers.Add((JsonNode)provider);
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
            ["socialProviders"] = providers
        };
    }
}
