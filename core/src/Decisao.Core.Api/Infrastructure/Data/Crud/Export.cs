using System.Globalization;
using System.Text;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static void MapExport(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapGet("/export", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var queryParams = ExtractQueryParams(ctx.Request.Query);
            var filterCols = spec.FilterColumnsFor(caller);

            var where = BuildVisibleQuery(caller, spec, " where tenant_id = ");
            where.ApplyFilters(filterCols, queryParams, spec.SearchSqlColumns(), spec.ExtraFilterParams,
                inlineShortSearch: spec.Table == "product");
            spec.Hooks.Filter(ctx.Request.Query, where, caller);
            var orderBy = SqlQueryBuilder.BuildOrderBy(filterCols, queryParams, "id");

            var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var sql = $"select {spec.SelectColumnList} from {spec.Table}{where.Sql}{orderBy} limit 10000";
                if (spec.RowSecurity)
                    return await DbSession.ReadScopedAsync(conn, caller, sql, where.Parameters,
                        (reader, ct) => ReadRecordsAsync(reader, spec, ct), token);
                var cmd = conn.Sql(sql);
                return await ReadRecordsAsync(cmd, [.. where.Parameters], spec, token);
            }, ct);

            var format = (ctx.Request.Query["format"].FirstOrDefault() ?? "csv").Trim().ToLowerInvariant();
            if (format is not ("csv" or "json"))
                throw ProblemException.Invalid("format", "Use csv ou json.");
            if (format == "json")
            {
                ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{spec.Table}-{DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddHours(-3).DateTime):yyyy-MM-dd}.json\"";
                return WriteRecordsResult(caller, records, ctx.RequestServices);
            }

            var sb = new StringBuilder(Math.Max(512, records.Count * 128));
            var visibleFields = new List<(int Index, FieldSpec Field)>(spec.Fields.Count);
            sb.Append("id");
            for (var i = 0; i < spec.Fields.Count; i++)
            {
                var f = spec.Fields[i];
                if (f.Mode == FieldMode.Hidden) continue;
                if (!caller.Access.Owner && !string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission)) continue;
                visibleFields.Add((i, f));
                sb.Append(';').Append(f.JsonName);
            }
            sb.Append("\r\n");

            static string CsvEscape(string? raw)
            {
                if (string.IsNullOrEmpty(raw)) return string.Empty;
                if (raw[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
                    raw = "'" + raw;
                if (raw.IndexOfAny([';', '"', '\r', '\n']) < 0) return raw;
                return "\"" + raw.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            }

            foreach (var r in records)
            {
                sb.Append(r.Id?.ToString() ?? string.Empty);
                foreach (var (fi, f) in visibleFields)
                {
                    sb.Append(';');
                    var val = r.Values[fi];
                    if (val is null) continue;
                    var str = f.Kind switch
                    {
                        ColumnKind.Date => ((DateOnly)val).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ColumnKind.Instant => ((DateTimeOffset)val).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ColumnKind.Decimal => Math.Round((decimal)val, f.DecimalScale, MidpointRounding.AwayFromZero).ToString($"F{f.DecimalScale}", CultureInfo.InvariantCulture).Replace(".", ",", StringComparison.Ordinal),
                        ColumnKind.Bool => (bool)val ? "true" : "false",
                        ColumnKind.TextList => string.Join(",", (string[])val),
                        _ => Convert.ToString(val, CultureInfo.InvariantCulture)
                    };
                    sb.Append(CsvEscape(str));
                }
                sb.Append("\r\n");
            }

            var payload = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            var exportDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddHours(-3).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return Results.File(payload, "text/csv; charset=utf-8", $"{spec.Table}-{exportDate}.csv");
        }).WithSummary($"Export {spec.Entity} as CSV or JSON");
    }
}
