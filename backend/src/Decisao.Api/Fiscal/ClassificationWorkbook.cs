using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Decisao.Api.Fiscal;

internal static class ClassificationWorkbook
{
    internal static readonly string[] Headers = ["Produto ID","Versão","SKU","Produto","NCM atual","CEST atual",
        "Origem atual","Novo NCM","Novo CEST","Nova origem","Loja ID"];
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>Reads an XML part from the uploaded classification workbook.</summary>
    private static XElement Read(ZipArchiveEntry? entry)
    {
        if (entry == null) throw new InvalidDataException();
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream,new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000
        });
        return XElement.Load(reader);
    }

    /// <summary>Extracts classification rows from the workbook for validation.</summary>
    internal static List<(int Line,string[] Cells)> Parse(Stream input)
    {
        using var zip = new ZipArchive(input,ZipArchiveMode.Read);
        if (zip.Entries.Count > 64 || zip.Entries.Any(e => e.Length > 5_000_000 ||
            e.FullName.EndsWith(".bin",StringComparison.OrdinalIgnoreCase)) ||
            zip.Entries.Sum(e => e.Length) > 5_000_000 ||
            zip.Entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count ||
            Read(zip.GetEntry("xl/workbook.xml")).Descendants(Ns+"sheet").Count() != 1)
            throw new InvalidDataException();

        // Combines text runs into a single spreadsheet value.
        static string Rich(XElement? element) => element == null ? "" :
            string.Concat(element.Descendants(Ns+"t").Select(x => x.Value));
        var strings = zip.GetEntry("xl/sharedStrings.xml") is { } table
            ? Read(table).Elements(Ns+"si").Select(x => Rich(x)).ToArray() : Array.Empty<string>();
        var sheet = Read(zip.GetEntry("xl/worksheets/sheet1.xml"));
        var data = sheet.Element(Ns+"sheetData") ?? throw new InvalidDataException();
        var result = new List<(int Line,string[] Cells)>();
        int line = 0, count = 0;
        foreach (var row in data.Elements(Ns+"row"))
        {
            if (++count > 101) throw new InvalidDataException();
            int next = line + 1;
            if (row.Attribute("r") is { } number && (!int.TryParse(number.Value,out next) || next <= line || next > 1048576))
                throw new InvalidDataException();
            line = next;
            var cells = Enumerable.Repeat("",Headers.Length).ToArray();
            int column = 0;
            foreach (var cell in row.Elements(Ns+"c"))
            {
                if (cell.Attribute("r") is { Value: var address })
                {
                    if (address.Length < 2 || address[0]-'A' < column || address[1..] != line.ToString())
                        throw new InvalidDataException();
                    column = address[0]-'A';
                }
                if (column >= cells.Length) throw new InvalidDataException();
                var value = cell.Element(Ns+"v")?.Value ?? "";
                cells[column++] = cell.Element(Ns+"f") != null ? "#INVALID" : (string?)cell.Attribute("t") switch
                {
                    "inlineStr" => Rich(cell.Element(Ns+"is")),
                    "s" when int.TryParse(value,out var index) && index >= 0 && index < strings.Length => strings[index],
                    null or "n" => value,
                    _ => "#INVALID"
                };
            }
            if (count == 1)
            {
                if (line != 1 || !cells.SequenceEqual(Headers)) throw new InvalidDataException();
            }
            else if (cells.Any(x => x.Length > 0)) result.Add((line,cells));
        }
        if (result.Count == 0) throw new InvalidDataException();
        return result;
    }
}
