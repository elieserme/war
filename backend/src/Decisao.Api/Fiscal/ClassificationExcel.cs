using System.Xml;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalReferencesService
{
    /// <summary>Exports classifications for review outside the system.</summary>
    internal async Task<IResult> ExportClassifications(Guid store, Guid[] ids)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("products.update")) return Error(403,"forbidden");
        if (ids.Length is < 1 or > 100 || ids.Distinct().Count() != ids.Length)
            return Error(422,"invalid_selection");
        var products = await EditableProducts().AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,Ct);
        if (products.Count != ids.Length) return Missing();
        var rows = new List<object[]> { ClassificationWorkbook.Headers };
        foreach (var id in ids)
        {
            var p = products[id];
            rows.Add([id,p.Version,p.Sku,p.Name,p.Ncm ?? "",p.Cest ?? "",p.Origin,"","","",store]);
        }
        return Results.File(CalculationExport.Workbook(rows,true),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","classificacoes.xlsx");
    }

    /// <summary>Previews workbook edits before any product classification is changed.</summary>
    internal async Task<IResult> PreviewClassifications(Guid store)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("products.update")) return Error(403,"forbidden");
        if (http.Request.ContentLength is not (> 0 and <= 1048576)) return Error(422,"invalid_workbook");
        List<(int Line,string[] Cells)> rows;
        try
        {
            var bytes = new byte[(int)http.Request.ContentLength.Value];
            await http.Request.Body.ReadExactlyAsync(bytes,Ct);
            using var stream = new MemoryStream(bytes);
            rows = ClassificationWorkbook.Parse(stream);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or ArgumentException)
        {
            return Error(422,"invalid_workbook");
        }

        var ids = rows.Select(r => Guid.TryParse(r.Cells[0],out var id) ? id : Guid.Empty).ToArray();
        var products = await EditableProducts().AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,Ct);
        var seen = new HashSet<Guid>();
        var errors = new List<object>();
        var changes = new List<object>();
        var catalog = await References(store);
        var day = ReferenceDay();
        int unchanged = 0;
        foreach (var (line,c) in rows)
        {
            if (c.Contains("#INVALID")) errors.Add(new { line,code = "cell" });
            else if (!Guid.TryParse(c[10],out var scope) || scope != store ||
                !Guid.TryParse(c[0],out var id) || !products.TryGetValue(id,out var p))
                errors.Add(new { line,code = "product" });
            else if (!seen.Add(id)) errors.Add(new { line,code = "duplicate" });
            else if (c[1] != p.Version.ToString() || c[2] != p.Sku || c[3] != p.Name ||
                c[4] != (p.Ncm ?? "") || c[5] != (p.Cest ?? "") || c[6] != p.Origin.ToString())
                errors.Add(new { line,code = "stale" });
            else
            {
                var ncm = c[7].Trim() is { Length: > 0 } n ? n : p.Ncm;
                var cest = c[8].Trim() switch { "" => p.Cest, "REMOVER" => null, var value => value };
                var origin = c[9].Trim() switch { "" => p.Origin, [>= '0' and <= '8'] => (short)(c[9].Trim()[0]-'0'), _ => (short)-1 };
                var classification = new ClassificationFix(p.Version,ncm ?? "",cest,origin);
                if (ncm == p.Ncm && cest == p.Cest && origin == p.Origin) unchanged++;
                else if (!ValidClassification(classification)) errors.Add(new { line,code = "classification" });
                else if (catalog.Problem(classification.Ncm,classification.Cest,day) is { } code) errors.Add(new { line,code });
                else changes.Add(new { p.Id,p.Version,p.Name,p.Sku,p.Ncm,p.Cest,p.Origin,classification });
            }
        }
        if (errors.Count > 0) changes.Clear();
        return Results.Ok(new { errors,changes,unchanged,referenceValidation = catalog.Enforce });
    }
}
