using Decisao.Api.Common.Settings;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// The database at the start: the migrations (as the owner of DATABASE_MIGRATION_URL when
/// given, then granting the rows to the role of DATABASE_URL), and the check that the role of
/// the API is subject to the row level security.
/// </summary>
public static class DatabaseSetup
{
    public static async Task Migrate(AppSettings settings, CancellationToken ct = default)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DesignTimeDbContextFactory.Configure(options, settings.MigrationConnectionString());
        await using var db = new AppDbContext(options.Options);
        await db.Database.MigrateAsync(ct);
        if (settings.DatabaseMigrationUrl.Trim().Length == 0)
        {
            return;
        }
        var app = new NpgsqlConnectionStringBuilder(settings.ConnectionString()).Username ?? "";
        var owner = await db.Database.SqlQuery<string>($"select current_user::text as \"Value\"").SingleAsync(ct);
        if (app.Length == 0 || app == owner)
        {
            return;
        }
        var schema = Quote(await db.Database.SqlQuery<string>($"select current_schema()::text as \"Value\"").SingleAsync(ct));
        var role = Quote(app);
        // Rows only: no DDL, so not the owner, and never the row level security off. The
        // schema and the role are identifiers (no parameters), quoted
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync($"""
            grant usage on schema {schema} to {role};
            grant select, insert, update, delete on all tables in schema {schema} to {role};
            grant usage, select, update on all sequences in schema {schema} to {role};
            grant execute on all functions in schema {schema} to {role};
            """, ct);
#pragma warning restore EF1002
    }

    /// <summary>The problem of the role of the API with the row level security, or null when it is subject to it</summary>
    public static async Task<string?> RowSecurityProblem(AppDbContext db, CancellationToken ct = default)
    {
        var role = await db.Database.SqlQuery<RoleRow>($"""
            select rolname::text as name, rolsuper as super, rolbypassrls as bypass
            from pg_roles where rolname = current_user
            """).SingleAsync(ct);
        if (role.Super || role.Bypass)
        {
            return $"the database role {role.Name} is {(role.Super ? "a superuser" : "BYPASSRLS")}: the row level security does not apply to it";
        }
        return null;
    }

    private sealed record RoleRow(string Name, bool Super, bool Bypass);

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
