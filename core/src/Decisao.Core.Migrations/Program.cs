using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Decisao.Core.Migrations;

internal static class MigrationCommand
{
    public static async Task Main()
    {
        var connection = Environment.GetEnvironmentVariable("CORE_MIGRATIONS_CONNECTION")
            ?? throw new InvalidOperationException("Set CORE_MIGRATIONS_CONNECTION to the target PostgreSQL connection string.");
        await using var context = new CoreContext(connection);
        await context.Database.MigrateAsync();
    }
}

public sealed class DesignFactory : IDesignTimeDbContextFactory<CoreContext>
{
    public CoreContext CreateDbContext(string[] args) =>
        new(Environment.GetEnvironmentVariable("CORE_MIGRATIONS_CONNECTION") ?? "Host=localhost;Database=core_design");
}

public sealed class CoreContext(string connection) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(connection);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasPostgresExtension("unaccent");
        model.HasPostgresExtension("pg_trgm");
        Schema.Configure(model);
    }
}
