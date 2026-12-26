using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static readonly TimeSpan RecoverCooldown = TimeSpan.FromMinutes(2);

    private static async Task<IResult> RecoverPasswordAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var rawEmail = AuthParitySupport.GetOptionalString(body, "email");
        if (string.IsNullOrWhiteSpace(rawEmail) || !DocumentValidator.IsValidEmail(rawEmail))
            throw ProblemException.Invalid("email", "Informe um e-mail válido.");

        var email = DocumentValidator.NormalizeEmail(rawEmail);

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            var user = await FindFullUserByEmailAsync(tx.Connection, tx.Transaction, email, ct);
            if (user is not null)
            {
                var cutoff = tx.Now - RecoverCooldown;
                bool recentExists;
                {
                    var checkCmd = tx.Sql("""
                        select exists (
                            select 1 from public.password_reset_token
                            where user_id = $1 and used_at is null and created_at > $2
                        )
                        """);
                    recentExists = (bool)(await checkCmd.ExecuteScalarAsync([user.Id, cutoff], ct))!;
                }

                if (!recentExists)
                {
                    var plainToken = PasswordHasher.GenerateOpaqueToken();
                    var tokenHash = PasswordHasher.HashOpaqueToken(plainToken);
                    var minutes = settings.PasswordResetTtlMinutes;
                    var ip = ExtractClientIp(ctx);

                    await tx.Sql("""
                        insert into public.password_reset_token (id, user_id, token_hash, expires_at, ip, created_at)
                        values ($1, $2, $3, $4, $5, $6)
                        """).ExecuteAsync([
                        Guid.CreateVersion7(),
                        user.Id,
                        tokenHash,
                        tx.Now.AddMinutes(minutes),
                        ip,
                        tx.Now
                    ], ct);

                    await AuthParitySupport.EnqueueEmailAsync(tx, null, user.Email, "reset_password", new JsonObject
                    {
                        ["name"] = user.Name,
                        ["link"] = settings.WebUrl + "/auth/change-password?token=" + plainToken,
                        ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture)
                    }, ct);
                }
            }

            await tx.CommitAsync(ct);
        }

        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ResetPasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var rawToken = AuthParitySupport.GetOptionalString(body, "token");
        var newPassword = AuthParitySupport.GetOptionalString(body, "newPassword");
        if (string.IsNullOrWhiteSpace(rawToken))
            errors.Add("token", "não deve estar em branco");
        if (newPassword is null)
            errors.Add("newPassword", "não deve ser nulo");
        errors.ThrowIfAny();

        var tokenHash = PasswordHasher.HashOpaqueToken(rawToken!);

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            Guid resetId;
            Guid userId;
            {
                var cmd = tx.Sql("""
                    select id, user_id
                    from public.password_reset_token
                    where token_hash = $1 and used_at is null and expires_at > $2
                    for update
                    """);
                await using var r = await cmd.ExecuteReaderAsync([tokenHash, tx.Now], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.Invalid("token", "Link inválido ou expirado.");
                resetId = r.GetGuid(0);
                userId = r.GetGuid(1);
            }

            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, userId, ct)
                ?? throw ProblemException.Invalid("token", "Link inválido ou expirado.");

            var policyErrors = PasswordHasher.PolicyErrors(newPassword, user.Email);
            if (policyErrors.Count > 0)
                throw ProblemException.Validation(new Dictionary<string, List<string>> { ["newPassword"] = policyErrors });

            var newHash = await hasher.HashAsync(newPassword!, ct);

            await tx.Sql("""
                update public.custom_user
                set password_hash = $1,
                    password_changed_at = $2,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $2
                where id = $3
                """).ExecuteAsync([newHash, tx.Now, user.Id], ct);

            await tx.Sql("update public.password_reset_token set used_at = $1 where id = $2").ExecuteAsync([tx.Now, resetId], ct);

            await tx.Sql("update public.refresh_token set revoked_at = $1 where user_id = $2 and revoked_at is null").ExecuteAsync([tx.Now, user.Id], ct);

            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }
}
