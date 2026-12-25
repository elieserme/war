"""Build four search strategies in a disposable API copy."""
from pathlib import Path
import shutil
import sys

target = Path(sys.argv[1])
target.mkdir()
for name in ('global.json', 'Directory.Build.props'):
    shutil.copy(Path('core') / name, target)
shutil.copytree('core/src', target / 'src',
                ignore=shutil.ignore_patterns('bin', 'obj', 'Decisao.Core.FiscalWorker'))
page = target / 'src/Decisao.Core.Api/Infrastructure/Data/FlatPageResult.cs'
text = page.read_text()
start = text.index('    protected override')
text = text[:start] + '''    private static readonly string Strategy = Environment.GetEnvironmentVariable("BENCH_COUNT") ?? "baseline";

''' + text[start:]
a = text.index('            var deferCount')
b = text.index('            batch.Add(pageSql', a)
text = text[:a] + '''            var search = spec.Table == "product" && !string.IsNullOrWhiteSpace(context.Request.Query["q"]);
            var deferCount = search && Strategy is "baseline" or "auto";
            if (!search || Strategy == "batch-auto") batch.Add(countSql, where.Parameters);
            if (search) batch.Add(SearchPlan, []);
            if (search && Strategy == "batch-custom") batch.Add(countSql, where.Parameters);
''' + text[b:]
assert text.count('exact.Add(SearchPlan, []);') == 1
page.write_text(text.replace('exact.Add(SearchPlan, []);',
                            'if (Strategy == "baseline") exact.Add(SearchPlan, []);'))
