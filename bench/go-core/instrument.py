"""Copy the API to a new scratch directory before adding timing probes."""
from pathlib import Path
import shutil
import sys

source = Path('core')
target = Path(sys.argv[1])
target.mkdir()
for name in ('global.json', 'Directory.Build.props'):
    shutil.copy(source / name, target)
shutil.copytree(source / 'src', target / 'src',
                ignore=shutil.ignore_patterns('bin', 'obj', 'Decisao.Core.FiscalWorker'))
api = target / 'src/Decisao.Core.Api'
data = api / 'Infrastructure/Data'


def insert(path, marker, extra, before=False):
    text = path.read_text()
    if text.count(marker) != 1:
        raise ValueError((path, marker))
    path.write_text(text.replace(marker, extra + marker if before else marker + extra))


(api / 'CatalogTiming.cs').write_text("""
using System.Diagnostics;

internal sealed class CatalogTiming
{
    private static readonly AsyncLocal<CatalogTiming?> Active = new();
    private readonly long[] ticks = new long[5];

    public static async Task Measure(HttpContext context, RequestDelegate next)
    {
        var timing = new CatalogTiming();
        Active.Value = timing;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Catalog-Us"] = string.Join(",",
                timing.ticks.Select(t => (long)(t * 1_000_000d / Stopwatch.Frequency)));
            return Task.CompletedTask;
        });
        await next(context);
    }

    public readonly struct Span(int index) : IDisposable
    {
        private readonly long start = Stopwatch.GetTimestamp();
        public void Dispose()
        {
            var elapsed = Stopwatch.GetTimestamp() - start;
            Active.Value!.ticks[index] += elapsed;
        }
    }
}
""")
insert(api / 'Program.cs', 'app.UseResponseCompression();',
       'app.Use(CatalogTiming.Measure);\n', before=True)
insert(api / 'Infrastructure/Security/MembershipReader.cs',
       'var access = await db.ReadAsync(claims.CompanyId, (conn, token) =>',
       'using var accessTime = new CatalogTiming.Span(0);\n        ', before=True)
insert(data / 'FlatPageResult.cs', 'await using var reader = await batch.ExecuteReaderAsync(token);',
       'using var pageTime = new CatalogTiming.Span(1);\n            ', before=True)
insert(data / 'FlatPageResult.cs', 'exact.Add(countSql, where.Parameters);',
       '\n            using var countTime = new CatalogTiming.Span(2);')
insert(data / 'AuthorizedDetail.cs', 'await using (var reader = await cmd.ExecuteReaderAsync([',
       'using (new CatalogTiming.Span(1))\n            ', before=True)
for index, (filename, method) in enumerate((
        ('RecordReads.cs', 'internal static void ReadInto('),
        ('JsonWriter.cs', 'public static void WriteRecordJson(')), 3):
    path = data / 'Crud' / filename
    marker = next(line for line in path.read_text().splitlines() if method in line)
    insert(path, marker + '\n    {', f'\n        using var timing = new CatalogTiming.Span({index});')
