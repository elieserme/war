"""Create a private source copy with independent benchmark switches."""
from pathlib import Path
import shutil
import sys

src = Path("core")
dest = Path(sys.argv[1]) / "core"
shutil.copytree(src / "src", dest / "src", ignore=shutil.ignore_patterns(
    # The archived experiments use the schema immediately before the live-parent optimization.
    "bin", "obj", ".env*", "*.pfx", "*.pem", "0003_LiveParentChecks.sql"))
for file in ["Directory.Build.props", "global.json"]:
    shutil.copy(src / file, dest)
api = dest / "src/Decisao.Core.Api"
mode = sys.argv[2] if len(sys.argv) > 2 else "options"
if mode not in ("options", "before", "number", "final"):
    raise ValueError(mode)
if mode == "final":
    sys.exit()

if mode in ("options", "before"):
    p = api / "Features/Sales/SalesEndpoints.cs"
    s = p.read_text()
    start = s.index('            if (existing is null && record.Get("number") is null)')
    end = s.index('            if (completeNow && existing is null)', start)
    reserve = s[s.index('                var (num, code)', start):s.index('            }', start)]
    s = s[:start] + s[end:]
    pos = s.index('                record.Set("status", status);', s.index("private sealed class SalesOrderHooks"))
    p.write_text(s[:pos] + reserve + s[pos:])

p = api / "Features/Stock/StockService.cs"
s = p.read_text()
i = s.index('        await using (var ins = tx.CreateCommand("""\n            insert into stock_balance')
j = s.index('"""))', i)
candidate = s[s.index('"""',i):j+3]
original = candidate[:candidate.index("            where not exists (")] + candidate[candidate.index("            order by n.position"):]
original = original.replace("select (select public.core_company($1)), n.id", "select public.core_company($1), n.id")
if mode != "options":
    s = s[:i] + s[i:].replace(candidate, original, 1)
    p.write_text(s.replace("        // ON CONFLICT covers concurrent creation after the existence check.\n", ""))
    sys.exit()
s = s[:i] + '        await using (var ins = tx.CreateCommand(Environment.GetEnvironmentVariable("BENCH_BALANCES") == "1" ? '+candidate+' : '+original+s[j+3:]
p.write_text(s)

p = api / "Infrastructure/Data/ChildWrites.cs"
s = p.read_text().replace("    private const int ChildBatchSize", """    private static readonly bool BulkItems = Environment.GetEnvironmentVariable("BENCH_ITEMS") == "1";
    private const int ChildBatchSize""")
i = s.index("        var values =")
s = s[:i] + '''        if (BulkItems && child.Table == "sales_order_item" && rows.Count > 1)
        {
            foreach (var chunk in rows.Chunk(64))
            {
                await using var insert = tx.CreateCommand($"insert into {child.Table} ({string.Join(", ", columns)}) values ");
                insert.Parameters.AddWithValue(tx.TenantId);
                insert.Parameters.AddWithValue(parentId);
                insert.Parameters.AddWithValue(tx.Now);
                insert.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                var groups = new List<string>(chunk.Length);
                foreach (var entry in chunk)
                {
                    entry.Id ??= Guid.CreateVersion7();
                    var start = insert.Parameters.Count + 1;
                    insert.Parameters.AddWithValue(entry.Id.Value);
                    for (int j = 0; j < child.Fields.Count; j++)
                        AddTypedParameter(insert.Parameters, child.Fields[j], entry.Values[j]);
                    var fields = string.Join(",", Enumerable.Range(start + 1, child.Fields.Count).Select(k => $"${k}"));
                    groups.Add($"(public.core_company($1), ${start}, $2, $3, $4, $3, $4, {fields})");
                }
                insert.CommandText += string.Join(",", groups);
                if (await insert.ExecuteNonQueryAsync(ct) != chunk.Length)
                    throw new InvalidOperationException("Unexpected inserted item count");
            }
            return;
        }
''' + s[i:]
p.write_text(s)
