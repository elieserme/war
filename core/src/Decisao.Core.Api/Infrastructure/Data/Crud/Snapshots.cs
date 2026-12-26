using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    public static string BuildSnapshotJson(CrudRecord record)
    {
        var obj = new JsonObject { ["id"] = record.Id?.ToString() };
        for (var i = 0; i < record.Spec.Fields.Count; i++)
            obj[record.Spec.Fields[i].JsonName] = ToJsonNode(record.Spec.Fields[i], record.Values[i]);

        for (var c = 0; c < record.Spec.Children.Count; c++)
        {
            var child = record.Spec.Children[c];
            var arr = new JsonArray();
            foreach (var row in record.Children[c])
            {
                var co = new JsonObject { ["id"] = row.Id?.ToString() };
                for (var i = 0; i < child.Fields.Count; i++)
                    co[child.Fields[i].JsonName] = ToJsonNode(child.Fields[i], row.Values[i]);
                arr.Add((JsonNode)co);
            }
            obj[child.JsonName] = arr;
        }

        return obj.ToJsonString();
    }

    // Reapply current field permissions before returning a historical version to the caller.
    private static JsonNode? PresentSnapshot(ResourceSpec spec, CallerContext caller, string snapshotJson, IServiceProvider? services)
    {
        var parsed = JsonNode.Parse(snapshotJson);
        if (parsed is not JsonObject obj)
            return parsed;

        var rec = HydrateFromSnapshot(spec, obj);
        return PresentRecord(caller, rec, services);
    }

    private static CrudRecord HydrateFromSnapshot(ResourceSpec spec, JsonObject obj)
    {
        var record = new CrudRecord(spec);
        var ignoredErrors = new ValidationErrors();
        if (obj.TryGetPropertyValue("id", out var idNode) && idNode is JsonValue idVal &&
            idVal.TryGetValue<string>(out var idStr) && Guid.TryParse(idStr, out var gid))
        {
            record.Id = gid;
        }

        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (obj.TryGetPropertyValue(f.JsonName, out var node))
            {
                try { record.Values[i] = ParseFieldValue(f, node, f.JsonName, ignoredErrors, allowNullPrimitive: true); }
                catch { record.Values[i] = ResolveDefault(f); }
            }
            else
            {
                record.Values[i] = ResolveDefault(f);
            }
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            if (!obj.TryGetPropertyValue(child.JsonName, out var childNode) || childNode is not JsonArray arr)
                continue;
            for (var r = 0; r < arr.Count; r++)
            {
                if (arr[r] is not JsonObject itemObj) continue;
                var row = new ChildRow(child.Fields.Count);
                if (itemObj.TryGetPropertyValue("id", out var cidNode) && cidNode is JsonValue cjv &&
                    cjv.TryGetValue<string>(out var cidStr) && Guid.TryParse(cidStr, out var cid))
                {
                    row.Id = cid;
                }
                for (var fi = 0; fi < child.Fields.Count; fi++)
                {
                    var cf = child.Fields[fi];
                    if (itemObj.TryGetPropertyValue(cf.JsonName, out var fn))
                    {
                        try { row.Values[fi] = ParseFieldValue(cf, fn, cf.JsonName, ignoredErrors, allowNullPrimitive: true); }
                        catch { row.Values[fi] = ResolveDefault(cf); }
                    }
                    else
                    {
                        row.Values[fi] = ResolveDefault(cf);
                    }
                }
                record.Children[c].Add(row);
            }
        }

        return record;
    }
}
