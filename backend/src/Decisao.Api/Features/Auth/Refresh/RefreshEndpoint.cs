using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.Refresh;

/// <summary>
/// POST /v1/auth/refresh: the next tokens of the session; the refresh token used is revoked.
/// A revoked token used again may have been stolen, so its whole session ends.
/// </summary>
public sealed class RefreshEndpoint(AppDbContext db, Writes writes, TokenIssuer issuer) : Endpoint<RefreshRequest, AuthResponse>
{
    public override void Configure()
    {
        Post("/v1/auth/refresh");
    }

    public override async Task HandleAsync(RefreshRequest request, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(request.RefreshToken!);
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var sql = db.Sql;
            var token = (await sql.List<RefreshToken>(sql.From<RefreshToken>($"t.token_hash = {hash}").Push(" for update"), ct))
                .FirstOrDefault() ?? throw AuthProblems.InvalidRefresh();
            if (token.RevokedAt is not null)
            {
                // Reuse of a rotated token: it may have been stolen, so the session ends
                SecurityLog.Event(HttpContext, "refresh_token_reuse", "userId", token.UserId);
                await RefreshTokens.RevokeFamily(db, token.FamilyId, ct);
                await write.Commit(ct);
                throw AuthProblems.InvalidRefresh();
            }
            if (token.ExpiresAt <= Clock.Now())
            {
                throw Problem.Unauthorized("token_expired", "Sessão expirada. Entre de novo.").ToException();
            }
            token.RevokedAt = Clock.Now();
            var user = (await sql.Find<CustomUser>(token.UserId, ct))!;
            (response, var next) = await issuer.Issue(db, user, token.CompanyId, token.FamilyId, ClientInfo.Of(HttpContext), ct);
            token.ReplacedBy = next;
            await sql.Update(token, ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}
