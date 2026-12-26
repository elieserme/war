using System.Data.Common;
using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformShared
{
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

    public static JsonObject ReadAccountView(DbDataReader r, int o = 0) => BuildAccountView(
        id: r.GetGuid(o),
        email: r.GetString(o + 1),
        name: r.GetString(o + 2),
        role: r.GetString(o + 3),
        status: r.GetString(o + 4),
        partnerId: r.IsDBNull(o + 5) ? null : r.GetGuid(o + 5),
        mfaEnabled: !r.IsDBNull(o + 6),
        lastLoginAt: r.IsDBNull(o + 7) ? null : r.GetFieldValue<DateTimeOffset>(o + 7),
        createdAt: r.GetFieldValue<DateTimeOffset>(o + 8));
}
