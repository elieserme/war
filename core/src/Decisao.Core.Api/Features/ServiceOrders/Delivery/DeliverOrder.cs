using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    [GeneratedRegex("^data:image/[a-zA-Z0-9.+-]+;base64,", RegexOptions.Compiled)]
    private static partial Regex DataUrlPrefixRegex();

    private static async Task<IResult> DeliverAsync(HttpContext ctx, Guid id, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        Guid? paymentTermId = null;
        if (body.TryGetPropertyValue("paymentTermId", out var ptNode) && ptNode is not null)
        {
            if (ptNode is not JsonValue ptv || !ptv.TryGetValue<string>(out var ptStr) || !Guid.TryParse(ptStr, out var ptGuid))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'paymentTermId' deve ser um UUID.");
            paymentTermId = ptGuid;
        }

        byte[]? signatureBytes = null;
        string? signatureExt = null;
        string? signatureContentType = null;
        var rawSig = AuthParitySupport.OptionalString(body, "signature");
        if (!string.IsNullOrWhiteSpace(rawSig))
        {
            var cleaned = DataUrlPrefixRegex().Replace(rawSig.Trim(), string.Empty);
            try
            {
                signatureBytes = Convert.FromBase64String(cleaned);
                if (signatureBytes.Length == 0)
                    throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
                (signatureExt, signatureContentType) = ImageService.DetectImageFormat(signatureBytes);
            }
            catch (FormatException)
            {
                throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
            catch (ProblemException ex) when (ex.Status == 415)
            {
                throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
        }

        var payments = ParseDeliverPayments(body);

        string? uploadedSigKey = null;
        if (signatureBytes is not null)
        {
            uploadedSigKey = $"{caller.CompanyId}/service-orders/{id}/signature-{Guid.CreateVersion7()}{signatureExt}";
            await storage.PutAsync(uploadedSigKey, signatureBytes, signatureContentType!, "private, max-age=31536000", ct);
        }

        string? previousSigKey = null;
        try
        {
            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
            var current = existing.GetString("status") ?? string.Empty;
            if (current != "completed")
                throw GenericCrudEngine.InvalidDocumentStatus(current, "entregar");

            var updated = existing.Clone();
            var total = updated.GetDecimal("total");

            await PostDeliveryPaymentsAsync(tx, caller, updated, paymentTermId, payments, ct);

            if (uploadedSigKey is not null)
            {
                previousSigKey = existing.GetString("customerSignaturePath");
                updated.Set("customerSignaturePath", uploadedSigKey);
            }

            updated.Set("paidAmount", FinanceLedgerService.Scale2(total));
            updated.Set("status", "delivered");
            updated.Set("deliveredAt", tx.Now);
            await RecordStatusHistoryAsync(tx, id, current, "delivered", null, ct);
            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            // A failed delivery must leave the previous signature available.
            if (uploadedSigKey is not null)
            {
                try { await storage.DeleteAsync(uploadedSigKey, CancellationToken.None); } catch { }
            }
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousSigKey))
        {
            try { await storage.DeleteAsync(previousSigKey, CancellationToken.None); } catch { }
        }

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
