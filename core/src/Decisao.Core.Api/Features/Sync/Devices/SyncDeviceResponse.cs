using System.Data.Common;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Features.Sync;

public sealed record SyncDeviceResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("userId")] Guid UserId,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("appVersion")] string? AppVersion,
    [property: JsonPropertyName("hasPushToken")] bool HasPushToken,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("lastSeenAt")] string LastSeenAt,
    [property: JsonPropertyName("revokedAt")] string? RevokedAt,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public static partial class SyncEndpoints
{
    private static SyncDeviceResponse ReadDevice(DbDataReader r) => new(
        Id: r.GetGuid(0),
        UserId: r.GetGuid(1),
        Number: r.GetInt32(2),
        Platform: r.GetString(3),
        Name: r.IsDBNull(4) ? null : r.GetString(4),
        AppVersion: r.IsDBNull(5) ? null : r.GetString(5),
        HasPushToken: !r.IsDBNull(6) && !string.IsNullOrEmpty(r.GetString(6)),
        Pending: r.GetInt32(7),
        LastSeenAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(8)),
        RevokedAt: r.IsDBNull(9) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(9)),
        CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(10)));

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
