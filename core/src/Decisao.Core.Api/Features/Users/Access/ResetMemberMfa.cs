using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> ResetMemberMfaAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.update", ct);
        if (!caller.Access.Owner)
            throw ProblemException.Forbidden("forbidden", "Só um proprietário pode desativar o segundo fator de outro usuário.");

        var companyId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx, companyId, id, ct)
                ?? throw ProblemException.NotFound();

            if (member.Status != "active")
                throw ProblemException.Conflict("membership_inactive", "Só para um usuário ativo na empresa.");
            if (member.UserId == caller.UserId)
                throw ProblemException.Conflict("self", "Para desativar o seu segundo fator, use Minha conta > Segurança.");

            if (await IsActiveInOtherCompanyAsync(tx, member.UserId, companyId, ct))
            {
                throw ProblemException.Forbidden(
                    "multi_company_user",
                    "Este usuário pertence a mais de uma empresa; o segundo fator só pode ser redefinido pelo próprio usuário ou pelo suporte da plataforma.");
            }

            string targetName;
            string targetEmail;
            bool mfaEnabled;
            {
                var uCmd = tx.Sql(
                "select name, email, (totp_enabled_at is not null)::boolean from public.custom_user where id = $1 for update");
                await using var r = await uCmd.ExecuteReaderAsync([member.UserId], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();
                targetName = r.GetString(0);
                targetEmail = r.GetString(1);
                mfaEnabled = r.GetBoolean(2);
            }

            if (!mfaEnabled)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.");

            await tx.Sql("""
                update public.custom_user
                set totp_secret = null,
                    totp_enabled_at = null,
                    totp_last_step = 0,
                    totp_recovery_codes = '{}',
                    updated_at = $1
                where id = $2
                """).ExecuteAsync([tx.Now, member.UserId], ct);

            {
                var rev = tx.Sql(
                "update public.refresh_token set revoked_at = $1 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null) and user_id = $2 and revoked_at is null");
                await rev.ExecuteAsync([tx.Now, member.UserId, caller.CompanyId], ct);
            }

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores,
                extraTimestampField: "mfaResetAt", extraTimestampValue: tx.Now);
            await tx.AuditAsync("Membership", member.Id, AuditRevType.Update, snapshot, ct);

            var (ownerName, tradeName) = await GetOwnerAndCompanyNamesAsync(tx, caller.UserId, companyId, ct);
            await AuthParitySupport.EnqueueEmailAsync(tx, companyId, targetEmail, "mfa_disabled", new JsonObject
            {
                ["name"] = targetName,
                ["by"] = $"{ownerName}, proprietário de {tradeName}",
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        return await MembershipResultAsync(db, caller, id, ct);
    }
}
