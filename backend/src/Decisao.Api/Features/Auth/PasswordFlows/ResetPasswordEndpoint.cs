using Decisao.Api.Domain.Entities;
using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using PasswordHasher = Decisao.Api.Common.Security.Passwords;

namespace Decisao.Api.Features.Auth.PasswordFlows;

/// <summary>POST /v1/auth/reset-password: every session ends, as whoever had the old password is signed out</summary>
public sealed class ResetPasswordEndpoint(AppDbContext db, Writes writes, PasswordHasher passwords) : Endpoint<ResetPasswordRequest>
{
    public override void Configure()
    {
        Post("/v1/auth/reset-password");
    }

    public override async Task HandleAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(request.Token!);
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var now = Clock.Now();
            var reset = (await db.Sql.List<PasswordResetToken>(db.Sql.From<PasswordResetToken>(
                    $"t.token_hash = {hash} and t.used_at is null and t.expires_at > {now}").Push(" for update"), ct)).FirstOrDefault()
                ?? throw Problem.Invalid("token", "Link inválido ou expirado.").ToException();
            var user = await RefreshTokens.LockUser(db, reset.UserId, ct);
            RefreshTokens.CheckPolicy("newPassword", request.NewPassword!, user.Email);
            user.PasswordHash = await passwords.Hash(request.NewPassword!);
            user.PasswordChangedAt = now;
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.UpdatedAt = now;
            reset.UsedAt = now;
            await db.Sql.Update(user, ct);
            await db.Sql.Update(reset, ct);
            await RefreshTokens.RevokeUser(db, user.Id, null, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
