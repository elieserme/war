using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.Invitations;

/// <summary>
/// POST /v1/auth/invitations/{token}/accept: the user (new, or the one of the e-mail) joins
/// the company with the roles and stores of the invitation that still exist, and gets its
/// tokens there
/// </summary>
public sealed class AcceptInvitationEndpoint(AppDbContext db, Writes writes, Authenticator authenticator,
    Common.Security.Passwords passwords, AuditTrail trail, AccessCache accesses, TokenIssuer issuer, Common.Security.JwtTokens jwt)
    : Endpoint<AcceptInvitationRequest, AuthResponse>
{
    public override void Configure()
    {
        Post("/v1/auth/invitations/{token}/accept");
    }

    public override async Task HandleAsync(AcceptInvitationRequest request, CancellationToken ct)
    {
        var caller = await authenticator.MaybeCaller();
        var invitation = await PendingInvitations.Of(db, Route<string>("token", isRequired: false), ct);
        var sql = db.Sql;
        var existing = await sql.First<CustomUser>($"t.email = {invitation.Email}", ct: ct);
        Guid userId;
        string? newHash = null;
        if (existing is null)
        {
            var errors = new FieldErrors();
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                errors.Add("name", "Informe o nome.");
            }
            foreach (var message in Common.Security.Passwords.PolicyErrors(request.Password, invitation.Email))
            {
                errors.Add("password", message);
            }
            errors.ThrowIfAny();
            userId = Ids.New();
            newHash = await passwords.Hash(request.Password!);
        }
        else
        {
            if (caller?.UserId != existing.Id
                && (request.Password is null || !await passwords.Matches(request.Password, existing.PasswordHash)))
            {
                throw AuthProblems.InvalidCredentials();
            }
            if (await sql.Exists<UserCompany>($"t.user_id = {existing.Id} and t.company_id = {invitation.CompanyId}", ct))
            {
                throw Problem.Conflict("duplicate", "Você já faz parte desta empresa.").ToException();
            }
            userId = existing.Id;
        }
        await using (var write = await writes.Begin(invitation.CompanyId, caller?.UserId ?? Guid.Empty, ct))
        {
            var now = Clock.Now();
            if (newHash is not null)
            {
                await sql.Insert(new CustomUser
                {
                    Id = userId, Name = request.Name!.Trim(), Email = invitation.Email, PasswordHash = newHash,
                }, ct);
            }
            var row = (await sql.List<Invitation>(sql.From<Invitation>($"t.id = {invitation.Id}").Push(" for update"), ct)).Single();
            if (row.Status != "pending")
            {
                throw Problem.NotFound().ToException();
            }
            row.Status = "accepted";
            row.AcceptedAt = now;
            row.AcceptedUserId = userId;
            await sql.Update(row, ct);
            var roles = (await sql.List<Role>($"t.id = any({invitation.RoleIds.ToArray()})", ct: ct))
                .Select(r => new RoleRef(r.Id, r.Code, r.Name)).ToList();
            var stores = (await sql.List<Store>($"t.id = any({invitation.StoreIds.ToArray()})", ct: ct)).Select(s => s.Id).ToList();
            await Memberships.Create(db, trail, userId, roles, stores, owner: false);
            // The invitation counted already; a plan changed since may no longer fit it
            await Billing.Subscriptions.CheckUsers(db, invitation.CompanyId, ct);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        // Accepted with the password by a user with the second factor: the code comes next
        if (existing is not null && caller?.UserId != existing.Id && existing.TotpEnabledAt is not null)
        {
            await Send.ResultAsync(Common.Json.JsonConventions.Result(Mfa.SecondFactor.Challenge(jwt, userId, invitation.CompanyId)));
            return;
        }
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(userId, ct))
        {
            var user = (await sql.Find<CustomUser>(userId, ct))!;
            (response, _) = await issuer.Issue(db, user, invitation.CompanyId, null, ClientInfo.Of(HttpContext), ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}
