using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>
/// The database and the keys of a test run, as the e2e of the Go API: a PostgreSQL of
/// TEST_DATABASE_ADMIN_URL (a superuser URL) when set, else a container of Testcontainers;
/// a fresh database owned by a role that is not a superuser, migrated by the API at start.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private static readonly SemaphoreSlim Starting = new(1, 1);
    private PostgreSqlContainer? container;
    private string directory = "";

    public string AppUrl { get; private set; } = "";
    public string AdminUrl { get; private set; } = "";
    public TestApi Api { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var admin = Environment.GetEnvironmentVariable("TEST_DATABASE_ADMIN_URL");
        if (string.IsNullOrEmpty(admin))
        {
            container = new PostgreSqlBuilder("postgres:18")
                .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=300")
                .Build();
            await container.StartAsync();
            admin = container.GetConnectionString();
        }
        else
        {
            admin = Decisao.Api.Common.Settings.AppSettings.From(k => k == "DATABASE_URL" ? admin : null).ConnectionString();
        }
        var database = $"decisao_test_{Environment.ProcessId}";
        await using (var root = new NpgsqlConnection(admin))
        {
            await root.OpenAsync();
            await Exec(root, "do $$ begin if not exists (select 1 from pg_roles where rolname = 'decisao_app') then create role decisao_app login password 'decisao'; end if; end $$");
            await Exec(root, $"drop database if exists {database} with (force)");
            await Exec(root, $"create database {database} owner decisao_app");
        }
        var builder = new NpgsqlConnectionStringBuilder(admin) { Database = database };
        AdminUrl = builder.ConnectionString;
        // The extensions need a superuser; the API (not one) finds them
        await using (var db = new NpgsqlConnection(AdminUrl))
        {
            await db.OpenAsync();
            await Exec(db, "create extension if not exists unaccent with schema public; create extension if not exists pg_trgm with schema public");
        }
        builder.Username = "decisao_app";
        builder.Password = "decisao";
        AppUrl = builder.ConnectionString;
        directory = Directory.CreateTempSubdirectory("decisao-test-").FullName;
        using var rsa = RSA.Create(2048);
        await File.WriteAllTextAsync(Path.Combine(directory, "jwt-private.pem"), rsa.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(Path.Combine(directory, "jwt-public.pem"), rsa.ExportSubjectPublicKeyInfoPem());
        Api = await Start();
        // The plan of the signup without limits: the tests of the limits give a company a plan of
        // their own (PlatformTests, BillingTests)
        await using (var db = new NpgsqlConnection(AdminUrl))
        {
            await db.OpenAsync();
            await Exec(db, "update plan set max_users = null, max_stores = null where is_default");
        }
    }

    /// <summary>The settings of the tests (MAIL_MOCK, memory storage, no jobs, the tenant guard on)</summary>
    public Dictionary<string, string> BaseEnvironment() => new()
    {
        ["DATABASE_URL"] = AppUrl,
        ["DATABASE_MAX_CONNECTIONS"] = "5",
        ["JWT_PRIVATE_KEY_LOCATION"] = Path.Combine(directory, "jwt-private.pem"),
        ["JWT_PUBLIC_KEY_LOCATION"] = Path.Combine(directory, "jwt-public.pem"),
        ["STORAGE_BACKEND"] = "memory",
        ["MAIL_MOCK"] = "true",
        ["SUPPORT_EMAIL"] = "suporte@e2e.test",
        ["JOBS_ENABLED"] = "false",
        ["MIGRATE_AT_START"] = "true",
        ["TENANT_SQL_CHECK"] = "true",
        ["EXTERNAL_LOOKUPS_ENABLED"] = "false",
    };

    /// <summary>An API of its own with these settings over the ones of the tests (key, value, ...)</summary>
    public Task<TestApi> Start(params string[] overrides) => Start(kestrel: false, overrides);

    /// <summary>
    /// With kestrel, the API on Kestrel and its listener of Program (PORT, TLS_CERT_FILE)
    /// instead of the in-process server: the protocols and TLS of the real one. Its client
    /// (Send) is the in-process one no longer; the test makes its own.
    /// </summary>
    public Task<TestApi> Start(bool kestrel, params string[] overrides) => Start(kestrel, null, overrides);

    /// <summary>An API of its own, with <paramref name="services"/> added to the ones of Program</summary>
    public async Task<TestApi> Start(bool kestrel, Action<IServiceCollection>? services, params string[] overrides)
    {
        var env = BaseEnvironment();
        for (var i = 0; i + 1 < overrides.Length; i += 2)
        {
            env[overrides[i]] = overrides[i + 1];
        }
        // The API reads its settings from the environment when it starts: one start at a time
        await Starting.WaitAsync();
        try
        {
            var previous = env.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
            foreach (var (k, v) in env)
            {
                Environment.SetEnvironmentVariable(k, v);
            }
            try
            {
                var factory = services is null
                    ? new WebApplicationFactory<Program>()
                    : new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureServices(services));
                if (kestrel)
                {
                    factory.UseKestrel();
                    factory.StartServer();
                    return new TestApi(factory, new HttpClient(), AdminUrl);
                }
                var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                return new TestApi(factory, client, AdminUrl);
            }
            finally
            {
                foreach (var (k, v) in previous)
                {
                    Environment.SetEnvironmentVariable(k, v);
                }
            }
        }
        finally
        {
            Starting.Release();
        }
    }

    public async Task DisposeAsync()
    {
        await Api.DisposeAsync();
        if (container is not null)
        {
            await container.DisposeAsync();
        }
        if (directory.Length > 0)
        {
            Directory.Delete(directory, true);
        }
        Contract.Report();
    }

    private static async Task Exec(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>;
