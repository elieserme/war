using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static void MapTrash(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapGet("/trash", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.EffectiveTrashPermission(), ct);
            var paging = PageRequest.Parse(ctx.Request.Query);

            var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                // A deletion belongs in the trash only until the next revision of that entity.
                var listCmd = conn.Sql("""
                    select ar.revision_id, rev."timestamp", rev.user_id, ar.data
                    from public.audit_record ar
                    join public.audit_revision rev on rev.company_uuid = ar.company_uuid and rev.id = ar.revision_id
                    where (ar.tenant_id, ar.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and ar.entity_type = $2 and ar.rev_type = 2
                      and not exists (
                          select 1 from public.audit_record newer
                          where newer.tenant_id = ar.tenant_id and newer.company_uuid = ar.company_uuid
                            and newer.entity_type = ar.entity_type and newer.entity_id = ar.entity_id
                            and newer.revision_id > ar.revision_id
                      )
                    order by ar.revision_id desc, ar.entity_id desc
                    """);

                var page = new JsonArray();
                long visible = 0;
                await using var reader = await listCmd.ExecuteReaderAsync([caller.CompanyId, spec.Entity], cancellationToken: token);
                while (await reader.ReadAsync(token))
                {
                    if (JsonNode.Parse(reader.GetString(3)) is not JsonObject snapshot) continue;
                    var rec = HydrateFromSnapshot(spec, snapshot);
                    if (!CanCallerSee(caller, spec, rec)) continue;

                    // Permissions apply before pagination. Keep counting after the page fills.
                    var index = visible++;
                    if (index < paging.Offset || page.Count >= paging.Size) continue;
                    page.Add((JsonNode)new JsonObject
                    {
                        ["revision"] = reader.GetInt64(0),
                        ["type"] = "delete",
                        ["timestamp"] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["userId"] = reader.IsDBNull(2) ? null : reader.GetGuid(2).ToString(),
                        ["data"] = PresentRecord(caller, rec, ctx.RequestServices)
                    });
                }
                return (page, visible);
            }, ct);

            PaginationHeaders.Apply(ctx, paging, total);
            return Results.Text(items.ToJsonString(), "application/json");
        }).WithSummary($"List deleted {spec.Entity} records");
    }

    private static void MapRevisions(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapGet("/{id}/revisions", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("audit"), ct);
            var uuid = ParsePathGuid(id);

            var arr = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var cmd = conn.Sql("""
                    select ar.revision_id, ar.rev_type, rev."timestamp", rev.user_id, ar.data
                    from public.audit_record ar
                    join public.audit_revision rev on rev.company_uuid = ar.company_uuid and rev.id = ar.revision_id
                    where (ar.tenant_id, ar.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and ar.entity_type = $2 and ar.entity_id = $3
                    order by ar.revision_id asc
                    """);

                var list = new JsonArray();
                CrudRecord? latestRec = null;
                await using (var reader = await cmd.ExecuteReaderAsync([caller.CompanyId, spec.Entity, uuid], cancellationToken: token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        var revType = reader.GetInt16(1) switch
                        {
                            0 => "create",
                            1 => "update",
                            2 => "delete",
                            _ => "unknown"
                        };
                        var dataJson = reader.GetString(4);
                        JsonNode? presented;
                        if (JsonNode.Parse(dataJson) is JsonObject parsedObj)
                        {
                            latestRec = HydrateFromSnapshot(spec, parsedObj);
                            presented = PresentRecord(caller, latestRec, ctx.RequestServices);
                        }
                        else
                        {
                            presented = JsonNode.Parse(dataJson);
                        }
                        list.Add((JsonNode)new JsonObject
                        {
                            ["revision"] = reader.GetInt64(0),
                            ["type"] = revType,
                            ["timestamp"] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                            ["userId"] = reader.IsDBNull(3) ? null : reader.GetGuid(3).ToString(),
                            ["data"] = presented
                        });
                    }
                }
                if (list.Count == 0)
                {
                    var current = await ReadByIdAsync(conn, caller, spec, uuid, token);
                    if (current is null || !CanCallerSee(caller, spec, current))
                        throw ProblemException.NotFound();
                }
                else if (latestRec is not null && !CanCallerSee(caller, spec, latestRec))
                {
                    throw ProblemException.NotFound();
                }
                return list;
            }, ct);

            return Results.Text(arr.ToJsonString(), "application/json");
        }).WithSummary($"Get {spec.Entity} audit revisions");
    }
}
