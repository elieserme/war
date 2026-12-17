using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Decisao.Domain.Fiscal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    // ICP-Brasil identifies a legal entity with a SAN otherName.
    private static string? Holder(X509Certificate2 certificate)
    {
        if (certificate.Extensions["2.5.29.17"] is not { } san) return null;
        var tag = new Asn1Tag(TagClass.ContextSpecific,0,true);
        var names = new AsnReader(san.RawData,AsnEncodingRules.DER).ReadSequence();
        string? result = null;
        while (names.HasData)
        {
            if (names.PeekTag() != tag) { names.ReadEncodedValue(); continue; }
            var entry = names.ReadSequence(tag);
            if (entry.ReadObjectIdentifier() != "2.16.76.1.3.3") continue;
            if (result != null) return null;
            var value = entry.ReadSequence(tag);
            result = value.PeekTag().TagValue switch
            {
                4 => System.Text.Encoding.ASCII.GetString(value.ReadOctetString()),
                12 => value.ReadCharacterString(UniversalTagNumber.UTF8String),
                19 => value.ReadCharacterString(UniversalTagNumber.PrintableString),
                22 => value.ReadCharacterString(UniversalTagNumber.IA5String),
                _ => null
            };
            value.ThrowIfNotEmpty();
            entry.ThrowIfNotEmpty();
        }
        return result;
    }

    internal async Task<IResult> Import(Guid store)
    {
        if (await Check(store,"manage") is { } error) return error;
        if (await Rows<Issuer>(store).SingleOrDefaultAsync(Ct) is not { } issuer) return Missing();
        var protection = http.RequestServices.GetKeyedService<IDataProtectionProvider>("fiscal");
        if (protection == null) return Error(503,"fiscal_keyring_unavailable");
        const int limit = 1024 * 1024;
        var request = http.Request;
        if (request.ContentLength is not (> 0 and <= limit) ||
            request.ContentType?.StartsWith("multipart/form-data",StringComparison.OrdinalIgnoreCase) != true)
            return Error(422,"invalid_upload");
        try
        {
            var form = await request.ReadFormAsync(new FormOptions { MemoryBufferThreshold = limit,
                MultipartBodyLengthLimit = limit, ValueCountLimit = 2, ValueLengthLimit = 1024 },Ct);
            if (form.Files.Count != 1 || form.Files.GetFile("file") is not { Length: > 0 } file ||
                form["password"].Count != 1 || string.IsNullOrEmpty(form["password"][0]))
                return Error(422,"invalid_upload");
            var bytes = new byte[file.Length];
            try
            {
                await using var stream = file.OpenReadStream();
                await stream.ReadExactlyAsync(bytes,Ct);
                using var certificate = X509CertificateLoader.LoadPkcs12(bytes,form["password"][0],
                    X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                using var key = certificate.GetRSAPrivateKey();
                var now = DateTime.UtcNow;
                var start = certificate.NotBefore.ToUniversalTime();
                var end = certificate.NotAfter.ToUniversalTime();
                if (key is null || key.KeySize < 2048 || start > now || end <= now ||
                    certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(x => x.CertificateAuthority) ||
                    certificate.Extensions.OfType<X509KeyUsageExtension>().Any(x => !x.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)))
                    return Error(422,"invalid_certificate");
                if (Holder(certificate) != issuer.Cnpj) return Error(422,"issuer_mismatch");
                var protector = protection.CreateProtector("Decisao.Fiscal.A1.v1",Tenant.ToString(),CompanyId.ToString(),store.ToString(),issuer.Cnpj);
                var bundle = certificate.Export(X509ContentType.Pkcs12);
                byte[] encrypted;
                try { encrypted = protector.Protect(bundle); }
                finally { CryptographicOperations.ZeroMemory(bundle); }
                var hash = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                var row = await Rows<SigningCredential>(store).SingleOrDefaultAsync(Ct);
                if (row == null)
                {
                    row = new SigningCredential { TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
                        Fingerprint = hash, ProtectedBundle = encrypted };
                    db.Add(row);
                }
                row.Fingerprint = hash;
                row.ProtectedBundle = encrypted;
                row.ValidFrom = start;
                row.ValidUntil = end;
                return Results.Ok(new { row.Fingerprint, row.ValidFrom, row.ValidUntil });
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException or InvalidDataException or EndOfStreamException)
        {
            return Error(422,"invalid_certificate");
        }
    }
}
