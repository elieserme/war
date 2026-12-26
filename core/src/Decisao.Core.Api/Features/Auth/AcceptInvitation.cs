using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<IResult> AcceptInvitationAsync(
        HttpContext ctx,
        string token,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await MaybeAuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);
        var name = AuthParitySupport.GetOptionalString(body, "name");
        var password = AuthParitySupport.GetOptionalString(body, "password");

        var tokenHash = PasswordHasher.HashOpaqueToken(token ?? string.Empty);
        var now = DateTimeOffset.UtcNow;

        var invitation = await db.GlobalAsync(async (conn, ct2) =>
        {
            var cmd = conn.Sql("""
                select id, company_id, email, role_ids, store_ids
                from public.invitation
                where token_hash = $1 and status = 'pending' and expires_at > $2
                limit 1
                """);
            await using var r = await cmd.ExecuteReaderAsync([tokenHash, now], cancellationToken: ct2);
            if (!await r.ReadAsync(ct2))
                throw ProblemException.NotFound();

            return (
                Id: r.GetGuid(0),
                CompanyId: r.GetString(1),
                Email: r.GetString(2),
                RoleIds: r.IsDBNull(3) ? Array.Empty<Guid>() : r.GetFieldValue<Guid[]>(3),
                StoreIds: r.IsDBNull(4) ? Array.Empty<Guid>() : r.GetFieldValue<Guid[]>(4)
            );
        }, ct);

        var existing = await db.GlobalAsync((conn, ct2) => FindFullUserByEmailAsync(conn, null, invitation.Email, ct2), ct);

        Guid userId;
        string? newPasswordHash = null;

        if (existing is null)
        {
            var errors = new ValidationErrors();
            if (string.IsNullOrWhiteSpace(name))
                errors.Add("name", "Informe o nome.");
            foreach (var msg in PasswordHasher.PolicyErrors(password, invitation.Email))
                errors.Add("password", msg);
            errors.ThrowIfAny();

            userId = Guid.CreateVersion7();
            newPasswordHash = await hasher.HashAsync(password!, ct);
        }
        else
        {
            if (caller?.UserId != existing.Id)
            {
                if (string.IsNullOrEmpty(password) || !await hasher.VerifyAsync(password, existing.PasswordHash, ct))
                    throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
            }

            var alreadyMember = await db.GlobalAsync(async (conn, ct2) =>
            {
                var cmd = conn.Sql("select exists (select 1 from public.user_company where user_id = $1 and (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and company_id = $2)");
                return (bool)(await cmd.ExecuteScalarAsync([existing.Id, invitation.CompanyId], ct2))!;
            }, ct);

            if (alreadyMember)
                throw ProblemException.Conflict("duplicate", "Você já faz parte desta empresa.");

            userId = existing.Id;
        }

        await using (var tx = await db.BeginWriteAsync(invitation.CompanyId, caller?.UserId ?? userId, ct))
        {
            if (newPasswordHash is not null)
            {
                await tx.Sql("""
                    insert into public.custom_user (id, created_at, updated_at, name, email, password_hash, locale)
                    values ($1, $2, $2, $3, $4, $5, 'pt-BR')
                    """).ExecuteAsync([userId, tx.Now, name!.Trim(), invitation.Email, newPasswordHash], ct);
            }

            string? currentStatus;
            {
                var lockInv = tx.Sql("select status from public.invitation where id = $1 for update");
                currentStatus = await lockInv.ExecuteScalarAsync([invitation.Id], ct) as string;
            }
            if (!string.Equals(currentStatus, "pending", StringComparison.Ordinal))
                throw ProblemException.NotFound();

            await tx.Sql("""
                update public.invitation
                set status = 'accepted', accepted_at = $1, accepted_user_id = $2
                where id = $3
                """).ExecuteAsync([tx.Now, userId, invitation.Id], ct);

            var roles = new List<(Guid Id, string Code, string Name)>();
            if (invitation.RoleIds.Length > 0)
            {
                var rCmd = tx.Sql("""
                    select id, code, name
                    from active_role
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and id = any($2)
                    order by code
                    """);
                await using var rr = await rCmd.ExecuteReaderAsync([invitation.CompanyId, invitation.RoleIds.Distinct().ToArray()], cancellationToken: ct);
                while (await rr.ReadAsync(ct))
                    roles.Add((rr.GetGuid(0), rr.GetString(1), rr.GetString(2)));
            }

            var stores = new List<Guid>();
            if (invitation.StoreIds.Length > 0)
            {
                var sCmd = tx.Sql("""
                    select id
                    from active_store
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and id = any($2)
                    order by id
                    """);
                await using var sr = await sCmd.ExecuteReaderAsync([invitation.CompanyId, invitation.StoreIds.Distinct().ToArray()], cancellationToken: ct);
                while (await sr.ReadAsync(ct))
                    stores.Add(sr.GetGuid(0));
            }

            var membershipId = Guid.CreateVersion7();
            await tx.Sql("""
                insert into membership (company_uuid, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner, commission_percent, joined_at)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, 'active', false, 0, $3)
                """).ExecuteAsync([
                invitation.CompanyId,
                membershipId,
                tx.Now,
                caller is not null ? (object)caller.UserId : DBNull.Value,
                userId
            ], ct);

            if (roles.Count > 0)
            {
                await tx.Sql("""
                    insert into membership_role (company_uuid, membership_id, role_id)
                    select (select public.core_company($1)), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """).ExecuteAsync([invitation.CompanyId, membershipId, roles.Select(x => x.Id).ToArray()], ct);
            }

            if (stores.Count > 0)
            {
                await tx.Sql("""
                    insert into membership_store (company_uuid, membership_id, store_id)
                    select (select public.core_company($1)), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """).ExecuteAsync([invitation.CompanyId, membershipId, stores.ToArray()], ct);
            }

            await tx.Sql("""
                insert into public.user_company (membership_id, user_id, company_id, status, roles)
                values ($1, $2, $3, 'active', $4)
                on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles
                """).ExecuteAsync([membershipId, userId, invitation.CompanyId, roles.Select(x => x.Code).ToArray()], ct);

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                membershipId, userId, "active", isOwner: false, jobTitle: null,
                commissionPercent: 0m, defaultStoreId: null, tx.Now, roles, stores);
            await tx.AuditAsync("Membership", membershipId, AuditRevType.Create, snapshot, ct);

            await AuthParitySupport.CheckSubscriptionUsersAsync(tx, invitation.CompanyId, ct);
            await tx.CommitAsync(ct);
        }


        // If accepted with password by an existing user who has MFA enabled, return challenge
        if (existing is not null && caller?.UserId != existing.Id && existing.TotpEnabledAt.HasValue)
        {
            var challenge = SpecialJwtHelper.IssueMfaChallenge(settings, userId, invitation.CompanyId, DateTimeOffset.UtcNow);
            return AuthParitySupport.JsonResult(challenge);
        }

        var authResponse = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, userId, invitation.CompanyId, null, ct);
        return Results.Json(authResponse, AppJsonContext.Default.AuthResponse);
    }
}
