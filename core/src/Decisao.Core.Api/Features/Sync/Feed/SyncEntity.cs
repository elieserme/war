using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

public sealed record SyncSessionContext(
    NpgsqlConnection Connection,
    NpgsqlTransaction Transaction,
    CallerContext Caller,
    IServiceProvider Services,
    Guid[] Stores,
    bool Mobile);

public abstract class SyncEntity(string name, string permission)
{
    public string Name => name;
    public string Permission => permission;
    public virtual string? AuditType => null;

    public abstract SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take);
    public abstract Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct);
    public virtual Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) => Task.FromResult(new List<Guid>());

    protected static SqlQueryBuilder Positions(
        SyncSessionContext s,
        string table,
        Action<SqlQueryBuilder> appendWhere,
        SyncPosition? after,
        DateTime horizon,
        int take)
    {
        var qb = new SqlQueryBuilder($"select t.updated_at, t.id from {table} t where t.tenant_id = ")
            .BindTenant(s.Caller, "t.");
        qb.Push(" and t.deleted_at is null");
        appendWhere(qb);
        qb.Push(" and t.updated_at <= ").Bind(new DateTimeOffset(DateTime.SpecifyKind(horizon, DateTimeKind.Utc)));
        if (after is { } last)
        {
            qb.Push(" and (t.updated_at, t.id) > (")
              .Bind(new DateTimeOffset(DateTime.SpecifyKind(last.At, DateTimeKind.Utc)))
              .Push(", ")
              .Bind(last.Id)
              .Push(")");
        }
        return qb.Push(" order by t.updated_at, t.id limit ").Bind(take);
    }

    protected static async Task<List<Guid>> QueryAliveIdsAsync(
        SyncSessionContext s,
        string table,
        Guid[] ids,
        CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql($"select id from {table} where tenant_id = $1 and company_uuid = $2 and id = any($3) and deleted_at is null", s.Transaction);
        var list = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
            list.Add(r.GetGuid(0));
        return list;
    }
}
