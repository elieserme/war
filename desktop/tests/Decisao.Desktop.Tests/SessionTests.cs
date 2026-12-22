using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Platform;

namespace Decisao.Desktop.Tests;

public class SessionTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeApi fake = new();
    readonly AppSettings settings;

    public SessionTests()
    {
        settings = new AppSettings(dir.Path);
        settings.ApiUrl = "https://api.test/v1";
        fake.On("POST /auth/signin", (_, body) => Json.Parse(body).Str("password") switch
        {
            "certa" => (200, Auth("a1", "r1", "12345678000199").ToJsonString()),
            "mfa" => (200, """{"mfaRequired":true,"challenge":"ch1"}"""),
            _ => (401, FakeApi.ProblemBody("invalid_credentials", "E-mail ou senha incorretos.")),
        });
        fake.On("POST /auth/mfa/verify", (_, body) => Json.Parse(body).Str("code") == "123456"
            ? (200, Auth("a1", "r1", "12345678000199").ToJsonString())
            : (422, FakeApi.ProblemBody("mfa_invalid", "Código inválido.")));
        fake.On("POST /auth/switch-tenant", (_, _) => (200, Auth("a2", "r2", "98765432000155").ToJsonString()));
        fake.On("GET /auth/me", 200, """{"user":{"id":"u1","name":"Ana Lima"},"permissions":["sales.offline","products.read"],"stores":["s1","s3"]}""");
        fake.On("GET /stores", 200, """[{"id":"s1","name":"Centro","active":true},{"id":"s2","name":"Norte","active":true},{"id":"s3","name":"Sul","active":false}]""");
        fake.On("POST /auth/refresh", (_, body) => Json.Parse(body).Str("refreshToken") is "r1" or "r9"
            ? (200, """{"accessToken":"a9","refreshToken":"r9"}""")
            : (401, FakeApi.ProblemBody("token_invalid", "Encerrada.")));
        fake.On("POST /auth/signout", 204, "");
    }

    public void Dispose() => dir.Dispose();

    static JsonObject Auth(string access, string refresh, string company) => new()
    {
        ["accessToken"] = access,
        ["refreshToken"] = refresh,
        ["user"] = new JsonObject { ["id"] = "u1", ["name"] = "Ana" },
        ["company"] = new JsonObject { ["id"] = company, ["tradeName"] = "Mercado " + company[..2], ["cnpj"] = company },
        ["companies"] = new JsonArray(new JsonObject { ["tenantId"] = "12345678000199", ["tradeName"] = "Mercado 12" },
            new JsonObject { ["tenantId"] = "98765432000155", ["tradeName"] = "Mercado 98" }),
        ["permissions"] = new JsonArray("products.read", "sales.create"),
    };

    Session NewSession() => new(settings, new PlainSealer(), fake);

    [Fact]
    public async Task RefreshCompaniesPreservesCurrentDatabaseAndTokens()
    {
        using var session = NewSession();
        await session.SignInAsync("ana@x.com", "certa");
        var file = session.DbFile;
        var me = Auth("", "", session.CompanyId);
        me["company"]!["tradeName"] = "Nova";
        fake.On("GET /auth/me", me);
        await session.RefreshCompaniesAsync();
        Assert.Equal("Nova", session.CompanyName);
        Assert.Equal(file, session.DbFile);
        Assert.Equal("r1", session.Api.Tokens.Refresh);
    }

    [Fact]
    public async Task SignInKeepsTheSessionAndTheStoresOfTheBond()
    {
        using var session = NewSession();
        var e = await Assert.ThrowsAsync<ApiException>(() => session.SignInAsync("ana@x.com", "errada"));
        Assert.Equal("invalid_credentials", e.Code);
        Assert.Equal(SignInResult.SignedIn, await session.SignInAsync(" ana@x.com ", "certa"));
        Assert.Equal("CNPJ 12.345.678/0001-99", session.CompanyDocument);
        Assert.Equal(2, session.Companies.Count);
        Assert.True(session.Can("sales.create"));
        Assert.False(session.Can("sales.offline"));
        // The bond has s1 and s3, and s3 is inactive
        Assert.Equal(["Centro"], (await session.LoadStoresAsync()).Select(s => s.Name));
        Assert.Throws<InvalidOperationException>(() => session.SelectStore("s2"));
        session.SelectStore("s1");
        Assert.Equal("Centro", session.StoreName);
        Assert.Equal("12345678000199", settings.LastCompany);
        using var db = session.OpenDb();
        Assert.Equal("plain:r1", db.GetMeta("refresh_token"));
        Assert.DoesNotContain("r1", db.GetMeta("auth"));
    }

    [Fact]
    public async Task TheTwoStepCodeAndAnotherCompany()
    {
        using var session = NewSession();
        Assert.Equal(SignInResult.MfaRequired, await session.SignInAsync("ana@x.com", "mfa"));
        await Assert.ThrowsAsync<ApiException>(() => session.VerifyMfaAsync("000000"));
        await session.VerifyMfaAsync("123456");
        Assert.True(session.SignedIn);
        await session.SwitchCompanyAsync("98765432000155");
        Assert.Equal("98765432000155", session.CompanyId);
        Assert.EndsWith("98765432000155.db", session.DbFile);
        Assert.True(File.Exists(settings.DatabaseFile("12345678000199")));
    }

    [Fact]
    public async Task RevokedStoreIsUnavailableAfterOnlineAndOfflineResume()
    {
        using (var first = NewSession())
        {
            await first.SignInAsync("ana@x.com", "certa");
            await first.LoadStoresAsync();
            first.SelectStore("s1");
        }
        fake.On("GET /auth/me", 200, """{"user":{"id":"u1"},"permissions":[],"stores":[]}""");
        using (var online = NewSession())
        {
            Assert.Equal(ResumeResult.Online, await online.ResumeAsync());
            Assert.Empty(online.StoreId);
            Assert.Empty(online.Stores);
            Assert.Empty(await online.LoadStoresAsync());
            Assert.Throws<InvalidOperationException>(() => online.SelectStore("s1"));
        }
        fake.Offline = true;
        using var offline = NewSession();
        Assert.Equal(ResumeResult.Offline, await offline.ResumeAsync());
        Assert.Empty(offline.Stores);
        Assert.Empty(offline.StoreId);
    }

    [Fact]
    public async Task ResumeOnlineOfflineOrNot()
    {
        using (var first = NewSession())
        {
            await first.SignInAsync("ana@x.com", "certa");
            await first.LoadStoresAsync();
            first.SelectStore("s1");
        }
        using (var online = NewSession())
        {
            Assert.Equal(ResumeResult.Online, await online.ResumeAsync());
            Assert.True(online.Can("sales.offline")); // the permissions of /auth/me now
            Assert.Equal("Ana Lima", online.UserName);
            Assert.Equal("s1", online.StoreId);
            using var db = online.OpenDb();
            Assert.Equal("plain:r9", db.GetMeta("refresh_token"));
        }
        fake.Offline = true;
        using (var offline = NewSession())
        {
            Assert.Equal(ResumeResult.Offline, await offline.ResumeAsync());
            Assert.False(offline.Online);
            Assert.Equal("Centro", offline.StoreName);
        }
        fake.Offline = false;
        using (var other = new Session(settings, new OtherUserSealer(), fake))
            Assert.Equal(ResumeResult.None, await other.ResumeAsync());
        using (var signOut = NewSession())
        {
            await signOut.ResumeAsync();
            await signOut.SignOutAsync();
            Assert.False(signOut.SignedIn);
        }
        using (var after = NewSession())
            Assert.Equal(ResumeResult.None, await after.ResumeAsync());
    }

    sealed class OtherUserSealer : ISecretSealer
    {
        public string Seal(string secret, string slot) => "x";

        public string Unseal(string sealedText) => throw new System.Security.Cryptography.CryptographicException("outro usuário");
    }
}
