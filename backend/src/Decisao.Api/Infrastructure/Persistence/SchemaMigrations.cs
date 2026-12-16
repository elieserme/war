using Npgsql;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// The schema of the database: the SQL files of Infrastructure/Persistence/Schema (embedded,
/// applied in the order of their names), each once, in its own transaction. The applied ones
/// are kept in __ef_migrations_history, the table of the EF migrations they came from, so a
/// database made by EF goes on from where it was. A replica migrates at a time (advisory lock).
/// </summary>
/// <remarks>A new migration: Schema/yyyyMMddHHmmss_Name.sql, never an edit of an applied one</remarks>
public static class SchemaMigrations
{
    public const long MigrationLock = 1_000;

    private const string Prefix = "Decisao.Api.Schema.";

    /// <summary>The migrations of the API, in order: (id, SQL)</summary>
    public static IEnumerable<(string Id, string Sql)> All()
    {
        var assembly = typeof(SchemaMigrations).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            yield return (name[Prefix.Length..^".sql".Length], reader.ReadToEnd());
        }
    }

    /// <summary>Applies the migrations not yet applied; the ids of the ones applied now</summary>
    public static async Task<List<string>> Migrate(NpgsqlDataSource source, CancellationToken ct = default)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await Execute(connection, null, $"select pg_advisory_lock({MigrationLock})", ct);
        try
        {
            await Execute(connection, null, """
                create table if not exists __ef_migrations_history (
                    migration_id character varying(150) not null,
                    product_version character varying(32) not null,
                    constraint pk___ef_migrations_history primary key (migration_id))
                """, ct);
            var applied = new HashSet<string>(StringComparer.Ordinal);
            await using (var command = new NpgsqlCommand("select migration_id from __ef_migrations_history", connection))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    applied.Add(reader.GetString(0));
                }
            }
            var done = new List<string>();
            foreach (var (id, sql) in All().Where(m => !applied.Contains(m.Id)))
            {
                await using var tx = await connection.BeginTransactionAsync(ct);
                await Execute(connection, tx, sql, ct);
                await using (var command = new NpgsqlCommand(
                    "insert into __ef_migrations_history (migration_id, product_version) values ($1, 'sql')", connection, tx))
                {
                    command.Parameters.Add(new NpgsqlParameter { Value = id });
                    await command.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                done.Add(id);
            }
            return done;
        }
        finally
        {
            await Execute(connection, null, $"select pg_advisory_unlock({MigrationLock})", CancellationToken.None);
        }
    }

    private static async Task Execute(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync(ct);
    }
}
