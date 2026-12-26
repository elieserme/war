using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> ChangePasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var currentPassword = AuthParitySupport.GetOptionalString(body, "currentPassword") ?? string.Empty;
        var newPassword = AuthParitySupport.GetOptionalString(body, "newPassword") ?? string.Empty;

        var errors = new ValidationErrors();
        if (string.IsNullOrEmpty(currentPassword))
            errors.Add("currentPassword", "não deve estar em branco");
        if (string.IsNullOrEmpty(newPassword))
            errors.Add("newPassword", "não deve estar em branco");
        errors.ThrowIfAny();

        var user = await db.GlobalAsync((conn, token) => FindUserByIdAsync(conn, null, caller.UserId, token), ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        if (!await hasher.VerifyAsync(currentPassword, user.PasswordHash, ct))
            throw ProblemException.Invalid("currentPassword", "Senha atual incorreta.");

        var policyErrors = PasswordHasher.PolicyErrors(newPassword, user.Email);
        if (policyErrors.Count > 0)
            throw ProblemException.Validation(new Dictionary<string, List<string>> { ["newPassword"] = policyErrors });

        var newHash = await hasher.HashAsync(newPassword, ct);
        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        await tx.Sql("update public.custom_user set password_hash = $1, password_changed_at = now(), updated_at = now() where id = $2").ExecuteAsync([newHash, caller.UserId], ct);
        await tx.Sql("update public.refresh_token set revoked_at = now() where user_id = $1 and revoked_at is null and family_id is distinct from $2").ExecuteAsync([caller.UserId, caller.SessionId.HasValue ? (object)caller.SessionId.Value : DBNull.Value], ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
