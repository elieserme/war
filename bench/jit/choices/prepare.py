"""Generate disposable variants from the active Core and the EF prototype."""
from pathlib import Path
import re
import shutil
import subprocess
import sys

here = Path(__file__).resolve().parent
root = here.parents[2]
work = Path(sys.argv[1]).resolve()
target = work / sys.argv[2] / 'core'
if sys.argv[2] == 'dapper':
    shutil.copytree(root / 'core', target, ignore=shutil.ignore_patterns('bin', 'obj', '.env*', '*.pem', '*.pfx'))
    project = target / 'src/Decisao.Core.Api/Decisao.Core.Api.csproj'
    project.write_text(project.read_text().replace('<PublishAot>true', '<PublishAot>false'))
    sys.exit()
assert sys.argv[2] == 'direct'
subprocess.run([sys.executable, '-B', here.parent / 'prepare.py', target], check=True)
data = target / 'src/Decisao.Core.Api/Infrastructure/Data'
engine = data / 'GenericCrudEngine.cs'
code = engine.read_text()
marker = '            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);'
pos = code.index(marker, code.index('group.MapGet("",'))
code = code[:pos] + '''            if (spec.Table is "product" or "product_category" &&
                ctx.Request.Query.Keys.All(key => key is "page" or "size"))
                return await DirectAsync(ctx, db, spec, null, ct);
''' + code[pos:]
pos = code.index('            if (detailSql is not null')
engine.write_text(code[:pos] + '''            if (spec.Table is "product" or "product_category")
                return await DirectAsync(ctx, db, spec, id, ct);
''' + code[pos:])
rows = (data / 'CatalogRows.cs').read_text()
methods = []
for name in ('Product', 'Category'):
    fields = rows.split(f'class {name}Row : CatalogRow')[1].split('private static')[0]
    cols = re.findall(r'public ([^ ]+) (\w+) { get;', fields)
    args = ', '.join(t + ' ' + n for t, n in cols)
    projection = ', '.join('x.' + n for _, n in cols)
    writes = '\n'.join(f'                WriteColumn({i}, row.{n});' for i, (_, n) in enumerate(cols))
    methods.append(f'''
    private sealed record {name}Dto(Guid id, {args});
    private static readonly Func<CatalogContext, Guid, IAsyncEnumerable<{name}Dto>> {name}Detail =
        EF.CompileAsyncQuery((CatalogContext db, Guid id) => db.Set<{name}Row>().AsNoTracking()
            .Where(x => x.id == id).Select(x => new {name}Dto(x.id, {projection})));
    private static readonly Func<CatalogContext, int, int, IAsyncEnumerable<{name}Dto>> {name}Page =
        EF.CompileAsyncQuery((CatalogContext db, int skip, int take) => db.Set<{name}Row>().AsNoTracking()
            .OrderBy(x => x.id).Skip(skip).Take(take).Select(x => new {name}Dto(x.id, {projection})));

    private static async Task<IResult> {name}Result(CatalogContext db, HttpContext ctx, CallerContext caller,
        ResourceSpec spec, string? id, CancellationToken ct)
    {{
        List<{name}Dto> rows;
        if (id == null)
        {{
            var paging = PageRequest.Parse(ctx.Request.Query);
            var total = await db.Set<{name}Row>().LongCountAsync(ct);
            rows = paging.Offset >= total ? [] :
                await {name}Page(db, checked((int)paging.Offset), (int)paging.Size).ToListAsync(ct);
            PaginationHeaders.Apply(ctx, paging, total);
        }}
        else
        {{
            rows = await {name}Detail(db, ParsePathGuid(id)).ToListAsync(ct);
            if (rows.Count == 0) throw ProblemException.NotFound();
        }}
        var images = ctx.RequestServices.GetService<ImageService>();
        return new DirectJson(writer =>
        {{
            void WriteColumn(int i, object? value)
            {{
                var field = spec.Fields[i];
                if (field.Mode == FieldMode.Hidden) return;
                if (field.ReadPermission is string permission && !caller.Can(permission))
                    writer.WriteNull(field.EncodedJsonName);
                else WriteTypedProperty(writer, field, value);
            }}
            if (id == null) writer.WriteStartArray();
            foreach (var row in rows)
            {{
                writer.WriteStartObject();
                writer.WriteString("id", row.id);
{writes}
                writer.WriteString("imageUrl", images?.UrlOf(row.image_path));
                writer.WriteString("imageThumbUrl", images?.ThumbUrlOf(row.image_path));
                writer.WriteEndObject();
            }}
            if (id == null) writer.WriteEndArray();
        }});
    }}
''')
(data / 'Direct.cs').write_text((here / 'Direct.cs').read_text().replace('// Generated projections', '\n'.join(methods)))
