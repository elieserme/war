using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.SignIn;

/// <summary>
/// POST /v1/auth/signin: the tokens of the user in the asked company, else the last one used,
/// else the first by trade name. Five wrong passwords lock the account for 15 minutes; an
/// unknown e-mail costs the time of a password check, so the answer does not tell it apart.
/// </summary>
public sealed class SignInEndpoint(AppDbContext db, Writes writes, Passwords passwords, TokenIssuer issuer, JwtTokens jwt)
    : Endpoint<SignInRequest, AuthResponse>
{
    private const int MaxFailedLogins = 5;

    public override void Configure()
    {
        Post("/v1/auth/signin");
    }

    public override async Task HandleAsync(SignInRequest request, CancellationToken ct)
    {
        var password = request.Password!;
        var email = RuleExtensions.NormalizeEmail(request.Email!);
        var now = Clock.Now();
        var sql = db.Sql;
        var found = (await sql.Rows($"select id, password_hash, locked_until from custom_user where email = {email}",
            r => (Id: r.GetGuid(0), PasswordHash: r.GetString(1), LockedUntil: r.IsDBNull(2) ? (DateTime?)null : r.GetDateTime(2)), ct))
            .Cast<(Guid Id, string PasswordHash, DateTime? LockedUntil)?>().FirstOrDefault();
        if (found is not { } f)
        {
            await passwords.MatchDummy(password);
            throw AuthProblems.InvalidCredentials();
        }
        if (f.LockedUntil > now)
        {
            throw Problem.Unauthorized("account_locked",
                "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.").ToException();
        }
        var matches = await passwords.Matches(password, f.PasswordHash);
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(f.Id, ct))
        {
            var user = await RefreshTokens.LockUser(sql, f.Id, ct);
            var stored = sql.Copy(user);
            // Again, now with the row locked: a burst of parallel requests all read "not locked"
            // above, and one of them locked the account while the others waited for the hash
            if (user.LockedUntil > now)
            {
                throw Problem.Unauthorized("account_locked",
                    "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.").ToException();
            }
            if (!matches)
            {
                user.FailedLoginCount++;
                if (user.FailedLoginCount >= MaxFailedLogins)
                {
                    user.FailedLoginCount = 0;
                    user.LockedUntil = now.AddMinutes(15);
                    SecurityLog.Event(HttpContext, "account_locked", "userId", user.Id);
                }
                // The count survives the 401
                await sql.Save(user, stored, ct);
                await write.Commit(ct);
                throw AuthProblems.InvalidCredentials();
            }
            if (Passwords.NeedsRehash(user.PasswordHash))
            {
                user.PasswordHash = await passwords.Hash(password);
            }
            // With the second factor, the password gives a challenge (Mfa). The count of failures
            // is kept: it counts the wrong codes too, which the right password must not clear
            if (user.TotpEnabledAt is not null)
            {
                if (user.BlockedAt is not null)
                {
                    throw AuthProblems.AccountBlocked();
                }
                await sql.Save(user, stored, ct);
                await write.Commit(ct);
                await Send.ResultAsync(Common.Json.JsonConventions.Result(Mfa.SecondFactor.Challenge(jwt, user.Id, request.TenantId)));
                return;
            }
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.LastLoginAt = now;
            // A blocked account learns it only with the right password
            if (user.BlockedAt is not null)
            {
                throw AuthProblems.AccountBlocked();
            }
            var company = await ChooseCompany(db, user, request.TenantId, ct);
            await sql.Save(user, stored, ct);
            (response, _) = await issuer.Issue(db, user, company, null, ClientInfo.Of(HttpContext), ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }

    public static async Task<string> ChooseCompany(AppDbContext db, CustomUser user, string? tenant, CancellationToken ct)
    {
        var ids = (await TokenIssuer.ActiveCompanies(db, user.Id, ct)).Select(c => c.TenantId).ToList();
        if (ids.Count == 0)
        {
            // A member of companies blocked by the platform is told so
            if (await db.Sql.Exists<UserCompany>($"t.user_id = {user.Id} and t.status = 'active' and exists (select 1 from company c where c.id = t.company_id and c.status = 'suspended')", ct))
            {
                throw AuthProblems.CompanyBlocked();
            }
            throw Problem.Forbidden("membership_inactive", "Este usuário não tem acesso a nenhuma empresa ativa.").ToException();
        }
        if (tenant is not null)
        {
            return ids.Contains(tenant) ? tenant : throw AuthProblems.Inactive();
        }
        return user.LastTenantId is { } last && ids.Contains(last) ? last : ids[0];
    }
}
