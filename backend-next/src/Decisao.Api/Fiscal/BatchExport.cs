using System.Globalization;
using Decisao.Nfce;

namespace Decisao.Api.Fiscal;

internal static class BatchExport
{
    private static string Label(string? code) => code switch
    {
        "unit" => "Unidade indisponível", "variant" => "Sem variação padrão", "ncm" => "Verificar NCM",
        "origin" => "Verificar origem", "price" => "Verificar preço",
        "first" => "Sem regra inicial", "second" => "Sem regra final", "both" => "Sem regra nas duas datas",
        _ => "Comparável"
    };

    internal static byte[] Render(BatchResult r, string format)
    {
        var br = CultureInfo.GetCultureInfo("pt-BR");
        var dates = r.From.ToString("dd/MM/yyyy",br) + " a " + r.To.ToString("dd/MM/yyyy",br);
        var scope = $"{r.Destination} / {r.Recipient} / {r.StoreId}";
        var coverage = $"{r.Covered} de {r.Rows.Length} produtos comparáveis";
        const string note = "Soma dos componentes simulados em R$. Totais apenas para produtos com regra nas duas datas.";
        if (format == "xlsx")
        {
            static object Value(decimal? n) => n.HasValue ? n.Value : "-";
            var rows = new List<object[]> {
                new object[] { "Simulação sem valor fiscal",dates },
                new object[] { "Destino e loja",scope },
                new object[] { "Cobertura",coverage },
                new object[] { "Critério",note },
                new object[] { "Total inicial","Total final","Diferença" },
                new object[] { r.Before,r.After,r.Delta },
                new object[] { "SKU","Produto","Quantidade","Preço","Versão inicial","Inicial","Versão final","Final","Diferença","Situação" }
            };
            foreach (var item in r.Rows)
                rows.Add([item.Sku,item.Name,item.Quantity,item.Price,Value(item.Before?.Version),Value(item.Before?.Amount),
                    Value(item.After?.Version),Value(item.After?.Amount),Value(item.Delta),Label(item.Issue)]);
            return CalculationExport.Workbook(rows);
        }
        string Money(decimal? value) => value?.ToString("0.00",br) ?? "-";
        string Short(string value, int length) => value.Length <= length ? value : value[..(length-3)] + "...";
        var pages = new List<string[]>();
        foreach (var chunk in r.Rows.Chunk(19))
        {
            var lines = new List<string> {
                dates + "   /   " + coverage,scope,note,
                "Inicial " + Money(r.Before) + "   Final " + Money(r.After) + "   Diferença " + Money(r.Delta),
                " ", "Produto / SKU / Situação", "Quantidade    Preço          Inicial                Final                  Diferença"
            };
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
