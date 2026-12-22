using System.Formats.Asn1;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Resolves the fiscal route for the test establishment.</summary>
    private static async Task<string> FiscalPath(HttpClient c) =>
        "../fiscal/establishments/" + (await Call(c,"me")).GetProperty("stores")[0].GetGuid();

    /// <summary>Builds an issuer profile with a controlled revision.</summary>
    private static object ProfileFor(string root, int revision = 0) => new
    {
        cnpj = Cnpj.WithDigits(root), state = "SP", municipality = "3550308", regime = "mei",
        serviceProvider = "national", revision
    };

    /// <summary>Checks establishment isolation and rejection of stale fiscal changes.</summary>
    [Fact]
    public async Task FiscalScopeAndRevision()
    {
        using var a = await Shop("591012340001");
        using var b = await Shop("591012350001");
        var path = await FiscalPath(a);
        await Call(a,path,status:404);
        Assert.Equal(422,(int)(await a.PutAsJsonAsync(path,ProfileFor("591012350001"))).StatusCode);
        (await a.PutAsJsonAsync(path,ProfileFor("591012340001"))).EnsureSuccessStatusCode();
        Assert.Equal(409,(int)(await a.PutAsJsonAsync(path,ProfileFor("591012340001"))).StatusCode);
        Assert.Equal(409,(int)(await a.PutAsJsonAsync(path,ProfileFor("591012340002",1))).StatusCode);
        (await a.PutAsJsonAsync(path,ProfileFor("591012340001",1))).EnsureSuccessStatusCode();
        Assert.Equal(2,(await Call(a,path)).GetProperty("issuer").GetProperty("revision").GetInt32());
        await Call(b,path,status:404);
        Assert.Equal(404,(int)(await b.PutAsJsonAsync(path,ProfileFor("591012350001"))).StatusCode);
        await using var cmd = db.Source.CreateCommand("""
            SELECT array_agg(c.relname::text ORDER BY c.relname COLLATE "C"), bool_and(c.relrowsecurity AND c.relforcerowsecurity), (SELECT count(*) FROM fiscal.issuer)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'fiscal' AND c.relkind = 'r'
            """);
        await using var result = await cmd.ExecuteReaderAsync();
        Assert.True(await result.ReadAsync());
        Assert.Equal(new[] { "alert_record", "credential", "dispatch", "invalidation", "issuer", "number_series", "reservation" },
            result.GetFieldValue<string[]>(0));
        Assert.True(result.GetBoolean(1));
        Assert.Equal(0L,result.GetInt64(2));
    }

    /// <summary>Races number reservations and verifies terminal ownership.</summary>
    [Fact]
    public async Task FiscalConcurrentReservationsAndOfflineOwnership()
    {
        using var c = await Shop("591012360001");
        var path = await FiscalPath(c);
        (await c.PutAsJsonAsync(path,ProfileFor("591012360001"))).EnsureSuccessStatusCode();
        var route = path + "/series";
        const string environment = "homologation";
        var input = new { environment,model = 55, series = 1 };
        var id = Id(await Call(c,route,input,201));
        await Call(c,route,input,409);
        await Call(c,route,new { environment = "production",model = 55,series = 2 },422);
        var online = Id(await Call(c,route,new { environment,model = 65,series = 1 },201));
        var offline = Id(await Call(c,route,new { environment,model = 65,series = 2,terminalId = Ids.New() },201));
        var reserve = route + "/" + id + "/reservations";
        var op = new { documentId = Ids.New() };
        var replies = await Task.WhenAll(c.PostAsJsonAsync(reserve,op),c.PostAsJsonAsync(reserve,op));
        Assert.Equal(new[] { 200,201 },replies.Select(r => (int)r.StatusCode).Order());
        foreach (var reply in replies)
            Assert.Equal(1,(await reply.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32());
        await Call(c,route+"/"+online+"/reservations",op,409);
        await Call(c,route+"/"+offline+"/reservations",new { documentId = Ids.New() },409);
        var numbers = await Task.WhenAll(Enumerable.Range(0,6).Select(_ => Call(c,reserve,new { documentId = Ids.New() },201)));
        Assert.Equal(Enumerable.Range(2,6),numbers.Select(n => n.GetProperty("number").GetInt32()).Order());
        Assert.Equal(1,(await Call(c,route+"/"+online+"/reservations",new { documentId = Ids.New() },201)).GetProperty("number").GetInt32());
    }

    /// <summary>Checks restricted fiscal access and failure without signing keys.</summary>
    [Fact]
    public async Task FiscalReadOnlyAndUnconfiguredKeyRing()
    {
        using var owner = await Shop("591012380001");
        var path = await FiscalPath(owner);
        var profile = ProfileFor("591012380001");
        (await owner.PutAsJsonAsync(path,profile)).EnsureSuccessStatusCode();
        Assert.Equal(503,(int)(await owner.PutAsync(path+"/certificate",null)).StatusCode);
        var role = await Create(owner,"roles",new { code = "fiscal_reader",name = "Consulta fiscal",
            permissionCodes = new[] { "fiscal.read" } });
        var email = Email("fiscal-reader");
        await Create(owner,"users/invitations",new { email,roleIds = new[] { role },
            storeIds = new[] { Guid.Parse(path.Split('/').Last()) } });
        using var guest = Client();
        Use(guest,await Call(guest,"invitations/"+await Link(email,"invite")+"/accept",new { name = "Teste",password = Password }));
        await Call(guest,path);
        Assert.Equal(403,(int)(await guest.PutAsJsonAsync(path,profile)).StatusCode);
        Assert.Equal(403,(int)(await guest.PutAsync(path+"/certificate",null)).StatusCode);
        await Call(guest,path+"/series",new { environment = "homologation",model = 55,series = 1 },403);
        await Call(guest,path+"/series/"+Ids.New()+"/reservations",new { documentId = Ids.New() },403);
        await Call(guest,path+"/series/"+Ids.New()+"/invalidations",new { id = Ids.New(),year = 2026,first = 1,
            last = 1,reason = "Tentativa sem permissão",reservations = new[] { Ids.New() } },403);
    }

    /// <summary>Creates an ephemeral certificate bundle for simulated issuer operations.</summary>
    private static byte[] SyntheticPfx(string doc, string password, bool expired = false, DateTimeOffset? validUntil = null)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=Local test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var tag = new Asn1Tag(TagClass.ContextSpecific,0,true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(tag))
        {
            writer.WriteObjectIdentifier("2.16.76.1.3.3");
            using (writer.PushSequence(tag)) writer.WriteCharacterString(UniversalTagNumber.UTF8String,doc);
        }
        req.CertificateExtensions.Add(new X509Extension("2.5.29.17",writer.Encode(),false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),validUntil ?? DateTimeOffset.UtcNow.AddDays(expired ? -1 : 5));
        return cert.Export(X509ContentType.Pkcs12,password);
    }

    /// <summary>Ensures signing credentials cannot be substituted across issuer contexts.</summary>
    [Fact]
    public async Task FiscalCertificateUsesOnlyBoundProtectedMaterial()
    {
        var clock = new DispatchClock { Time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) };
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal", TestKeys);
        }));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        Use(c,await Call(c,"signup",Signup(Cnpj.WithDigits("591012370001")),201));
        var path = await FiscalPath(c);
        (await c.PutAsJsonAsync(path,ProfileFor("591012370001"))).EnsureSuccessStatusCode();
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(20));
        var doc = Cnpj.WithDigits("591012370001");
        var bytes = SyntheticPfx(doc,secret);
        // Uploads the generated test certificate for the selected issuer.
        async Task UploadCertificate(byte[] data,string password,int status)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(data),"file","test.pfx");
            form.Add(new StringContent(password),"password");
            using var response = await c.PutAsync(path+"/certificate",form);
            Assert.Equal(status,(int)response.StatusCode);
            Assert.DoesNotContain(password,await response.Content.ReadAsStringAsync());
        }
        var shortLived = SyntheticPfx(doc, secret, validUntil: clock.Time.AddMinutes(2));
        await UploadCertificate(shortLived, secret, 200);
        clock.Time = clock.Time.AddMinutes(2);
        await UploadCertificate(shortLived, secret, 422);
        await UploadCertificate(bytes,secret,200);
        await UploadCertificate(bytes,secret+"x",422);
        await UploadCertificate(SyntheticPfx(Cnpj.WithDigits("591012370002"),secret),secret,422);
        await UploadCertificate(SyntheticPfx(doc,secret,true),secret,422);
        var meta = (await Call(c,path)).GetProperty("certificate");
        Assert.Equal(3,meta.EnumerateObject().Count());
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT tenant_id,company_id,store_id,protected_bundle,
              (SELECT string_agg(changes::text,' ') FROM audit.revision r WHERE r.company_id = k.company_id)
            FROM fiscal.credential k WHERE store_id = @store
            """,owner);
        cmd.Parameters.AddWithValue("store",Guid.Parse(path.Split('/').Last()));
        await using var rows = await cmd.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        var blob = rows.GetFieldValue<byte[]>(3);
        var audit = rows.GetString(4);
        Assert.Contains(Value(meta,"fingerprint"),audit);
        Assert.DoesNotContain(secret,audit);
        Assert.DoesNotContain(Convert.ToBase64String(blob),audit);
        var scope = TestKeys.CreateProtector("Decisao.Fiscal.A1.v1",rows.GetGuid(0).ToString(),rows.GetGuid(1).ToString(),rows.GetGuid(2).ToString());
        Assert.Throws<CryptographicException>(() => scope.CreateProtector("other").Unprotect(blob));
        using var cert = X509CertificateLoader.LoadPkcs12(scope.CreateProtector(doc).Unprotect(blob),null,X509KeyStorageFlags.EphemeralKeySet);
        Assert.True(cert.HasPrivateKey);
        Assert.Equal(Value(meta,"fingerprint"),cert.GetCertHashString(HashAlgorithmName.SHA256));
    }
}
