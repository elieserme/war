using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    internal static async Task<SealedCertificatePayload> LoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string companyId,
        CancellationToken ct)
    {
        var bytes = await storage.ReadAsync(FiscalEndpoints.CertificateStorageKey(companyId), ct);
        if (bytes is null || bytes.Length == 0)
            throw ProblemException.Conflict("fiscal_certificate_missing", "Envie o certificado digital A1 em PUT /v1/fiscal/certificate antes de emitir documentos fiscais.");

        var sealedStr = Encoding.UTF8.GetString(bytes);
        var plainJson = sealer.UnsealString(sealedStr);
        var payload = JsonSerializer.Deserialize(plainJson, AppJsonContext.Default.SealedCertificatePayload);
        return payload ?? throw ProblemException.Conflict("fiscal_certificate_corrupt", "Reenvie o certificado digital A1.");
    }
}
