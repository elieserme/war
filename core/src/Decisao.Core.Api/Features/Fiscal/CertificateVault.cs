using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<SealedCertificatePayload> LoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var cert = await TryLoadCertificateVaultAsync(storage, sealer, tenantId, ct);
        return cert ?? throw ProblemException.Conflict("fiscal_certificate_missing",
            "Envie o certificado digital A1 em PUT /v1/fiscal/certificate antes de emitir ou alterar documentos fiscais.");
    }

    private static async Task<SealedCertificatePayload?> TryLoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var bytes = await storage.ReadAsync(FiscalEndpoints.CertificateStorageKey(tenantId), ct);
        if (bytes is null || bytes.Length == 0)
            return null;

        try
        {
            var sealedStr = Encoding.UTF8.GetString(bytes);
            var plainJson = sealer.UnsealString(sealedStr);
            return JsonSerializer.Deserialize(plainJson, AppJsonContext.Default.SealedCertificatePayload);
        }
        catch
        {
            return null;
        }
    }
}
