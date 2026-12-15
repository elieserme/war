using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Approval;

// The manager's approval of a discount (04 §11.1). The seller, signed in, asks a manager to
// type their e-mail and password on the seller's screen; POST /v1/auth/verify-approval checks
// them and answers a token of 5 minutes (JwtTokens.IssueApproval) that the sale sends as
// approvalToken, recording the manager in approvedDiscountBy.
//
// A refusal is 403 approval_denied, never a 401: the seller's own session is fine. Wrong
// passwords count against the manager's account like a signin (MaxFailedLogins locks it), so
// the screen of a seller is no way to guess a manager's password.

[BodyName("request")]
public sealed class ApprovalRequest
{
    public string? Email { get; init; }
    public string? Password { get; init; }
}

public sealed class ApprovalRequestValidator : Validator<ApprovalRequest>
{
    public ApprovalRequestValidator()
    {
        RuleFor(r => r.Email).NotBlank();
        RuleFor(r => r.Password).NotBlank();
    }
}

public sealed record ApprovalResponse(string ApprovalToken, Guid ApprovedBy, string ApproverName, DateTime ExpiresAt);

/// <summary>POST /v1/auth/verify-approval</summary>
public sealed class VerifyApprovalEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, Passwords passwords,
    JwtTokens jwt, AccessCache accesses) : Endpoint<ApprovalRequest, ApprovalResponse>
{
    private static ProblemException Denied() => Problem.Forbidden("approval_denied",
        "E-mail ou senha do aprovador inválidos, ou ele não pode aprovar descontos nesta empresa.").ToException();

    public override void Configure()
    {
        Post("/v1/auth/verify-approval");
    }

    public override async Task HandleAsync(ApprovalRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var tenant = caller.Company();
        if (!caller.Access.Active)
        {
            throw AuthProblems.Inactive();
        }
        var password = request.Password!;
        var email = RuleExtensions.NormalizeEmail(request.Email!);
        var now = Clock.Now();
        var found = await db.CustomUsers.AsNoTracking().Where(u => u.Email == email)
            .Select(u => new { u.Id, u.PasswordHash, u.LockedUntil }).FirstOrDefaultAsync(ct);
        if (found is null || found.LockedUntil > now)
        {
            await passwords.MatchDummy(password);
            throw Denied();
        }
        var matches = await passwords.Matches(password, found.PasswordHash);
        string name;
        await using (var write = await writes.BeginGlobal(found.Id, ct))
        {
            var user = await RefreshTokens.LockUser(db, found.Id, ct);
            if (!matches)
            {
                user.FailedLoginCount++;
                if (user.FailedLoginCount >= Mfa.SecondFactor.MaxFailedLogins)
                {
                    user.FailedLoginCount = 0;
                    user.LockedUntil = now.AddMinutes(15);
                    SecurityLog.Event(HttpContext, "account_locked", "userId", user.Id);
                }
                await write.Commit(ct);
                throw Denied();
            }
            if (user.BlockedAt is not null)
            {
                throw Denied();
            }
            // The manager must be an active member of the company with the permission
            var membership = await db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenant && m.UserId == user.Id)
                .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
            if (membership is not { } id)
            {
                throw Denied();
            }
            var access = await accesses.Load(tenant, id);
            if (!access.Active || !(access.Owner || access.Permissions.Contains("sales.discount_override")))
            {
                throw Denied();
            }
            name = user.Name;
            await write.Commit(ct);
        }
        var (token, expires) = jwt.IssueApproval(found.Id, caller.UserId, tenant, now);
        await Send.OkAsync(new ApprovalResponse(token, found.Id, name, expires), ct);
    }
}
