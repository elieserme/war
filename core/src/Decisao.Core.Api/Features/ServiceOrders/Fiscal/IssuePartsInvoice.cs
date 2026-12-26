using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> EmitServiceOrderPartsNfeAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var req = await ReadOptionalEmitFiscalRequestAsync(ctx, ct);
        var cert = await FiscalDocumentsEndpoints.LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        worker.RequireConfigured();
        var issue = await PreparePartsInvoiceAsync(db, caller, id, req, ct);
        return await FiscalDocumentsEndpoints.DispatchGoodsAsync(db, caller, issue, cert, storage, worker, ct);
    }

    private static async Task<EmitFiscalRequest> ReadOptionalEmitFiscalRequestAsync(HttpContext ctx, CancellationToken ct)
    {
        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = (await reader.ReadToEndAsync(ct)).Trim();
        if (raw.Length == 0 || raw == "null")
            return new EmitFiscalRequest();
        try
        {
            return JsonSerializer.Deserialize(raw, AppJsonContext.Default.EmitFiscalRequest) ?? new EmitFiscalRequest();
        }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido no corpo da emissão de NF-e.");
        }
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
