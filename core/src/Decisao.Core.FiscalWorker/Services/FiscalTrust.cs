using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Decisao.Core.Signing;
using Org.BouncyCastle.X509;

namespace Decisao.Core.FiscalWorker.Services;

public static class FiscalTrust
{
    public static CertificateVerdict Check(CertificateCheck check, string? rootsPath, string? directory)
    {
        if (string.IsNullOrEmpty(rootsPath) || string.IsNullOrEmpty(directory) ||
            check.Certificate is not { Length: > 0 and <= 24576 }) return new(false);
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(check.Certificate);
            return new(Trusted(cert, rootsPath, directory, check.IssuedAt.UtcDateTime));
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or
            Org.BouncyCastle.Security.GeneralSecurityException or ArgumentException)
        {
            return new(false);
        }
    }

    internal static bool Trusted(X509Certificate2 cert, string rootsPath, string directory, DateTime at)
    {
        var roots = new X509Certificate2Collection();
        var intermediates = new X509Certificate2Collection();
        try
        {
            roots.ImportFromPemFile(rootsPath);
            using var chain = new X509Chain();
            var policy = chain.ChainPolicy;
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.AddRange(roots);
            var filePath = Path.Combine(directory, "intermediates.pem");
            if (File.Exists(filePath)) intermediates.ImportFromPemFile(filePath);
            policy.ExtraStore.AddRange(intermediates);
            policy.VerificationTime = at;
            policy.DisableCertificateDownloads = true;
            // Check full, signed local CRLs below, without contacting any certificate URL.
            policy.RevocationMode = X509RevocationMode.NoCheck;
            if (!chain.Build(cert) || chain.ChainElements.Count < 2) return false;
            // A delayed note must have been valid when issued. Revocation evidence must be current at receipt.
            var now = DateTime.UtcNow;
            var parser = new X509CertificateParser();
            for (var i = 0; i < chain.ChainElements.Count - 1; i++)
            {
                var issuer = chain.ChainElements[i + 1].Certificate;
                if (issuer.Extensions.OfType<X509KeyUsageExtension>().Any(u => !u.KeyUsages.HasFlag(X509KeyUsageFlags.CrlSign)))
                    return false;
                var file = Path.Combine(directory, issuer.GetCertHashString(HashAlgorithmName.SHA256) + ".crl");
                var crl = new X509CrlParser().ReadCrl(File.ReadAllBytes(file));
                var ca = parser.ReadCertificate(issuer.RawData);
                if (crl == null || !crl.IssuerDN.Equivalent(ca.SubjectDN) || crl.ThisUpdate > now ||
                    crl.NextUpdate is not DateTime end || end <= now ||
                    crl.GetCriticalExtensionOids() is { Count: > 0 } ||
                    crl.GetExtensionValue(Org.BouncyCastle.Asn1.X509.X509Extensions.DeltaCrlIndicator) != null ||
                    crl.GetExtensionValue(Org.BouncyCastle.Asn1.X509.X509Extensions.IssuingDistributionPoint) != null)
                    return false;
                crl.Verify(ca.GetPublicKey());
                if (crl.IsRevoked(parser.ReadCertificate(chain.ChainElements[i].Certificate.RawData))) return false;
            }
            return true;
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
            foreach (var issuer in intermediates) issuer.Dispose();
        }
    }
}
