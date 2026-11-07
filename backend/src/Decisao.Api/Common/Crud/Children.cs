using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Common;

namespace Decisao.Api.Common.Crud;

/// <summary>A child row of a request: kept when it carries the id of a stored one, new otherwise</summary>
public interface IChildRequest
{
    Guid? Id { get; }
}

/// <summary>
/// The children of a record are replaced by the ones of the request (docs/02-api.md §8.1): the
/// stored rows whose id is not sent leave, the sent ones with a stored id are updated, the
/// others are new; the order of the request is kept
/// </summary>
public static class Children
{
    public static void Replace<TChild, TRequest>(List<TChild> stored, IReadOnlyList<TRequest>? requested,
        Action<TRequest, TChild> apply)
        where TChild : AuditedEntity, new()
        where TRequest : IChildRequest
    {
        requested ??= [];
        var kept = requested.Where(r => r.Id is not null).Select(r => r.Id!.Value).ToHashSet();
        stored.RemoveAll(c => !kept.Contains(c.Id));
        var byId = stored.ToDictionary(c => c.Id);
        var ordered = new List<TChild>();
        foreach (var row in requested)
        {
            if (row.Id is { } id && byId.TryGetValue(id, out var child))
            {
                apply(row, child);
                ordered.Add(child);
                continue;
            }
            if (row.Id is { } fresh && !Ids.IsV7(fresh))
            {
                throw Problem.BadRequest("JSON inválido: " + Ids.NotV7Message(fresh)).ToException();
            }
            child = new TChild { Id = row.Id ?? Ids.New() };
            apply(row, child);
            ordered.Add(child);
        }
        stored.Clear();
        stored.AddRange(ordered);
    }
}
