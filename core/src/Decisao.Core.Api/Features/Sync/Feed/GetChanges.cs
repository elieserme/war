using System.Data;
using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sync;

public static partial class SyncEndpoints
{
    private static async Task<IResult> GetChangesAsync(HttpContext ctx, DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
        var query = ctx.Request.Query;

        var profileRaw = query["profile"].FirstOrDefault();
        var mobile = profileRaw switch
        {
            null or "" or "desktop" => false,
            "mobile" => true,
            _ => throw ProblemException.Invalid("profile", "Informe desktop ou mobile.")
        };

        var limit = SyncFeed.DefaultLimit;
        var limitRaw = query["limit"].FirstOrDefault();
        if (!string.IsNullOrEmpty(limitRaw))
        {
            if (!int.TryParse(limitRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
                parsed < 1 || parsed > SyncFeed.MaxLimit)
            {
                throw ProblemException.Invalid("limit", "Informe um limite de 1 a 1000.");
            }
            limit = parsed;
        }

        var stores = caller.Access.StoreIds;
        var scope = SyncFeed.ScopeOf(caller, stores, mobile, settings.SyncGeneration);
        var cursor = SyncCursor.Decode(query["since"].FirstOrDefault(), scope);
        var horizon = DateTime.UtcNow - SyncFeed.Settle;

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await CheckDeviceQueryAsync(conn, null, caller, query, token);

            var changes = new JsonArray();
            var more = false;
            var remaining = limit;

            // Read the checkpoint, rows and deletions from one snapshot so the cursor describes this page.
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var session = new SyncSessionContext(conn, tx, caller, ctx.RequestServices, stores, mobile);

            var checkpoint = await cursor.BindScopeAndCheckHistoryAsync(session, token);
            var allowed = SyncFeed.Entities.Where(e => caller.Can(e.Permission));
            foreach (var group in allowed.Chunk(SyncFeed.PositionBatchSize))
            {
                if (remaining == 0) break;
                var pages = await SyncFeed.ReadPositionsAsync(session, group, cursor, horizon, remaining + 1, token);
                for (var i = 0; i < group.Length && remaining > 0; i++)
                {
                    var entity = group[i];
                    var page = pages[i];
                    // Earlier entities may have consumed part of this batch's original budget.
                    if (page.Count > remaining)
                    {
                        page.RemoveRange(remaining, page.Count - remaining);
                        more = true;
                    }
                    if (page.Count == 0) continue;

                    var views = await entity.PresentAsync(session, page.Select(p => p.Id).ToArray(), token);
                    cursor.Entities[entity.Name] = page[^1];
                    foreach (var pos in page)
                    {
                        if (views.TryGetValue(pos.Id, out var view))
                        {
                            changes.Add((JsonNode)SyncFeed.MakeChange(entity.Name, "upsert", pos.Id, view));
                            remaining--;
                        }
                    }
                }
            }

            if (remaining == 0)
            {
                more = true;
            }
            else
            {
                var byType = SyncFeed.Entities
                    .Where(e => e.AuditType is not null && caller.Can(e.Permission))
                    .ToDictionary(e => e.AuditType!, StringComparer.Ordinal);
                var kinds = byType.Keys.ToArray();
                if (kinds.Length > 0)
                {
                    var delCmd = conn.Sql($"""
                        select r.revision_id, r.entity_type, r.entity_id, v."timestamp"
                        from audit_record r
                        join audit_revision v on v.company_uuid = r.company_uuid and v.id = r.revision_id
                        where r.tenant_id = $1 and r.company_uuid = $2 and r.rev_type = 2 and r.revision_id > $3 and r.entity_type = any($4)
                        order by r.revision_id
                        limit {remaining + 1}
                        """, tx);

                    var rawDeletes = new List<(long RevId, string EntityType, Guid EntityId, long Timestamp)>();
                    await using (var r = await delCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, cursor.Deletes, kinds], cancellationToken: token))
                    {
                        while (await r.ReadAsync(token))
                            rawDeletes.Add((r.GetInt64(0), r.GetString(1), r.GetGuid(2), r.GetInt64(3)));
                    }

                    var untilMs = new DateTimeOffset(DateTime.SpecifyKind(horizon, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                    var found = rawDeletes.TakeWhile(d => d.Timestamp <= untilMs).ToList();
                    var delFull = found.Count > remaining;
                    if (delFull) found.RemoveAt(remaining);

                    if (found.Count > 0)
                    {
                        // A later restore can make a deletion obsolete before the client pulls it.
                        var alive = new HashSet<Guid>();
                        foreach (var grp in found.GroupBy(d => d.EntityType))
                        {
                            var aliveIds = await byType[grp.Key].AliveAsync(session, grp.Select(d => d.EntityId).Distinct().ToArray(), token);
                            alive.UnionWith(aliveIds);
                        }
                        cursor.Deletes = found[^1].RevId;
                        foreach (var d in found)
                        {
                            if (!alive.Contains(d.EntityId))
                                changes.Add((JsonNode)SyncFeed.MakeChange(byType[d.EntityType].Name, "delete", d.EntityId));
                        }
                    }
                    more |= delFull;
                }
            }

            if (changes.Count != 0 || cursor.Checkpoint == null) cursor.Checkpoint = checkpoint;
            await tx.CommitAsync(token);

            return new JsonObject
            {
                ["cursor"] = cursor.Encode(),
                ["more"] = more,
                ["scope"] = scope,
                ["changes"] = changes
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }
}
