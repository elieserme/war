using Decisao.Core.Api.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Decisao.Core.Api.Migrations;

internal sealed class SchemaContext(DbContextOptions<SchemaContext> options) : DbContext(options);

[DbContext(typeof(SchemaContext))]
[Migration("20261225000001_Initial")]
public sealed class Initial : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        using var stream = typeof(Initial).Assembly.GetManifestResourceStream("0001_Initial.sql")!;
        using var reader = new StreamReader(stream);
        migration.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("The prototype only supports fresh databases.");
}

public static class CoreMigrator
{
    public static int Upgrade(string connection)
    {
        var options = new NpgsqlConnectionStringBuilder(connection) { Pooling = false, MaxAutoPrepare = 0 };
        using var guard = new NpgsqlConnection(options.ConnectionString);
        guard.Open();
        guard.Sql("""
            select pg_advisory_lock(hashtextextended('decisao.core.migrations', 0));
            do $guard$
            begin
                if to_regclass('ef."__EFMigrationsHistory"') is null and exists (
                    select 1 from pg_class c join pg_namespace n on n.oid = c.relnamespace
                    where n.nspname not in ('pg_catalog', 'information_schema')
                      and n.nspname not like 'pg_%' and c.relkind in ('r','p','v','m','S','f')
                ) then
                    raise exception 'The first Core migration requires an empty database.';
                end if;
            end
            $guard$;
            """).Execute(Array.Empty<object?>());
        using var db = new SchemaContext(new DbContextOptionsBuilder<SchemaContext>()
            .UseNpgsql(guard, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "ef").CommandTimeout(300))
            .Options);
        var pending = db.Database.GetPendingMigrations().Count();
        db.Database.Migrate();
        return pending;
    }
}
