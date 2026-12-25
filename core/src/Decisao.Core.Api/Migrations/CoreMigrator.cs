using Decisao.Core.Api.Infrastructure.Data;
using DbUp;
using Npgsql;

namespace Decisao.Core.Api.Migrations;

public static class CoreMigrator
{
    public static int Upgrade(string connection)
    {
        // Serialize the journal check and upgrade across concurrent deployments.
        var options = new NpgsqlConnectionStringBuilder(connection) { Pooling = false, MaxAutoPrepare = 0 };
        using var guard = new NpgsqlConnection(options.ConnectionString);
        guard.Open();
        var prepare = guard.Sql("""
            select pg_advisory_lock(hashtextextended('decisao.core.migrations', 0));
            do $guard$
            begin
                if to_regclass('dbup.schema_versions') is null and exists (
                    select 1 from pg_class c join pg_namespace n on n.oid = c.relnamespace
                    where n.nspname not in ('pg_catalog', 'information_schema')
                      and n.nspname not like 'pg_%' and c.relkind in ('r','p','v','m','S','f')
                ) then
                    raise exception 'The first Core migration requires an empty database.';
                end if;
            end
            $guard$;
            create schema if not exists dbup;
            """);
        prepare.Execute(Array.Empty<object?>());

        var result = DeployChanges.To.PostgresqlDatabase(options.ConnectionString)
            .WithScriptsEmbeddedInAssembly(typeof(CoreMigrator).Assembly, name => name.EndsWith(".sql", StringComparison.Ordinal))
            .WithVariablesDisabled()
            .JournalToPostgresqlTable("dbup", "schema_versions")
            .WithTransaction()
            .WithExecutionTimeout(TimeSpan.FromMinutes(5))
            .Build().PerformUpgrade();

        if (!result.Successful)
            throw new InvalidOperationException($"Migration failed: {result.ErrorScript?.Name}", result.Error);
        return result.Scripts.Count();
    }
}
