extern alias FiscalWorker;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Authority = FiscalWorker::Decisao.Core.FiscalWorker.Services.SimulatedNfceAuthority;
using Submission = FiscalWorker::Decisao.Core.Signing.SimulationJob;
using Worker = FiscalWorker::Decisao.Core.FiscalWorker.Services.LocalNfceSigner;
using Trust = FiscalWorker::Decisao.Core.FiscalWorker.Services.FiscalTrust;
using Check = FiscalWorker::Decisao.Core.Signing.CertificateCheck;
using Job = FiscalWorker::Decisao.Core.Signing.SigningJob;

namespace Decisao.Core.Api.Tests.Features;

internal sealed class SigningWorker : HttpMessageHandler
{
    private readonly X509Certificate2 _root = StoreCertificateTests.Root();
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    public string Roots => Path.Combine(_folder.FullName, "root.pem");
    public string Secret { get; } = Guid.NewGuid().ToString();
    public string Key { get; set; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly Authority _authority = new();
    public Func<Task>? AfterAcceptance { get; set; }
    private Submission? _lookup;

    public string AcceptBeforeRestore(Guid tenant, Guid company, Guid store, Guid document, string xml)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
        var marker = "Id=\"NFe";
        var start = xml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var job = new Submission(tenant, company, store, document, xml.Substring(start + marker.Length, 44),
            Convert.ToHexString(SHA256.HashData(bytes)), null);
        var sealer = new Decisao.Core.Api.Infrastructure.Security.SecretSealer(Convert.FromBase64String(Key));
        var prior = _authority.Exchange(job with { Document = sealer.SealBytes(bytes, job.Context()) }, Key);
        Assert.Equal("100", prior.Code);
        return prior.Protocol!;
    }

    public void VerifyCancellationAfterBackup()
    {
        var job = _lookup!;
        Assert.Null(job.Document);
        Assert.Null(_authority.Cancel(job with { StoreId = Guid.NewGuid() }, AcceptedProtocol!));
        Assert.Null(_authority.Cancel(job with { DocumentId = Guid.NewGuid() }, AcceptedProtocol!));
        Assert.Null(_authority.Cancel(job with { Digest = "wrong" }, AcceptedProtocol!));
        Assert.Null(_authority.Cancel(job, "wrong"));
        var cancelled = _authority.Cancel(job, AcceptedProtocol!);
        Assert.NotNull(cancelled);
        Assert.Equal("101", cancelled.Code);
        Assert.Equal(AcceptedProtocol, cancelled.Protocol);
        Assert.Equal(15, cancelled.CancelProtocol!.Length);
        Assert.NotEqual(AcceptedProtocol, cancelled.CancelProtocol);
        Assert.Equal(cancelled, _authority.Cancel(job, AcceptedProtocol!));
        Assert.Equal(cancelled, _authority.Exchange(job, null));
    }

    public int Submissions { get; private set; }
    public bool LookupUnavailable { get; set; }
    public int Lookups { get; private set; }
    public string? AcceptedProtocol { get; private set; }
    public int Calls { get; private set; }

    private readonly X509Certificate2 _issuer;
    public int Checks { get; private set; }
    public bool Offline { get; set; }

    public SigningWorker()
    {
        File.WriteAllText(Roots, _root.ExportCertificatePem());
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test Intermediate", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var issued = request.Create(_root, DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(30),
            RandomNumberGenerator.GetBytes(16));
        _issuer = issued.CopyWithPrivateKey(key);
        File.WriteAllText(Path.Combine(_folder.FullName, "intermediates.pem"), _issuer.ExportCertificatePem());
    }

    public byte[] Issue(string company, string password)
    {
        var bytes = StoreCertificateTests.Issue(_issuer, company, password);
        using var leaf = X509CertificateLoader.LoadPkcs12(bytes, password,
            X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
        using var authority = X509CertificateLoader.LoadCertificate(_issuer.RawData);
        return new X509Certificate2Collection { leaf, authority }.Export(X509ContentType.Pkcs12, password)!;
    }

    public void Publish(byte[] bundle, string password, bool revoked, bool expired = false,
        bool revokeIssuer = false, bool omitRootList = false)
    {
        using var leaf = X509CertificateLoader.LoadPkcs12(bundle, password, X509KeyStorageFlags.EphemeralKeySet);
        WriteList(_issuer, revoked ? leaf : null, expired);
        if (!omitRootList) WriteList(_root, revokeIssuer ? _issuer : null, false);
    }

    private void WriteList(X509Certificate2 authority, X509Certificate2? revoked, bool expired)
    {
        var crl = new CertificateRevocationListBuilder();
        if (revoked != null) crl.AddEntry(revoked);
        var now = DateTimeOffset.UtcNow;
        var bytes = crl.Build(authority, 1, expired ? now.AddMinutes(-1) : now.AddDays(1), HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1, now.AddMinutes(-5));
        File.WriteAllBytes(Path.Combine(_folder.FullName, authority.GetCertHashString(HashAlgorithmName.SHA256) + ".crl"), bytes);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.Equal(Secret, request.Headers.GetValues("X-Fiscal-Worker-Secret").Single());
        if (request.RequestUri!.AbsolutePath == "/internal/nfce/certificate")
        {
            Checks++;
            if (Offline) throw new HttpRequestException("Worker offline");
            var check = (await request.Content!.ReadFromJsonAsync<Check>(ct))!;
            var verdict = Trust.Check(check, Roots, _folder.FullName);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(verdict) };
        }
        if (request.RequestUri.AbsolutePath == "/internal/nfce/simulation")
        {
            var item = (await request.Content!.ReadFromJsonAsync<Submission>(ct))!;
            var reply = _authority.Exchange(item, Key);
            if (item.Document != null)
            {
                Submissions++;
                AcceptedProtocol = reply.Protocol;
                if (AfterAcceptance != null) await AfterAcceptance();
                throw new HttpRequestException("Simulated lost response after acceptance");
            }
            _lookup = item;
            Lookups++;
            if (LookupUnavailable) throw new HttpRequestException("Simulator unavailable");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        }
        Assert.Equal("/internal/nfce/sign", request.RequestUri.AbsolutePath);
        var job = await request.Content!.ReadFromJsonAsync<Job>(ct);
        Calls++;
        var result = Worker.Sign(job!, Key, Roots, _folder.FullName);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _issuer.Dispose();
            _root.Dispose();
            if (Directory.Exists(_folder.FullName)) _folder.Delete(true);
        }
        base.Dispose(disposing);
    }
}
