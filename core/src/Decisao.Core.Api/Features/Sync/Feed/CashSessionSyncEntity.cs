using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Sync;

public sealed class CashSessionSyncEntity() : SyncEntity("cash_session", "cash_sessions.open")
{
    public override string? AuditType => "CashSession";

    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, "cash_session", qb =>
        {
            qb.Push(" and t.updated_at is not null and t.operator_id = ").Bind(s.Caller.UserId);
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            if (s.Mobile)
                qb.Push(" and t.status = 'open'");
            else
                qb.Push(" and (t.status = 'open' or t.opened_at >= ").Bind(DateTimeOffset.UtcNow.AddDays(-SyncFeed.Window)).Push(")");
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql("""
            select id, store_id, financial_account_id, operator_id, status, opened_at, opening_amount,
                   closed_at, closing_amount_declared, closing_amount_expected, difference, closing_summary::text, notes, late_cash
            from cash_session
            where tenant_id = $1 and company_uuid = $2 and id = any($3)
            """, s.Transaction);

        var dict = new Dictionary<Guid, JsonNode?>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var resp = CashSessionsEndpoints.ReadSession(r);
            var json = JsonSerializer.Serialize(resp, AppJsonContext.Default.CashSessionResponse);
            dict[resp.Id] = JsonNode.Parse(json);
        }
        return dict;
    }

    public override Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) =>
        QueryAliveIdsAsync(s, "cash_session", ids, ct);
}
