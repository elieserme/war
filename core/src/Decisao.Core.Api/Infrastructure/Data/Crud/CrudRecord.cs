using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Infrastructure.Data;

public sealed class CrudRecord
{
    public ResourceSpec Spec { get; }
    public Guid? Id { get; set; }
    public object?[] Values { get; }
    public List<ChildRow>[] Children { get; }
    private HashSet<string>? _providedFields;
    public HashSet<string> ProvidedFields => _providedFields ??= new(StringComparer.Ordinal);
    public JsonObject? RawBody { get; set; }
    public object? Preloaded { get; set; }
    public IServiceProvider? Services { get; set; }

    public CrudRecord(ResourceSpec spec)
    {
        Spec = spec;
        Values = new object?[spec.Fields.Count];
        if (spec.Children.Count == 0)
        {
            Children = [];
        }
        else
        {
            Children = new List<ChildRow>[spec.Children.Count];
            for (var i = 0; i < Children.Length; i++)
                Children[i] = [];
        }
    }

    public object? Get(string jsonName)
    {
        var idx = Spec.FieldIndex(jsonName);
        return idx >= 0 ? Values[idx] : null;
    }

    public void Set(string jsonName, object? value)
    {
        var idx = Spec.FieldIndex(jsonName);
        if (idx >= 0) Values[idx] = value;
    }

    public string? GetString(string jsonName) => Get(jsonName) as string;
    public bool GetBool(string jsonName) => Get(jsonName) is true;
    public Guid? GetGuid(string jsonName) => Get(jsonName) is Guid g ? g : null;
    public decimal GetDecimal(string jsonName) => Get(jsonName) is decimal d ? d : 0m;
    public decimal? GetNullableDecimal(string jsonName) => Get(jsonName) is decimal d ? d : null;
    public DateTimeOffset? GetInstant(string jsonName) => Get(jsonName) is DateTimeOffset dt ? dt : null;

    public CrudRecord Clone()
    {
        var copy = new CrudRecord(Spec) { Id = Id };
        Array.Copy(Values, copy.Values, Values.Length);
        for (var c = 0; c < Children.Length; c++)
        {
            foreach (var row in Children[c])
            {
                var rCopy = new ChildRow(row.Values.Length) { Id = row.Id };
                Array.Copy(row.Values, rCopy.Values, row.Values.Length);
                copy.Children[c].Add(rCopy);
            }
        }
        return copy;
    }
}

public sealed class ChildRow
{
    public Guid? Id { get; set; }
    public object?[] Values { get; }

    public ChildRow(int fieldCount)
    {
        Values = new object?[fieldCount];
    }

    public object? Get(ChildSpec spec, string jsonName)
    {
        for (var i = 0; i < spec.Fields.Count; i++)
            if (spec.Fields[i].JsonName == jsonName) return Values[i];
        return null;
    }

    public void Set(ChildSpec spec, string jsonName, object? value)
    {
        for (var i = 0; i < spec.Fields.Count; i++)
            if (spec.Fields[i].JsonName == jsonName) { Values[i] = value; return; }
    }
}
