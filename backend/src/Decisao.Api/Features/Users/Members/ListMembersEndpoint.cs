using Decisao.Api.Common.Crud;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Members;

/// <summary>GET /v1/users: the members of the company, by the date they joined</summary>
public sealed class ListMembersEndpoint(AppDbContext db) : EndpointWithoutRequest<List<MemberResponse>>
{
    public override void Configure()
    {
        Get("/v1/users");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("users.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (list, total) = await Memberships.Page(db, page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(await MemberViews.Of(db, list, ct), ct);
    }
}
