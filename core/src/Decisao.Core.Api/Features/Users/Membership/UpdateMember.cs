using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> UpdateMemberAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.update", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);

        var roleIds = AuthParitySupport.GetOptionalGuidList(body, "roleIds");
        var storeIds = AuthParitySupport.GetOptionalGuidList(body, "storeIds") ?? [];
        var status = AuthParitySupport.GetOptionalString(body, "status");
        var jobTitle = AuthParitySupport.GetOptionalString(body, "jobTitle");
        var commissionPercent = AuthParitySupport.GetOptionalDecimal(body, "commissionPercent");
        var defaultStoreId = AuthParitySupport.GetOptionalGuid(body, "defaultStoreId");

        var errors = new ValidationErrors();
        if (roleIds is null)
            errors.Add("roleIds", "não deve ser nulo");
        if (status is not null && status is not ("active" or "suspended"))
            errors.Add("status", "formato inválido");
        if (jobTitle is not null && jobTitle.Length > 255)
            errors.Add("jobTitle", "deve ter no máximo 255 caracteres");
        if (commissionPercent.HasValue && (commissionPercent.Value < 0m || commissionPercent.Value > 100m))
            errors.Add("commissionPercent", "deve estar entre 0 e 100");
        errors.ThrowIfAny();

        var companyId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx, companyId, id, ct)
                ?? throw ProblemException.NotFound();

            // Compare both snapshots under the same membership lock to avoid duplicate revisions.
            var beforeSnapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores);

            var roles = await ValidateRolesAsync(tx, companyId, roleIds!, "roleIds", ct);
            var hadOwnerRole = member.Roles.Any(r => r.Code == PermissionCatalog.OwnerRole);
            var ownerAfter = roles.Any(r => r.Code == PermissionCatalog.OwnerRole);

            if (!caller.Access.Owner && hadOwnerRole)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode alterar um proprietário.");
            if (hadOwnerRole != ownerAfter && !caller.Access.Owner)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.");

            RequireRoleSubset(caller, roles);

            var stores = await ValidateStoresAsync(tx, companyId, storeIds, "storeIds", ct);
            if (defaultStoreId.HasValue)
            {
                var foundDefault = await ExistingStoreIdsAsync(tx, companyId, [defaultStoreId.Value], ct);
                if (foundDefault.Count == 0)
                    throw ProblemException.InvalidReference("defaultStoreId");
            }

            var newStatus = status ?? member.Status;
            var wasActive = member.Status == "active";
            if (hadOwnerRole && wasActive && !(ownerAfter && newStatus == "active"))
                await RequireOtherActiveOwnerAsync(tx, companyId, ct);

            var roundedCommission = Math.Round(commissionPercent ?? 0m, 4, MidpointRounding.ToEven);

            await tx.Sql("""
                update membership
                set status = $1,
                    job_title = $2,
                    default_store_id = $3,
                    commission_percent = $4,
                    updated_at = $5,
                    updated_by = $6
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $7 and deleted_at is null)
                  and id = $8
                """).ExecuteAsync([
                newStatus,
                jobTitle,
                defaultStoreId.HasValue ? (object)defaultStoreId.Value : DBNull.Value,
                roundedCommission,
                tx.Now,
                caller.UserId,
                companyId,
                id
            ], ct);

            var newRoleIds = roles.Select(r => r.Id).Distinct().ToArray();
            var newStoreIds = stores.Distinct().ToArray();

            {
                var delRoles = tx.Sql(
                "delete from membership_role where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and membership_id = $2 and role_id <> all($3)");
                await delRoles.ExecuteAsync([companyId, id, newRoleIds], ct);
            }

            if (newRoleIds.Length > 0)
            {
                await tx.Sql("""
                    insert into membership_role (company_uuid, membership_id, role_id)
                    select (select public.core_company($1)), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """).ExecuteAsync([companyId, id, newRoleIds], ct);
            }

            {
                var delStores = tx.Sql(
                "delete from membership_store where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and membership_id = $2 and store_id <> all($3)");
                await delStores.ExecuteAsync([companyId, id, newStoreIds], ct);
            }

            if (newStoreIds.Length > 0)
            {
                await tx.Sql("""
                    insert into membership_store (company_uuid, membership_id, store_id)
                    select (select public.core_company($1)), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """).ExecuteAsync([companyId, id, newStoreIds], ct);
            }

            await tx.Sql("""
                insert into public.user_company (membership_id, user_id, company_id, status, roles)
                values ($1, $2, $3, $4, $5)
                on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles
                """).ExecuteAsync([id, member.UserId, companyId, newStatus, roles.Select(r => r.Code).ToArray()], ct);

            var roleRefs = roles.Select(r => (r.Id, r.Code, r.Name)).ToList();
            var afterSnapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, newStatus, member.IsOwner, jobTitle,
                roundedCommission, defaultStoreId, member.JoinedAt,
                roleRefs, stores);

            if (!string.Equals(afterSnapshot, beforeSnapshot, StringComparison.Ordinal))
                await tx.AuditAsync("Membership", id, AuditRevType.Update, afterSnapshot, ct);

            if (newStatus != "active")
            {
                await tx.Sql("""
                    update public.refresh_token
                    set revoked_at = $1
                    where user_id = $2 and (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                      and company_id = $3 and revoked_at is null
                    """).ExecuteAsync([tx.Now, member.UserId, companyId], ct);
            }
            else if (!wasActive)
            {
                await AuthParitySupport.CheckSubscriptionUsersAsync(tx, companyId, ct);
            }

            await tx.CommitAsync(ct);
        }

        return await MembershipResultAsync(db, caller, id, ct);
    }
}
