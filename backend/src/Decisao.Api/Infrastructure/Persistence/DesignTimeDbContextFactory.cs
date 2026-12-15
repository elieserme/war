using Decisao.Api.Common.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>The context of dotnet ef (migrations add, script), from DATABASE_URL without starting the API</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options, AppSettings.FromEnvironment().ConnectionString());
        return new AppDbContext(options.Options);
    }

    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history")
            // A list parameter (ids.Contains) is one array parameter: the SQL and its plan stay
            // the same for any count. No global split query: at the page size of the lists
            // (twenty rows) the extra round trips of one query per collection cost more than
            // the join of the small collections; only the biggest ones ask for it themselves
            // (ServiceOrderResource, AsSplitQuery)
            .UseParameterizedCollectionMode(ParameterTranslationMode.Parameter))
            .UseSnakeCaseNamingConvention();
}
