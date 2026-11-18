using Decisao.Api.Common.Crud;
using CrudHelpers = Decisao.Api.Common.Crud.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Common;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Common.Documents;

/// <summary>
/// An action on a document (complete, cancel, start...): the id of the path, the permission,
/// the document locked until the commit, the change, its history, and the document as it ends
/// </summary>
public static class DocumentActions
{
    public static async Task<TResponse> Act<TEntity, TRequest, TResponse>(this IEndpoint endpoint,
        CrudResource<TEntity, TRequest, TResponse> resource, string table, string permission,
        Func<CrudContext, TEntity, Task> change, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var id = Ids.FromPath(endpoint.HttpContext.Request.RouteValues["recordId"] as string);
        var caller = await endpoint.Caller(permission);
        var context = endpoint.Context(caller);
        var db = context.Db;
        var writes = endpoint.HttpContext.RequestServices.GetRequiredService<Writes>();
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Locks.Row(db, table, id, ct);
            var record = await resource.Query(db).FirstOrDefaultAsync(e => e.Id == id, ct) ?? throw Problem.NotFound().ToException();
            if (resource.Visible(caller) is { } visible && !visible.Compile()(record))
            {
                throw Problem.NotFound().ToException();
            }
            var before = CrudHelpers.Json(resource.Snapshot(record));
            await change(context, record);
            await db.SaveChangesAsync(ct);
            var snapshot = resource.Snapshot(record);
            if (CrudHelpers.Json(snapshot) != before)
            {
                context.Trail.Record(resource.Entity, id, RevType.Update, snapshot);
            }
            await write.Commit(ct);
        }
        resource.AfterWrite(endpoint.HttpContext.RequestServices);
        var answer = await resource.Query(db).AsNoTracking().FirstAsync(e => e.Id == id, ct);
        return resource.Present(answer, caller);
    }
}
