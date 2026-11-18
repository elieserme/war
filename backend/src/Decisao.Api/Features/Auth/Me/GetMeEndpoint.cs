using Decisao.Api.Common.Security;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.Me;

/// <summary>GET /v1/auth/me</summary>
public sealed class GetMeEndpoint(Authenticator authenticator, Profiles profiles) : EndpointWithoutRequest<MeResponse>
{
    public override void Configure()
    {
        Get("/v1/auth/me");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct) =>
        await Send.OkAsync(await profiles.Of(await authenticator.Caller(), ct), ct);
}
