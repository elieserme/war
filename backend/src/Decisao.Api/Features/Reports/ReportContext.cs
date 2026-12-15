using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Reports;

/// <summary>The validated parameters, the user, the reads and the filters as text (02 §17.2)</summary>
public sealed class ReportContext(SqlReader reader, Caller caller, Report report, IReadOnlyDictionary<string, object> values, CancellationToken ct)
{
    private readonly List<string> filters = [];
    private readonly Dictionary<Guid, string> names = [];

    public AppDbContext Db => reader.Db;

    public Caller Caller => caller;

    /// <summary>The columns of the catalog entry</summary>
    public IReadOnlyList<Column> Columns => report.Columns;

    public CancellationToken Cancellation => ct;

    public IReadOnlyList<string> Filters => filters;

    public ReportSql Sql(string text) => reader.Sql(text);

    public Task<List<object?[]>> Rows(ReportSql sql) => reader.Rows(sql, ct);

    public Task<object?> Scalar(ReportSql sql) => reader.Scalar(sql, ct);

    public DateOnly? Date(string name) => values.TryGetValue(name, out var v) && v is DateOnly d ? d : null;

    public Guid? Uuid(string name) => values.TryGetValue(name, out var v) && v is Guid id ? id : null;

    public string? String(string name) => values.TryGetValue(name, out var v) ? v as string : null;

    public string StringOr(string name, string fallback) => String(name) ?? fallback;

    public bool Flag(string name) => values.TryGetValue(name, out var v) && v is true;

    public decimal Decimal(string name) => values.TryGetValue(name, out var v) && v is decimal d ? d : 0m;

    public bool Can(string permission) => caller.Can(permission);

    public Guid UserId => caller.UserId;

    /// <summary>dateFrom as an instant of the company: the start of the day</summary>
    public DateTime Start => Clock.StartOfDay(Date("dateFrom") ?? Clock.Today());

    /// <summary>The start of the day after dateTo</summary>
    public DateTime End => Clock.StartOfDay((Date("dateTo") ?? Clock.Today()).AddDays(1));

    /// <summary>A filter shown in the PDF header, when it has a value</summary>
    public void Filter(string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            filters.Add(label + ": " + value);
        }
    }

    /// <summary>The name of the row of the parameter, for the filters; 422 when it does not exist</summary>
    public async Task<string?> NameOf(string table, string param)
    {
        if (Uuid(param) is not { } id)
        {
            return null;
        }
        var sql = Sql($"select name from {table} where tenant_id = $1 and id = ").Value(id);
        var rows = await Rows(sql);
        if (rows.Count == 0)
        {
            throw Problem.Invalid(param, "Registro não encontrado.").ToException();
        }
        return rows[0][0] as string;
    }

    /// <summary>The category of the parameter and its subcategories (null without one)</summary>
    public async Task<Guid[]?> Categories()
    {
        if (Uuid("categoryId") is not { } id)
        {
            return null;
        }
        var sql = Sql("with recursive tree (id) as (select id from product_category where tenant_id = $1 and id = ").Value(id)
            .Push(" union select c.id from product_category c join tree t on c.parent_id = t.id where c.tenant_id = $1) select id from tree");
        return (await Rows(sql)).Select(r => Cells.Uuid(r[0])).OfType<Guid>().ToArray();
    }

    /// <summary>The name of a user, looked up once each</summary>
    public async Task<string?> UserName(Guid? id)
    {
        if (id is not { } user)
        {
            return null;
        }
        if (!names.TryGetValue(user, out var name))
        {
            name = await Db.CustomUsers.Where(u => u.Id == user).Select(u => u.Name).FirstOrDefaultAsync(ct) ?? user.ToString("D");
            names[user] = name;
        }
        return name;
    }
}
