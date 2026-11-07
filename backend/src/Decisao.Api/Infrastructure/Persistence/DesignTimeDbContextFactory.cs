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
        return new AppDbContext(options.Options, new TenantContext(), new AuditTrail());
    }

    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history")
            // A list parameter (ids.Contains) is one array parameter: the SQL and its plan stay the same for any count
            .UseParameterizedCollectionMode(ParameterTranslationMode.Parameter))
            .UseSnakeCaseNamingConvention();
}
