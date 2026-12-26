using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<IResult> GetSocialStatusAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    private static async Task<IResult> LinkSocialAsync(
        HttpContext ctx,
        DbSession db,
        IHttpClientFactory httpClientFactory,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var req = await ParseSocialRequestAsync(ctx, ct);
        var identity = await SocialOidcVerifier.VerifyAsync(settings, httpClientFactory, req.Provider, req.IdToken, req.Nonce, ct);
        var displayName = SocialOidcVerifier.DisplayName(identity.Provider);

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.SocialLoginDisabledAt.HasValue)
                throw SocialDisabledException();

            Guid? existingOwner = null;
            {
                var oCmd = tx.Sql(
                "select user_id from public.user_identity where provider = $1 and subject = $2 limit 1");
                var obj = await oCmd.ExecuteScalarAsync([identity.Provider, identity.Subject], ct);
                if (obj is Guid g) existingOwner = g;
            }

            if (existingOwner.HasValue && existingOwner.Value != caller.UserId)
            {
                throw ProblemException.Conflict(
                    "social_identity_taken",
                    $"Esta conta {displayName} já está conectada a outro usuário.");
            }

            if (!existingOwner.HasValue)
            {
                bool alreadyHasProvider;
                {
                    var pCmd = tx.Sql(
                    "select exists (select 1 from public.user_identity where user_id = $1 and provider = $2)");
                    alreadyHasProvider = (bool)(await pCmd.ExecuteScalarAsync([caller.UserId, identity.Provider], ct))!;
                }

                if (alreadyHasProvider)
                {
                    throw ProblemException.Conflict(
                        "social_identity_exists",
                        $"Já há uma conta {displayName} conectada. Desconecte-a antes de conectar outra.");
                }

                await InsertSocialIdentityAndNotifyAsync(tx, settings, caller.CompanyId, user, identity, tx.Now, ct);
            }

            await tx.CommitAsync(ct);
        }

        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    private static async Task<IResult> UnlinkSocialAsync(
        HttpContext ctx,
        string provider,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (!SocialOidcVerifier.IsKnownProvider(provider))
            throw ProblemException.NotFound();

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var cmd = tx.Sql(
                "delete from public.user_identity where user_id = $1 and provider = $2");
            var affected = await cmd.ExecuteAsync([caller.UserId, provider], ct);
            if (affected == 0)
                throw ProblemException.NotFound();
            await tx.CommitAsync(ct);
        }

        var status = await BuildSocialStatusJsonAsync(db, settings, caller.UserId, ct);
        return AuthParitySupport.JsonResult(status);
    }

    private static async Task<JsonObject> BuildSocialStatusJsonAsync(
        DbSession db,
        AppSettings settings,
        Guid userId,
        CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, ct2) =>
        {
            DateTimeOffset? disabledAt;
            string? disabledBy;
            {
                var uCmd = conn.Sql("select social_login_disabled_at, social_login_disabled_by from public.custom_user where id = $1");
                await using var r = await uCmd.ExecuteReaderAsync([userId], cancellationToken: ct2);
                if (!await r.ReadAsync(ct2))
                    throw ProblemException.NotFound();
                disabledAt = r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0);
                disabledBy = r.IsDBNull(1) ? null : r.GetString(1);
            }

            var identities = new List<(string Provider, string? Email, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt)>();
            {
                var iCmd = conn.Sql("""
                    select provider, email, created_at, last_used_at
                    from public.user_identity
                    where user_id = $1
                    """);
                await using var r = await iCmd.ExecuteReaderAsync([userId], cancellationToken: ct2);
                while (await r.ReadAsync(ct2))
                {
                    identities.Add((
                        r.GetString(0),
                        r.IsDBNull(1) ? null : r.GetString(1),
                        r.GetFieldValue<DateTimeOffset>(2),
                        r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3)));
                }
            }

            identities.Sort((a, b) => SocialOidcVerifier.ProviderOrder(a.Provider).CompareTo(SocialOidcVerifier.ProviderOrder(b.Provider)));

            var idArr = new JsonArray();
            foreach (var item in identities)
            {
                idArr.Add((JsonNode)new JsonObject
                {
                    ["provider"] = item.Provider,
                    ["email"] = item.Email,
                    ["createdAt"] = AuthParitySupport.FormatInstant(item.CreatedAt),
                    ["lastUsedAt"] = item.LastUsedAt.HasValue ? AuthParitySupport.FormatInstant(item.LastUsedAt.Value) : null
                });
            }

            return new JsonObject
            {
                ["enabled"] = !disabledAt.HasValue,
                ["disabledAt"] = disabledAt.HasValue ? AuthParitySupport.FormatInstant(disabledAt.Value) : null,
                ["disabledBy"] = disabledBy,
                ["providers"] = AuthParitySupport.ToJsonArray(SocialOidcVerifier.EnabledProviders(settings)),
                ["identities"] = idArr
            };
        }, ct);
    }

    private static async Task InsertSocialIdentityAndNotifyAsync(
        DbWriteTx tx,
        AppSettings settings,
        string? companyId,
        FullUserRow user,
        SocialIdentity identity,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await tx.Sql("""
            insert into public.user_identity (id, user_id, provider, subject, email, created_at, last_used_at)
            values ($1, $2, $3, $4, $5, $6, $6)
            """).ExecuteAsync([
            Guid.CreateVersion7(),
            user.Id,
            identity.Provider,
            identity.Subject,
            identity.Email.Length > 0 ? (object)identity.Email : DBNull.Value,
            now
        ], ct);

        await AuthParitySupport.EnqueueEmailAsync(tx, companyId, user.Email, "social_login_linked", new JsonObject
        {
            ["name"] = user.Name,
            ["provider"] = SocialOidcVerifier.DisplayName(identity.Provider),
            ["link"] = settings.WebUrl + "/account/security"
        }, ct);
    }
}
