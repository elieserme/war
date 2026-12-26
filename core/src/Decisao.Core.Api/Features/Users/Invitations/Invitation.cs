using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private sealed record InvitationRow(
        Guid Id,
        string Email,
        string? Name,
        Guid[] RoleIds,
        Guid[] StoreIds,
        string Status,
        DateTimeOffset ExpiresAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset? AcceptedAt);

    private static InvitationRow ReadInvitationRow(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Email: r.GetString(1),
        Name: r.IsDBNull(2) ? null : r.GetString(2),
        RoleIds: r.IsDBNull(3) ? [] : r.GetFieldValue<Guid[]>(3),
        StoreIds: r.IsDBNull(4) ? [] : r.GetFieldValue<Guid[]>(4),
        Status: r.GetString(5),
        ExpiresAt: r.GetFieldValue<DateTimeOffset>(6),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(7),
        AcceptedAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8));

    private static string EffectiveInvitationStatus(InvitationRow inv, DateTimeOffset now) =>
        inv.Status == "pending" && inv.ExpiresAt <= now ? "expired" : inv.Status;

    private static JsonObject ToInvitationJson(InvitationRow inv, DateTimeOffset now) => new()
    {
        ["id"] = inv.Id.ToString(),
        ["email"] = inv.Email,
        ["name"] = inv.Name,
        ["roleIds"] = AuthParitySupport.ToJsonArray(inv.RoleIds),
        ["storeIds"] = AuthParitySupport.ToJsonArray(inv.StoreIds),
        ["status"] = EffectiveInvitationStatus(inv, now),
        ["expiresAt"] = AuthParitySupport.FormatInstant(inv.ExpiresAt),
        ["createdAt"] = AuthParitySupport.FormatInstant(inv.CreatedAt),
        ["acceptedAt"] = inv.AcceptedAt.HasValue ? AuthParitySupport.FormatInstant(inv.AcceptedAt.Value) : null
    };

    private static async Task<InvitationRow?> LockInvitationAsync(DbWriteTx tx, string companyId, Guid id, CancellationToken ct)
    {
        var cmd = tx.Sql("""
            select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
            from public.invitation
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and company_id = $1 and id = $2
            for update
            """);
        await using var r = await cmd.ExecuteReaderAsync([companyId, id], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadInvitationRow(r) : null;
    }

    private static async Task EnqueueInviteEmailAsync(
        DbWriteTx tx,
        AppSettings settings,
        string companyId,
        string email,
        string? name,
        string plainToken,
        CancellationToken ct)
    {
        string tradeName;
        {
            var cmd = tx.Sql("select trade_name from public.company where id = $1");
            tradeName = (await cmd.ExecuteScalarAsync([companyId], ct) as string) ?? string.Empty;
        }

        await AuthParitySupport.EnqueueEmailAsync(tx, companyId, email, "invite", new JsonObject
        {
            ["name"] = name ?? string.Empty,
            ["company"] = tradeName,
            ["link"] = settings.WebUrl + "/auth/accept-invite?token=" + plainToken,
            ["hours"] = settings.InviteTtlHours.ToString(CultureInfo.InvariantCulture)
        }, ct);
    }
}
