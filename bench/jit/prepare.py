"""Materialize a separate, disposable JIT build. The active Core is read-only."""
from pathlib import Path
import re
import shutil
import sys

here = Path(__file__).resolve().parent
source = here.parents[1] / 'core'
target = Path(sys.argv[1]).resolve()
if target.exists():
    raise SystemExit('Choose a new output directory')
shutil.copytree(source, target, ignore=shutil.ignore_patterns('bin', 'obj', '.env*', '*.pem', '*.pfx'))
api = target / 'src/Decisao.Core.Api'
tests = target / 'tests/Decisao.Core.Api.Tests'
data = api / 'Infrastructure/Data'


def edit(path, *pairs):
    text = path.read_text()
    for old, new in pairs:
        if old not in text:
            raise ValueError(f'Unexpected Core version in {path}: {old}')
        text = text.replace(old, new)
    path.write_text(text)


edit(api / 'Decisao.Core.Api.csproj',
     ('<PublishAot>true', '<PublishAot>false'),
     ('Include="dbup-postgresql" Version="7.0.1"', 'Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="11.0.0"'))
migrations = api / 'Migrations'
scripts = sorted(migrations.glob('*.sql'))
if len(scripts) != 9 or scripts[-1].name != '0009_ProductScope.sql':
    raise ValueError('Review the initial schema against D66')
schema = '\n'.join(p.read_text() for p in scripts)
# Brand has one EF writer. Other tables still have SQL paths including imports and cascades.
schema, count = re.subn(r'^CREATE TRIGGER log_write .* ON public\.brand FOR EACH ROW .*;$', '', schema, flags=re.M)
assert count == 1
for script in scripts:
    script.unlink()
(migrations / '0001_Initial.sql').write_text(schema)
shutil.copy(here / 'CoreMigrator.cs', migrations)
edit(tests / 'CoreFoundationTests.cs', ('0001_InitialCore.sql', '0001_Initial.sql'))
edit(tests / 'Features/DatabaseTests.cs',
     ('JournalMatchesEmbeddedScripts', 'JournalContainsOnlyTheNewBaseline'),
     ('var expected = typeof(CoreMigrator).Assembly.GetManifestResourceNames()\n            .Where(name => name.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();',
      'string[] expected = ["20261225000001_Initial"];'),
     ('"select array_agg(scriptname::text order by schemaversionsid) from dbup.schema_versions"',
      r'"select array_agg(\"MigrationId\"::text) from ef.\"__EFMigrationsHistory\""'),
     ("'dbup'", "'ef'"))
edit(tests / 'Infrastructure/ApiFixture.cs',
     ('            await Api.Exec($"alter table public.{table}', '            if (Environment.GetEnvironmentVariable("JIT_FORCE_RLS") == "1")\n                await Api.Exec($"alter table public.{table}'))
edit(data / 'DbWriteTx.cs', ('    public Guid ActorId', '''    internal Guid? Account { get; init; }
    internal Guid? Branch { get; init; }
    internal void NoteCatalog(string table) => _touchedEntities.Add(SyncedTables.Entities[table]);
    public Guid ActorId'''))
edit(data / 'DbSession.cs', ('new DbWriteTx(conn, tx, slot, tenantId, actorId);',
                            'new DbWriteTx(conn, tx, slot, tenantId, actorId) { Account = tenant, Branch = scope };'))
for name in ('CatalogContext.cs', 'CatalogAudit.cs', 'CatalogReads.cs'):
    shutil.copy(here / name, data)
shutil.copy(here / 'CatalogProbeTests.cs', tests / 'Features')

edit(data / 'GenericCrudEngine.cs',
     ('            var whereSql = where.Sql;', '''            if (CatalogContext.Supports(spec) && paging.Offset <= int.MaxValue &&
                queryParams.All(p => p.Key is "page" or "size"))
            {
                var page = await db.ReadAsync(caller.CompanyId, (conn, token) =>
                    CatalogContext.ReadAsync(conn, caller, spec, paging, null, token), ct);
                PaginationHeaders.Apply(ctx, paging, page.Total);
                return WriteRecordsResult(caller, page.Rows, ctx.RequestServices);
            }
            var whereSql = where.Sql;'''),
     ('        if (spec.Children.Count != 0)\n        {\n            var batch = spec.RowSecurity',
      '''        if (CatalogContext.Supports(spec))
            return (await CatalogContext.ReadAsync(conn, caller, spec, null, id, ct)).Rows.SingleOrDefault();
        if (spec.Children.Count != 0)
        {
            var batch = spec.RowSecurity'''),
     ('            await cmd.ExecuteAsync(args, ct);\n            for (var c = 0; c < spec.Children.Count; c++)',
      '''            if (CatalogContext.Supports(spec))
                await CatalogContext.SaveAsync(tx, record, Change.Create, ct);
            else
                await cmd.ExecuteAsync(args, ct);
            for (var c = 0; c < spec.Children.Count; c++)'''),
     ('            await cmd.ExecuteAsync(args, ct);\n\n            for (var c = 0; c < spec.Children.Count; c++)',
      '''            if (CatalogContext.Supports(spec))
                await CatalogContext.SaveAsync(tx, record, Change.Update, ct);
            else
                await cmd.ExecuteAsync(args, ct);

            for (var c = 0; c < spec.Children.Count; c++)'''))
edit(data / 'CatalogRecovery.cs',
     ('            if (await command.ExecuteAsync([caller.CompanyId, id, caller.UserId], ct) != 1)',
      '''            if (CatalogContext.Supports(record.Spec))
                await CatalogContext.SaveAsync(tx, record, deleted ? Change.Delete : Change.Restore, ct);
            else if (await command.ExecuteAsync([caller.CompanyId, id, caller.UserId], ct) != 1)'''))

# Generate strongly typed scalar properties and preserve the v1 projection order.
registers = api / 'Features/Registers'
specs = (registers / 'RegistersEndpoints.cs').read_text() + (registers / 'ProductsEndpoints.cs').read_text()
types = dict(Text='string', Decimal='decimal', Bool='bool', Uuid='Guid', Int='int', SmallInt='short',
             Instant='DateTimeOffset', TextList='string[]')
models = ['using Microsoft.EntityFrameworkCore;', 'using System.Linq.Expressions;', 'namespace Decisao.Core.Api.Infrastructure.Data;',
          'internal sealed class ModelRow : CatalogRow { public Guid brand_id { get; set; } public long position { get; set; } public string name { get; set; } = null!; }']
for table, model in [('unit', 'UnitRow'), ('brand', 'BrandRow'), ('product_category', 'CategoryRow'), ('product', 'ProductRow')]:
    fields = specs.split(f'Table = "{table}",', 1)[1].split('Fields =', 1)[1].split('],', 1)[0]
    cols = re.findall(r'new\("[^"]+", "(\w+)", ColumnKind\.(\w+)', fields)
    assert cols and (table != 'product' or cols[-1][0] == 'active')
    ddl = schema.split(f'CREATE TABLE public.{table} (')[1].split('\n);')[0]
    models.append('internal sealed class ' + model + ' : CatalogRow\n{')
    parameters = []
    for name, kind in cols:
        line = next(v for v in ddl.splitlines() if v.startswith('    ' + name + ' '))
        nullable = 'NOT NULL' not in line
        parameters.append(types[kind] + ('?' if nullable else '') + ' ' + name)
        init = ' = null!;' if not nullable and types[kind].startswith('string') else ''
        models.append(f'    public {types[kind]}{"?" if nullable else ""} {name} {{ get; set; }}{init}')
    models.append('    private static CatalogContext.Projection Project(Guid id, ' + ', '.join(parameters) + ') =>')
    models.append('        new(id, [' + ', '.join(n for n, _ in cols) + ']);')
    models.append(f'    internal static readonly Expression<Func<{model}, CatalogContext.Projection>> Select =')
    projection = 'x => Project(x.id, ' + ', '.join('x.' + n for n, _ in cols) + ')'
    models.append('        ' + projection + ';')
    models.append('    internal static readonly Func<CatalogContext, Guid, IAsyncEnumerable<CatalogContext.Projection>> Detail =')
    models.append(f'        EF.CompileAsyncQuery((CatalogContext db, Guid id) => db.Set<{model}>().AsNoTracking()')
    models.append('            .Where(x => x.id == id).Select(' + projection + '));\n}')
(data / 'CatalogRows.cs').write_text('\n'.join(models) + '\n')


def replace_lookup(path, start, end, body):
    code = path.read_text()
    pos = code.index('        var cmd = tx.Sql(', code.index(start))
    stop = code.index(end, pos) + len(end)
    if 'using Microsoft.EntityFrameworkCore;' not in code:
        body_text = 'using Microsoft.EntityFrameworkCore;\n'
    else:
        body_text = ''
    path.write_text(body_text + code[:pos] + '''        await using var db = CatalogContext.Open(tx.Connection, tx.Account!.Value, tx.Branch!.Value);
        await db.Database.UseTransactionAsync(tx.Transaction, ct);
''' + body + code[stop:])


sales = api / 'Features/Sales/SaleLookups.cs'
replace_lookup(sales, 'LoadSaleProductsAsync(', 'return products;', '''        var now = tx.Now;
        var query = from p in db.Set<ProductRow>().AsNoTracking()
                    join u in db.Set<UnitRow>().AsNoTracking()
                        on new { p.tenant_id, p.company_uuid, id = p.unit_id } equals new { u.tenant_id, u.company_uuid, u.id }
                    where ids.Contains(p.id)
                    select new
                    {
                        p.id, p.name, u.code,
                        Price = p.promo_price != null && (p.promo_starts_at == null || p.promo_starts_at <= now)
                            && (p.promo_ends_at == null || p.promo_ends_at > now) ? p.promo_price.Value : p.sale_price
                    };
        return await query.ToDictionaryAsync(p => p.id, p => new SaleProduct(p.name, p.code, p.Price), ct);''')
replace_lookup(sales, 'LoadSalePaymentsAsync(', 'return methods;', '''        return await db.Set<PaymentRow>().AsNoTracking().Where(p => ids.Contains(p.id))
            .Select(p => new PaymentMethodMeta(p.id, p.name, p.kind, p.financial_account_id,
                p.fee_percent, p.days_to_settle, p.max_installments, p.generates_receivable, p.allows_change, p.active))
            .ToDictionaryAsync(p => p.Id, ct);''')
stock = api / 'Features/Stock/StockService.cs'
replace_lookup(stock, 'LoadProductsAsync(DbWriteTx', 'return map;', '''        return await db.Set<ProductRow>().AsNoTracking().Where(p => unique.Contains(p.id))
            .Select(p => new ProductStockInfo(p.id, p.sku, p.kind, p.controls_stock, p.cost_price, p.tracking))
            .ToDictionaryAsync(p => p.Id, ct);''')
edit(stock, ('var map = new Dictionary<Guid, ProductStockInfo>(unique.Length);\n        if (unique.Length == 0) return map;',
             'if (unique.Length == 0) return [];'))
