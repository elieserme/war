using System.Text.Json;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalTaxService
{
    /// <summary>Lists previously saved calculations in the store's scope.</summary>
    internal async Task<IResult> Calculations(Guid store, string? q, string? tax, DateOnly? from, DateOnly? to, int page)
    {
        if (await Check(store,"read") is { } error) return error;
        http.Response.Headers.CacheControl = "private, no-store";
        var term = q?.Trim() ?? "";
        if (term.Length > 150 || page is < 0 or > 1000000 || from > to ||
            tax is not (null or "icms" or "ipi" or "pis" or "cofins" or "iss" or "ibs_state" or "ibs_city" or "cbs"))
            return Error(422,"invalid_calculation_filter");

        // Search archived names and codes even after the product has been renamed or removed.
        var rows = db.Set<CalculationItem>().FromSql($"""
            SELECT * FROM tax.calculation_item
            WHERE tenant_id = {Tenant} AND company_id = {CompanyId} AND store_id = {store}
              AND (strpos(lower(snapshot->'item'->>'name'),lower({term})) > 0
                OR strpos(lower(snapshot->'item'->>'sku'),lower({term})) > 0
                OR strpos(lower(snapshot->'variant'->>'sku'),lower({term})) > 0)
            """).AsNoTracking();
        if (from.HasValue) rows = rows.Where(x => x.Competence >= from.Value);
        if (to.HasValue) rows = rows.Where(x => x.Competence <= to.Value);
        if (tax != null)
        {
            var filter = JsonSerializer.Serialize(new { components = new[] { new { tax } } });
            rows = rows.Where(x => EF.Functions.JsonContains(x.Snapshot,filter));
        }
        var records = await rows.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(page * 20).Take(21).Select(x => new { x.CreatedAt,x.Snapshot }).ToArrayAsync(Ct);
        return Results.Ok(new { more = records.Length > 20, items = records.Take(20).Select(x =>
            new { x.CreatedAt, snapshot = JsonSerializer.Deserialize<JsonElement>(x.Snapshot) }) });
    }

    /// <summary>Compares a stored assessment with another reference date.</summary>
    internal async Task<IResult> CompareStored(Guid store, Guid id, Guid other)
    {
        if (await Check(store,"read") is { } error) return error;
        http.Response.Headers.CacheControl = "private, no-store";
        if (id == other) return Error(422,"same_calculation");
        var rows = await Rows<CalculationItem>(store).Where(x => x.Id == id || x.Id == other)
            .ToDictionaryAsync(x => x.Id,x => x.Snapshot,Ct);
        if (rows.Count != 2) return Missing();
        var first = JsonSerializer.Deserialize<JsonElement>(rows[id]);
        var second = JsonSerializer.Deserialize<JsonElement>(rows[other]);
        var changes = ComponentChanges(first.GetProperty("components").Deserialize<Breakdown[]>(Wire)!,
            second.GetProperty("components").Deserialize<Breakdown[]>(Wire)!);
        return Results.Ok(new { input = first.GetProperty("input"), compareTo = second.GetProperty("input").GetProperty("competence"),
            beforeRule = first.GetProperty("rule"), afterRule = second.GetProperty("rule"), changes });
    }

    /// <summary>Exports the selected calculation from its historical data.</summary>
    internal async Task<IResult> ExportCalculation(Guid store, Guid id, string format)
    {
        if (await Check(store,"read") is { } error) return error;
        http.Response.Headers.CacheControl = "private, no-store";
        if (format is not ("pdf" or "xlsx")) return Error(422,"invalid_export_format");
        var row = await Rows<CalculationItem>(store).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id,Ct);
        if (row == null) return Missing();
        var data = CalculationExport.Build(row,format);
        return Results.File(data,format == "pdf" ? "application/pdf" :
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"simulacao-{id}.{format}");
    }
}
