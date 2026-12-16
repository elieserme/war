using Decisao.Api.Domain.Entities;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using PasswordHasher = Decisao.Api.Common.Security.Passwords;

namespace Decisao.Api.Features.Auth.PasswordFlows;

/// <summary>POST /v1/auth/change-password: the other sessions of the user end, this one stays</summary>
public sealed class ChangePasswordEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, PasswordHasher passwords)
    : Endpoint<ChangePasswordRequest>
{
    public override void Configure()
    {
        Post("/v1/auth/change-password");
    }

    public override async Task HandleAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var user = await RefreshTokens.LockUser(db, caller.UserId, ct);
            if (!await passwords.Matches(request.CurrentPassword!, user.PasswordHash))
            {
                throw Problem.Invalid("currentPassword", "Senha atual incorreta.").ToException();
            }
            RefreshTokens.CheckPolicy("newPassword", request.NewPassword!, user.Email);
            var now = Common.Clock.Now();
            user.PasswordHash = await passwords.Hash(request.NewPassword!);
            user.PasswordChangedAt = now;
            user.UpdatedAt = now;
            await db.Sql.Update(user, ct);
            await RefreshTokens.RevokeUser(db, user.Id, caller.SessionId, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
