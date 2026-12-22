using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Users;

/// <summary>
/// Parity endpoints for /v1/users/* (invitations CRUD/resend, member update, audit revisions, MFA reset, social login toggles).
/// 100% Native AOT compatible.
/// </summary>
public static class UsersParityEndpoints
{
    public static void MapUsersParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var users = routes.MapGroup("/v1/users").WithTags("Users");

        users.MapGet("/invitations", ListInvitationsAsync)
            .WithSummary("List company invitations");
        users.MapPost("/invitations", CreateInvitationAsync)
            .WithSummary("Invite a user to the company by email");
        users.MapDelete("/invitations/{id:guid}", RevokeInvitationAsync)
            .WithSummary("Revoke a company invitation");
        users.MapPost("/invitations/{id:guid}/resend", ResendInvitationAsync)
            .WithSummary("Resend a pending or expired invitation with a fresh token");

        users.MapPut("/{id:guid}", UpdateMemberAsync)
            .WithSummary("Update company membership roles, stores, status, job title, and commission");
        users.MapGet("/{id:guid}/revisions", GetMemberRevisionsAsync)
            .WithSummary("List audit revisions for a company membership");
        users.MapPost("/{id:guid}/reset-mfa", ResetMemberMfaAsync)
            .WithSummary("Disable MFA for a company member (owner only)");
        users.MapPost("/{id:guid}/enable-social-login", EnableMemberSocialLoginAsync)
            .WithSummary("Re-enable social login for a company member (owner only)");
        users.MapPost("/{id:guid}/disable-social-login", DisableMemberSocialLoginAsync)
            .WithSummary("Disable social login and unlink providers for a company member (owner only)");
    }

    // -------------------------------------------------------------------------
    // Invitations
    // -------------------------------------------------------------------------

    private static async Task<IResult> ListInvitationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        var now = DateTimeOffset.UtcNow;

        var items = await db.GlobalAsync(async (conn, ct2) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
                from public.invitation
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1
                order by created_at desc, id desc
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(ct2);
            while (await r.ReadAsync(ct2))
            {
                var row = ReadInvitationRow(r);
                arr.Add((JsonNode)ToInvitationJson(row, now));
            }
            return arr;
        }, ct);

        return AuthParitySupport.JsonResult(items);
    }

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
        var tenantId = caller.CompanyId;

        InvitationRow created;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var roles = await ValidateRolesAsync(tx.Connection, tx.Transaction, tenantId, roleIds!, "roleIds", ct);
            if (roles.Any(r => r.Code == PermissionCatalog.OwnerRole) && !caller.Access.Owner)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.");

            RequireRoleSubset(caller, roles);

            var stores = await ValidateStoresAsync(tx.Connection, tx.Transaction, tenantId, storeIds, "storeIds", ct);

            bool alreadyMember;
            await using (var mCmd = tx.CreateCommand("""
                select exists (
                    select 1 from public.user_company c
                    join public.custom_user u on u.id = c.user_id
                    where c.tenant_id = public.core_tenant($1) and c.company_uuid = public.core_company($1) and c.company_id = $1 and u.email = $2
                )
                """))
            {
                mCmd.Parameters.AddWithValue(tenantId);
                mCmd.Parameters.AddWithValue(email);
                alreadyMember = (bool)(await mCmd.ExecuteScalarAsync(ct))!;
            }
            if (alreadyMember)
                throw ProblemException.Conflict("duplicate", "Este e-mail já faz parte da empresa.");

            bool pendingExists;
            await using (var pCmd = tx.CreateCommand("""
                select exists (
                    select 1 from public.invitation
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and email = $2 and status = 'pending' and expires_at > $3
                )
                """))
            {
                pCmd.Parameters.AddWithValue(tenantId);
                pCmd.Parameters.AddWithValue(email);
                pCmd.Parameters.AddWithValue(tx.Now);
                pendingExists = (bool)(await pCmd.ExecuteScalarAsync(ct))!;
            }
            if (pendingExists)
                throw ProblemException.Conflict("duplicate", "Já existe um convite pendente para este e-mail.");

            // Expire any stale pending invitation for this email (unique pending index per company + email)
            await using (var expCmd = tx.CreateCommand("""
                update public.invitation
                set status = 'expired'
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and email = $2 and status = 'pending'
                """))
            {
                expCmd.Parameters.AddWithValue(tenantId);
                expCmd.Parameters.AddWithValue(email);
                await expCmd.ExecuteNonQueryAsync(ct);
            }

            var invitationId = Guid.CreateVersion7();
            var plainToken = PasswordHasher.GenerateOpaqueToken();
            var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
            var expiresAt = tx.Now.AddHours(settings.InviteTtlHours);
            var roleIdArray = roles.Select(r => r.Id).ToArray();
            var storeIdArray = stores.ToArray();

            await using (var insCmd = tx.CreateCommand("""
                insert into public.invitation (id, company_id, email, name, role_ids, store_ids, token_hash, status, expires_at, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, $7, 'pending', $8, $9, $10)
                """))
            {
                insCmd.Parameters.AddWithValue(invitationId);
                insCmd.Parameters.AddWithValue(tenantId);
                insCmd.Parameters.AddWithValue(email);
                insCmd.Parameters.AddWithValue((object?)rawName ?? DBNull.Value);
                insCmd.Parameters.AddWithValue(roleIdArray);
                insCmd.Parameters.AddWithValue(storeIdArray);
                insCmd.Parameters.AddWithValue(tokenHash);
                insCmd.Parameters.AddWithValue(expiresAt);
                insCmd.Parameters.AddWithValue(tx.Now);
                insCmd.Parameters.AddWithValue(caller.UserId);
                await insCmd.ExecuteNonQueryAsync(ct);
            }

            await EnqueueInviteEmailAsync(tx, settings, tenantId, email, rawName, plainToken, ct);
            await AuthParitySupport.CheckSubscriptionUsersAsync(tx, tenantId, ct);
            await tx.CommitAsync(ct);

            created = new InvitationRow(
                invitationId, email, rawName, roleIdArray, storeIdArray, "pending", expiresAt, tx.Now, null);
        }

        return AuthParitySupport.JsonResult(ToInvitationJson(created, DateTimeOffset.UtcNow), StatusCodes.Status201Created);
    }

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

            await using (var upd = tx.CreateCommand("update public.invitation set status = 'revoked' where id = $1"))
            {
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
            }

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
        var tenantId = caller.CompanyId;

        InvitationRow updated;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var inv = await LockInvitationAsync(tx, tenantId, id, ct)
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
            var plainToken = PasswordHasher.GenerateOpaqueToken();
            var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
            var expiresAt = tx.Now.AddHours(settings.InviteTtlHours);

            await using (var upd = tx.CreateCommand("""
                update public.invitation
                set token_hash = $1, expires_at = $2, status = 'pending'
                where id = $3
                """))
            {
                upd.Parameters.AddWithValue(tokenHash);
                upd.Parameters.AddWithValue(expiresAt);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await EnqueueInviteEmailAsync(tx, settings, tenantId, inv.Email, inv.Name, plainToken, ct);

            if (wasExpired)
                await AuthParitySupport.CheckSubscriptionUsersAsync(tx, tenantId, ct);

            await tx.CommitAsync(ct);
            updated = inv with { Status = "pending", ExpiresAt = expiresAt };
        }

        return AuthParitySupport.JsonResult(ToInvitationJson(updated, DateTimeOffset.UtcNow));
    }

    // -------------------------------------------------------------------------
    // Members Management
    // -------------------------------------------------------------------------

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

        var tenantId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx.Connection, tx.Transaction, tenantId, id, ct)
                ?? throw ProblemException.NotFound();

            var beforeSnapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores);

            var roles = await ValidateRolesAsync(tx.Connection, tx.Transaction, tenantId, roleIds!, "roleIds", ct);
            var hadOwnerRole = member.Roles.Any(r => r.Code == PermissionCatalog.OwnerRole);
            var ownerAfter = roles.Any(r => r.Code == PermissionCatalog.OwnerRole);

            if (!caller.Access.Owner && hadOwnerRole)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode alterar um proprietário.");
            if (hadOwnerRole != ownerAfter && !caller.Access.Owner)
                throw ProblemException.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.");

            RequireRoleSubset(caller, roles);

            var stores = await ValidateStoresAsync(tx.Connection, tx.Transaction, tenantId, storeIds, "storeIds", ct);
            if (defaultStoreId.HasValue)
            {
                var foundDefault = await ExistingStoreIdsAsync(tx.Connection, tx.Transaction, tenantId, [defaultStoreId.Value], ct);
                if (foundDefault.Count == 0)
                    throw ProblemException.InvalidReference("defaultStoreId");
            }

            var newStatus = status ?? member.Status;
            var wasActive = member.Status == "active";
            if (hadOwnerRole && wasActive && !(ownerAfter && newStatus == "active"))
                await RequireOtherActiveOwnerAsync(tx.Connection, tx.Transaction, tenantId, ct);

            var roundedCommission = Math.Round(commissionPercent ?? 0m, 4, MidpointRounding.ToEven);

            await using (var upd = tx.CreateCommand("""
                update membership
                set status = $1,
                    job_title = $2,
                    default_store_id = $3,
                    commission_percent = $4,
                    updated_at = $5,
                    updated_by = $6
                where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and id = $8
                """))
            {
                upd.Parameters.AddWithValue(newStatus);
                upd.Parameters.AddWithValue((object?)jobTitle ?? DBNull.Value);
                upd.Parameters.AddWithValue(defaultStoreId.HasValue ? (object)defaultStoreId.Value : DBNull.Value);
                upd.Parameters.AddWithValue(roundedCommission);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(caller.UserId);
                upd.Parameters.AddWithValue(tenantId);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            var newRoleIds = roles.Select(r => r.Id).Distinct().ToArray();
            var newStoreIds = stores.Distinct().ToArray();

            await using (var delRoles = tx.CreateCommand(
                "delete from membership_role where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and membership_id = $2 and role_id <> all($3)"))
            {
                delRoles.Parameters.AddWithValue(tenantId);
                delRoles.Parameters.AddWithValue(id);
                delRoles.Parameters.AddWithValue(newRoleIds);
                await delRoles.ExecuteNonQueryAsync(ct);
            }

            if (newRoleIds.Length > 0)
            {
                await using var insRoles = tx.CreateCommand("""
                    insert into membership_role (company_uuid, membership_id, role_id)
                    select public.core_company($1), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """);
                insRoles.Parameters.AddWithValue(tenantId);
                insRoles.Parameters.AddWithValue(id);
                insRoles.Parameters.AddWithValue(newRoleIds);
                await insRoles.ExecuteNonQueryAsync(ct);
            }

            await using (var delStores = tx.CreateCommand(
                "delete from membership_store where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and membership_id = $2 and store_id <> all($3)"))
            {
                delStores.Parameters.AddWithValue(tenantId);
                delStores.Parameters.AddWithValue(id);
                delStores.Parameters.AddWithValue(newStoreIds);
                await delStores.ExecuteNonQueryAsync(ct);
            }

            if (newStoreIds.Length > 0)
            {
                await using var insStores = tx.CreateCommand("""
                    insert into membership_store (company_uuid, membership_id, store_id)
                    select public.core_company($1), $2, unnest($3::uuid[])
                    on conflict do nothing
                    """);
                insStores.Parameters.AddWithValue(tenantId);
                insStores.Parameters.AddWithValue(id);
                insStores.Parameters.AddWithValue(newStoreIds);
                await insStores.ExecuteNonQueryAsync(ct);
            }

            await using (var ucCmd = tx.CreateCommand("""
                insert into public.user_company (membership_id, user_id, company_id, status, roles)
                values ($1, $2, $3, $4, $5)
                on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles
                """))
            {
                ucCmd.Parameters.AddWithValue(id);
                ucCmd.Parameters.AddWithValue(member.UserId);
                ucCmd.Parameters.AddWithValue(tenantId);
                ucCmd.Parameters.AddWithValue(newStatus);
                ucCmd.Parameters.AddWithValue(roles.Select(r => r.Code).ToArray());
                await ucCmd.ExecuteNonQueryAsync(ct);
            }

            var roleRefs = roles.Select(r => (r.Id, r.Code, r.Name)).ToList();
            var afterSnapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, newStatus, member.IsOwner, jobTitle,
                roundedCommission, defaultStoreId, member.JoinedAt,
                roleRefs, stores);

            if (!string.Equals(afterSnapshot, beforeSnapshot, StringComparison.Ordinal))
                await tx.AuditAsync("Membership", id, AuditRevType.Update, afterSnapshot, ct);

            if (newStatus != "active")
            {
                await using var rev = tx.CreateCommand("""
                    update public.refresh_token
                    set revoked_at = $1
                    where user_id = $2 and tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and company_id = $3 and revoked_at is null
                    """);
                rev.Parameters.AddWithValue(tx.Now);
                rev.Parameters.AddWithValue(member.UserId);
                rev.Parameters.AddWithValue(tenantId);
                await rev.ExecuteNonQueryAsync(ct);
            }
            else if (!wasActive)
            {
                await AuthParitySupport.CheckSubscriptionUsersAsync(tx, tenantId, ct);
            }

            await tx.CommitAsync(ct);
        }

        var view = await LoadMemberViewJsonAsync(db, tenantId, id, ct);
        return AuthParitySupport.JsonResult(view);
    }

    private static async Task<IResult> GetMemberRevisionsAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.audit", ct);

        var revisions = await db.ReadAsync(caller.CompanyId, async (conn, ct2) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select ar.revision_id, ar.rev_type, rev."timestamp", rev.user_id, ar.data
                from public.audit_record ar
                join public.audit_revision rev on rev.company_uuid = ar.company_uuid and rev.id = ar.revision_id
                where ar.tenant_id = public.core_tenant($1) and ar.company_uuid = public.core_company($1) and ar.entity_type = 'Membership' and ar.entity_id = $2
                order by ar.revision_id asc
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);

            var arr = new JsonArray();
            await using (var r = await cmd.ExecuteReaderAsync(ct2))
            {
                while (await r.ReadAsync(ct2))
                {
                    var revType = r.GetInt16(1) switch
                    {
                        0 => "create",
                        1 => "update",
                        2 => "delete",
                        _ => "unknown"
                    };

                    arr.Add((JsonNode)new JsonObject
                    {
                        ["revision"] = r.GetInt64(0),
                        ["timestamp"] = AuthParitySupport.FormatInstant(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2))),
                        ["userId"] = r.IsDBNull(3) ? null : r.GetGuid(3).ToString(),
                        ["type"] = revType,
                        ["data"] = JsonNode.Parse(r.GetString(4))
                    });
                }
            }
            if (arr.Count == 0)
            {
                await using var existsCmd = new NpgsqlCommand("select exists (select 1 from membership where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2)", conn);
                existsCmd.Parameters.AddWithValue(caller.CompanyId);
                existsCmd.Parameters.AddWithValue(id);
                if (!(bool)(await existsCmd.ExecuteScalarAsync(ct2))!)
                    throw ProblemException.NotFound();
            }
            return arr;
        }, ct);

        return AuthParitySupport.JsonResult(revisions);
    }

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

        var tenantId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx.Connection, tx.Transaction, tenantId, id, ct)
                ?? throw ProblemException.NotFound();

            if (member.Status != "active")
                throw ProblemException.Conflict("membership_inactive", "Só para um usuário ativo na empresa.");
            if (member.UserId == caller.UserId)
                throw ProblemException.Conflict("self", "Para desativar o seu segundo fator, use Minha conta > Segurança.");

            if (await IsActiveInOtherCompanyAsync(tx, member.UserId, tenantId, ct))
            {
                throw ProblemException.Forbidden(
                    "multi_company_user",
                    "Este usuário pertence a mais de uma empresa; o segundo fator só pode ser redefinido pelo próprio usuário ou pelo suporte da plataforma.");
            }

            string targetName;
            string targetEmail;
            bool mfaEnabled;
            await using (var uCmd = tx.CreateCommand(
                "select name, email, (totp_enabled_at is not null)::boolean from public.custom_user where id = $1 for update"))
            {
                uCmd.Parameters.AddWithValue(member.UserId);
                await using var r = await uCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();
                targetName = r.GetString(0);
                targetEmail = r.GetString(1);
                mfaEnabled = r.GetBoolean(2);
            }

            if (!mfaEnabled)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.");

            await using (var upd = tx.CreateCommand("""
                update public.custom_user
                set totp_secret = null,
                    totp_enabled_at = null,
                    totp_last_step = 0,
                    totp_recovery_codes = '{}',
                    updated_at = $1
                where id = $2
                """))
            {
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(member.UserId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await using (var rev = tx.CreateCommand(
                "update public.refresh_token set revoked_at = $1 where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and user_id = $2 and revoked_at is null"))
            {
                rev.Parameters.AddWithValue(tx.Now);
                rev.Parameters.AddWithValue(member.UserId);
                rev.Parameters.AddWithValue(caller.CompanyId);
                await rev.ExecuteNonQueryAsync(ct);
            }

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores,
                extraTimestampField: "mfaResetAt", extraTimestampValue: tx.Now);
            await tx.AuditAsync("Membership", member.Id, AuditRevType.Update, snapshot, ct);

            var (ownerName, tradeName) = await GetOwnerAndCompanyNamesAsync(tx, caller.UserId, tenantId, ct);
            await AuthParitySupport.EnqueueEmailAsync(tx, tenantId, targetEmail, "mfa_disabled", new JsonObject
            {
                ["name"] = targetName,
                ["by"] = $"{ownerName}, proprietário de {tradeName}",
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        var view = await LoadMemberViewJsonAsync(db, tenantId, id, ct);
        return AuthParitySupport.JsonResult(view);
    }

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

        var tenantId = caller.CompanyId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var member = await LockMembershipAsync(tx.Connection, tx.Transaction, tenantId, id, ct)
                ?? throw ProblemException.NotFound();

            if (member.Status != "active")
                throw ProblemException.Conflict("membership_inactive", "Só para um usuário ativo na empresa.");

            string targetName;
            string targetEmail;
            DateTimeOffset? disabledAt;
            string? disabledBy;

            if (enable && await IsActiveInOtherCompanyAsync(tx, member.UserId, tenantId, ct))
            {
                throw ProblemException.Forbidden(
                    "multi_company_user",
                    "Este usuário pertence a mais de uma empresa; o login com Google e Apple só pode ser reativado pelo suporte da plataforma.");
            }

            await using (var uCmd = tx.CreateCommand("""
                select name, email, social_login_disabled_at, social_login_disabled_by
                from public.custom_user
                where id = $1
                for update
                """))
            {
                uCmd.Parameters.AddWithValue(member.UserId);
                await using var r = await uCmd.ExecuteReaderAsync(ct);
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

                await using var upd = tx.CreateCommand("""
                    update public.custom_user
                    set social_login_disabled_at = null,
                        social_login_disabled_by = null,
                        updated_at = $1
                    where id = $2
                    """);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(member.UserId);
                await upd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                if (disabledAt.HasValue)
                    throw ProblemException.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.");

                await using (var upd = tx.CreateCommand("""
                    update public.custom_user
                    set social_login_disabled_at = $1,
                        social_login_disabled_by = 'owner',
                        updated_at = $1
                    where id = $2
                    """))
                {
                    upd.Parameters.AddWithValue(tx.Now);
                    upd.Parameters.AddWithValue(member.UserId);
                    await upd.ExecuteNonQueryAsync(ct);
                }

                await using (var delId = tx.CreateCommand("delete from public.user_identity where user_id = $1"))
                {
                    delId.Parameters.AddWithValue(member.UserId);
                    await delId.ExecuteNonQueryAsync(ct);
                }

                Guid? keepFamilyId = member.UserId == caller.UserId ? caller.SessionId : null;
                await using (var rev = tx.CreateCommand("""
                    update public.refresh_token
                    set revoked_at = $1
                    where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and user_id = $2 and revoked_at is null and family_id is distinct from $3
                    """))
                {
                    rev.Parameters.AddWithValue(tx.Now);
                    rev.Parameters.AddWithValue(member.UserId);
                    rev.Parameters.AddWithValue(keepFamilyId.HasValue ? (object)keepFamilyId.Value : DBNull.Value);
                    rev.Parameters.AddWithValue(caller.CompanyId);
                    await rev.ExecuteNonQueryAsync(ct);
                }
            }

            var snapshot = AuthParitySupport.BuildMembershipSnapshot(
                member.Id, member.UserId, member.Status, member.IsOwner, member.JobTitle,
                member.CommissionPercent, member.DefaultStoreId, member.JoinedAt,
                member.Roles, member.Stores,
                extraTimestampField: enable ? "socialLoginEnabledAt" : "socialLoginDisabledAt",
                extraTimestampValue: tx.Now);
            await tx.AuditAsync("Membership", member.Id, AuditRevType.Update, snapshot, ct);

            var (ownerName, tradeName) = await GetOwnerAndCompanyNamesAsync(tx, caller.UserId, tenantId, ct);
            await AuthParitySupport.EnqueueEmailAsync(
                tx,
                tenantId,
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

        var view = await LoadMemberViewJsonAsync(db, tenantId, id, ct);
        return AuthParitySupport.JsonResult(view);
    }

    // -------------------------------------------------------------------------
    // Internal Helpers
    // -------------------------------------------------------------------------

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

    private sealed record RoleWithPermissions(Guid Id, string Code, string Name, string[] PermissionCodes);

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

    private static InvitationRow ReadInvitationRow(NpgsqlDataReader r) => new(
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
        await using var cmd = tx.CreateCommand("""
            select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
            from public.invitation
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and company_id = $1 and id = $2
            for update
            """);
        cmd.Parameters.AddWithValue(companyId);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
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
        await using (var cmd = tx.CreateCommand("select trade_name from public.company where id = $1"))
        {
            cmd.Parameters.AddWithValue(companyId);
            tradeName = (await cmd.ExecuteScalarAsync(ct) as string) ?? string.Empty;
        }

        await AuthParitySupport.EnqueueEmailAsync(tx, companyId, email, "invite", new JsonObject
        {
            ["name"] = name ?? string.Empty,
            ["company"] = tradeName,
            ["link"] = settings.WebUrl + "/auth/accept-invite?token=" + plainToken,
            ["hours"] = settings.InviteTtlHours.ToString(CultureInfo.InvariantCulture)
        }, ct);
    }

    private static async Task<List<RoleWithPermissions>> ValidateRolesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        IReadOnlyCollection<Guid> ids,
        string field,
        CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            return [];

        var found = new List<RoleWithPermissions>(distinct.Length);
        await using var cmd = new NpgsqlCommand("""
            select id, code, name, permission_codes
            from active_role
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
            order by code
            """, conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(distinct);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            found.Add(new RoleWithPermissions(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? [] : r.GetFieldValue<string[]>(3)));
        }

        if (found.Count != distinct.Length)
            throw ProblemException.InvalidReference(field);

        return found;
    }

    private static void RequireRoleSubset(CallerContext caller, IReadOnlyCollection<RoleWithPermissions> roles)
    {
        if (caller.Access.Owner || roles.Count == 0)
            return;

        foreach (var role in roles)
        {
            foreach (var code in role.PermissionCodes)
            {
                if (!caller.Can(code))
                    throw ProblemException.Forbidden("forbidden", "Você não pode atribuir perfis com permissões que não possui.");
            }
        }
    }

    private static async Task<List<Guid>> ValidateStoresAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        IReadOnlyCollection<Guid> ids,
        string field,
        CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            return [];

        var found = await ExistingStoreIdsAsync(conn, tx, tenantId, distinct, ct);
        if (found.Count != distinct.Length)
            throw ProblemException.InvalidReference(field);

        return found;
    }

    private static async Task<List<Guid>> ExistingStoreIdsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        Guid[] distinctIds,
        CancellationToken ct)
    {
        var found = new List<Guid>(distinctIds.Length);
        await using var cmd = new NpgsqlCommand("""
            select id
            from active_store
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
            order by id
            """, conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(distinctIds);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found.Add(r.GetGuid(0));
        return found;
    }

    private static async Task RequireOtherActiveOwnerAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select count(*)
            from membership m
            where m.tenant_id = public.core_tenant($1) and m.company_uuid = public.core_company($1)
              and m.status = 'active'
              and exists (
                  select 1 from membership_role mr
                  join active_role r on r.company_uuid = mr.company_uuid and r.id = mr.role_id
                  where mr.company_uuid = m.company_uuid and mr.membership_id = m.id and r.code = $2
              )
            """, conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(PermissionCatalog.OwnerRole);
        var owners = (long)(await cmd.ExecuteScalarAsync(ct))!;
        if (owners <= 1)
            throw ProblemException.Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.");
    }

    private static async Task<bool> IsActiveInOtherCompanyAsync(
        DbWriteTx tx, Guid userId, string tenantId, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select exists (
                select 1 from public.user_company
                where user_id = $1 and company_id <> $2 and status = 'active'
            )
            """);
        cmd.Parameters.AddWithValue(userId);
        cmd.Parameters.AddWithValue(tenantId);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<(string OwnerName, string TradeName)> GetOwnerAndCompanyNamesAsync(
        DbWriteTx tx, Guid ownerId, string tenantId, CancellationToken ct)
    {
        string ownerName;
        await using (var oCmd = tx.CreateCommand("select name from public.custom_user where id = $1"))
        {
            oCmd.Parameters.AddWithValue(ownerId);
            ownerName = (await oCmd.ExecuteScalarAsync(ct) as string) ?? string.Empty;
        }

        string tradeName;
        await using (var cCmd = tx.CreateCommand("select trade_name from public.company where id = $1"))
        {
            cCmd.Parameters.AddWithValue(tenantId);
            tradeName = (await cCmd.ExecuteScalarAsync(ct) as string) ?? string.Empty;
        }

        return (ownerName, tradeName);
    }

    private static async Task<LockedMembership?> LockMembershipAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string tenantId,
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

        await using (var cmd = new NpgsqlCommand("""
            select user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
            from membership
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
            for update
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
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
        await using (var rCmd = new NpgsqlCommand("""
            select r.id, r.code, r.name
            from membership_role mr
            join active_role r on r.company_uuid = mr.company_uuid and r.id = mr.role_id
            where mr.tenant_id = public.core_tenant($1) and mr.company_uuid = public.core_company($1) and mr.membership_id = $2
            order by r.code
            """, conn, tx))
        {
            rCmd.Parameters.AddWithValue(tenantId);
            rCmd.Parameters.AddWithValue(id);
            await using var rr = await rCmd.ExecuteReaderAsync(ct);
            while (await rr.ReadAsync(ct))
                roles.Add((rr.GetGuid(0), rr.GetString(1), rr.GetString(2)));
        }

        var stores = new List<Guid>();
        await using (var sCmd = new NpgsqlCommand("""
            select store_id
            from membership_store
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and membership_id = $2
            order by store_id
            """, conn, tx))
        {
            sCmd.Parameters.AddWithValue(tenantId);
            sCmd.Parameters.AddWithValue(id);
            await using var sr = await sCmd.ExecuteReaderAsync(ct);
            while (await sr.ReadAsync(ct))
                stores.Add(sr.GetGuid(0));
        }

        return new LockedMembership(id, userId, status, isOwner, jobTitle, commissionPercent, defaultStoreId, joinedAt, roles, stores);
    }

    private static async Task<JsonObject> LoadMemberViewJsonAsync(DbSession db, string tenantId, Guid membershipId, CancellationToken ct)
    {
        return await db.ReadAsync(tenantId, async (conn, ct2) =>
        {
            Guid userId;
            string status;
            bool isOwner;
            string? jobTitle;
            decimal commissionPercent;
            Guid? defaultStoreId;
            DateTimeOffset joinedAt;
            JsonObject? userJson = null;

            await using (var cmd = new NpgsqlCommand("""
                select m.user_id, m.status, m.is_owner, m.job_title, m.commission_percent, m.default_store_id, m.joined_at,
                       u.name, u.email, (u.totp_enabled_at is not null)::boolean, (u.social_login_disabled_at is null)::boolean
                from membership m
                left join public.custom_user u on u.id = m.user_id
                where m.tenant_id = public.core_tenant($1) and m.company_uuid = public.core_company($1) and m.id = $2
                """, conn))
            {
                cmd.Parameters.AddWithValue(tenantId);
                cmd.Parameters.AddWithValue(membershipId);
                await using var r = await cmd.ExecuteReaderAsync(ct2);
                if (!await r.ReadAsync(ct2))
                    throw ProblemException.NotFound();

                userId = r.GetGuid(0);
                status = r.GetString(1);
                isOwner = r.GetBoolean(2);
                jobTitle = r.IsDBNull(3) ? null : r.GetString(3);
                commissionPercent = r.GetDecimal(4);
                defaultStoreId = r.IsDBNull(5) ? null : r.GetGuid(5);
                joinedAt = r.GetFieldValue<DateTimeOffset>(6);

                if (!r.IsDBNull(7))
                {
                    userJson = new JsonObject
                    {
                        ["id"] = userId.ToString(),
                        ["name"] = r.GetString(7),
                        ["email"] = r.GetString(8),
                        ["mfaEnabled"] = r.GetBoolean(9),
                        ["socialLoginEnabled"] = r.GetBoolean(10)
                    };
                }
            }

            if (userJson is not null)
            {
                var providerSet = new HashSet<string>(StringComparer.Ordinal);
                await using var pCmd = new NpgsqlCommand(
                    "select provider from public.user_identity where user_id = $1", conn);
                pCmd.Parameters.AddWithValue(userId);
                await using var pr = await pCmd.ExecuteReaderAsync(ct2);
                while (await pr.ReadAsync(ct2))
                    providerSet.Add(pr.GetString(0));

                var orderedProviders = new List<string>(2);
                if (providerSet.Contains("google")) orderedProviders.Add("google");
                if (providerSet.Contains("apple")) orderedProviders.Add("apple");
                userJson["socialProviders"] = AuthParitySupport.ToJsonArray(orderedProviders);
            }

            var rolesArr = new JsonArray();
            await using (var rCmd = new NpgsqlCommand("""
                select r.id, r.code, r.name
                from membership_role mr
                join active_role r on r.company_uuid = mr.company_uuid and r.id = mr.role_id
                where mr.tenant_id = public.core_tenant($1) and mr.company_uuid = public.core_company($1) and mr.membership_id = $2
                order by r.code
                """, conn))
            {
                rCmd.Parameters.AddWithValue(tenantId);
                rCmd.Parameters.AddWithValue(membershipId);
                await using var rr = await rCmd.ExecuteReaderAsync(ct2);
                while (await rr.ReadAsync(ct2))
                {
                    rolesArr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = rr.GetGuid(0).ToString(),
                        ["code"] = rr.GetString(1),
                        ["name"] = rr.GetString(2)
                    });
                }
            }

            var storesArr = new JsonArray();
            await using (var sCmd = new NpgsqlCommand("""
                select store_id
                from membership_store
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and membership_id = $2
                order by store_id
                """, conn))
            {
                sCmd.Parameters.AddWithValue(tenantId);
                sCmd.Parameters.AddWithValue(membershipId);
                await using var sr = await sCmd.ExecuteReaderAsync(ct2);
                while (await sr.ReadAsync(ct2))
                    storesArr.Add((JsonNode)JsonValue.Create(sr.GetGuid(0).ToString())!);
            }

            return new JsonObject
            {
                ["id"] = membershipId.ToString(),
                ["user"] = userJson,
                ["roles"] = rolesArr,
                ["storeIds"] = storesArr,
                ["status"] = status,
                ["isOwner"] = isOwner,
                ["jobTitle"] = jobTitle,
                ["commissionPercent"] = Math.Round(commissionPercent, 4, MidpointRounding.ToEven).ToString("F4", CultureInfo.InvariantCulture),
                ["defaultStoreId"] = defaultStoreId?.ToString(),
                ["joinedAt"] = AuthParitySupport.FormatInstant(joinedAt)
            };
        }, ct);
    }
}
