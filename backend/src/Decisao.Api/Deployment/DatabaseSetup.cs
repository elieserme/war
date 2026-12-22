using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Deployment;

internal static class DatabaseSetup
{
    /// <summary>Runs the dedicated database setup command separately from normal HTTP startup.</summary>
    internal static async Task Run()
    {
        var admin = Environment.GetEnvironmentVariable("DECISAO_MIGRATIONS");
        ArgumentException.ThrowIfNullOrWhiteSpace(admin);
        var roles = new[] { "decisao_api", "decisao_billing", "decisao_mail" };
        var secrets = roles.Select(role => Environment.GetEnvironmentVariable(role.ToUpperInvariant() + "_PASSWORD")).ToArray();
        if (secrets.Any(s => s is not { Length: 64 } || !s.All(char.IsAsciiHexDigit)) ||
            secrets.Distinct().Count() != roles.Length)
            throw new InvalidOperationException("Supply unique 64-character hex service passwords.");
        await using var db = new DesignFactory().CreateDbContext([]);
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        // Refuse an unrelated database before EF can create its own history table and make the target look initialized.
        await using (var guard = new NpgsqlCommand("""
            SELECT NOT EXISTS (SELECT FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema'))
                OR (to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
                    AND to_regclass('saas.subscription') IS NOT NULL AND to_regclass('organization.company') IS NOT NULL)
            """, connection))
            if (await guard.ExecuteScalarAsync() is not true)
                throw new InvalidOperationException("Expected an empty database or a migrated Decisao database.");

        await db.Database.MigrateAsync();
        // Migrations have already run. If login provisioning fails, investigate service roles before rerunning setup.
        await using (var tx = await connection.BeginTransactionAsync())
        {
            for (var i = 0; i < roles.Length; i++)
            {
                await using var parameter = new NpgsqlCommand("SELECT set_config($1, $2, true)", connection, tx);
                parameter.Parameters.Add(new NpgsqlParameter<string> { TypedValue = "deploy." + roles[i] });
                parameter.Parameters.Add(new NpgsqlParameter<string> { TypedValue = secrets[i]! });
                await parameter.ExecuteNonQueryAsync();
            }
            using var reader = new StreamReader(typeof(DatabaseSetup).Assembly.GetManifestResourceStream("deployment.roles.sql")!);
            await using var grants = new NpgsqlCommand(await reader.ReadToEndAsync(), connection, tx);
            await grants.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        for (var i = 0; i < roles.Length; i++)
        {
            var cs = new NpgsqlConnectionStringBuilder(admin) { Username = roles[i], Password = secrets[i], Pooling = false };
            await using var service = new NpgsqlConnection(cs.ConnectionString);
            await service.OpenAsync();
        }
        Console.WriteLine("Database migration and service logins verified.");
    }
}
