using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    public static JsonObject PresentRecord(CallerContext caller, CrudRecord record, IServiceProvider? services = null)
    {
        var obj = new JsonObject { ["id"] = record.Id?.ToString() };
        var spec = record.Spec;
        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (f.Mode == FieldMode.Hidden) continue;
            if (!string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission))
            {
                obj[f.JsonName] = null;
                continue;
            }
            obj[f.JsonName] = ToJsonNode(f, record.Values[i]);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            var arr = new JsonArray();
            foreach (var row in record.Children[c])
            {
                var childObj = new JsonObject { ["id"] = row.Id?.ToString() };
                for (var i = 0; i < child.Fields.Count; i++)
                {
                    var cf = child.Fields[i];
                    if (cf.Mode == FieldMode.Hidden) continue;
                    if ((!string.IsNullOrEmpty(cf.ReadPermission) && !caller.Can(cf.ReadPermission)) ||
                        spec.Hooks.ShouldMaskChildField(caller, record, child, cf))
                    {
                        childObj[cf.JsonName] = null;
                        continue;
                    }
                    childObj[cf.JsonName] = ToJsonNode(cf, row.Values[i]);
                }
                arr.Add((JsonNode)childObj);
            }
            obj[child.JsonName] = arr;
        }

        if (services is not null)
            spec.Hooks.Present(caller, record, obj, services);
        else
            spec.Hooks.Present(caller, record, obj);
        return obj;
    }

    private static JsonNode? ToJsonNode(FieldSpec f, object? value)
    {
        if (value is null) return null;
        return f.Kind switch
        {
            ColumnKind.Text => JsonValue.Create((string)value),
            ColumnKind.Bool => JsonValue.Create((bool)value),
            ColumnKind.Uuid => JsonValue.Create(((Guid)value).ToString()),
            ColumnKind.SmallInt => JsonValue.Create((short)value),
            ColumnKind.Int => JsonValue.Create((int)value),
            ColumnKind.BigInt => JsonValue.Create((long)value),
            ColumnKind.Decimal => JsonValue.Create(
                Math.Round((decimal)value, f.DecimalScale, MidpointRounding.AwayFromZero)
                    .ToString($"F{f.DecimalScale}", CultureInfo.InvariantCulture)),
            ColumnKind.Date => JsonValue.Create(((DateOnly)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ColumnKind.Instant => JsonValue.Create(((DateTimeOffset)value).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)),
            ColumnKind.Json => JsonNode.Parse((string)value),
            ColumnKind.TextList => BuildTextArray((string[])value),
            _ => JsonValue.Create(value.ToString())
        };
    }

    private static JsonArray BuildTextArray(string[] items)
    {
        var arr = new JsonArray();
        foreach (var item in items)
            arr.Add((JsonNode)JsonValue.Create(item)!);
        return arr;
    }
}
