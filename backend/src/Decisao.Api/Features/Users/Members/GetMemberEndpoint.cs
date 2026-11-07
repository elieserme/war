using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Members;

/// <summary>GET /v1/users/{id}</summary>
public sealed class GetMemberEndpoint(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<MemberResponse>
{
    public override void Configure()
    {
        Get("/v1/users/{id}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await this.Caller("users.read");
        await Send.OkAsync(await MemberViews.One(db, id, ct), ct);
    }
}
