using System.Globalization;
using Decisao.Nfce;

namespace Decisao.Api.Fiscal;

internal static class BatchExport
{
    /// <summary>Builds a readable label for the exported tax result.</summary>
    private static string Label(string? code) => code switch
    {
        "unit" => "Unidade indisponível", "variant" => "Sem variação padrão", "ncm" => "Verificar NCM",
        "origin" => "Verificar origem", "price" => "Verificar preço",
        "first" => "Sem regra inicial", "second" => "Sem regra final", "both" => "Sem regra nas duas datas",
        _ => "Comparável"
    };

    /// <summary>Maps a tax identifier to its report label.</summary>
    private static string TaxName(string tax) => tax switch
    {
        "ibs_state" => "IBS estadual", "ibs_city" => "IBS municipal", _ => tax.ToUpperInvariant()
    };

    /// <summary>Renders the reviewed batch in the requested export format.</summary>
    internal static byte[] Render(BatchResult r, string format)
    {
        var br = CultureInfo.GetCultureInfo("pt-BR");
        var dates = r.From.ToString("dd/MM/yyyy",br) + " a " + r.To.ToString("dd/MM/yyyy",br);
        var scope = $"{r.Destination} / {r.Recipient} / {r.StoreId}";
        var coverage = $"{r.Covered} de {r.Rows.Length} produtos comparáveis";
        const string note = "Soma dos componentes simulados em R$. Totais apenas para produtos com regra nas duas datas.";
        if (format == "xlsx")
        {
            // Keeps numeric values numeric and marks unavailable amounts explicitly.
            static object Value(decimal? n) => n.HasValue ? n.Value : "-";
            var rows = new List<object[]> {
                new object[] { "Simulação sem valor fiscal",dates },
                new object[] { "Destino e loja",scope },
                new object[] { "Cobertura",coverage },
                new object[] { "Critério",note },
                new object[] { "Total inicial","Total final","Diferença" },
                new object[] { r.Before,r.After,r.Delta },
                new object[] { "Tributo","Nas duas","Incluído","Removido","Valor inicial","Valor final","Impacto (R$)" }
            };
            foreach (var tax in r.Impacts)
                rows.Add([TaxName(tax.Tax),(decimal)tax.Retained,(decimal)tax.Added,(decimal)tax.Removed,
                    tax.Before,tax.After,tax.Contribution]);
            rows.Add(["SKU","Produto","Quantidade","Preço","Versão inicial","Inicial","Versão final","Final","Diferença","Situação"]);
            foreach (var item in r.Rows)
                rows.Add([item.Sku,item.Name,item.Quantity,item.Price,Value(item.Before?.Version),Value(item.Before?.Amount),
                    Value(item.After?.Version),Value(item.After?.Amount),Value(item.Delta),Label(item.Issue)]);
            rows.Add(["SKU","Produto","Tributo","Inicial","Final","Situação"]);
            foreach (var item in r.Rows.Where(x => x.Issue == null))
            {
                var left = item.Before!.Components;
                var right = item.After!.Components;
                foreach (var key in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
                {
                    var existed = left.TryGetValue(key,out var before);
                    var exists = right.TryGetValue(key,out var after);
                    rows.Add([item.Sku,item.Name,TaxName(key),existed ? before : "-",exists ? after : "-",
                        !existed ? "Incluído" : !exists ? "Removido" : "Nas duas"]);
                }
            }
            return CalculationExport.Workbook(rows);
        }
        // Formats nullable amounts for the Brazilian report layout.
        string Money(decimal? value) => value?.ToString("0.00",br) ?? "-";
        // Bounds long labels to the space available in the report.
        string Short(string value, int length) => value.Length <= length ? value : value[..(length-3)] + "...";
        var pages = new List<string[]>();
        foreach (var chunk in r.Rows.Chunk(15))
        {
            var lines = new List<string> {
                dates + "   /   " + coverage,scope,note,
                "Inicial " + Money(r.Before) + "   Final " + Money(r.After) + "   Diferença " + Money(r.Delta),
                "Tributo         Nas duas  Entrou  Saiu  Inicial            Final              Impacto"
            };
            foreach (var tax in r.Impacts)
                lines.Add($"{TaxName(tax.Tax),-16}{tax.Retained,-10}{tax.Added,-8}{tax.Removed,-6}{Money(tax.Before),-19}{Money(tax.After),-19}{Money(tax.Contribution)}");
            lines.Add("Contagens por produto comparável. Entradas somam e saídas subtraem do impacto.");
            lines.Add("Produto / SKU / Situação");
            lines.Add("Quantidade    Preço          Inicial                Final                  Diferença");
            foreach (var item in chunk)
            {
                lines.Add(Short(item.Name,40) + " / " + Short(item.Sku,20) + " / " + Label(item.Issue));
                lines.Add($"{item.Quantity.ToString("0.####",br),-14}{item.Price.ToString("0.00##",br),-15}{Money(item.Before?.Amount),-23}{Money(item.After?.Amount),-23}{Money(item.Delta)}");
            }
            pages.Add(lines.ToArray());
        }
        return A4Document.ReportPages("Simulação tributária em lote",pages);
    }
}
