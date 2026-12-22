using System.Net.Mail;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Features.Auth.SignUp;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Auth;

internal sealed partial class AuthFlow
{
    /// <summary>Creates the initial account and company membership for sign-up.</summary>
    internal async Task<IResult> Register(SignUpRequest input)
    {
        var u = input.User;
        var c = input.Company;
        var doc = Cnpj.Normalize(c?.Cnpj ?? "");
        var email = u?.Email?.Trim().ToLowerInvariant() ?? "";
        var regime = c?.TaxRegime ?? "simples_nacional";
        if (!Cnpj.IsValid(doc)) return Invalid("company.cnpj", "CNPJ inválido.");
        if (u?.AcceptTerms != true || string.IsNullOrWhiteSpace(u.Name) || u.Name.Length > 255 ||
            !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || email.Length > 255 ||
            !ValidPassword(u.Password, email) || u.Phone?.Length > 30 ||
            string.IsNullOrWhiteSpace(c?.LegalName) || c.LegalName.Length > 200 ||
            string.IsNullOrWhiteSpace(c.TradeName) || c.TradeName.Length > 255 ||
            regime is not ("mei" or "simples_nacional" or "simples_excesso" or "lucro_presumido" or "lucro_real"))
            return Error(422, "validation_error");

        user = new Account { Name = u.Name.Trim(), Email = email, Phone = u.Phone };
        user.PasswordHash = passwords.HashPassword(user, u.Password!);
        var tenant = Ids.New();
        var id = Ids.New();
        company = new Company(tenant, id, doc, c.LegalName.Trim());
        var link = new CompanyUser(user.Id, tenant, id, doc, c.TradeName.Trim(), ["owner"], [], true, true);
        choices = [link];
        await BindActor();
        await BindCompany(link);
        var store = new Store(tenant, id, "Matriz");
        var details = JsonSerializer.Serialize(new { c.Address, c.Email, c.Phone, c.StateRegistration,
            TaxRegime = regime, input.ReferralCode, link.TradeName });
        db.AddRange(user, new Tenant(tenant, link.TradeName[..Math.Min(150, link.TradeName.Length)]),
            new Subscription(tenant, SignupPlan.Essential, SignupPlan.Users),
            company, store, new Warehouse(tenant, id, store.Id, "Principal"),
            new Registration(tenant, id, details), new TenantUser(user.Id, tenant, true), link);
        Commercial.Catalog.SeedUnits();
        Enqueue(user.Email, "welcome");
        return await Issue(201, initialStores: [store.Id]);
    }

    /// <summary>Authenticates the password and determines whether a challenge is required.</summary>
    internal async Task<IResult> Login(SignIn input)
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        if (input.Password is not { Length: > 0 and <= 256 } password) return Denied();
        var account = await db.Set<Account>().SingleOrDefaultAsync(x => x.Email == email, ct);
        if (account is null) return Denied();
        user = account;
        if (user.LockedUntil > DateTime.UtcNow) return Error(401, "account_locked");
        if (passwords.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
            return await Failed();
        await LoadChoices();
        var doc = Cnpj.Normalize(input.TenantId ?? "");
        if (!await Select(string.IsNullOrWhiteSpace(input.TenantId) ? choices.FirstOrDefault()
                : choices.SingleOrDefault(x => x.Document == doc))) return Forbidden();
        if (user.EnabledAt is null)
        {
            user.Failures = 0;
            user.LockedUntil = null;
            return await Issue();
        }
        return Challenge();
    }

    /// <summary>Issues a five-minute challenge bound to the selected company or invitation.</summary>
    private IResult Challenge(string? invitation = null)
    {
        var challenge = invitation ?? Token();
        user.ChallengeHash = Hash(challenge);
        user.ChallengeCompany = company.Id;
        user.ChallengeExpires = DateTime.UtcNow.AddMinutes(5);
        return Results.Ok(new MfaChallenge(true, challenge, user.ChallengeExpires.Value));
    }

    // Failed sign-ins have no selected company. Update only the global lockout counter.
    /// <summary>Records a failed attempt for authentication throttling.</summary>
    private async Task<IResult> Failed(string error = "invalid_credentials")
    {
        var until = DateTime.UtcNow.AddMinutes(15);
        await db.Set<Account>().Where(x => x.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Failures, x => (x.Failures + 1) % 5)
                .SetProperty(x => x.LockedUntil, x => x.Failures >= 4 ? until : x.LockedUntil), ct);
        return Error(401, error);
    }

    /// <summary>Issues the access and refresh credentials for this session.</summary>
    private async Task<IResult> Issue(int status = 200, Guid? family = null, Guid[]? initialStores = null)
    {
        var refresh = Token();
        var now = DateTime.UtcNow;
        var login = new LoginSession
        {
            UserId = user.Id, CompanyId = company.Id, TenantId = company.TenantId,
            StartedAt = family.HasValue ? session.StartedAt : now, LastUsedAt = now,
            Ip = requestContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = requestContext.Request.Headers.UserAgent.ToString(),
            RefreshHash = Hash(refresh), Expires = now.AddDays(30)
        };
        if (family.HasValue) login.FamilyId = family.Value;
        db.Add(login);
        var expires = now.AddMinutes(15);
        var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "decisao", Audience = "decisao-api", IssuedAt = now, Expires = expires,
            SigningCredentials = new(signing, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user.Id.ToString(), ["sid"] = login.Id.ToString(), ["tenantId"] = company.Document
            }
        });
        return Results.Json(new AuthResponse(jwt, expires, refresh, login.Expires, User, Company,
            membership.Roles, Permissions, Companies, initialStores ?? await StoreIds()), statusCode: status);
    }

    /// <summary>Rotates refresh credentials after rechecking the session.</summary>
    internal async Task<IResult> Renew(Refresh input)
    {
        if (string.IsNullOrWhiteSpace(input.RefreshToken)) return Invalid("refreshToken");
        if (input.RefreshToken.Length != 43) return Error(401, "token_invalid");
        var hash = Hash(input.RefreshToken);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.refresh_hash', {hash}, true)", ct);
        var owner = await db.Set<LoginSession>().Where(x => x.RefreshHash == hash)
            .Select(x => x.UserId).SingleOrDefaultAsync(ct);
        if (owner == Guid.Empty) return Error(401, "token_invalid");
        await Actor(owner);
        // A replay, including a concurrent retry, ends the entire rotation family.
        var current = await db.Set<LoginSession>()
            .FromSql($"SELECT *, xmin FROM identity.login_session WHERE refresh_hash = {hash} FOR UPDATE")
            .SingleAsync(ct);
        if (current.Revoked)
        {
            user = await db.Set<Account>().SingleAsync(x => x.Id == owner, ct);
            await LoadChoices();
            if (await Select(choices.SingleOrDefault(x => x.TenantId == current.TenantId && x.CompanyId == current.CompanyId)))
            {
                var live = await db.Set<LoginSession>().Where(x => x.UserId == owner &&
                    x.FamilyId == current.FamilyId && !x.Revoked).ToListAsync(ct);
                foreach (var item in live) item.Revoked = true;
            }
            return Error(401, "token_invalid");
        }
        if (!await Resume(db.Set<LoginSession>().Where(x => x.Id == current.Id)))
            return Error(401, "token_invalid");
        current.Revoked = true;
        return await Issue(family: current.FamilyId);
    }

    /// <summary>Ends other sessions while preserving the specified session.</summary>
    private async Task RevokeOthers(bool all = false)
    {
        var keep = all ? Guid.Empty : session.Id;
        var others = await db.Set<LoginSession>().Where(x => x.UserId == user.Id &&
            !x.Revoked && x.Id != keep).ToListAsync(ct);
        foreach (var other in others) other.Revoked = true;
        user.ChallengeHash = null;
        user.ChallengeExpires = null;
    }

    /// <summary>Revokes the current session so its refresh grant cannot be reused.</summary>
    internal async Task<IResult> Logout(SignOut? input)
    {
        if (input?.AllDevices == true) await RevokeOthers();
        else if (!string.IsNullOrEmpty(input?.RefreshToken) && Hash(input.RefreshToken) != session.RefreshHash)
            return Error(401, "invalid_refresh_token");
        session.Revoked = true;
        return Results.NoContent();
    }
}
