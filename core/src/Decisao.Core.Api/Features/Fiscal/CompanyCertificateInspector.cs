using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class CompanyCertificateInspector
{
    [GeneratedRegex(@":(\d{14})\b")]
    private static partial Regex SubjectCnpjRegex();

    // Company and platform uploads inspect the PFX in memory. Store provisioning has its own trust checks.
    public static FiscalCertificateSummary Inspect(byte[] pfxBytes, string password)
    {
        X509Certificate2 cert;
        try
        {
            cert = X509CertificateLoader.LoadPkcs12(pfxBytes, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException)
        {
            throw ProblemException.Invalid("certificate", "Certificado digital inválido ou senha incorreta.");
        }

        using (cert)
        {
            if (!cert.HasPrivateKey)
                throw ProblemException.Invalid("certificate", "O certificado A1 deve conter a chave privada.");

            var now = DateTimeOffset.UtcNow;
            if (cert.NotAfter.ToUniversalTime() <= now)
                throw ProblemException.Invalid("certificate", "O certificado digital está vencido.");

            string? cnpj = null;
            var match = SubjectCnpjRegex().Match(cert.Subject);
            if (match.Success)
                cnpj = match.Groups[1].Value;

            return new FiscalCertificateSummary(
                Subject: cert.Subject,
                Cnpj: cnpj,
                Issuer: cert.Issuer,
                Serial: cert.SerialNumber,
                Thumbprint: cert.Thumbprint,
                ValidFrom: cert.NotBefore.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                ValidUntil: cert.NotAfter.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                UploadedAt: now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
        }
    }
}
