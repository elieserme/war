using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static Task<IResult> EnableMemberSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetMemberSocialLoginAsync(ctx, id, enable: true, db, settings, ct);

    private static Task<IResult> DisableMemberSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetMemberSocialLoginAsync(ctx, id, enable: false, db, settings, ct);

    private static async Task<IResult> SetMemberSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        bool enable,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.update", ct);
        if (!caller.Access.Owner)
            throw ProblemException.Forbidden("forbidden", "Só um proprietário pode mudar o login com Google e Apple de um usuário.");

        var companyId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx, companyId, id, ct)
                ?? throw ProblemException.NotFound();

            if (member.Status != "active")
                throw ProblemException.Conflict("membership_inactive", "Só para um usuário ativo na empresa.");

            string targetName;
            string targetEmail;
            DateTimeOffset? disabledAt;
            string? disabledBy;

            if (enable && await IsActiveInOtherCompanyAsync(tx, member.UserId, companyId, ct))
            {
                throw ProblemException.Forbidden(
                    "multi_company_user",
                    "Este usuário pertence a mais de uma empresa; o login com Google e Apple só pode ser reativado pelo suporte da plataforma.");
            }

            {
                var uCmd = tx.Sql("""
                    select name, email, social_login_disabled_at, social_login_disabled_by
                    from public.custom_user
                    where id = $1
                    for update
                    """);
                await using var r = await uCmd.ExecuteReaderAsync([member.UserId], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();
                targetName = r.GetString(0);
                targetEmail = r.GetString(1);
                disabledAt = r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2);
                disabledBy = r.IsDBNull(3) ? null : r.GetString(3);
            }

            if (enable)
            {
                if (!disabledAt.HasValue)
                    throw ProblemException.Conflict("social_login_enabled", "O login com Google e Apple já está ativo para este usuário.");
                if (string.Equals(disabledBy, "platform", StringComparison.Ordinal))
                {
                    throw ProblemException.Forbidden(
                        "social_login_disabled_by_platform",
                        "O login com Google e Apple deste usuário foi desativado pelo suporte; só o suporte pode reativá-lo.");
                }

                await tx.Sql("""
                    update public.custom_user
                    set social_login_disabled_at = null,
                        social_login_disabled_by = null,
                        updated_at = $1
                    where id = $2
                    """).ExecuteAsync([tx.Now, member.UserId], ct);
            }
            else
            {
                if (disabledAt.HasValue)
                    throw ProblemException.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.");

                await tx.Sql("""
                    update public.custom_user
                    set social_login_disabled_at = $1,
                        social_login_disabled_by = 'owner',
                        updated_at = $1
                    where id = $2
                    """).ExecuteAsync([tx.Now, member.UserId], ct);

                await tx.Sql("delete from public.user_identity where user_id = $1").ExecuteAsync([member.UserId], ct);

                Guid? keepFamilyId = member.UserId == caller.UserId ? caller.SessionId : null;
                await tx.Sql("""
                    update public.refresh_token
                    set revoked_at = $1
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
                      and user_id = $2 and revoked_at is null and family_id is distinct from $3
                    """).ExecuteAsync([
                    tx.Now,
                    member.UserId,
                    keepFamilyId.HasValue ? (object)keepFamilyId.Value : DBNull.Value,
                    caller.CompanyId
                ], ct);
            }

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores,
                extraTimestampField: enable ? "socialLoginEnabledAt" : "socialLoginDisabledAt",
                extraTimestampValue: tx.Now);
            await tx.AuditAsync("Membership", member.Id, AuditRevType.Update, snapshot, ct);

            var (ownerName, tradeName) = await GetOwnerAndCompanyNamesAsync(tx, caller.UserId, companyId, ct);
            await AuthParitySupport.EnqueueEmailAsync(
                tx,
                companyId,
                targetEmail,
                enable ? "social_login_enabled" : "social_login_disabled",
                new JsonObject
                {
                    ["name"] = targetName,
                    ["by"] = $"{ownerName}, proprietário de {tradeName}",
                    ["link"] = settings.WebUrl + "/account/security"
                },
                ct);

            await tx.CommitAsync(ct);
        }

        return await MembershipResultAsync(db, caller, id, ct);
    }
}
