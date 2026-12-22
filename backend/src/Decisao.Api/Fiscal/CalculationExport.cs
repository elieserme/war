using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain.Tax;
using Decisao.Nfce;

namespace Decisao.Api.Fiscal;

internal static class CalculationExport
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>Builds an export from the saved calculation and its supporting data.</summary>
    internal static byte[] Build(CalculationItem row, string format)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(row.Snapshot);
        var item = data.GetProperty("item");
        var input = data.GetProperty("input");
        var amounts = input.GetProperty("amounts").Deserialize<ItemAmounts>(JsonSerializerOptions.Web)!;
        var version = data.GetProperty("rule");
        var policy = version.GetProperty("policy").Deserialize<TaxPolicy>(JsonSerializerOptions.Web)!;
        var scenario = policy.Scenario;
        var components = data.GetProperty("components").Deserialize<Breakdown[]>(JsonSerializerOptions.Web)!;
        var header = new List<object[]> {
            new object[] { "Simulação interna", "Sem valor fiscal" },
            new object[] { "Identificador", row.Id.ToString() },
            new object[] { "Estabelecimento", row.StoreId.ToString() },
            new object[] { "Registro UTC", row.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture) },
            new object[] { "Competência", row.Competence.ToString("dd/MM/yyyy",Br) },
            new object[] { "Item", item.GetProperty("name").ToString() },
            new object[] { "SKU", item.GetProperty("sku").ToString(), "Unidade", item.GetProperty("unit").ToString() },
            new object[] { "Regime", scenario.Regime, "Operação", scenario.Operation },
            new object[] { "Origem e destino", scenario.State + " / " + scenario.Destination, "Classificação", scenario.Classification },
            new object[] { "Regra", version.GetProperty("version").ToString(), "CFOP", policy.Cfop ?? "-" },
            new object[] { "Referência", policy.Reference },
            new object[] { "Algoritmo", data.GetProperty("algorithm").ToString() },
            new object[] { "Quantidade", amounts.Quantity, "Preço unitário (R$)", amounts.UnitPrice },
            new object[] { "Bruto (R$)", data.GetProperty("gross").GetDecimal(), "Desconto (R$)", amounts.Discount },
            new object[] { "Frete (R$)", amounts.Freight, "Outras despesas (R$)", amounts.Other }
        };
        var table = components.Select(c => new object[] { c.Tax.ToUpperInvariant(),c.Code,c.TaxClass ?? "-",
            c.Rate,c.Deduction,c.Basis,c.Amount }).ToArray();
        if (format == "xlsx")
        {
            header.Add(["Tributo","Código","Classe","Alíquota (%)","Dedução (R$)","Base (R$)","Valor (R$)"]);
            header.AddRange(table);
            return Workbook(header);
        }

        // Formats a calculation value for human review.
        static string Display(object value) => value is decimal n ? n.ToString("0.00####",Br) : value.ToString()!;
        var lines = new List<string>();
        // Adds a labeled calculation row to the export.
        void Line(string text)
        {
            text = text.Replace('\r',' ').Replace('\n',' ');
            for (int i = 0; i < text.Length; i += 96)
                lines.Add(text.Substring(i,Math.Min(96,text.Length-i)));
        }
        foreach (var cells in header.Skip(1)) Line(string.Join("   ",cells.Select(Display)));
        Line(" ");
        Line("Tributo      Código   Classe  Taxa (%)     Dedução (R$)     Base (R$)        Valor (R$)");
        foreach (var cells in table)
        {
            var v = cells.Select(Display).ToArray();
            Line($"{v[0],-13}{v[1],-9}{v[2],-8}{v[3],-13}{v[4],-17}{v[5],-17}{v[6]}");
        }
        return A4Document.Report("Memória de cálculo tributário",lines);
    }

    /// <summary>Packages the calculation rows as an Excel workbook.</summary>
    internal static byte[] Workbook(List<object[]> rows, bool classification = false,string sheetName = "Simulação")
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output,ZipArchiveMode.Create,true))
        {
            // Writes an XML part into the workbook archive.
            void Add(string path, XElement xml)
            {
                using var stream = archive.CreateEntry(path).Open();
                xml.Save(stream,SaveOptions.DisableFormatting);
            }
            XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
            XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
            XNamespace doc = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            // Declares a relationship between workbook parts.
            XElement Link(string kind, string target) => new(rel+"Relationships",new XElement(rel+"Relationship",
                new XAttribute("Id","rId1"),new XAttribute("Type",doc.NamespaceName+"/"+kind),new XAttribute("Target",target)));
            // Declares the content type of an individual workbook part.
            XElement Part(string path, string kind) => new(types+"Override",new XAttribute("PartName",path),
                new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml."+kind+"+xml"));
            Add("[Content_Types].xml",new XElement(types+"Types",
                new XElement(types+"Default",new XAttribute("Extension","rels"),
                    new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
                classification ? Part("/xl/styles.xml","styles") : null,
                Part("/xl/workbook.xml","sheet.main"),Part("/xl/worksheets/sheet1.xml","worksheet")));
            Add("_rels/.rels",Link("officeDocument","xl/workbook.xml"));
            var links = Link("worksheet","worksheets/sheet1.xml");
            if (classification)
            {
                links.Add(new XElement(rel+"Relationship",new XAttribute("Id","rId2"),
                    new XAttribute("Type",doc.NamespaceName+"/styles"),new XAttribute("Target","styles.xml")));
                Add("xl/styles.xml",XElement.Parse("""
                    <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>
                      <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
                      <borders count="1"><border/></borders>
                      <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                      <cellXfs count="2"><xf numFmtId="0" xfId="0"/><xf numFmtId="49" xfId="0" applyNumberFormat="1"/></cellXfs>
                      <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                    </styleSheet>
                    """));
            }
            Add("xl/_rels/workbook.xml.rels",links);
            Add("xl/workbook.xml",new XElement(Sheet+"workbook",new XAttribute(XNamespace.Xmlns+"r",doc),
                new XElement(Sheet+"sheets",new XElement(Sheet+"sheet",new XAttribute("name",classification ? "Classificações" : sheetName),
                    new XAttribute("sheetId",1),new XAttribute(doc+"id","rId1")))));
            // User-controlled text is always an inline string, never a formula.
            // Encodes a spreadsheet cell according to its value type.
            XElement Cell(object value) => value is decimal n
                ? new XElement(Sheet+"c",new XElement(Sheet+"v",n))
                : new XElement(Sheet+"c",classification ? new XAttribute("s",1) : null,new XAttribute("t","inlineStr"),new XElement(Sheet+"is",new XElement(Sheet+"t",value)));
            Add("xl/worksheets/sheet1.xml",new XElement(Sheet+"worksheet",
                new XElement(Sheet+"cols",Enumerable.Range(1,rows.Max(r => r.Length)).Select(i => new XElement(Sheet+"col",
                    classification ? new XAttribute("style",1) : null,new XAttribute("min",i),new XAttribute("max",i),new XAttribute("width",classification ? (i is 1 or 4 or 11 ? 42 : 18) : i==2?44:22),new XAttribute("customWidth",1)))),
                new XElement(Sheet+"sheetData",rows.Select(row => new XElement(Sheet+"row",row.Select(Cell))))));
        }
        return output.ToArray();
    }
}
