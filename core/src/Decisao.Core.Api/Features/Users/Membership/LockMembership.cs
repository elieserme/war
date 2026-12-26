using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private sealed record LockedMembership(
        Guid Id,
        Guid UserId,
        string Status,
        bool IsOwner,
        string? JobTitle,
        decimal CommissionPercent,
        Guid? DefaultStoreId,
        DateTimeOffset JoinedAt,
        List<(Guid Id, string Code, string Name)> Roles,
        List<Guid> Stores);

    private static async Task<LockedMembership?> LockMembershipAsync(
        DbWriteTx tx,
        string companyId,
        Guid id,
        CancellationToken ct)
    {
        Guid userId;
        string status;
        bool isOwner;
        string? jobTitle;
        decimal commissionPercent;
        Guid? defaultStoreId;
        DateTimeOffset joinedAt;

        {
            var cmd = tx.Sql("""
                select user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
                from membership
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and id = $2 and deleted_at is null
                for update
                """);
            await using var r = await cmd.ExecuteReaderAsync([companyId, id], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return null;
            userId = r.GetGuid(0);
            status = r.GetString(1);
            isOwner = r.GetBoolean(2);
            jobTitle = r.IsDBNull(3) ? null : r.GetString(3);
            commissionPercent = r.GetDecimal(4);
            defaultStoreId = r.IsDBNull(5) ? null : r.GetGuid(5);
            joinedAt = r.GetFieldValue<DateTimeOffset>(6);
        }

        var roles = new List<(Guid Id, string Code, string Name)>();
        {
            var rCmd = tx.Sql("""
                select r.id, r.code, r.name
                from membership_role mr
                join active_role r on r.tenant_id = mr.tenant_id and r.company_uuid = mr.company_uuid and r.id = mr.role_id
                where (mr.tenant_id, mr.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and mr.membership_id = $2 and mr.deleted_at is null
                order by r.code
                """);
            await using var rr = await rCmd.ExecuteReaderAsync([companyId, id], cancellationToken: ct);
            while (await rr.ReadAsync(ct))
                roles.Add((rr.GetGuid(0), rr.GetString(1), rr.GetString(2)));
        }

        var stores = new List<Guid>();
        {
            var sCmd = tx.Sql("""
                select store_id
                from membership_store
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and membership_id = $2 and deleted_at is null
                order by store_id
                """);
            await using var sr = await sCmd.ExecuteReaderAsync([companyId, id], cancellationToken: ct);
            while (await sr.ReadAsync(ct))
                stores.Add(sr.GetGuid(0));
        }

        return new LockedMembership(id, userId, status, isOwner, jobTitle, commissionPercent, defaultStoreId, joinedAt, roles, stores);
    }
}
