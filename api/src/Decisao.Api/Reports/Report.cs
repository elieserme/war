using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Decisao.Api.Auth;
using Decisao.Api.Core;
using Decisao.Api.Stock;
using Decisao.Api.Util;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Decisao.Api.Reports;

/// <summary>
/// A report of 04 §12.2: its catalog entry (parameters, columns, orientation of the PDF)
/// and the query that the three formats share (02 §17.1). The queries are SQL on the
/// connection of the request, each with tenant_id = @tenant on its tables.
/// </summary>
public abstract class Report(string id, string title, string description, string fileName, string? permission, bool landscape,
    List<Report.Column> columns, params Report.Param[] parameters)
{
    public const string Text = "text", Money = "money", Quantity = "quantity", Percent = "percent", Integer = "integer",
        Date = "date", DateTime = "datetime";

    // The parameter types of the catalog
    public const string PDate = "date", PMonth = "month", PUuid = "uuid", PEnum = "enum", PBoolean = "boolean", PDecimal = "decimal";

    // The period of dateFrom and dateTo (04 §12.2)
    public const int MaxPeriodDays = 366;

    public sealed record Param(string Name, string Label, string Type, bool Required, string? DefaultValue, List<string>? Values)
    {
        public static Param Of(string name, string label, string type) => new(name, label, type, false, null, null);

        public static Param Need(string name, string label, string type) => new(name, label, type, true, null, null);

        public static Param Choice(string name, string label, string defaultValue, params string[] values) =>
            new(name, label, PEnum, false, defaultValue, [.. values]);

        public static Param Flag(string name, string label, bool defaultValue) =>
            new(name, label, PBoolean, false, defaultValue ? "true" : "false", null);

        public static Param Number(string name, string label, string defaultValue) => new(name, label, PDecimal, false, defaultValue, null);

        public static Param Enum(string name, string label, bool required, string enumName) =>
            new(name, label, PEnum, required, null, Enums.All[enumName].Select(o => o.Value).ToList());
    }

    /// <summary>
    /// A column of the rows: key of the row, label for the CSV and the screens, type for the
    /// formatting, and whether it is summed (by group and in the total)
    /// </summary>
    public sealed record Column(string Key, string Label, string Type, bool Sum)
    {
        public static Column Of(string key, string label, string type = Text) => new(key, label, type, false);

        public static Column MoneyOf(string key, string label) => new(key, label, Money, true);

        public static Column Summed(string key, string label, string type) => new(key, label, type, true);
    }

    public sealed class Row : Dictionary<string, object?>;

    // count and the sums of the summed columns
    public sealed class Totals : Dictionary<string, object?>;

    /// <summary>
    /// The result: the visible columns (without the cost columns when the user cannot see
    /// them), the rows (with the key "group" when grouped), and the lines after the totals
    /// </summary>
    public sealed record Data(List<Column> Columns, List<Row> Rows, List<string> Notes)
    {
        public Data(List<Column> columns, List<Row> rows) : this(columns, rows, []) { }
    }

    public string Id => id;
    public string Title => title;
    public string Description => description;
    public string FileName => fileName;

    // Who may emit it; null when the report decides by itself (cash-session)
    public string? Permission => permission;
    public bool Landscape => landscape;
    public List<Param> Params => [.. parameters];
    public List<Column> Columns => columns;

    // Whether the rows carry the key "group" (a header and subtotals in the PDF)
    public virtual bool Grouped => false;

    public virtual string GroupLabel => "Grupo";

    public virtual Task<bool> Allowed(Current current) => current.Can(permission!);

    public abstract Task<Data> Query(Context context);

    protected List<Column> Without(params string[] keys) => columns.Where(c => !keys.Contains(c.Key)).ToList();

    protected static Row RowOf(params object?[] keysAndValues)
    {
        var row = new Row();
        for (var i = 0; i < keysAndValues.Length; i += 2)
        {
            row[(string)keysAndValues[i]!] = keysAndValues[i + 1];
        }
        return row;
    }

    protected static decimal Round(decimal value, int places) => Decimals.ToScale(value, places);

    // The validated parameters, the user and the filters as text (02 §17.2)
    public sealed class Context(AppDb db, Current current, Dictionary<string, object> values)
    {
        public AppDb Db => db;
        public List<string> Filters { get; } = [];

        public Task<bool> Can(string permission) => current.Can(permission);

        public Guid UserId => current.UserId;

        public DateOnly? Date(string name) => values.GetValueOrDefault(name) as DateOnly?;

        // dateFrom and dateTo as instants in the company's zone: [start of dateFrom, start of the day after dateTo)
        public DateTimeOffset Start => StockQueries.StartOfDay(Date("dateFrom")!.Value);

        public DateTimeOffset End => StockQueries.StartOfDay(Date("dateTo")!.Value.AddDays(1));

        public DateOnly? Month(string name) => values.GetValueOrDefault(name) as DateOnly?;

        public Guid? Uuid(string name) => values.GetValueOrDefault(name) as Guid?;

        public string? String(string name) => values.GetValueOrDefault(name) as string;

        public bool Flag(string name) => values.GetValueOrDefault(name) is true;

        public decimal Decimal(string name) => (decimal)values[name];

        // A filter shown in the PDF header, when it has a value
        public void Filter(string label, object? value)
        {
            if (value is not null && !string.IsNullOrWhiteSpace(value.ToString()))
            {
                Filters.Add(label + ": " + value);
            }
        }

        // The name of the row in the parameter, for the filters; 422 when it does not exist
        public async Task<string?> NameOf(string table, string param, string field = "name")
        {
            if (Uuid(param) is not { } id)
            {
                return null;
            }
            var rows = await Rows($"select {field} from {table} where id = @p0 and tenant_id = @tenant", id);
            return rows.Count == 0 ? throw Problem.Validation(param, "Registro não encontrado.") : rows[0][0] as string;
        }

        // The rows of a query; @p0, @p1... are the arguments
        public Task<List<object?[]>> Rows(string sql, params object?[] arguments) => Sql.Rows(db, sql, arguments);

        public async Task<object?> Scalar(string sql, params object?[] arguments) => (await Rows(sql, arguments)).FirstOrDefault()?[0];

        public Task<List<Guid>> WithSubcategories(Guid id) => Registers.Categories.WithSubcategories(db, id);

        // The names of the users by id, looked up once each
        private readonly Dictionary<Guid, string> names = [];

        public async Task<string?> UserName(Guid? id)
        {
            if (id is not { } user)
            {
                return null;
            }
            if (!names.TryGetValue(user, out var name))
            {
                name = await db.Set<User>().AsNoTracking().Where(u => u.Id == user).Select(u => u.Name).FirstOrDefaultAsync()
                    ?? user.ToString();
                names[user] = name;
            }
            return name;
        }
    }
}

/// <summary>Conditions added only when their value is given (CustomWhere), for the SQL of the reports</summary>
public sealed class Where(int first = 0)
{
    private readonly StringBuilder sql = new();
    public List<object?> Arguments { get; } = [];

    // sql with "?" for the value, skipped when the value is null
    public Where And(string condition, object? value)
    {
        if (value is not null)
        {
            sql.Append(" and ").Append(condition.Replace("?", "@p" + (first + Arguments.Count)));
            Arguments.Add(value);
        }
        return this;
    }

    public Where And(bool when, string condition)
    {
        if (when)
        {
            sql.Append(" and ").Append(condition);
        }
        return this;
    }

    public override string ToString() => sql.ToString();
}

public static class Sql
{
    /// <summary>
    /// The rows of a query on the connection of the context; @tenant is the company of the context,
    /// and a query without it is refused, as nothing else keeps it in the company. Dates come
    /// as DateOnly, instants as DateTimeOffset, numbers as decimal or long.
    /// </summary>
    public static async Task<List<object?[]>> Rows(AppDb db, string sql, params object?[] arguments)
    {
        if (!sql.Contains("@tenant", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Report SQL without tenant_id = @tenant: " + sql);
        }
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var tenant = command.CreateParameter();
        tenant.ParameterName = "tenant";
        tenant.Value = db.TenantId;
        command.Parameters.Add(tenant);
        for (var i = 0; i < arguments.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "p" + i;
            parameter.Value = arguments[i] switch
            {
                null => DBNull.Value,
                DateTimeOffset instant => instant.ToUniversalTime(),
                System.Collections.IEnumerable list and not string => list,
                var value => value,
            };
            command.Parameters.Add(parameter);
        }
        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : Read(reader, i);
            }
            rows.Add(row);
        }
        return rows;
    }

    private static object Read(DbDataReader reader, int i) => reader.GetDataTypeName(i) switch
    {
        "date" => reader.GetFieldValue<DateOnly>(i),
        "timestamp with time zone" => reader.GetFieldValue<DateTimeOffset>(i),
        "integer" or "smallint" or "bigint" => Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture),
        _ => reader.GetValue(i),
    };
}

/// <summary>
/// The CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, numbers with a decimal
/// comma and dates as dd/MM/yyyy, as a spreadsheet in pt-BR opens them.
/// </summary>
public static class ReportCsv
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Of(Report report, Report.Data data)
    {
        var csv = new StringBuilder("﻿");
        var header = new List<string>();
        if (report.Grouped)
        {
            header.Add(report.GroupLabel);
        }
        header.AddRange(data.Columns.Select(c => c.Label));
        Line(csv, header);
        foreach (var row in data.Rows)
        {
            var values = new List<string>();
            if (report.Grouped)
            {
                values.Add(Text(row.GetValueOrDefault("group")));
            }
            values.AddRange(data.Columns.Select(c => Text(row.GetValueOrDefault(c.Key))));
            Line(csv, values);
        }
        return csv.ToString();
    }

    private static void Line(StringBuilder csv, List<string> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                csv.Append(';');
            }
            var value = values[i];
            if (value.Contains(';') || value.Contains('"') || value.Contains('\n'))
            {
                value = '"' + value.Replace("\"", "\"\"") + '"';
            }
            csv.Append(value);
        }
        csv.Append("\r\n");
    }

    public static string Text(object? value) => value switch
    {
        null => "",
        decimal number => number.ToString(CultureInfo.InvariantCulture).Replace('.', ','),
        DateOnly date => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        DateTimeOffset instant => TimeZoneInfo.ConvertTime(instant, Clock.Zone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        bool flag => flag ? "Sim" : "Não",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    // R$ 1.234,56, for the lines of text of the reports
    public static string Money(decimal value) => "R$ " + value.ToString("#,##0.00", PtBr);

    // 12.345.678/0001-95 (also the alphanumeric CNPJ)
    public static string Cnpj(string? cnpj) => cnpj is not { Length: 14 }
        ? cnpj ?? ""
        : $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";

    public static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// The PDF of a report (02 §17): the header (logo, company, title, filters), the table of
/// the visible columns with group subtotals and the totals, the notes, and the footer
/// (when and by whom, pages). At most REPORT_MAX_CONCURRENT at once; the others wait up to
/// REPORT_TIMEOUT_SECONDS.
/// </summary>
public sealed class ReportRenderer
{
    public sealed record Header(string CompanyName, string CompanyCnpj, byte[]? CompanyLogo, string Title, string Filters,
        DateTimeOffset GeneratedAt, string? GeneratedBy);

    private readonly SemaphoreSlim permits;
    private readonly TimeSpan timeout;

    public ReportRenderer(Settings settings)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        permits = new SemaphoreSlim(settings.ReportMaxConcurrent);
        timeout = TimeSpan.FromSeconds(settings.ReportTimeoutSeconds);
    }

    public async Task<byte[]> Pdf(Report report, Report.Data data, Report.Totals totals, Header header)
    {
        if (!await permits.WaitAsync(timeout))
        {
            throw new Problem(503, "service_unavailable", "Serviço indisponível", "Muitos relatórios sendo gerados; tente de novo em instantes.");
        }
        try
        {
            return await Task.Run(() => Render(report, data, totals, header));
        }
        finally
        {
            permits.Release();
        }
    }

    private static byte[] Render(Report report, Report.Data data, Report.Totals totals, Header header)
    {
        var columns = data.Columns;
        return Document.Create(document => document.Page(page =>
        {
            page.Size(report.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(24);
            page.DefaultTextStyle(text => text.FontSize(8));
            page.Header().PaddingBottom(8).Row(row =>
            {
                if (header.CompanyLogo is { } logo)
                {
                    row.ConstantItem(56).Height(40).Image(logo).FitArea();
                    row.ConstantItem(8);
                }
                row.RelativeItem().Column(column =>
                {
                    column.Item().Text(header.CompanyName).Bold().FontSize(11);
                    column.Item().Text("CNPJ " + header.CompanyCnpj).FontColor(Colors.Grey.Darken1);
                    column.Item().PaddingTop(4).Text(header.Title).Bold().FontSize(13);
                    if (header.Filters.Length > 0)
                    {
                        column.Item().Text(header.Filters).FontColor(Colors.Grey.Darken2);
                    }
                });
            });
            page.Content().Column(content =>
            {
                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(definition =>
                    {
                        foreach (var column in columns)
                        {
                            if (column.Type == Report.Text)
                            {
                                definition.RelativeColumn(2);
                            }
                            else
                            {
                                definition.RelativeColumn();
                            }
                        }
                    });
                    table.Header(row =>
                    {
                        foreach (var column in columns)
                        {
                            Align(row.Cell().Background(Colors.Grey.Lighten3).Padding(3), column).Text(column.Label).Bold();
                        }
                    });
                    string? group = null;
                    var subtotal = new Dictionary<string, decimal>();
                    void Subtotal()
                    {
                        if (group is null || !columns.Any(c => c.Sum))
                        {
                            return;
                        }
                        foreach (var column in columns)
                        {
                            var cell = Align(table.Cell().BorderTop(0.5f).Padding(3), column);
                            if (column.Sum)
                            {
                                cell.Text(Format(subtotal.GetValueOrDefault(column.Key), column)).Bold();
                            }
                            else if (column == columns[0])
                            {
                                cell.Text("Subtotal").Bold();
                            }
                        }
                    }
                    foreach (var row in data.Rows)
                    {
                        if (report.Grouped && row.GetValueOrDefault("group") as string is { } current && current != group)
                        {
                            Subtotal();
                            group = current;
                            subtotal.Clear();
                            table.Cell().ColumnSpan((uint)columns.Count).PaddingTop(6).Padding(3).Text(current).Bold().FontSize(9);
                        }
                        foreach (var column in columns)
                        {
                            var value = row.GetValueOrDefault(column.Key);
                            if (column.Sum && value is decimal or long)
                            {
                                subtotal[column.Key] = subtotal.GetValueOrDefault(column.Key) + Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                            }
                            Align(table.Cell().BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten2).Padding(3), column)
                                .Text(Format(value, column));
                        }
                    }
                    Subtotal();
                });
                content.Item().PaddingTop(6).Text(text =>
                {
                    text.Span($"Total ({totals["count"]})").Bold();
                    foreach (var column in columns.Where(c => c.Sum))
                    {
                        text.Span($"   ·   {column.Label}: {Format(totals.GetValueOrDefault(column.Key), column)}");
                    }
                });
                if (data.Rows.Count == 0)
                {
                    content.Item().PaddingTop(6).Text("Nenhum registro encontrado para os filtros informados.").Italic();
                }
                foreach (var note in data.Notes)
                {
                    content.Item().PaddingTop(2).Text(note);
                }
            });
            page.Footer().Row(row =>
            {
                row.RelativeItem().Text($"Emitido em {TimeZoneInfo.ConvertTime(header.GeneratedAt, Clock.Zone):dd/MM/yyyy HH:mm}"
                    + (header.GeneratedBy is null ? "" : " por " + header.GeneratedBy)).FontColor(Colors.Grey.Darken1);
                row.RelativeItem().AlignRight().Text(text =>
                {
                    text.Span("Página ");
                    text.CurrentPageNumber();
                    text.Span(" de ");
                    text.TotalPages();
                });
            });
        })).WithMetadata(new DocumentMetadata { Title = header.Title, Author = header.CompanyName, Creator = "ERP" }).GeneratePdf();
    }

    private static IContainer Align(IContainer cell, Report.Column column) => column.Type == Report.Text ? cell : cell.AlignRight();

    // The patterns of the Java templates: R$ #,##0.00, #,##0.###, #,##0.00'%' and #,##0
    private static string Format(object? value, Report.Column column) => value switch
    {
        null => "",
        decimal number => column.Type switch
        {
            Report.Money => "R$ " + number.ToString("#,##0.00", ReportCsv.PtBr),
            Report.Percent => number.ToString("#,##0.00", ReportCsv.PtBr) + "%",
            Report.Integer => number.ToString("#,##0", ReportCsv.PtBr),
            _ => number.ToString("#,##0.###", ReportCsv.PtBr),
        },
        long number => number.ToString("#,##0", ReportCsv.PtBr),
        _ => ReportCsv.Text(value),
    };
}
