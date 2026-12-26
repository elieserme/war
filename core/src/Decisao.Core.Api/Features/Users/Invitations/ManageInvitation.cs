using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> RevokeInvitationAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.invite", ct);

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var inv = await LockInvitationAsync(tx, caller.CompanyId, id, ct)
                ?? throw ProblemException.NotFound();

            if (inv.Status == "accepted")
                throw ProblemException.Conflict("conflict", "Este convite já foi aceito.");

            await tx.Sql("""
                update public.invitation set status = 'revoked'
                where id = $1 and tenant_id = $2 and company_uuid = $3
                """).ExecuteAsync([id, caller.TenantId, caller.CompanyUuid], ct);

            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ResendInvitationAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.invite", ct);
        var companyId = caller.CompanyId;

        InvitationRow updated;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var inv = await LockInvitationAsync(tx, companyId, id, ct)
                ?? throw ProblemException.NotFound();

            var effectiveStatus = EffectiveInvitationStatus(inv, tx.Now);
            switch (effectiveStatus)
            {
                case "pending" or "expired":
                    break;
                case "accepted":
                    throw ProblemException.Conflict("conflict", "Este convite já foi aceito.");
                default:
                    throw ProblemException.Conflict("conflict", "Este convite já foi revogado.");
            }

            var wasExpired = effectiveStatus == "expired";
            // Resending replaces the token so only the most recent link can be accepted.
            var plainToken = PasswordHasher.GenerateOpaqueToken();
            var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
            var expiresAt = tx.Now.AddHours(settings.InviteTtlHours);

            await tx.Sql("""
                update public.invitation
                set token_hash = $1, expires_at = $2, status = 'pending'
                where id = $3 and tenant_id = $4 and company_uuid = $5
                """).ExecuteAsync([tokenHash, expiresAt, id, caller.TenantId, caller.CompanyUuid], ct);

            await EnqueueInviteEmailAsync(tx, settings, companyId, inv.Email, inv.Name, plainToken, ct);

            if (wasExpired)
                await AuthParitySupport.CheckSubscriptionUsersAsync(tx, companyId, ct);

            await tx.CommitAsync(ct);
            updated = inv with { Status = "pending", ExpiresAt = expiresAt };
        }

        return AuthParitySupport.JsonResult(ToInvitationJson(updated, DateTimeOffset.UtcNow));
    }
}
