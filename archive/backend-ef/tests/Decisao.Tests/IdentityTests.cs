using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Decisao.Tests;

/// <summary>Shares the test server and database fixture across the partial API integration scenarios.</summary>
public sealed partial class IdentityTests(Database db) : IClassFixture<Database>, IDisposable
{
    private readonly WebApplicationFactory<Program> app = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:App", new NpgsqlConnectionStringBuilder(db.Connection) { MaxPoolSize = 5 }.ConnectionString)
            .UseSetting("Auth:SigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
            .ConfigureServices(s => s.AddSingleton<IDataProtectionProvider>(TestKeys)));
    private const string Password = "Demo1234!tests";
    /// <summary>Derives an isolated test address from the company identifier.</summary>
    private static string Email(string doc) => doc + "@example.invalid";
    /// <summary>Builds the onboarding payload used across identity tests.</summary>
    private static object Signup(string doc) => new
    {
        company = new { cnpj = doc, legalName = "Demo", tradeName = "Demo", taxRegime = "mei" },
        user = new { name = "Teste", email = Email(doc), password = Password, acceptTerms = true }
    };

    [Fact]
    public async Task HealthProbesDistinguishProcessAndDatabaseAvailability()
    {
        using var client = Client();
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(System.Net.HttpStatusCode.OK, live.StatusCode);
        Assert.Empty(await live.Content.ReadAsStringAsync());
        Assert.Empty(await client.GetStringAsync("/health/ready"));

        using var offline = app.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:App",
            "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;Timeout=1;Pooling=false"));
        using var probe = offline.CreateClient();
        Assert.Empty(await probe.GetStringAsync("/health/live"));
        using var ready = await probe.GetAsync("/health/ready");
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    /// <summary>Creates a client bound to the test application.</summary>
    private HttpClient Client()
    {
        var client = app.CreateClient();
        client.BaseAddress = new Uri("http://localhost/v1/auth/");
        return client;
    }

    /// <summary>Executes an API request and checks the expected status before reading JSON.</summary>
    private static async Task<JsonElement> Call(HttpClient client, string route, object? input = null, int status = 200)
    {
        using var response = input == null ? await client.GetAsync(route) : await client.PostAsJsonAsync(route, input);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"{route} expected {status}, got {response.StatusCode}");
        return body.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(body);
    }

    /// <summary>Reads the named string field from a test response.</summary>
    private static string Value(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    /// <summary>Attaches the issued access token to subsequent client requests.</summary>
    private static void Use(HttpClient c, JsonElement result) =>
        c.DefaultRequestHeaders.Authorization = new("Bearer", Value(result, "accessToken"));

    /// <summary>Exercises sign-up, credential rotation and logout as one session lifecycle.</summary>
    [Fact]
    public async Task OnboardingRefreshAndSignout()
    {
        using var c = Client();
        var doc = Cnpj.WithDigits("123456780001");
        await Call(c, "signup", Signup("00000000000000"), 422);
        var result = await Call(c, "signup", Signup(doc), 201);
        Assert.Equal(new[] { "accessToken", "accessTokenExpiresAt", "companies", "company", "permissions",
            "refreshToken", "refreshTokenExpiresAt", "roles", "stores", "user" }, result.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(doc, Value(result.GetProperty("company"), "id"));
        Assert.Equal("*", Assert.Single(result.GetProperty("permissions").EnumerateArray()).GetString());
        Assert.Equal(doc, Value(result.GetProperty("companies")[0], "tenantId"));
        await Call(c, "signup", Signup(doc), 409);
        await Call(c, "me", status: 401);
        Use(c, result);
        var me = await Call(c, "me");
        Assert.Single(me.GetProperty("stores").EnumerateArray());
        Assert.Equal(me.GetProperty("stores").GetRawText(), result.GetProperty("stores").GetRawText());
        Assert.Equal(new[] { "avatarThumbUrl", "avatarUrl", "email", "id", "locale", "mfaEnabled", "name", "phone" },
            result.GetProperty("user").EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(new[] { "cnpj", "id", "legalName", "logoThumbUrl", "logoUrl", "tradeName" },
            result.GetProperty("company").EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(new[] { "cnpj", "roles", "tenantId", "tradeName" },
            result.GetProperty("companies")[0].EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal("Matriz", Value((await Call(c, "stores"))[0], "name"));
        var refresh = new { refreshToken = Value(result, "refreshToken") };
        var responses = await Task.WhenAll(c.PostAsJsonAsync("refresh", refresh), c.PostAsJsonAsync("refresh", refresh));
        Assert.Equal(new[] { 200, 401 }, responses.Select(x => (int)x.StatusCode).Order());
        await Call(c, "me", status: 401);
        var rotated = await responses.Single(x => x.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonElement>();
        await Call(c, "refresh", new { refreshToken = Value(rotated, "refreshToken") }, 401);
        var login = await Call(c, "signin", new { email = Email(doc).ToUpperInvariant(), password = Password });
        Use(c, await Call(c, "refresh", new { refreshToken = Value(login, "refreshToken") }));
        await Call(c, "me");
        await Call(c, "signout", new { allDevices = true }, 204);
        await Call(c, "me", status: 401);
    }

    /// <summary>Checks replay rejection for both challenges and recovery codes.</summary>
    [Fact]
    public async Task ChallengesAndRecoveryCodesAreSingleUse()
    {
        using var c = Client();
        var doc = Cnpj.WithDigits("222333440001");
        Use(c, await Call(c, "signup", Signup(doc), 201));
        var setup = await Call(c, "mfa/setup", new {});
        var secret = Value(setup, "secret");
        Assert.StartsWith("otpauth://", Value(setup, "otpauthUrl"));
        var step = Totp.Step(DateTime.UtcNow);
        var enabled = await Call(c, "mfa/enable", new { code = Totp.Code(secret, step - 1) });
        var codes = enabled.GetProperty("recoveryCodes");
        Assert.Equal(10, codes.GetArrayLength());
        var login = new { email = Email(doc), password = Password, tenantId = doc };
        // Obtains a fresh second-factor challenge for the test account.
        async Task<string> Challenge()
        {
            var response = await Call(c, "signin", login);
            Assert.Equal(new[] { "challenge", "challengeExpiresAt", "mfaRequired" },
                response.EnumerateObject().Select(x => x.Name).Order());
            Assert.True(response.GetProperty("mfaRequired").GetBoolean());
            return Value(response, "challenge");
        }
        var challenge = await Challenge();
        var otp = new { challenge, code = Totp.Code(secret, step) };
        Use(c, await Call(c, "mfa/verify", otp));
        await Call(c, "mfa/verify", otp, 401);
        var code = codes[0].GetString();
        Use(c, await Call(c, "mfa/verify", new { challenge = await Challenge(), code }));
        await Call(c, "mfa/verify", new { challenge = await Challenge(), code }, 401);
        Assert.Equal(9, (await Call(c, "mfa")).GetProperty("recoveryCodesLeft").GetInt32());
        await Call(c, "mfa/disable", new { code = codes[1] }, 204);
        Assert.False((await Call(c, "mfa")).GetProperty("enabled").GetBoolean());
    }

    /// <summary>Requires the authenticator to replace recovery codes and rejects the earlier batch.</summary>
    [Fact]
    public async Task RecoveryRotationRequiresAuthenticatorAndInvalidatesPreviousBatch()
    {
        using var c = Client();
        using var second = Client();
        var doc = Cnpj.WithDigits("222333440099");
        Use(c, await Call(c, "signup", Signup(doc), 201));
        var setup = await Call(c, "mfa/setup", new {});
        Assert.Equal(new[] { "otpauthUrl", "secret" }, setup.EnumerateObject().Select(x => x.Name).Order());
        var secret = Value(setup, "secret");
        var step = Totp.Step(DateTime.UtcNow);
        var enabled = await Call(c, "mfa/enable", new { code = Totp.Code(secret, step - 1) });
        var oldCode = enabled.GetProperty("recoveryCodes")[0].GetString();
        var status = await Call(c, "mfa");
        Assert.Equal(new[] { "enabled", "enabledAt", "recoveryCodesLeft" },
            status.EnumerateObject().Select(x => x.Name).Order());
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.Equal(10, status.GetProperty("recoveryCodesLeft").GetInt32());
        await Call(c, "mfa/recovery-codes", new { code = oldCode }, 422);
        var challenge = Value(await Call(second, "signin", new { email = Email(doc), password = Password }), "challenge");
        Use(second, await Call(second, "mfa/verify", new { challenge, code = enabled.GetProperty("recoveryCodes")[1].GetString() }));
        var fresh = await Call(c, "mfa/recovery-codes", new { code = Totp.Code(secret, step) });
        Assert.Equal("recoveryCodes", Assert.Single(fresh.EnumerateObject()).Name);
        Assert.Equal(10, fresh.GetProperty("recoveryCodes").GetArrayLength());
        await Call(second, "me", status: 401);
        await Call(c, "mfa/disable", new { code = oldCode }, 422);
        await Call(c, "mfa/disable", new { code = fresh.GetProperty("recoveryCodes")[0].GetString() }, 204);
        Assert.Equal(0, (await Call(c, "mfa")).GetProperty("recoveryCodesLeft").GetInt32());
    }

    /// <summary>Checks membership and store grants after a company context change.</summary>
    [Fact]
    public async Task CompanyScopeIsRecomputedAndStoresAreRestricted()
    {
        using var c = Client();
        var doc = Cnpj.WithDigits("998877660001");
        var first = await Call(c, "signup", Signup(doc), 201);
        var actor = first.GetProperty("user").GetProperty("id").GetGuid();
        Use(c, first);
        var target = Cnpj.WithDigits("998877660002");
        var selection = new { tenantId = target };
        await Call(c, "switch-tenant", selection, 403);
        var scope = db.Scope(db.SecondTenantId) with { ActorId = actor };
        var store = new Store(scope.TenantId, scope.CompanyId, "Permitida");
        await db.Session.RunAsync(scope, (ctx, _) =>
        {
            ctx.Add(new Company(scope.TenantId, scope.CompanyId, target, "Outra"));
            ctx.AddRange(store, new Store(scope.TenantId, scope.CompanyId, "Oculta"));
            return Task.FromResult(true);
        });
        await using (var conn = await db.Source.OpenConnectionAsync())
        {
            await using var tx = await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT set_config('app.actor_id', @actor::text, true);
                SELECT set_config('app.tenant_id',@t::text,true), set_config('app.company_id',@c::text,true);
                INSERT INTO identity.tenant_user(user_id,tenant_id,active) VALUES (@actor,@t,true);
                INSERT INTO identity.company_user(user_id,tenant_id,company_id,document,trade_name,roles,permissions,all_stores,active)
                VALUES (@actor,@t,@c,@doc,'Outra',ARRAY['seller'],'{}',false,true);
                INSERT INTO identity.store_user(user_id,tenant_id,company_id,store_id) VALUES (@actor,@t,@c,@store);
                """;
            cmd.Parameters.AddWithValue("actor", actor);
            cmd.Parameters.AddWithValue("t", scope.TenantId);
            cmd.Parameters.AddWithValue("c", scope.CompanyId);
            cmd.Parameters.AddWithValue("doc", target);
            cmd.Parameters.AddWithValue("store", store.Id);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        var second = await Call(c, "switch-tenant", selection);
        Assert.Equal(store.Id, Assert.Single(second.GetProperty("stores").EnumerateArray()).GetGuid());
        await Call(c, "me", status: 401);
        Use(c, second);
        var me = await Call(c, "me");
        Assert.Equal(target, Value(me.GetProperty("company"), "id"));
        Assert.Equal(store.Id, Assert.Single(me.GetProperty("stores").EnumerateArray()).GetGuid());
        Assert.DoesNotContain("users.update", me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal("Permitida", Value(Assert.Single((await Call(c, "stores")).EnumerateArray()), "name"));
        var rotation = await Call(c, "refresh", new { refreshToken = Value(second, "refreshToken") });
        Assert.Equal(store.Id, Assert.Single(rotation.GetProperty("stores").EnumerateArray()).GetGuid());
        await using var check = db.Source.CreateCommand("SELECT count(*) FROM identity.company_user");
        Assert.Equal(0L, await check.ExecuteScalarAsync());
    }

    /// <summary>Verifies that authentication failures do not lock unrelated users.</summary>
    [Fact]
    public async Task InvalidCredentialsLockOnlyTheAffectedAccount()
    {
        using var c = Client();
        var doc = Cnpj.WithDigits("882233440001");
        await Call(c, "signup", Signup(doc), 201);
        for (int i = 0; i < 5; i++)
            await Call(c, "signin", new { email = Email(doc), password = "Invalid123" }, 401);
        var problem = await Call(c, "signin", new { email = Email(doc), password = Password }, 401);
        Assert.Equal("account_locked", Value(problem, "code"));
        await using var check = db.Source.CreateCommand("SELECT count(*) FROM identity.login_session");
        Assert.Equal(0L, await check.ExecuteScalarAsync());
    }

    /// <summary>Checks audit field selection and atomic rollback on duplicate onboarding data.</summary>
    [Fact]
    public async Task SignupAuditsOnlyApprovedFieldsAndRollsBackConflicts()
    {
        using var c = Client();
        var doc = Cnpj.WithDigits("AB1234560001");
        var first = await Call(c, "signup", Signup(doc), 201);
        var actor = first.GetProperty("user").GetProperty("id").GetGuid();
        var other = Cnpj.WithDigits("AB1234560002");
        var conflict = await Call(c, "signup", new
        {
            company = new { cnpj = other, legalName = "Outra", tradeName = "Outra" },
            user = new { name = "Teste", email = Email(doc), password = Password, acceptTerms = true }
        }, 409);
        Assert.Equal("email_already_registered", Value(conflict, "code"));
        await Call(c, "signup", Signup(other), 201);
        await using var conn = await db.Source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.CommandText = """
            SELECT set_config('app.actor_id', @actor::text, true);
            SELECT set_config('app.tenant_id',tenant_id::text,true),
                   set_config('app.company_id',company_id::text,true) FROM identity.company_user;
            """;
        await cmd.ExecuteNonQueryAsync();
        cmd.CommandText = "SELECT name FROM inventory.warehouse";
        Assert.Equal("Principal", await cmd.ExecuteScalarAsync());
        cmd.CommandText = "SELECT changes::text FROM audit.revision WHERE actor_id = @actor";
        var revision = Assert.IsType<string>(await cmd.ExecuteScalarAsync());
        Assert.Contains("LoginSession", revision);
        Assert.Contains("Warehouse", revision);
        Assert.DoesNotContain(Email(doc), revision);
        Assert.DoesNotContain(Password, revision);
        Assert.DoesNotContain(Value(first, "refreshToken"), revision);
        Assert.DoesNotContain("Hash", revision);
    }

    /// <summary>Releases resources owned by this test instance.</summary>
    public void Dispose() => app.Dispose();
}
