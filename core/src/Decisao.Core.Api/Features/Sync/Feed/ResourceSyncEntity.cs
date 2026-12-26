using System.Data;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sync;

public sealed class ResourceSyncEntity(
    string name,
    ResourceSpec spec,
    Action<SyncSessionContext, SqlQueryBuilder>? extraScope = null)
    : SyncEntity(name, spec.ActionPermission("read"))
{
    private readonly string _selectByIds = $"""
        select id, {string.Join(", ", spec.Fields.Select(f => f.SqlColumn))}
        from {spec.Table}
        where tenant_id = $1 and company_uuid = $2 and id = any($3) and deleted_at is null
        """;

    public override string? AuditType => spec.Entity;

    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, spec.Table, qb =>
        {
            qb.Push(" and t.updated_at is not null");
            extraScope?.Invoke(s, qb);
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql(_selectByIds, s.Transaction);
        var rows = await GenericCrudEngine.ReadRecordsAsync(cmd, [s.Caller.TenantId, s.Caller.CompanyUuid, ids], spec, ct);
        await GenericCrudEngine.LoadChildrenAsync(s.Connection, s.Caller.CompanyId, rows, ct, s.Transaction);
        if (spec.Hooks is not null)
            await spec.Hooks.PreloadAsync(s.Connection, s.Transaction, s.Caller, rows, ct);

        var dict = new Dictionary<Guid, JsonNode?>(rows.Count);
        foreach (var rec in rows)
            dict[rec.Id!.Value] = GenericCrudEngine.PresentRecord(s.Caller, rec, s.Services);
        return dict;
    }

    public override Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) =>
        QueryAliveIdsAsync(s, spec.Table, ids, ct);
}
