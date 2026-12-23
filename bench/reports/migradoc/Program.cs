using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using System.Text.Json;
using System.Diagnostics;

GlobalFontSettings.FontResolver = new Fonts();
if (args[0] == "parallel")
{
    ThreadPool.SetMinThreads(4, 4);
    Render("warmup.pdf");
    var wall = Stopwatch.StartNew();
    var samples = new double[24];
    Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, worker =>
    {
        for (var i = worker; i < samples.Length; i += 4)
            samples[i] = Render($"parallel-{i}.pdf");
    });
    Console.WriteLine(wall.Elapsed.TotalMilliseconds);
    Console.WriteLine(Process.GetCurrentProcess().PeakWorkingSet64);
    foreach (var time in samples) Console.WriteLine(time);
}
else
{
    for (var run = 0; run < int.Parse(args[0]); run++)
        Console.WriteLine(Render("sample.pdf"));
}

static double Render(string output)
{
    var clock = Stopwatch.StartNew();
    using var input = JsonDocument.Parse(File.ReadAllBytes("report.json"));
    var data = input.RootElement;
    var doc = new Document();
    doc.Styles["Normal"].Font.Name = "DejaVu Sans";
    doc.Styles["Normal"].Font.Size = 7.5;
    var section = doc.AddSection();
    section.PageSetup.TopMargin = Unit.FromMillimeter(14);
    section.PageSetup.BottomMargin = Unit.FromMillimeter(18);
    section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromMillimeter(13);
    var footer = section.Footers.Primary.AddParagraph(data.GetProperty("footer").GetString() + "   Página ");
    footer.AddPageField(); footer.AddText(" de "); footer.AddNumPagesField();
    section.AddParagraph(data.GetProperty("company").GetString());
    var title = section.AddParagraph(data.GetProperty("title").GetString());
    title.Format.Font.Bold = true; title.Format.Font.Size = 15;
    var table = section.AddTable();
    foreach (var width in new[] { 26, 55, 23, 25, 25, 28 }) table.AddColumn(Unit.FromMillimeter(width));
    table.TopPadding = table.BottomPadding = Unit.FromPoint(4);
    void Add(JsonElement cells, bool header)
    {
        var row = table.AddRow();
        row.HeadingFormat = header;
        row.Shading.Color = header ? Colors.DarkBlue : table.Rows.Count % 2 == 0 ? Colors.AliceBlue : Colors.White;
        if (header) row.Format.Font.Color = Colors.White;
        int col = 0;
        foreach (var cell in cells.EnumerateArray())
        {
            var p = row.Cells[col].AddParagraph(cell.GetString());
            if (col >= 3) p.Format.Alignment = ParagraphAlignment.Right;
            col++;
        }
    }
    Add(data.GetProperty("labels"), true);
    foreach (var row in data.GetProperty("rows").EnumerateArray()) Add(row, false);
    var renderer = new PdfDocumentRenderer { Document = doc };
    renderer.RenderDocument();
    renderer.PdfDocument.Save(output);
    return clock.Elapsed.TotalMilliseconds;
}
class Fonts : IFontResolver
{
    public byte[] GetFont(string name) => File.ReadAllBytes("fonts/" + name + ".ttf");
    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? "DejaVuSans-Bold" : "DejaVuSans");
}
