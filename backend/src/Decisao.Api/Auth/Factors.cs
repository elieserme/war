using Decisao.Api.Common.Security;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed partial class AuthFlow
{
    private IDataProtector Protector => protection.CreateProtector("decisao.totp.v1", user.Id.ToString());

    /// <summary>Reports enrollment state without returning a factor secret.</summary>
    internal IResult Status() => Results.Ok(new
    {
        enabled = user.EnabledAt.HasValue, user.EnabledAt, recoveryCodesLeft = user.Recovery.Count
    });

    /// <summary>Prepares authenticator enrollment before enabling the factor.</summary>
    internal IResult Setup()
    {
        if (user.EnabledAt.HasValue) return Error(409, "mfa_enabled");
        var secret = Totp.NewSecret();
        user.ProtectedSecret = Protector.Protect(secret);
        user.SetupExpires = DateTime.UtcNow.AddMinutes(10);
        user.LastStep = 0;
        return Results.Ok(new { secret, otpauthUrl = Totp.Url("decisao.net", user.Email, secret) });
    }

    /// <summary>Validates the supplied factor and consumes a recovery code when used.</summary>
    private bool Consume(string? code, bool allowRecovery)
    {
        if (user.ProtectedSecret is null || string.IsNullOrWhiteSpace(code)) return false;
        if (allowRecovery && RecoveryCodes.Is(code)) return RecoveryCodes.Take(user.Recovery, code);
        var step = Totp.Check(Protector.Unprotect(user.ProtectedSecret), code, DateTime.UtcNow, user.LastStep);
        if (step is null) return false;
        user.LastStep = step.Value;
        return true;
    }

    /// <summary>Applies a factor change after checking the account credentials.</summary>
    internal async Task<IResult> ChangeFactor(string action, Factor input)
    {
        var enable = action == "enable";
        if (enable && user.EnabledAt.HasValue) return Error(409, "mfa_enabled");
        if (enable ? !(user.SetupExpires > DateTime.UtcNow) : !user.EnabledAt.HasValue)
            return Error(409, enable ? "mfa_setup_required" : "mfa_disabled");
        if (!Consume(input.Code, action == "disable")) return Invalid("code");
        await RevokeOthers();
        user.SetupExpires = null;
        if (action == "disable")
        {
            user.EnabledAt = null;
            user.ProtectedSecret = null;
            user.Recovery.Clear();
            return Results.NoContent();
        }
        user.EnabledAt ??= DateTime.UtcNow;
        var codes = RecoveryCodes.New();
        user.Recovery = codes.Hashes;
        return Results.Ok(new { recoveryCodes = codes.Codes });
    }

    /// <summary>Checks the submitted second factor against this account.</summary>
    internal async Task<IResult> Verify(Factor input)
    {
        if (input.Challenge is not { Length: > 0 and <= 512 } challenge) return Denied();
        var invitation = challenge.StartsWith("invite.", StringComparison.Ordinal);
        if (!invitation && challenge.Length != 43) return Denied();
        var hash = Hash(challenge);
        var account = await db.Set<Account>().SingleOrDefaultAsync(x => x.ChallengeHash == hash &&
            x.ChallengeExpires > DateTime.UtcNow && x.EnabledAt != null, ct);
        if (account is null) return Error(401, "token_invalid");
        if (account.LockedUntil > DateTime.UtcNow) return Error(401, "account_locked");
        user = account;
        if (invitation)
        {
            string tokenHash;
            try { tokenHash = InvitationChallenge.Unprotect(challenge["invite.".Length..]); }
            catch (System.Security.Cryptography.CryptographicException) { return Error(401, "token_invalid"); }
            var item = await PendingByHash(tokenHash);
            if (item == null || item.CompanyId != user.ChallengeCompany || item.Email != user.Email)
                return Error(401, "token_invalid");
            return await JoinInvitation(item, false, input);
        }
        await LoadChoices();
        if (!await Select(choices.SingleOrDefault(x => x.CompanyId == user.ChallengeCompany)))
            return Forbidden();
        if (!CompleteFactor(input)) return await Failed("invalid_code");
        return await Issue();
    }

    /// <summary>Consumes the proof and clears challenge and failure state on success.</summary>
    private bool CompleteFactor(Factor input)
    {
        if (!Consume(input.Code, true)) return false;
        user.ChallengeHash = null;
        user.ChallengeExpires = null;
        user.Failures = 0;
        user.LockedUntil = null;
        return true;
    }
}
