using System.Net.Mail;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record InviteInput(string? Email, string? Name, Guid[]? RoleIds, Guid[]? StoreIds);
internal sealed record Acceptance(string? Name, string? Password);

internal sealed partial class AuthFlow
{
    /// <summary>Projects invitation status and grants without exposing the raw token.</summary>
    private object InvitationView(Invitation item) => new
    {
        item.Id, item.Email, item.Name, item.RoleIds, item.StoreIds,
        status = item.RevokedAt != null ? "revoked" : item.AcceptedAt != null ? "accepted" : item.ExpiresAt <= clock.GetUtcNow().UtcDateTime ? "expired" : "pending",
        item.ExpiresAt, item.CreatedAt, item.AcceptedAt
    };

    /// <summary>Lists invitations in the current company's directory.</summary>
    internal async Task<IResult> Invitations()
    {
        if (!Can("users.invite") && !Can("users.read")) return Refused();
        var rows = await DirectoryRows(Scoped<Invitation>().OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id));
        return Results.Ok(rows.Select(InvitationView));
    }

    /// <summary>Queues delivery of the current invitation link.</summary>
    private IResult SendInvitation(Invitation item, int status)
    {
        var raw = Token();
        item.TokenHash = Hash(raw);
        item.ExpiresAt = clock.GetUtcNow().UtcDateTime.AddDays(7);
        Enqueue(item.Email, "invite", raw);
        return Results.Json(InvitationView(item), statusCode: status);
    }

    /// <summary>Validates the proposed grants before issuing an invitation.</summary>
    internal async Task<IResult> Invite(InviteInput input)
    {
        if (!Can("users.invite")) return Refused();
        var email = input.Email?.Trim().ToLowerInvariant() ?? "";
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email || email.Length > 255)
            return Invalid("email");
        var stores = input.StoreIds ?? [];
        if (await ValidateGrant(input.RoleIds, stores) is { } error) return error;
        await DirectoryAccess();
        if (await (from member in Scoped<CompanyUser>()
                   join account in db.Set<Account>() on member.UserId equals account.Id
                   where account.Email == email select account.Id).AnyAsync(ct)) return Error(409, "duplicate");
        var item = await Scoped<Invitation>().SingleOrDefaultAsync(x => x.Email == email, ct);
        if (item == null)
        {
            item = new Invitation { Email = email, TokenHash = "", Document = company.Document,
                TradeName = membership.TradeName, TenantId = company.TenantId, CompanyId = company.Id };
            db.Add(item);
        }
        else if (item.AcceptedAt != null || item.RevokedAt == null && item.ExpiresAt > clock.GetUtcNow().UtcDateTime) return Error(409, "duplicate");
        item.CreatedAt = clock.GetUtcNow().UtcDateTime;
        item.RevokedAt = null;
        item.Name = input.Name;
        item.RoleIds = input.RoleIds!;
        item.StoreIds = stores;
        return SendInvitation(item, 201);
    }

    /// <summary>Closes an outstanding invitation and releases its seat reservation.</summary>
    internal async Task<IResult> CancelInvitation(Guid id)
    {
        if (!Can("users.invite")) return Refused();
        var item = await Scoped<Invitation>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item == null) return Missing();
        if (item.AcceptedAt.HasValue) return Error(409, "conflict");
        if (await ValidateGrant(item.RoleIds, item.StoreIds) is { } error) return error;
        item.RevokedAt = clock.GetUtcNow().UtcDateTime;
        return Results.NoContent();
    }

    /// <summary>Reissues an invitation so the previous link cannot be reused.</summary>
    internal async Task<IResult> Resend(Guid id)
    {
        if (!Can("users.invite")) return Refused();
        var item = await Scoped<Invitation>().SingleOrDefaultAsync(x => x.Id == id && x.AcceptedAt == null && x.RevokedAt == null, ct);
        if (item == null) return Missing();
        if (await ValidateGrant(item.RoleIds, item.StoreIds) is { } error) return error;
        return SendInvitation(item, 200);
    }

    /// <summary>Checks the link format before looking up the pending invitation by digest.</summary>
    private async Task<Invitation?> Pending(string token)
    {
        if (token.Length != 43) return null;
        return await PendingByHash(Hash(token));
    }

    /// <summary>Resolves a pending link using only its stored token digest.</summary>
    private async Task<Invitation?> PendingByHash(string hash)
    {
        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.invitation_hash', {hash}, true)", ct);
        return await db.Set<Invitation>().SingleOrDefaultAsync(x => x.TokenHash == hash &&
            x.AcceptedAt == null && x.RevokedAt == null && x.ExpiresAt > clock.GetUtcNow().UtcDateTime, ct);
    }

    /// <summary>Shows the invitation details needed before acceptance.</summary>
    internal async Task<IResult> Preview(string token)
    {
        var item = await Pending(token);
        if (item == null) return Missing();
        var hasAccount = await db.Set<Account>().AnyAsync(x => x.Email == item.Email, ct);
        return Results.Ok(new { companyName = item.TradeName, item.Email, hasAccount, item.ExpiresAt });
    }

    /// <summary>Checks the account associated with the current sign-in.</summary>
    private async Task<bool> SignedIn(Guid id)
    {
        var principal = requestContext.User;
        if (principal.Identity?.IsAuthenticated != true || principal.FindFirst("sub")?.Value != id.ToString() ||
            !Guid.TryParse(principal.FindFirst("sid")?.Value, out var sid)) return false;
        await Actor(id);
        return await Resume(db.Set<LoginSession>().Where(x => x.Id == sid && x.UserId == id));
    }

    /// <summary>Validates the link and recipient before joining the company.</summary>
    internal async Task<IResult> Accept(string token, Acceptance? input)
    {
        var item = await Pending(token);
        if (item == null) return Missing();
        var existing = await db.Set<Account>().SingleOrDefaultAsync(x => x.Email == item.Email, ct);
        if (existing == null)
        {
            if (string.IsNullOrWhiteSpace(input?.Name) || input.Name.Length > 255) return Invalid("name");
            if (!ValidPassword(input.Password, item.Email)) return Invalid("password");
            user = new Account { Name = input.Name.Trim(), Email = item.Email };
            user.PasswordHash = passwords.HashPassword(user, input.Password!);
        }
        else
        {
            user = existing;
            if (existing.LockedUntil > clock.GetUtcNow().UtcDateTime) return Error(401, "account_locked");
            if (!await SignedIn(existing.Id) && (input?.Password == null ||
                passwords.VerifyHashedPassword(existing, existing.PasswordHash, input.Password) == PasswordVerificationResult.Failed))
                return await Failed();
        }

        return await JoinInvitation(item, existing == null);
    }

    private IDataProtector InvitationChallenge => protection.CreateProtector("decisao.invitation-mfa.v1");

    /// <summary>Converts the invitation into membership without charging a second seat.</summary>
    private async Task<IResult> JoinInvitation(Invitation item, bool newAccount, Factor? proof = null)
    {
        await LoadChoices();
        var tenant = await db.Set<TenantUser>().SingleOrDefaultAsync(x =>
            x.UserId == user.Id && x.TenantId == item.TenantId, ct);
        if (tenant is { Active: false }) return Forbidden();
        var link = new CompanyUser(user.Id, item.TenantId, item.CompanyId, item.Document, item.TradeName,
            [], [], item.StoreIds.Length == 0, true);
        await LockDirectory(link.CompanyId);
        // Resend or cancellation may have won the lock since the initial token lookup.
        if (!await db.Set<Invitation>().AnyAsync(x => x.Id == item.Id && x.TokenHash == item.TokenHash &&
            x.AcceptedAt == null && x.RevokedAt == null && x.ExpiresAt > clock.GetUtcNow().UtcDateTime, ct)) return Missing();
        if (!await Select(link)) return Missing();
        if ((await BillingState()).Blocked) return Error(423, "billing_read_only");
        if (await Scoped<CompanyUser>().AnyAsync(x => x.UserId == user.Id, ct)) return Error(409, "duplicate");
        var codes = roles.Where(r => item.RoleIds.Contains(r.Id)).Select(r => r.Code).ToArray();
        if (codes.Length != item.RoleIds.Length ||
            await db.Stores.CountAsync(s => item.StoreIds.Contains(s.Id), ct) != item.StoreIds.Length) return Missing();
        if (user.EnabledAt.HasValue)
        {
            if (proof == null) return Challenge("invite." + InvitationChallenge.Protect(item.TokenHash));
            if (!CompleteFactor(proof)) return await Failed("invalid_code");
        }
        membership = link with { Roles = codes };
        choices = [.. choices, membership];
        if (newAccount) db.Add(user);
        if (tenant == null) db.Add(new TenantUser(user.Id, item.TenantId, true));
        db.Add(membership);
        foreach (var store in item.StoreIds) db.Add(new StoreUser(user.Id, item.TenantId, item.CompanyId, store));
        item.AcceptedAt = clock.GetUtcNow().UtcDateTime;
        // Restricted store links are validated above but not yet committed to the database.
        return await Issue(initialStores:
            membership.AllStores ? null : item.StoreIds.Order().ToArray());
    }
}
