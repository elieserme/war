using Decisao.Api.Infrastructure.Jobs;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Features;

/// <summary>The retention of inactive companies: two warnings, then the deletion of everything of the company</summary>
[Collection("api")]
public sealed class RetentionTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<(int Warned, int Deleted)> Retain(DateTime now)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Retention>().Run(now);
    }

    private Task Idle(Session c, int days) =>
        Api.Exec("update company set last_access_at = now() - make_interval(days => $1) where id = $2", days, c.CompanyId);

    private async Task<short> Warnings(Session c) =>
        await Api.Scalar<short>("select inactivity_warnings from company where id = $1", c.CompanyId);

    private async Task<long> Warned(Session c) =>
        await Api.Scalar<long>("select count(*) from email_outbox where to_email = $1 and template = 'company_inactive'", c.Email);

    private async Task<bool> Exists(Session c) =>
        await Api.Scalar<bool>("select exists (select 1 from company where id = $1)", c.CompanyId);

    [Fact]
    public async Task AnInactiveCompanyIsWarnedTwiceThenDeleted()
    {
        var c = await Api.SignUp("Loja Parada");
        await Api.Create(c, "/v1/colors", new { name = "Azul" });
        var storage = Api.Services.GetRequiredService<IObjectStorage>();
        await storage.Put(c.CompanyId + "/products/x.png", [1], "image/png", "");
        var user = Guid.Parse(c.Auth.S("user.id"));
        await Idle(c, 77);
        var now = DateTime.UtcNow;
        // Day 77: the first warning, to the owner
        await Retain(now);
        Assert.Equal((short)1, await Warnings(c));
        Assert.Equal(1L, await Warned(c));
        var payload = await Api.Scalar<string>("select payload::text from email_outbox where to_email = $1 and template = 'company_inactive'", c.Email);
        Assert.Contains("\"days\": \"14\"", payload);
        Assert.Contains("\"inactiveDays\": \"77\"", payload);
        Assert.Contains("\"company\": \"Loja Parada\"", payload);
        // The same day again: nothing new
        await Retain(now);
        Assert.Equal((short)1, await Warnings(c));
        Assert.Equal(1L, await Warned(c));
        // A week later: the second warning; never deleted before it
        var later = now.AddDays(7);
        await Retain(later);
        Assert.Equal((short)2, await Warnings(c));
        Assert.Equal(2L, await Warned(c));
        Assert.True(await Exists(c));
        // Day 91: deleted, every row, memberships, sessions, files and all; the user stays
        var (_, deleted) = await Retain(later.AddDays(7));
        Assert.True(deleted >= 1);
        Assert.False(await Exists(c));
        foreach (var table in new[] { "user_company", "refresh_token", "invitation" })
        {
            Assert.Equal(0L, await Api.Scalar<long>($"select count(*) from {table} where company_id = $1", c.CompanyId));
        }
        foreach (var table in TenantTables.Names)
        {
            Assert.Equal(0L, await Api.Scalar<long>($"select count(*) from {table} where tenant_id = $1", c.CompanyId));
        }
        Assert.True(await Api.Scalar<bool>("select exists (select 1 from custom_user where id = $1)", user));
        Assert.Equal(1, await Api.Scalar<int>("select files_deleted from company_deletion where company_id = $1", c.CompanyId));
        Assert.Null(await storage.Read(c.CompanyId + "/products/x.png"));
        // Its token no longer opens anything, and its owner has no company to sign in to
        (await Api.Get("/v1/units", c)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/signin", new { email = c.Email, password = TestApi.Password })).Problem(403, "membership_inactive");
    }

    [Fact]
    public async Task ASigninCancelsTheCountdown()
    {
        var c = await Api.SignUp("Loja Voltou");
        await Idle(c, 84);
        var now = DateTime.UtcNow;
        await Retain(now);
        Assert.Equal((short)1, await Warnings(c));
        await Api.SignIn(c.Email);
        Assert.Equal((short)0, await Warnings(c));
        // Even two weeks later (still well within 90 days of the signin) nothing happens
        await Retain(now.AddDays(14));
        Assert.Equal((short)0, await Warnings(c));
        Assert.True(await Exists(c));
    }

    [Fact]
    public async Task ARefreshCountsAsAnAccess()
    {
        var c = await Api.SignUp("Loja Renovada");
        var session = await Api.SignIn(c.Email);
        await Idle(c, 80);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = session.RefreshToken })).Expect(200);
        var last = await Api.Scalar<DateTime>("select last_access_at from company where id = $1", c.CompanyId);
        Assert.True(DateTime.UtcNow - last.ToUniversalTime() < TimeSpan.FromMinutes(1), $"last access {last:o}");
    }

    [Fact]
    public async Task AWarnedCompanyWithoutTheSecondWarningIsKept()
    {
        var c = await Api.SignUp("Loja Atrasada");
        // The job was down: the company is past 90 days with one warning only
        await Idle(c, 120);
        var now = DateTime.UtcNow;
        await Retain(now);
        await Retain(now.AddHours(1));
        Assert.Equal((short)1, await Warnings(c));
        Assert.True(await Exists(c));
        // The second warning a week after the first, the deletion a week after that
        await Retain(now.AddDays(7));
        Assert.Equal((short)2, await Warnings(c));
        Assert.True(await Exists(c));
        await Retain(now.AddDays(14));
        Assert.False(await Exists(c));
    }

    /// <summary>With several replicas, a pass is skipped while another one holds the lock</summary>
    [Fact]
    public async Task APassIsSkippedWhileAnotherReplicaRunsIt()
    {
        var c = await Api.SignUp("Loja Travada");
        await Idle(c, 77);
        await using var other = new Npgsql.NpgsqlConnection(Api.AdminUrl);
        await other.OpenAsync();
        await using (var hold = new Npgsql.NpgsqlCommand($"select pg_advisory_lock({Retention.RetentionLock})", other))
        {
            await hold.ExecuteNonQueryAsync();
        }
        Assert.Equal((0, 0), await Retain(DateTime.UtcNow));
        Assert.Equal((short)0, await Warnings(c));
        await using (var release = new Npgsql.NpgsqlCommand($"select pg_advisory_unlock({Retention.RetentionLock})", other))
        {
            await release.ExecuteNonQueryAsync();
        }
        await Retain(DateTime.UtcNow);
        Assert.Equal((short)1, await Warnings(c));
    }

    /// <summary>
    /// The cleanup of the storage: an old object nothing refers to goes; a referenced one, a recent
    /// one, one of a record in the trash and one of an unknown prefix stay; and a company whose files
    /// would mostly go is held back
    /// </summary>
    [Fact]
    public async Task TheStorageCleanupDeletesOnlyOldOrphans()
    {
        await using var api = await fixture.Start();
        var storage = (MemoryStorage)api.Services.GetRequiredService<IObjectStorage>();
        var old = DateTime.UtcNow.AddHours(-48);
        var o = await api.SignUp("Loja A");
        var unit = (await api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");
        var kept = await api.Create(o, "/v1/products", new { sku = "K", name = "Fica", unitId = unit, salePrice = "1" });
        (await api.Put($"/v1/products/{kept}/image", Uploads.Image("k.png"), o)).Expect(200);
        var trashed = await api.Create(o, "/v1/products", new { sku = "T", name = "Lixeira", unitId = unit, salePrice = "1" });
        (await api.Put($"/v1/products/{trashed}/image", Uploads.Image("t.png"), o)).Expect(200);
        (await api.Delete("/v1/products/" + trashed, o)).Expect(204);
        async Task Put(string key, DateTime at)
        {
            await storage.Put(key, "x"u8.ToArray(), "image/png", "");
            storage.SetModified(key, at);
        }
        async Task<OrphanReport> Clean()
        {
            await using var scope = api.Services.CreateAsyncScope();
            var report = await StorageCleanup.Run(scope.ServiceProvider.GetRequiredService<AppDbContext>(), storage,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, DateTime.UtcNow);
            return Assert.IsType<OrphanReport>(report);
        }
        // Every image of the company so far is old: only references keep them
        var products = o.CompanyId + "/products/";
        foreach (var key in storage.Objects.Keys.Where(k => k.StartsWith(o.CompanyId + "/", StringComparison.Ordinal)))
        {
            storage.SetModified(key, old);
        }
        var (orphan, recent, unknown) = (products + "orphan.png", products + "recent.png", "elsewhere/x.png");
        // Two images and their thumbnails
        Assert.Equal(4, storage.Objects.Keys.Count(k => k.StartsWith(products, StringComparison.Ordinal)));
        await Put(orphan, old);
        await Put(recent, DateTime.UtcNow);
        await Put(unknown, old);
        var report = await Clean();
        Assert.False(storage.Objects.ContainsKey(orphan));
        Assert.True(storage.Objects.ContainsKey(recent));
        Assert.True(storage.Objects.ContainsKey(unknown));
        // The product's image and the one in the trash, with thumbnails
        Assert.Equal(4, storage.Objects.Keys.Count(k => k.StartsWith(products, StringComparison.Ordinal) && k != recent));
        Assert.True(report is { Deleted: >= 1, Unknown: >= 1 }, report.ToString());

        // A company whose files are almost all unreferenced: held back, nothing deleted
        var b = await api.SignUp("Loja B");
        for (var i = 0; i < 25; i++)
        {
            await Put($"{b.CompanyId}/products/lost-{i}.png", old);
        }
        report = await Clean();
        Assert.True(report.Held >= 25, report.ToString());
        Assert.True(storage.Objects.ContainsKey(b.CompanyId + "/products/lost-0.png"));
    }
}
