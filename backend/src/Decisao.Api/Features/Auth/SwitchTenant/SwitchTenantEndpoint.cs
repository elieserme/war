using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.SwitchTenant;

/// <summary>POST /v1/auth/switch-tenant: a new session in another company of the user; the current one ends</summary>
public sealed class SwitchTenantEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, TokenIssuer issuer)
    : Endpoint<SwitchTenantRequest, AuthResponse>
{
    public override void Configure()
    {
        Post("/v1/auth/switch-tenant");
        AllowAnonymous();
    }

    public override async Task HandleAsync(SwitchTenantRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var tenant = request.TenantId!;
        // Not the shape of a CNPJ: no such company
        if (!Cnpj.IsValidTenant(tenant))
        {
            throw AuthProblems.Inactive();
        }
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var user = await db.CustomUsers.FirstAsync(u => u.Id == caller.UserId, ct);
            (response, _) = await issuer.Issue(db, user, tenant, null, ClientInfo.Of(HttpContext), ct);
            if (caller.SessionId is { } session)
            {
                await RefreshTokens.RevokeFamily(db, session, ct);
            }
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}
