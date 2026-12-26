using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> SaveSignatureAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);

        byte[] data;
        string kind;

        if (ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                ?? throw ProblemException.Invalid("file", "Envie a imagem da assinatura.");
            if (file.Length <= 0) throw ProblemException.Invalid("file", "Arquivo vazio.");
            if (file.Length > settings.MaxUploadBytes) throw ProblemException.TooLarge();

            await using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            data = ms.ToArray();
            kind = (form["kind"].FirstOrDefault() ?? "customer").Trim().ToLowerInvariant();
        }
        else
        {
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var rawBody = await reader.ReadToEndAsync(ct);
            if (string.IsNullOrWhiteSpace(rawBody))
                throw ProblemException.Invalid("signature", "Informe a assinatura em base64 ou envie o arquivo via multipart/form-data.");

            JsonObject obj;
            try
            {
                obj = JsonNode.Parse(rawBody) as JsonObject
                    ?? throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");
            }
            catch (JsonException)
            {
                throw ProblemException.BadRequest("JSON inválido.");
            }

            kind = (obj["kind"]?.GetValue<string>() ?? "customer").Trim().ToLowerInvariant();
            var rawSig = obj["signature"]?.GetValue<string>()
                ?? obj["dataUrl"]?.GetValue<string>()
                ?? obj["imageBase64"]?.GetValue<string>();

            if (string.IsNullOrWhiteSpace(rawSig))
                throw ProblemException.Invalid("signature", "Informe a assinatura (PNG, JPEG ou WebP em base64).");

            var cleanB64 = DataUrlPrefixRegex().Replace(rawSig.Trim(), string.Empty);
            try
            {
                data = Convert.FromBase64String(cleanB64);
            }
            catch (FormatException)
            {
                throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem válida em base64.");
            }

            if (data.Length == 0)
                throw ProblemException.Invalid("signature", "A assinatura está vazia.");
            if (data.Length > settings.MaxUploadBytes)
                throw ProblemException.TooLarge();
        }

        if (kind is not ("customer" or "technician"))
            throw ProblemException.Invalid("kind", "Informe customer ou technician.");

        var (ext, contentType) = ImageService.DetectImageFormat(data);
        var key = $"{caller.CompanyId}/service-orders/{id}/signature-{kind}-{Guid.CreateVersion7()}{ext}";
        await storage.PutAsync(key, data, contentType, "private, max-age=31536000", ct);

        string? previousKey = null;
        CrudRecord updated;
        try
        {
            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
            if (existing.GetString("status") == "cancelled")
                throw GenericCrudEngine.InvalidDocumentStatus("cancelled", "assinar");

            updated = existing.Clone();
            if (kind == "customer")
            {
                previousKey = existing.GetString("customerSignaturePath");
                updated.Set("customerSignaturePath", key);
            }
            else
            {
                previousKey = existing.GetString("technicianSignaturePath");
                updated.Set("technicianSignaturePath", key);
            }

            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await SafeDeleteStorageAsync(storage, key);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousKey))
            await SafeDeleteStorageAsync(storage, previousKey);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }
}
