using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Decisao.Core.Api.Infrastructure.Data;

public enum FieldMode
{
    ReadWrite,
    ReadOnly,
    Derived,
    Hidden
}

public sealed record FieldSpec(
    string JsonName,
    string SqlColumn,
    ColumnKind Kind,
    FieldMode Mode = FieldMode.ReadWrite,
    bool Required = false,
    bool NotBlank = false,
    int? MaxLength = null,
    decimal? MinValue = null,
    decimal? MaxValue = null,
    int DecimalScale = 2,
    string? Pattern = null,
    string? PatternMessage = null,
    object? DefaultValue = null,
    bool DefaultToday = false,
    Func<string, string?>? Transform = null,
    bool ExactFilter = false,
    string? ReadPermission = null,
    bool AllowBlankElements = false)
{
    private Regex? _compiledPattern;
    private JsonEncodedText? _encodedJsonName;

    public JsonEncodedText EncodedJsonName => _encodedJsonName ??= JsonEncodedText.Encode(JsonName);

    public bool MatchesPattern(string value)
    {
        if (Pattern is null) return true;
        _compiledPattern ??= new Regex($"^(?:{Pattern})$", RegexOptions.Compiled);
        return _compiledPattern.IsMatch(value);
    }
}

public sealed record ChildSpec(
    string JsonName,
    string Table,
    string ParentColumn,
    string OrderBySql,
    IReadOnlyList<FieldSpec> Fields)
{
    private JsonEncodedText? _encodedJsonName;
    private string? _selectManySql;
    private string? _selectSingleSql;
    private string? _scopedSingleSql;

    public JsonEncodedText EncodedJsonName => _encodedJsonName ??= JsonEncodedText.Encode(JsonName);

    public string SelectManySql => _selectManySql ??= BuildSelectSql($"and {ParentColumn} = any($2)");
    public string SelectSingleSql => _selectSingleSql ??= BuildSelectSql($"and {ParentColumn} = $2");

    internal string ScopedSingleSql => _scopedSingleSql ??= BuildSelectSql($"and {ParentColumn} = $3", scoped: true);

    private string BuildSelectSql(string parentPredicate, bool scoped = false)
    {
        var sb = new StringBuilder("select id, ").Append(ParentColumn);
        for (var i = 0; i < Fields.Count; i++)
            sb.Append(", ").Append(Fields[i].SqlColumn);
        sb.Append(" from ").Append(Table)
          .Append(scoped ? " where tenant_id = $1 and company_uuid = $2 "
              : " where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) ")
          .Append("and deleted_at is null ").Append(parentPredicate)
          .Append(" order by ").Append(OrderBySql);
        return sb.ToString();
    }
}
