using Decisao.Domain.Fiscal;
using Decisao.Infrastructure.References;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalReferencesService
{
    /// <summary>Returns the audit history behind reference and coverage changes.</summary>
    internal async Task<IResult> ComplianceLog(Guid store,DateOnly? from,DateOnly? to,bool excel)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read")) return Error(403,"forbidden");
        if (from > to) return Error(422,"invalid_coverage_filter");
        http.Response.Headers.CacheControl = "private, no-store";
        var json = await Rows<Issuer>(store).Select(x => EF.Property<string?>(x,ComplianceHistory.Column))
            .SingleOrDefaultAsync(Ct);
        var days = ComplianceHistory.Read(json).Days.Where(x =>
            (from == null || x.Day >= from) && (to == null || x.Day <= to)).ToArray();
        if (!excel) return Results.Ok(days);
        var rows = new List<object[]> {
            new object[] { "Conformidade", "Venda interna a consumidor final",store.ToString() },
            new object[] { "Data","UF","Regime","Referências ativas","Produtos","Regulares","Atenção","Críticos",
                "Regulares (%)","Novos críticos","Resolvidos","Novos (até 20 SKUs)","Resolvidos (até 20 SKUs)" }
        };
        foreach (var x in days)
            rows.Add([x.Day.ToString("yyyy-MM-dd"),x.State,x.Regime,x.Enforce ? "Sim" : "Não",
                (decimal)x.Total,(decimal)x.Regular,(decimal)x.Attention,(decimal)x.Critical,
                x.Percent.HasValue ? x.Percent.Value : "",x.Opened.HasValue ? (decimal)x.Opened.Value : "",
                x.Resolved.HasValue ? (decimal)x.Resolved.Value : "",string.Join(", ",x.OpenedSkus),string.Join(", ",x.ResolvedSkus)]);
        return Results.File(CalculationExport.Workbook(rows,sheetName:"Conformidade"),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","conformidade.xlsx");
    }
}
