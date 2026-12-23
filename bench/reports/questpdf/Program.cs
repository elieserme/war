using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using QuestPDF.Drawing;
using System.Text.Json;
using System.Diagnostics;

QuestPDF.Settings.License = LicenseType.Evaluation;
QuestPDF.Settings.UseSystemFonts = false;
FontManager.RegisterFontsFromDirectory("fonts");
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
    Document.Create(root => root.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.MarginHorizontal(13, Unit.Millimetre);
        page.MarginTop(14, Unit.Millimetre);
        page.MarginBottom(18, Unit.Millimetre);
        page.DefaultTextStyle(t => t.FontFamily("DejaVu Sans").FontSize(7.5f));
        page.Content().Column(col =>
        {
            col.Item().Text(data.GetProperty("company").GetString());
            col.Item().Text(data.GetProperty("title").GetString()).Bold().FontSize(15);
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    foreach (var width in new[] { 26, 55, 23, 25, 25, 28 }) c.RelativeColumn(width);
                });
                void Add(Func<IContainer> target, JsonElement cells, int row)
                {
                    int index = 0;
                    foreach (var cell in cells.EnumerateArray())
                    {
                        var area = target().Background(row == 0 ? "#183447" : row % 2 == 0 ? "#f0f5f7" : "#ffffff").PaddingVertical(4).PaddingHorizontal(3);
                        if (index++ >= 3) area = area.AlignRight();
                        area.Text(cell.GetString()).FontColor(row == 0 ? "#ffffff" : "#183447");
                    }
                }
                table.Header(h => Add(() => h.Cell(), data.GetProperty("labels"), 0));
                int row = 1;
                foreach (var cells in data.GetProperty("rows").EnumerateArray()) Add(() => table.Cell(), cells, row++);
            });
        });
        page.Footer().Text(t =>
        {
            t.Span(data.GetProperty("footer").GetString() + "   Página ");
            t.CurrentPageNumber(); t.Span(" de "); t.TotalPages();
        });
    })).GeneratePdf(output);
    return clock.Elapsed.TotalMilliseconds;
}
