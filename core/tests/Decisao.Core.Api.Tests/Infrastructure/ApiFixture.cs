using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Decisao.Core.Api.Migrations;
using System.Security.Cryptography;
using Decisao.Core.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Decisao.Core.Api.Tests.Infrastructure;

/// <summary>
/// Database and JWT keys for an E2E/Contract test run: uses TEST_DATABASE_ADMIN_URL (superuser URL)
/// when set, else starts a PostgreSQL 18 container via Testcontainers. Starts the API with a fresh database
/// and runs the API with a separate role restricted to application data.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private static readonly SemaphoreSlim Starting = new(1, 1);
    private PostgreSqlContainer? _container;
    private string _directory = string.Empty;

    public string AppUrl { get; private set; } = string.Empty;
    public string AdminUrl { get; private set; } = string.Empty;
    public TestApi Api { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var admin = Environment.GetEnvironmentVariable("TEST_DATABASE_ADMIN_URL");
        if (string.IsNullOrEmpty(admin))
        {
            _container = new PostgreSqlBuilder("postgres:18")
                .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=300")
                .Build();
            await _container.StartAsync();
            admin = _container.GetConnectionString();
        }
        else
        {
            admin = AppSettings.FromLookup(k => k == "DATABASE_URL" ? admin : null).BuildNpgsqlConnectionString();
        }

        var database = $"decisao_core_test_{Environment.ProcessId}";
        await using (var root = new NpgsqlConnection(admin))
        {
            await root.OpenAsync();
            await Exec(root, "do $$ begin if not exists (select 1 from pg_roles where rolname = 'decisao_app') then create role decisao_app login password 'decisao'; end if; end $$");
            await Exec(root, $"drop database if exists {database} with (force)");
            await Exec(root, $"create database {database}");
        }

        var builder = new NpgsqlConnectionStringBuilder(admin) { Database = database };
        AdminUrl = builder.ConnectionString;

        builder.Username = "decisao_app";
        builder.Password = "decisao";
        AppUrl = builder.ConnectionString;

        await using (var owner = new NpgsqlConnection(AdminUrl))
        {
            await owner.OpenAsync();
            await Exec(owner, """
                grant usage on schema public to decisao_app;
                alter default privileges in schema public grant select, insert, update, delete on tables to decisao_app;
                alter default privileges in schema public grant usage on sequences to decisao_app;
                """);
        }

        _directory = Directory.CreateTempSubdirectory("decisao-core-test-").FullName;
        using var rsa = RSA.Create(2048);
        await File.WriteAllTextAsync(Path.Combine(_directory, "jwt-private.pem"), rsa.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(Path.Combine(_directory, "jwt-public.pem"), rsa.ExportSubjectPublicKeyInfoPem());

        Api = await Start();
        foreach (var table in new[] { "color", "cost_center", "service_order_question", "contract_template", "brand", "brand_model", "unit", "product_category", "product" })
        {
            Assert.False(await Api.Scalar<bool>("select relrowsecurity from pg_class where oid = $1::regclass", "public." + table));
            await Api.Exec($"alter table public.{table} enable row level security, force row level security");
        }
        Assert.Equal(0, CoreMigrator.Upgrade(AdminUrl));

        await using (var db = new NpgsqlConnection(AdminUrl))
        {
            await db.OpenAsync();
            await Exec(db, "update plan set max_users = null, max_stores = null where is_default");
        }
    }

    public Dictionary<string, string> BaseEnvironment() => new()
    {
        ["DATABASE_URL"] = AppUrl,
        ["CORE_MIGRATIONS_CONNECTION"] = AdminUrl,
        ["CLOUDFLARE_PROXY_IP"] = "192.0.2.5",
        ["DATABASE_MAX_CONNECTIONS"] = "5",
        ["JWT_PRIVATE_KEY_LOCATION"] = Path.Combine(_directory, "jwt-private.pem"),
        ["JWT_PUBLIC_KEY_LOCATION"] = Path.Combine(_directory, "jwt-public.pem"),
        ["STORAGE_BACKEND"] = "memory",
        ["MAIL_MOCK"] = "true",
        ["MERCADOPAGO_API_URL"] = "http://127.0.0.1:1",
        ["MERCADOPAGO_ACCESS_TOKEN"] = "",
        ["MERCADOPAGO_WEBHOOK_SECRET"] = "",
        ["SUPPORT_EMAIL"] = "suporte@e2e.test",
        ["JOBS_ENABLED"] = "false",
        ["TENANT_SQL_CHECK"] = "true",
        ["EXTERNAL_LOOKUPS_ENABLED"] = "false",
        ["FISCAL_WORKER_URL"] = "",
    };

    public Task<TestApi> Start(params string[] overrides) => Start(kestrel: false, overrides);

    public Task<TestApi> Start(bool kestrel, params string[] overrides) => Start(kestrel, null, overrides);

    public async Task<TestApi> Start(bool kestrel, Action<IServiceCollection>? services, params string[] overrides)
    {
        var env = BaseEnvironment();
        for (var i = 0; i + 1 < overrides.Length; i += 2)
            env[overrides[i]] = overrides[i + 1];

        await Starting.WaitAsync();
        try
        {
            var previous = env.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
            foreach (var (k, v) in env)
                Environment.SetEnvironmentVariable(k, v);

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

                factory = factory.WithWebHostBuilder(host => host.ConfigureServices(s => s.AddSingleton<IStartupFilter, TestProxy>()));
                var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                return new TestApi(factory, client, AdminUrl);
            }
            finally
            {
                foreach (var (k, v) in previous)
                    Environment.SetEnvironmentVariable(k, v);
            }
        }
        finally
        {
            Starting.Release();
        }
    }

    public async Task DisposeAsync()
    {
        if (Api is not null)
            await Api.DisposeAsync();
        if (_container is not null)
            await _container.DisposeAsync();
        if (_directory.Length > 0 && Directory.Exists(_directory))
            Directory.Delete(_directory, true);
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

internal sealed class TestProxy : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, run) =>
        {
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.0.2.5");
            return run(context);
        });
        next(app);
    };
}
