using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class StoreCertificateTests(ApiFixture fixture)
{
    internal static X509Certificate2 Root()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test Root", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(60));
    }

    internal static byte[] Issue(X509Certificate2 root, string cnpj, string password, int start = -1, bool a1 = true)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test Store", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        var names = new AsnWriter(AsnEncodingRules.DER);
        using (names.PushSequence())
        using (names.PushSequence(tag))
        {
            names.WriteObjectIdentifier("2.16.76.1.3.3");
            using (names.PushSequence(tag)) names.WriteOctetString(Encoding.ASCII.GetBytes(cnpj));
        }
        request.CertificateExtensions.Add(new X509Extension("2.5.29.17", names.Encode(), false));
        var policies = new AsnWriter(AsnEncodingRules.DER);
        using (policies.PushSequence())
        using (policies.PushSequence())
            policies.WriteObjectIdentifier(a1 ? "2.16.76.1.2.1.123" : "2.16.76.1.2.10.123");
        request.CertificateExtensions.Add(new X509Extension("2.5.29.32", policies.Encode(), false));
        var from = DateTimeOffset.UtcNow.AddDays(start);
        using var leaf = request.Create(root, from, from.AddDays(3), RandomNumberGenerator.GetBytes(16));
        using var signed = leaf.CopyWithPrivateKey(key);
        return signed.Export(X509ContentType.Pkcs12, password);
    }

    internal static MultipartFormDataContent Upload(byte[] bytes, string password, string? previous = null,
        string filename = "test.pfx")
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(bytes), "file", filename },
            { new StringContent(password), "password" }
        };
        if (previous != null) form.Add(new StringContent(previous), "previousFingerprint");
        return form;
    }

    [Fact]
    public async Task MissingProtectionAndStoreRestrictionsPreventImport()
    {
        await using var api = await fixture.Start("FISCAL_A1_KEY", "", "FISCAL_A1_ROOTS_FILE", "");
        var owner = await api.SignUp("Fiscal");
        var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var branch = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        var admin = await api.Member(owner, "admin");
        (await api.Put($"/v1/users/{await api.MemberId(owner, admin.Email)}",
            new { roleIds = new[] { await api.RoleId(owner, "admin") }, storeIds = new[] { branch }, status = "active" }, owner)).Expect(200);
        var path = "/v1/fiscal/establishments/" + store;
        var endpoint = "https://localhost" + path + "/certificate";
        var input = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei", revision = 0 };
        (await api.Put(path, input, owner)).Expect(200);
        var password = Guid.NewGuid().ToString();
        (await api.Put(endpoint, Upload([1], password), admin)).Problem(403, "store_forbidden");
        (await api.Put(endpoint, Upload([1], password), owner)).Problem(503, "fiscal_keyring_unavailable");
        Assert.Equal("null", (await api.Get(path, owner)).Expect(200).S("certificate"));
    }

    [Fact]
    public async Task OnlyValidStoreCertificatesCanReplaceTheCurrentIdentity()
    {
        using var root = Root();
        var trusted = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(trusted, root.ExportCertificatePem());
            var key = RandomNumberGenerator.GetBytes(32);
            await using var api = await fixture.Start("FISCAL_A1_KEY", Convert.ToBase64String(key),
                "FISCAL_A1_ROOTS_FILE", trusted);
            var owner = await api.SignUp("Fiscal");
            var seller = await api.Member(owner, "seller");
            var other = await api.SignUp("Outra");
            var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
            var path = "/v1/fiscal/establishments/" + store;
            var endpoint = "https://localhost" + path + "/certificate";
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var first = Issue(root, owner.CompanyId, password);
            var input = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei", revision = 0, stateRegistration = "123" };
            (await api.Put(endpoint, Upload(first, password), owner)).Expect(404);
            (await api.Put(path, input, owner)).Expect(200);
            (await api.Put(path + "/certificate", Upload(first, password), owner)).Problem(403, "https_required");
            (await api.Put(endpoint, Upload(first, password), seller)).Problem(403, "forbidden");
            (await api.Put(endpoint, Upload(first, password), other)).Expect(404);
            (await api.Put(endpoint, Upload(first, password, filename: "test.p12"), owner)).Problem(422, "invalid_upload");
            (await api.Put(endpoint, Upload(new byte[1048576], password), owner)).Problem(422, "invalid_upload");
            var saved = (await api.Put(endpoint, Upload(first, password, ""), owner)).Expect(200);
            var fingerprint = saved.S("fingerprint");
            Assert.Equal(64, fingerprint.Length);
            var terminalId = Guid.CreateVersion7();
            (await api.Put("/v1/sync/devices/" + terminalId, new { platform = "android", pending = 0 }, owner)).Expect(201);
            var series = (await api.Post(path + "/series",
                new { model = 65, series = 1, environment = "homologation", terminalId }, owner)).Expect(201);
            var offline = (await api.Get(path + "/series/" + series.S("id") + "/offline-profile", owner)).Expect(200);
            Assert.Equal(fingerprint, offline.S("fingerprint"));
            Assert.Equal(terminalId.ToString(), offline.S("terminalId"));
            Assert.Equal(store, offline.S("storeId"));
            Assert.Equal(series.S("id"), offline.S("seriesId"));
            Assert.Equal("1", offline.S("revision"));
            Assert.Equal(fingerprint, (await api.Put(endpoint, Upload(first, password, ""), owner)).Expect(200).S("fingerprint"));
            (await api.Put(endpoint, Upload(first, password + "x"), owner)).Problem(422, "invalid_certificate");
            (await api.Put(endpoint, Upload(Issue(root, other.CompanyId, password), password), owner)).Problem(422, "issuer_mismatch");
            foreach (var start in new[] { -5, 1 })
                (await api.Put(endpoint, Upload(Issue(root, owner.CompanyId, password, start), password), owner))
                    .Problem(422, "invalid_certificate");
            using var untrusted = Root();
            (await api.Put(endpoint, Upload(Issue(untrusted, owner.CompanyId, password), password), owner))
                .Problem(422, "invalid_certificate");
            (await api.Put(endpoint, Upload(Issue(root, owner.CompanyId, password, a1: false), password), owner))
                .Problem(422, "invalid_certificate");

            var profile = (await api.Get(path, owner)).Expect(200);
            Assert.Equal(fingerprint, profile.S("certificate.fingerprint"));
            Assert.Equal(3, profile["certificate"]!.AsObject().Count);
            Assert.Equal("1", profile.S("issuer.revision"));
            var branch = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
            var branchPath = "/v1/fiscal/establishments/" + branch;
            var branchCnpj = DocumentValidator.CnpjWithDigits(owner.CompanyId[..8] + "0002");
            (await api.Put(branchPath, input with { cnpj = branchCnpj }, owner)).Expect(200);
            (await api.Put("https://localhost" + branchPath + "/certificate", Upload(first, password), owner))
                .Problem(422, "issuer_mismatch");
            Assert.Equal("null", (await api.Get(branchPath, owner)).Expect(200).S("certificate"));
            var second = Issue(root, owner.CompanyId, password);
            var third = Issue(root, owner.CompanyId, password);
            var results = await Task.WhenAll(api.Put(endpoint, Upload(second, password, fingerprint), owner),
                api.Put(endpoint, Upload(third, password, fingerprint), owner));
            var active = Assert.Single(results, x => x.Status == 200).Expect(200).S("fingerprint");
            Assert.Single(results, x => x.Status == 409).Problem(409, "certificate_changed");
            Assert.NotEqual(fingerprint, active);
            Assert.Equal(active, (await api.Get(path, owner)).Expect(200).S("certificate.fingerprint"));
            Assert.Equal(2L, await api.Scalar<long>("""
                select count(*) from audit_logs where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and entity_name = 'StoreCertificate' and entity_id = $2
                and not (new_values ? 'body') and not (coalesce(old_values,'{}') ? 'body')
                """, owner.CompanyId, store));
            var body = await api.Scalar<byte[]>("""
                select body from store_certificate where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and id = $2
                """, owner.CompanyId, Guid.Parse(store));
            var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
            var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
            byte[] Context(string id) => Encoding.UTF8.GetBytes($"fiscal-a1/v1/{tenant}/{company}/{id}/{owner.CompanyId}/{active}");
            var sealer = new SecretSealer(key);
            Assert.ThrowsAny<CryptographicException>(() => sealer.UnsealBytes(body!, Context(branch)));
            var bundle = sealer.UnsealBytes(body!, Context(store));
            try
            {
                using var restored = X509CertificateLoader.LoadPkcs12(bundle, "", X509KeyStorageFlags.EphemeralKeySet);
                Assert.True(restored.HasPrivateKey);
                Assert.Equal(active, restored.GetCertHashString(HashAlgorithmName.SHA256));
            }
            finally { CryptographicOperations.ZeroMemory(bundle); }
        }
        finally { File.Delete(trusted); }
    }
}
