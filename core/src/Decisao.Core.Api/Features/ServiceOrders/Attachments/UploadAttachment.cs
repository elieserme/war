using System.Security.Cryptography;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private const int MaxAttachmentsPerOrder = 30;

    private static async Task<IResult> UploadAttachmentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);

        byte[] data;
        string? rawKind = null;
        string? rawDescription = null;
        string? rawFileName = null;
        string? rawClientId = null;

        if (ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                ?? throw ProblemException.Invalid("file", "Envie um arquivo.");
            if (file.Length <= 0) throw ProblemException.Invalid("file", "Arquivo vazio.");
            if (file.Length > settings.MaxUploadBytes) throw ProblemException.TooLarge();

            await using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct);
            data = ms.ToArray();

            rawKind = form["kind"].FirstOrDefault();
            rawDescription = form["description"].FirstOrDefault();
            rawFileName = form["fileName"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(rawFileName)) rawFileName = file.FileName;
            rawClientId = form["id"].FirstOrDefault();
        }
        else
        {
            await using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ct);
            if (ms.Length <= 0) throw ProblemException.Invalid("file", "Arquivo vazio.");
            if (ms.Length > settings.MaxUploadBytes) throw ProblemException.TooLarge();
            data = ms.ToArray();
            rawKind = ctx.Request.Query["kind"].FirstOrDefault();
            rawDescription = ctx.Request.Query["description"].FirstOrDefault();
            rawFileName = ctx.Request.Query["fileName"].FirstOrDefault();
        }

        string ext;
        string mimeType;
        var isPdf = IsPdf(data);
        if (isPdf)
        {
            ext = ".pdf";
            mimeType = "application/pdf";
        }
        else if (TryDetectImage(data, out var imgExt, out var imgMime))
        {
            ext = imgExt;
            mimeType = imgMime;
        }
        else
        {
            throw new ProblemException(
                415,
                "unsupported_media_type",
                "Tipo de arquivo não suportado",
                "Envie uma foto (JPEG, PNG ou WebP) ou um PDF.");
        }

        var kind = (rawKind ?? string.Empty).Trim();
        if (kind.Length == 0) kind = isPdf ? "document" : "photo";

        var errors = new ValidationErrors();
        if (kind is not ("photo" or "document" or "other"))
            errors.Add("kind", "deve ser photo, document ou other");

        var description = string.IsNullOrWhiteSpace(rawDescription) ? null : rawDescription.Trim();
        if (description is not null && description.EnumerateRunes().Count() > 255)
            errors.Add("description", "tamanho deve ser entre 0 e 255");
        errors.ThrowIfAny();

        var fileName = SanitizeFileName(rawFileName, isPdf);

        var idempotencyRaw = !string.IsNullOrWhiteSpace(rawClientId)
            ? rawClientId.Trim()
            : ctx.Request.Headers["X-Idempotency-Key"].ToString().Trim();

        Guid attachmentId;
        var hasClientId = false;
        if (idempotencyRaw.Length > 0)
        {
            if (!Guid.TryParse(idempotencyRaw, out attachmentId) || !DocumentValidator.IsUuidV7(attachmentId))
                throw ProblemException.BadRequest("Chave de idempotência inválida: informe um UUID v7.");
            hasClientId = true;
        }
        else
        {
            attachmentId = Guid.CreateVersion7();
        }

        if (hasClientId)
        {
            var existing = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                await EnsureOrderAccessAsync(conn, null, caller, id, token);
                return await FindAttachmentAsync(conn, null, caller.CompanyId, id, attachmentId, images, token);
            }, ct);
            if (existing is not null)
                return Results.Ok(existing);
        }

        // A losing offline retry must only clean up its own upload.
        var storageKey = $"{caller.CompanyId}/service-orders/{id}/attachments/{Guid.CreateVersion7()}{ext}";
        var thumbKey = isPdf ? null : ImageService.ThumbKeyOf(storageKey);

        var checksum = Convert.ToHexStringLower(SHA256.HashData(data));
        ServiceOrderAttachmentResponse created;

        try
        {
            await storage.PutAsync(storageKey, data, mimeType, "private, max-age=86400", ct);
            if (thumbKey is not null)
                await storage.PutAsync(thumbKey, data, mimeType, "private, max-age=86400", ct);

            await using var tx = await db.BeginWriteAsync(caller, ct);
            var status = await EnsureOrderAccessAsync(tx.Connection, tx.Transaction, caller, id, ct, forUpdate: true);
            if (status == "cancelled")
                throw GenericCrudEngine.InvalidDocumentStatus("cancelled", "anexar");

            {
                var countCmd = tx.Sql(
                "select count(*) from active_attachment where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and entity_type = $2 and entity_id = $3");
                var count = (long)(await countCmd.ExecuteScalarAsync([caller.CompanyId, AttachmentEntityType, id], ct) ?? 0L);
                if (count >= MaxAttachmentsPerOrder)
                    throw ProblemException.Invalid("file", $"Uma OS tem no máximo {MaxAttachmentsPerOrder} anexos.");
            }

            await tx.Sql("""
                insert into attachment (
                    company_uuid, id, entity_type, entity_id, kind, path, thumb_path,
                    file_name, mime_type, size_bytes, checksum_sha256, description,
                    created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $13, $14)
                """).ExecuteAsync([
                caller.CompanyId,
                attachmentId,
                AttachmentEntityType,
                id,
                kind,
                storageKey,
                thumbKey,
                fileName,
                mimeType,
                data.Length,
                checksum,
                description,
                tx.Now,
                caller.UserId
            ], ct);

            await tx.CommitAsync(ct);

            created = new ServiceOrderAttachmentResponse(
                Id: attachmentId,
                Kind: kind,
                FileName: fileName,
                ContentType: mimeType,
                Size: data.Length,
                Description: description,
                Url: images.UrlOf(storageKey),
                ThumbUrl: thumbKey is null ? null : images.UrlOf(thumbKey),
                CreatedAt: FormatInstant(tx.Now),
                CreatedBy: caller.UserId);
        }
        catch (Exception ex) when (hasClientId && ex is DbConflictException or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await SafeDeleteStorageAsync(storage, storageKey);
            if (thumbKey is not null) await SafeDeleteStorageAsync(storage, thumbKey);
            var replay = await db.ReadAsync(caller.CompanyId, (conn, token) =>
                FindAttachmentAsync(conn, null, caller.CompanyId, id, attachmentId, images, token), ct);
            if (replay is not null) return Results.Ok(replay);
            throw new DbConflictException();
        }
        catch
        {
            await SafeDeleteStorageAsync(storage, storageKey);
            if (thumbKey is not null) await SafeDeleteStorageAsync(storage, thumbKey);
            throw;
        }

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/service-orders/{id}/attachments/{attachmentId}";
        return Results.Created(location, created);
    }
}
