using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using PasswordHasher = Decisao.Api.Common.Security.Passwords;

namespace Decisao.Api.Features.Auth.PasswordFlows;

/// <summary>POST /v1/auth/reset-password: every session ends, as whoever had the old password is signed out</summary>
public sealed class ResetPasswordEndpoint(AppDbContext db, Writes writes, PasswordHasher passwords) : Endpoint<ResetPasswordRequest>
{
    public override void Configure()
    {
        Post("/v1/auth/reset-password");
        AllowAnonymous();
    }

    public override async Task HandleAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(request.Token!);
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var now = Clock.Now();
            var reset = await db.PasswordResetTokens
                .FromSql($"select * from password_reset_token where token_hash = {hash} and used_at is null and expires_at > {now} for update")
                .FirstOrDefaultAsync(ct) ?? throw Problem.Invalid("token", "Link inválido ou expirado.").ToException();
            var user = await RefreshTokens.LockUser(db, reset.UserId, ct);
            RefreshTokens.CheckPolicy("newPassword", request.NewPassword!, user.Email);
            user.PasswordHash = await passwords.Hash(request.NewPassword!);
            user.PasswordChangedAt = now;
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.UpdatedAt = now;
            reset.UsedAt = now;
            await RefreshTokens.RevokeUser(db, user.Id, null, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
