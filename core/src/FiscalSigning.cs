using System.Text;

namespace Decisao.Core.Signing;

public sealed record SigningJob(Guid TenantId, Guid CompanyId, Guid StoreId, Guid DocumentId, Guid EventId,
    string Cnpj, string Fingerprint, byte[] Certificate, byte[] Document)
{
    public byte[] CertificateContext() =>
        CertificateContext(TenantId, CompanyId, StoreId, Cnpj, Fingerprint);

    public static byte[] CertificateContext(Guid tenant, Guid company, Guid store, string cnpj, string fingerprint) =>
        Encoding.UTF8.GetBytes($"fiscal-a1/v1/{tenant}/{company}/{store}/{cnpj}/{fingerprint}");

    public byte[] InputContext() =>
        Encoding.UTF8.GetBytes($"nfce/sign/v1/{TenantId}/{CompanyId}/{StoreId}/{DocumentId}/{EventId}/{Fingerprint}");

    public static byte[] OutputContext(Guid tenant, Guid company, Guid store, Guid document, Guid eventId,
        string fingerprint, string digest) =>
        Encoding.UTF8.GetBytes($"nfce/xml/v1/{tenant}/{company}/{store}/{document}/{eventId}/{fingerprint}/{digest}");
}

public sealed record CertificateCheck(byte[] Certificate, DateTimeOffset IssuedAt);
public sealed record CertificateVerdict(bool Trusted);

public sealed record SigningResult(string? Digest, byte[]? Body, string? Error);

public sealed record SimulationJob(Guid TenantId, Guid CompanyId, Guid StoreId, Guid DocumentId,
    string AccessKey, string Digest, byte[]? Document)
{
    public byte[] Context() => Encoding.UTF8.GetBytes(
        $"nfce/simulation/v1/{TenantId}/{CompanyId}/{StoreId}/{DocumentId}/{AccessKey}/{Digest}");
}

public sealed record SimulationReply(Guid DocumentId, string AccessKey, string Digest, string Code, string? Protocol,
    string? CancelProtocol = null);
