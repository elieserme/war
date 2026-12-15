using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Common;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;

namespace Decisao.Api.Common.Crud;

/// <summary>
/// The image of a record, kept in a field of its own: the files in
/// {companyId}/{folder}/{id}, the change in the history of the record
/// </summary>
public static class RecordImages
{
    /// <summary>Replaces (or with null removes) the image; answers the record as the caller sees it</summary>
    public static async Task<TResponse> Replace<TEntity, TRequest, TResponse>(this IEndpoint endpoint,
        CrudResource<TEntity, TRequest, TResponse> resource, string table, string folder, Func<TEntity, string?> get,
        Action<TEntity, string?> set, byte[]? data, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var services = endpoint.HttpContext.RequestServices;
        var permission = resource.Permission + ".update";
        var caller = await endpoint.Caller(permission);
        var id = Ids.FromPath(endpoint.HttpContext.Request.RouteValues["recordId"] as string);
        _ = await Crud.Find(resource, services.GetRequiredService<AppDbContext>(), caller, id, ct)
            ?? throw Problem.NotFound().ToException();
        TResponse? answer = null;
        await services.GetRequiredService<Images>().Replace($"{caller.CompanyId}/{folder}/{id}", data, async key =>
        {
            string? previous = null;
            answer = await endpoint.Act(resource, table, permission, (_, record) =>
            {
                previous = get(record);
                set(record, key);
                return Task.CompletedTask;
            }, ct);
            return previous;
        }, ct);
        return answer!;
    }
}
