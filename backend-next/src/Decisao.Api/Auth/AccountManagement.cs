using System.Text.Json;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record EditAccount(string? Name, string? Phone, string? Locale);
internal sealed record MailProtection(IDataProtector Protector);
internal sealed record PasswordRequest(string? CurrentPassword, string? NewPassword, string? Token);
internal sealed record RecoveryRequest(string? Email);

internal sealed partial class AuthFlow
{
    internal Task<IResult> Edit(EditAccount input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 255) return Task.FromResult(Invalid("name"));
        if (input.Phone?.Length > 30) return Task.FromResult(Invalid("phone"));
        if (input.Locale is { Length: > 20 }) return Task.FromResult(Invalid("locale"));
        user.Name = input.Name.Trim();
        user.Phone = input.Phone;
        user.Locale = input.Locale ?? user.Locale;
        return Me();
    }

    private void Enqueue(string address, string template, string? token = null)
    {
        var body = JsonSerializer.Serialize(new MailMessageData(address, template, token));
        db.Add(new PendingMail { Payload = mail.Protector.Protect(body) });
    }

    private static bool ValidPassword(string? password, string email) =>
        password is { Length: >= 8 and <= 128 } && password.Any(char.IsDigit) &&
        password.Any(char.IsLetter) && !password.Trim().Equals(email, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> AccountScope(Account account)
    {
        user = account;
        await LoadChoices();
        return await Select(choices.FirstOrDefault());
    }

    internal async Task<IResult> Recover(RecoveryRequest input)
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        var account = await db.Set<Account>().SingleOrDefaultAsync(x => x.Email == email, ct);
        if (account != null && !(account.ResetUntil > DateTime.UtcNow.AddMinutes(29)) && await AccountScope(account))
        {
            var raw = Token();
            user.ResetHash = Hash(raw);
            user.ResetUntil = DateTime.UtcNow.AddMinutes(30);
            Enqueue(user.Email, "reset", raw);
        }
        return Results.Accepted();
    }

    internal async Task<IResult> Reset(PasswordRequest input)
    {
        if (input.Token is not { Length: 43 } token) return Invalid("token");
        var hash = Hash(token);
        var account = await db.Set<Account>().SingleOrDefaultAsync(x =>
            x.ResetHash == hash && x.ResetUntil > DateTime.UtcNow, ct);
        if (account == null || !await AccountScope(account)) return Invalid("token");
        return await ReplacePassword(input.NewPassword, true);
    }

    internal async Task<IResult> ChangePassword(PasswordRequest input)
    {
        if (string.IsNullOrEmpty(input.CurrentPassword) ||
            passwords.VerifyHashedPassword(user, user.PasswordHash, input.CurrentPassword) == PasswordVerificationResult.Failed)
            return Invalid("currentPassword");
        return await ReplacePassword(input.NewPassword, false);
    }

    private async Task<IResult> ReplacePassword(string? password, bool reset)
    {
        if (!ValidPassword(password, user.Email)) return Invalid("newPassword");
        user.PasswordHash = passwords.HashPassword(user, password!);
        user.ResetHash = null;
        user.ResetUntil = null;
        user.Failures = 0;
        user.LockedUntil = null;
        await RevokeOthers(reset);
        Enqueue(user.Email, "changed");
        return Results.NoContent();
    }

    internal async Task<IResult> ListSessions()
    {
        var active = await db.Set<LoginSession>().Where(x => x.UserId == user.Id && !x.Revoked &&
            x.Expires > DateTime.UtcNow).OrderByDescending(x => x.Id == session.Id)
            .ThenByDescending(x => x.LastUsedAt).ToListAsync(ct);
        return Results.Ok(from l in active
                          join link in choices on (l.TenantId, l.CompanyId) equals (link.TenantId, link.CompanyId)
                          where !(link.InvalidBefore > l.StartedAt)
                          select new { l.FamilyId, companyId = link.Document, companyName = link.TradeName,
                              l.StartedAt, l.LastUsedAt, expiresAt = l.Expires, l.UserAgent, l.Ip, current = l.Id == session.Id });
    }

    internal async Task<IResult> EndSession(Guid id)
    {
        var active = await db.Set<LoginSession>().SingleOrDefaultAsync(x =>
            x.UserId == user.Id && x.FamilyId == id && !x.Revoked, ct);
        if (active == null) return Missing();
        active.Revoked = true;
        return Results.NoContent();
    }
}
