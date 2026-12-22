using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Logging;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public sealed record EmbeddedMigration(string Version, string Name, string Sql, bool UseTransaction);

/// <summary>
/// Port of api/internal/tenancy/migrate.go: validates atlas.sum SHA-256 checksums,
/// acquires pg_advisory_lock(1000), runs prelude.sql, and applies pending SQL migrations in order.
/// </summary>
public static partial class MigrationRunner
{
    private const long AdvisoryLockId = 1_000;
    private const string ResourcePrefix = "Decisao.Core.Api.Db.migrations.";
    private const string PreludeResource = "Decisao.Core.Api.Db.prelude.sql";
    private const string BaselineVersion = "20261114051359";

    [GeneratedRegex("^([0-9]+)_[a-z0-9_]+\\.sql$")]
    private static partial Regex MigrationFileRegex();

    public static (string Prelude, List<EmbeddedMigration> Migrations) LoadAndVerifyMigrations()
    {
        var asm = typeof(MigrationRunner).Assembly;
        var prelude = ReadResourceText(asm, PreludeResource);

        var resourceNames = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .ToArray();

        var sumFiles = new List<(string Name, byte[] Data)>();
        var list = new List<EmbeddedMigration>();
        string? expectedSum = null;

        foreach (var fullName in resourceNames)
        {
            var fileName = fullName[ResourcePrefix.Length..];
            if (fileName == "atlas.sum")
            {
                expectedSum = ReadResourceText(asm, fullName);
                continue;
            }

            var match = MigrationFileRegex().Match(fileName);
            if (!match.Success)
                throw new InvalidOperationException($"Migration '{fileName}' does not match <version>_<name>.sql");

            var bytes = ReadResourceBytes(asm, fullName);
            var sql = Encoding.UTF8.GetString(bytes);
            sumFiles.Add((fileName, bytes));
            list.Add(new EmbeddedMigration(match.Groups[1].Value, fileName, sql, !IsTxModeNone(sql)));
        }

        if (expectedSum is null)
            throw new InvalidOperationException("Embedded resource atlas.sum not found.");

        sumFiles.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        var computedSum = ComputeAtlasSum(sumFiles);
        if (!string.Equals(expectedSum.Trim(), computedSum.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "db/migrations/atlas.sum does not match embedded migrations; run `atlas migrate hash`.");
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Version, b.Version));
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].Version == list[i - 1].Version)
                throw new InvalidOperationException($"Duplicate migration version: {list[i - 1].Name} and {list[i].Name}");
        }

        return (prelude, list);
    }

    public static string ComputeAtlasSum(IReadOnlyList<(string Name, byte[] Data)> sortedFiles)
    {
        using var running = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var lines = new List<string>(sortedFiles.Count);

        foreach (var (name, data) in sortedFiles)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            running.AppendData(nameBytes);
            running.AppendData(data);

            // Running hash matches Go's sha256.New().Sum(nil) without resetting state
            var currentHashBytes = running.GetCurrentHash();
            var h = Convert.ToBase64String(currentHashBytes);
            lines.Add($"{name} h1:{h}");

            total.AppendData(nameBytes);
            total.AppendData(Encoding.UTF8.GetBytes(h));
        }

        var dirHash = Convert.ToBase64String(total.GetHashAndReset());
        return $"h1:{dirHash}\n{string.Join('\n', lines)}\n";
    }

    public static bool IsTxModeNone(string sql)
    {
        using var reader = new StringReader(sql);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("--", StringComparison.Ordinal)) return false;

            var directive = string.Join(' ', trimmed[2..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (directive == "atlas:txmode none")
                return true;
        }
        return false;
    }

    public static async Task MigrateAsync(NpgsqlDataSource dataSource, ILogger logger, CancellationToken ct = default)
    {
        var (prelude, migrations) = LoadAndVerifyMigrations();

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await ExecAsync(conn, "select pg_advisory_lock($1)", ct, AdvisoryLockId);
        try
        {
            var hasOldLayout = await ScalarAsync<bool>(conn, "select to_regclass('public.schema_migrations') is not null", ct);
            if (hasOldLayout)
                throw new InvalidOperationException("Legacy schema-per-company layout detected (public.schema_migrations). Recreate empty database for shared-table tenancy.");

            await ExecAsync(conn, "set search_path to public", ct);
            try
            {
                await ExecAsync(conn, prelude, ct);

                await ExecAsync(conn, """
                    create table if not exists public.migration (
                        version varchar(14) primary key,
                        name varchar(255) not null,
                        applied_at timestamptz not null default now()
                    )
                    """, ct);

                var isNumbered = await ScalarAsync<bool>(conn, """
                    select data_type = 'integer'
                    from information_schema.columns
                    where table_schema = 'public' and table_name = 'migration' and column_name = 'version'
                    """, ct);

                if (isNumbered)
                {
                    await ExecAsync(conn, $"""
                        alter table public.migration alter column version type varchar(14)
                        using case when version = 1 then '{BaselineVersion}' else version::text end
                        """, ct);
                }

                var applied = new HashSet<string>(StringComparer.Ordinal);
                var newest = string.Empty;
                await using (var cmd = new NpgsqlCommand("select version from public.migration", conn))
                await using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        var v = reader.GetString(0);
                        applied.Add(v);
                        if (string.CompareOrdinal(v, newest) > 0)
                            newest = v;
                    }
                }

                foreach (var m in migrations)
                {
                    if (applied.Contains(m.Version))
                        continue;

                    if (!string.IsNullOrEmpty(newest) && string.CompareOrdinal(m.Version, newest) < 0)
                        throw new InvalidOperationException($"Migration {m.Name} is older than already applied {newest}.");

                    if (m.UseTransaction)
                    {
                        await using var tx = await conn.BeginTransactionAsync(ct);
                        await ExecAsync(conn, m.Sql, ct, tx: tx);
                        await ExecAsync(conn, "insert into public.migration (version, name) values ($1, $2)", ct, tx, m.Version, m.Name);
                        await tx.CommitAsync(ct);
                    }
                    else
                    {
                        await ExecAsync(conn, m.Sql, ct);
                        await ExecAsync(conn, "insert into public.migration (version, name) values ($1, $2)", ct, null, m.Version, m.Name);
                    }

                    ApiLog.MigrationApplied(logger, m.Name);
                }
            }
            finally
            {
                await ExecAsync(conn, "reset search_path", CancellationToken.None);
            }
        }
        finally
        {
            await ExecAsync(conn, "select pg_advisory_unlock($1)", CancellationToken.None, AdvisoryLockId);
        }
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, NpgsqlTransaction? tx = null, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var arg in args)
            cmd.Parameters.AddWithValue(arg);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params object[] args) =>
        await ExecAsync(conn, sql, ct, null, args);

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        var val = await cmd.ExecuteScalarAsync(ct);
        return (T)val!;
    }

    private static byte[] ReadResourceBytes(Assembly asm, string name)
    {
        using var stream = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource not found: {name}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string ReadResourceText(Assembly asm, string name) =>
        Encoding.UTF8.GetString(ReadResourceBytes(asm, name));
}
