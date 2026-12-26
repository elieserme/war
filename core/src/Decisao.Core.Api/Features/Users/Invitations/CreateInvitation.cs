using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> CreateInvitationAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.invite", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);

        var rawEmail = AuthParitySupport.GetOptionalString(body, "email");
        var rawName = AuthParitySupport.GetOptionalString(body, "name");
        var roleIds = AuthParitySupport.GetOptionalGuidList(body, "roleIds");
        var storeIds = AuthParitySupport.GetOptionalGuidList(body, "storeIds") ?? [];

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(rawEmail))
            errors.Add("email", "não deve estar em branco");
        else
        {
            var trimmedEmail = rawEmail.Trim();
            if (!DocumentValidator.IsValidEmail(trimmedEmail))
                errors.Add("email", "Informe um e-mail válido.");
            if (trimmedEmail.Length > 255)
                errors.Add("email", "deve ter no máximo 255 caracteres");
        }
        if (rawName is not null && rawName.Length > 255)
            errors.Add("name", "deve ter no máximo 255 caracteres");
        if (roleIds is null || roleIds.Count == 0)
            errors.Add("roleIds", "não deve estar vazio");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(rawEmail!);
        var companyId = caller.CompanyId;

        InvitationRow created;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var roles = await ValidateRolesAsync(tx, companyId, roleIds!, "roleIds", ct);
            if (roles.Any(r => r.Code == PermissionCatalog.OwnerRole) && !caller.Access.Owner)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.");

            RequireRoleSubset(caller, roles);

            var stores = await ValidateStoresAsync(tx, companyId, storeIds, "storeIds", ct);

            bool alreadyMember;
            {
                var mCmd = tx.Sql("""
                    select exists (
                        select 1 from public.user_company c
                        join public.custom_user u on u.id = c.user_id
                        where (c.tenant_id, c.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                          and c.company_id = $1 and u.email = $2
                    )
                    """);
                alreadyMember = (bool)(await mCmd.ExecuteScalarAsync([companyId, email], ct))!;
            }
            if (alreadyMember)
                throw ProblemException.Conflict("duplicate", "Este e-mail já faz parte da empresa.");

            bool pendingExists;
            {
                var pCmd = tx.Sql("""
                    select exists (
                        select 1 from public.invitation
                        where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                          and company_id = $1 and email = $2 and status = 'pending' and expires_at > $3
                    )
                    """);
                pendingExists = (bool)(await pCmd.ExecuteScalarAsync([companyId, email, tx.Now], ct))!;
            }
            if (pendingExists)
                throw ProblemException.Conflict("duplicate", "Já existe um convite pendente para este e-mail.");

            // Expire any stale pending invitation for this email (unique pending index per company + email)
            await tx.Sql("""
                update public.invitation
                set status = 'expired'
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1 and email = $2 and status = 'pending'
                """).ExecuteAsync([companyId, email], ct);

            var invitationId = Guid.CreateVersion7();
            var plainToken = PasswordHasher.GenerateOpaqueToken();
            var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
            var expiresAt = tx.Now.AddHours(settings.InviteTtlHours);
            var roleIdArray = roles.Select(r => r.Id).ToArray();
            var storeIdArray = stores.ToArray();

            await tx.Sql("""
                insert into public.invitation (id, company_id, email, name, role_ids, store_ids, token_hash, status, expires_at, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, $7, 'pending', $8, $9, $10)
                """).ExecuteAsync([
                invitationId,
                companyId,
                email,
                rawName,
                roleIdArray,
                storeIdArray,
                tokenHash,
                expiresAt,
                tx.Now,
                caller.UserId
            ], ct);

            await EnqueueInviteEmailAsync(tx, settings, companyId, email, rawName, plainToken, ct);
            await AuthParitySupport.CheckSubscriptionUsersAsync(tx, companyId, ct);
            await tx.CommitAsync(ct);

            created = new InvitationRow(
                invitationId, email, rawName, roleIdArray, storeIdArray, "pending", expiresAt, tx.Now, null);
        }

        return AuthParitySupport.JsonResult(ToInvitationJson(created, DateTimeOffset.UtcNow), StatusCodes.Status201Created);
    }
}
