using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record StoreCertificateView(string Fingerprint, DateTimeOffset ValidFrom, DateTimeOffset ValidUntil);

internal static class A1Certificate
{
    internal static (StoreCertificateView View, byte[] Body) Protect(byte[] pfx, string password,
        string cnpj, Guid storeId, CallerContext caller, AppSettings settings)
    {
        var key = new byte[32];
        var roots = new X509Certificate2Collection();
        try
        {
            if (!Convert.TryFromBase64String(settings.FiscalA1Key, key, out var length) || length != key.Length ||
                string.IsNullOrEmpty(settings.FiscalA1RootsFile))
                throw Unavailable();
            try
            {
                roots.ImportFromPemFile(settings.FiscalA1RootsFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
            {
                throw Unavailable();
            }
            if (roots.Count == 0) throw Unavailable();
            var certificates = X509CertificateLoader.LoadPkcs12Collection(pfx, password,
                X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable,
                new Pkcs12LoaderLimits { MaxKeys = 1, MaxCertificates = 12 });
            try
            {
                var leaf = certificates.FirstOrDefault(c => c.HasPrivateKey) ?? throw Invalid();
                using var rsa = leaf.GetRSAPrivateKey();
                var view = new StoreCertificateView(leaf.GetCertHashString(HashAlgorithmName.SHA256),
                    leaf.NotBefore.ToUniversalTime(), leaf.NotAfter.ToUniversalTime());
                var now = DateTimeOffset.UtcNow;
                if (rsa is null || rsa.KeySize < 2048 || view.ValidFrom > now || view.ValidUntil <= now ||
                    leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority) ||
                    !leaf.Extensions.OfType<X509KeyUsageExtension>().Any(e => e.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)) ||
                    !HasA1Policy(leaf)) throw Invalid();
                if (Holder(leaf) != cnpj)
                    throw new ProblemException(422, "issuer_mismatch", "Titular inválido", "O CNPJ difere do emitente da loja.");

                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(roots);
                chain.ChainPolicy.ExtraStore.AddRange(certificates);
                chain.ChainPolicy.DisableCertificateDownloads = true;
                // Import is offline. Revocation must be checked before use by the worker.
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                if (!chain.Build(leaf) || chain.ChainElements.Count < 2) throw Invalid();

                var context = Encoding.UTF8.GetBytes($"fiscal-a1/v1/{caller.TenantId}/{caller.CompanyUuid}/{storeId}/{cnpj}/{view.Fingerprint}");
                // Keep only the signing identity. The user's password never enters the stored envelope.
                var bundle = leaf.Export(X509ContentType.Pkcs12);
                try { return (view, new SecretSealer(key).SealBytes(bundle, context)); }
                finally { CryptographicOperations.ZeroMemory(bundle); }
            }
            finally
            {
                foreach (var certificate in certificates) certificate.Dispose();
            }
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException)
        {
            throw Invalid();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            foreach (var root in roots) root.Dispose();
        }
    }

    private static bool HasA1Policy(X509Certificate2 leaf)
    {
        if (leaf.Extensions["2.5.29.32"] is not { } extension) return false;
        var policies = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
        while (policies.HasData)
        {
            var oid = policies.ReadSequence().ReadObjectIdentifier();
            if (oid == "2.16.76.1.2.1" || oid.StartsWith("2.16.76.1.2.1.", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string? Holder(X509Certificate2 certificate)
    {
        if (certificate.Extensions["2.5.29.17"] is not { } san) return null;
        var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        var names = new AsnReader(san.RawData, AsnEncodingRules.DER).ReadSequence();
        string? result = null;
        while (names.HasData)
        {
            if (names.PeekTag() != tag) { names.ReadEncodedValue(); continue; }
            var entry = names.ReadSequence(tag);
            if (entry.ReadObjectIdentifier() != "2.16.76.1.3.3") continue;
            if (result is not null) return null;
            var value = entry.ReadSequence(tag);
            result = value.PeekTag().TagValue switch
            {
                4 => Encoding.ASCII.GetString(value.ReadOctetString()),
                12 => value.ReadCharacterString(UniversalTagNumber.UTF8String),
                19 => value.ReadCharacterString(UniversalTagNumber.PrintableString),
                22 => value.ReadCharacterString(UniversalTagNumber.IA5String),
                _ => throw Invalid()
            };
            value.ThrowIfNotEmpty();
            entry.ThrowIfNotEmpty();
        }
        return result;
    }

    private static ProblemException Invalid() =>
        new(422, "invalid_certificate", "Certificado inválido", "Confira o arquivo A1, a senha, a cadeia e a validade.");

    private static ProblemException Unavailable() =>
        ProblemException.Unavailable("fiscal_keyring_unavailable", "Configuração fiscal indisponível",
            "Confira a chave fiscal e as autoridades confiáveis do servidor.");
}
