using System.Text.Json.Nodes;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.CashSessions;
using Decisao.Api.Features.Enums;

namespace Decisao.Api.Features.Reports;

/// <summary>How a column is formatted</summary>
public enum ColumnKind { Text, Money, Quantity, Percent, Integer, Date, DateTime }

/// <summary>
/// A column of the rows: key of the row, label for the CSV and the screens, kind for the
/// formatting, and whether it is summed (by group and in the total)
/// </summary>
public sealed record Column(string Key, string Label, ColumnKind Kind = ColumnKind.Text, bool Sum = false)
{
    public static Column Money(string key, string label) => new(key, label, ColumnKind.Money, true);

    public static Column Summed(string key, string label, ColumnKind kind) => new(key, label, kind, true);

    public string KindName => Kind switch
    {
        ColumnKind.DateTime => "datetime",
        _ => Kind.ToString().ToLowerInvariant(),
    };

    public JsonObject Json() => new() { ["key"] = Key, ["label"] = Label, ["type"] = KindName, ["sum"] = Sum };
}

/// <summary>The type of a parameter of the catalog</summary>
public enum ParamKind { Date, Month, Uuid, Enum, Boolean, Decimal }

/// <summary>A parameter of a report; the allowed values of an enum are listed, or those of an enum of /v1/enums</summary>
public sealed record Param(string Name, string Label, ParamKind Kind, bool Required = false, string? Default = null,
    IReadOnlyList<string>? List = null, string? Enum = null)
{
    public static Param Of(string name, string label, ParamKind kind) => new(name, label, kind);

    public static Param Need(string name, string label, ParamKind kind) => new(name, label, kind, Required: true);

    public static Param Choice(string name, string label, string fallback, params string[] values) =>
        new(name, label, ParamKind.Enum, Default: fallback, List: values);

    public static Param Listed(string name, string label, bool required, params string[] values) =>
        new(name, label, ParamKind.Enum, required, List: values);

    public static Param Flag(string name, string label, bool fallback) =>
        new(name, label, ParamKind.Boolean, Default: fallback ? "true" : "false");

    public static Param Number(string name, string label, string fallback) => new(name, label, ParamKind.Decimal, Default: fallback);

    public static Param Enumerated(string name, string label, bool required, string enumName) =>
        new(name, label, ParamKind.Enum, required, Enum: enumName);

    public IReadOnlyList<string>? Values => Enum is not null ? EnumCatalog.Values(Enum) : List;

    public JsonObject Json() => new()
    {
        ["name"] = Name,
        ["label"] = Label,
        ["type"] = Kind.ToString().ToLowerInvariant(),
        ["required"] = Required,
        ["defaultValue"] = Default,
        ["values"] = Values is { } values ? new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray()) : null,
    };
}

/// <summary>
/// Who may emit a report: the permission, the permission and products.view_cost (all cost),
/// or the operators of a cash session (or cash_sessions.read_all)
/// </summary>
public sealed record ReportAccess(string Permission, bool WithCost = false, bool CashSession = false)
{
    public bool Allows(Caller caller) => CashSession
        ? caller.Can(CashSessions.CashSessions.ReadAll) || caller.Can("cash_sessions.open")
        : caller.Can(Permission) && (!WithCost || caller.Can(ReportCatalog.ViewCost));

    public string Required => CashSession ? "cash_sessions.open" : Permission;
}

/// <summary>
/// A report of 04 §12.2: its catalog entry (parameters, columns, orientation of the PDF) and
/// the query that the three formats share (02 §17.1). Group is the label of the groups, when
/// the rows carry "group" (a header and subtotals in the PDF, the first column of the CSV).
/// </summary>
public sealed record Report(string Id, string Title, string Description, string FileName, ReportAccess Access,
    IReadOnlyList<Column> Columns, IReadOnlyList<Param> Params, Func<ReportContext, Task<ReportData>> Query,
    bool Landscape = false, string? Group = null);

/// <summary>A row of a report: the values by key, in their order (with "group" when grouped)</summary>
public sealed class ReportRow
{
    private readonly List<string> keys = [];
    private readonly Dictionary<string, object?> values = [];

    public static ReportRow Of(params object?[] pairs)
    {
        var row = new ReportRow();
        for (var i = 0; i + 1 < pairs.Length; i += 2)
        {
            row[(string)pairs[i]!] = pairs[i + 1];
        }
        return row;
    }

    public object? this[string key]
    {
        get => values.GetValueOrDefault(key);
        set
        {
            if (!values.ContainsKey(key))
            {
                keys.Add(key);
            }
            values[key] = value;
        }
    }

    public JsonObject Json()
    {
        var o = new JsonObject();
        foreach (var k in keys)
        {
            o[k] = Cells.Json(values[k]);
        }
        return o;
    }
}

/// <summary>
/// The result: the visible columns (without the cost columns when the user cannot see them),
/// the rows, and the lines after the totals
/// </summary>
public sealed record ReportData(IReadOnlyList<Column> Columns, List<ReportRow> Rows, List<string>? Notes = null)
{
    public IReadOnlyList<string> Lines => Notes ?? [];
}

/// <summary>A total of the report: count and the sums of the summed columns</summary>
public sealed record Total(string Key, object Value);
