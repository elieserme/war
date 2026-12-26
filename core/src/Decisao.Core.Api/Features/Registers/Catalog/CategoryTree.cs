using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    private static async Task<IResult> GetCategoryTreeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductCategorySpec.ActionPermission("read"), ct);
        var records = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            DbSession.ReadScopedAsync(conn, caller, """
                select id, parent_id, name, slug, description, image_path, sort_order, active
                from active_product_category where tenant_id = $1 and company_uuid = $2
                and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                order by sort_order, name, id
                """, [caller.TenantId, caller.CompanyUuid],
                (reader, ct) => GenericCrudEngine.ReadRecordsAsync(reader, ProductCategorySpec, ct), token), ct);

        // A parent omitted from this scope must not hide an otherwise visible category.
        var known = records.Select(r => r.Id!.Value).ToHashSet();
        var byParent = new Dictionary<Guid, List<CrudRecord>>();
        var roots = new List<CrudRecord>();

        foreach (var rec in records)
        {
            var parentId = rec.GetGuid("parentId");
            if (parentId is null || !known.Contains(parentId.Value))
                roots.Add(rec);
            else
            {
                if (!byParent.TryGetValue(parentId.Value, out var children))
                    byParent[parentId.Value] = children = [];
                children.Add(rec);
            }
        }

        var visited = new HashSet<Guid>();
        JsonArray Build(List<CrudRecord> list)
        {
            var arr = new JsonArray();
            foreach (var r in list)
            {
                var id = r.Id!.Value;
                if (!visited.Add(id)) continue;
                var children = byParent.TryGetValue(id, out var sub) ? Build(sub) : new JsonArray();
                arr.Add((JsonNode)new JsonObject
                {
                    ["data"] = GenericCrudEngine.PresentRecord(caller, r, ctx.RequestServices),
                    ["children"] = children
                });
            }
            return arr;
        }

        return Results.Text(Build(roots).ToJsonString(), "application/json");
    }
}
