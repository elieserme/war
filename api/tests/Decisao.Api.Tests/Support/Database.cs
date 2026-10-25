using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Npgsql;

namespace Decisao.Api.Tests.Support;

/// <summary>
/// A PostgreSQL 18 of its own for the test run, from the binaries of embedded-postgres
/// (EMBEDDED_POSTGRES_TXZ, or the cache of embedded-postgres-go), or the server of
/// TEST_DATABASE_ADMIN_URL when given. The API connects as decisao, which is not a
/// superuser, so row level security applies to it as in production.
/// </summary>
public sealed class Database : IAsyncDisposable
{
    public const string AppRole = "decisao_test";
    public const string AppPassword = "decisao_test";

    // The PostgreSQL of the tests (EMBEDDED_POSTGRES_VERSION of .github/workflows/api.yml)
    private const string Version = "18.6.0";

    private readonly string? dataDirectory;
    private readonly string? binaries;

    public string AdminUrl { get; }
    public string AppUrl { get; }

    private Database(string adminUrl, string appUrl, string? dataDirectory, string? binaries)
    {
        AdminUrl = adminUrl;
        AppUrl = appUrl;
        this.dataDirectory = dataDirectory;
        this.binaries = binaries;
    }

    public static async Task<Database> Start()
    {
        var name = "decisao_test_" + Guid.NewGuid().ToString("N")[..8];
        string adminBase;
        string? data = null;
        string? bin = null;
        if (Environment.GetEnvironmentVariable("TEST_DATABASE_ADMIN_URL") is { Length: > 0 } given)
        {
            adminBase = given;
        }
        else
        {
            (adminBase, data, bin) = await Embedded();
        }
        await using (var admin = new NpgsqlConnection(adminBase))
        {
            await admin.OpenAsync();
            await Execute(admin, $"""
                do $$ begin
                    if not exists (select 1 from pg_roles where rolname = '{AppRole}') then
                        create role {AppRole} login password '{AppPassword}' nosuperuser nobypassrls;
                    end if;
                end $$;
                """);
            await Execute(admin, $"create database {name} owner {AppRole}");
        }
        var adminUrl = new NpgsqlConnectionStringBuilder(adminBase) { Database = name }.ConnectionString;
        var appUrl = new NpgsqlConnectionStringBuilder(adminBase) { Database = name, Username = AppRole, Password = AppPassword }.ConnectionString;
        return new Database(adminUrl, appUrl, data, bin);
    }

    // initdb and pg_ctl start in a temporary directory, on a free port
    private static async Task<(string Url, string Data, string Bin)> Embedded()
    {
        // The binaries of the machine: amd64 here, arm64v8 on the runner of the CI
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64v8" : "amd64";
        var archive = Environment.GetEnvironmentVariable("EMBEDDED_POSTGRES_TXZ")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "embedded-postgres-go",
                $"embedded-postgres-binaries-linux-{arch}-{Version}.txz");
        if (!File.Exists(archive))
        {
            throw new InvalidOperationException($"No PostgreSQL for the tests: set TEST_DATABASE_ADMIN_URL or put the binaries at {archive}");
        }
        // One directory per build of the binaries, so another one left there is never run
        var root = Path.Combine(Path.GetTempPath(), $"decisao-tests-pg-{arch}-{Version}");
        var bin = Path.Combine(root, "bin");
        if (!File.Exists(Path.Combine(bin, "pg_ctl")))
        {
            Directory.CreateDirectory(root);
            await Run("tar", root, "xJf", archive);
        }
        var data = Path.Combine(root, "data-" + Guid.NewGuid().ToString("N")[..8]);
        await Run(Path.Combine(bin, "initdb"), root, "-D", data, "-U", "postgres", "-A", "trust", "-E", "UTF8", "--locale=C");
        var port = FreePort();
        await Run(Path.Combine(bin, "pg_ctl"), root, "-D", data, "-w", "-l", Path.Combine(data, "log.txt"), "-o",
            $"-p {port} -c listen_addresses=localhost -k {data} -c fsync=off -c synchronous_commit=off -c full_page_writes=off", "start");
        return ($"Host=localhost;Port={port};Database=postgres;Username=postgres;Pooling=false", data, bin);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task Run(string file, string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = directory, RedirectStandardError = true, RedirectStandardOutput = true };
        arguments.ToList().ForEach(start.ArgumentList.Add);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{file} failed: {await error}");
        }
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs SQL as the superuser, which row level security does not stop</summary>
    public async Task<List<object?[]>> Query(string sql, params object?[] arguments)
    {
        await using var connection = new NpgsqlConnection(AdminUrl);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var argument in arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = argument ?? DBNull.Value });
        }
        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            rows.Add(row);
        }
        return rows;
    }

    public async Task<int> Execute(string sql, params object?[] arguments)
    {
        await using var connection = new NpgsqlConnection(AdminUrl);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var argument in arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = argument ?? DBNull.Value });
        }
        return await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (dataDirectory is not null && binaries is not null)
        {
            try
            {
                await Run(Path.Combine(binaries, "pg_ctl"), Path.GetTempPath(), "-D", dataDirectory, "-m", "immediate", "stop");
                Directory.Delete(dataDirectory, true);
            }
            catch (Exception)
            {
                // A server left behind dies with the machine; never fail the run for it
            }
        }
    }
}
