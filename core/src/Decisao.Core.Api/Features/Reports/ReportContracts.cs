using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Features.Reports;

public sealed record ReportColumnDef(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("type")] string Kind,
    [property: JsonPropertyName("sum")] bool Total = false);

public sealed record ReportParamDef(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("required")] bool Required = false,
    [property: JsonPropertyName("defaultValue")] string? DefaultValue = null,
    [property: JsonPropertyName("values")] string[]? Values = null);

public sealed record ReportCatalogEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("permission")] string Permission,
    [property: JsonPropertyName("orientation")] string Orientation,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("formats")] string[] Formats,
    [property: JsonIgnore] ReportParamDef[]? RawParams = null,
    [property: JsonIgnore] string? Slug = null)
{
    [JsonPropertyName("params")]
    public ReportParamDef[] Params => RawParams ?? [];

    [JsonIgnore]
    public string FileSlug => string.IsNullOrEmpty(Slug) ? Id : Slug;

    // Only queries that read protected catalog tables need the PostgreSQL scope on their connection.
    [JsonIgnore]
    internal bool RequiresCatalogScope { get; init; }

    [JsonIgnore]
    internal bool RequiresPeriod => Params.Any(p => p.Name == "dateFrom" && p.Required);
}

public sealed record ReportDataResponse(
    [property: JsonPropertyName("report")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("generatedAt")] string GeneratedAt,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("rows")] Dictionary<string, string?>[] Rows,
    [property: JsonPropertyName("totals")] Dictionary<string, string> Totals,
    [property: JsonPropertyName("filters")] string[] Filters,
    [property: JsonPropertyName("notes")] string[] Notes);
