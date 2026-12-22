using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Decisao.Core.Api.Features.ServiceOrders;

public sealed record ServiceOrderAttachmentResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("contentType")] string ContentType,
    [property: JsonPropertyName("size")] int Size,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("thumbUrl")] string? ThumbUrl,
    [property: JsonPropertyName("createdAt")] string? CreatedAt,
    [property: JsonPropertyName("createdBy")] Guid? CreatedBy);

public sealed record ServiceOrderEquipmentInput(
    Guid? Id = null,
    [property: Required, StringLength(100)] string? EquipmentType = null,
    [property: StringLength(100)] string? Brand = null,
    [property: StringLength(100)] string? Model = null,
    [property: StringLength(100)] string? SerialNumber = null,
    [property: StringLength(20)] string? Imei = null,
    [property: StringLength(1000)] string? Accessories = null,
    [property: StringLength(1000)] string? Condition = null,
    [property: StringLength(255)] string? PasswordHint = null,
    [property: StringLength(5000)] string? Notes = null);

public sealed record ReplaceServiceOrderEquipmentsRequest(
    ServiceOrderEquipmentInput[]? Equipments);

public sealed record ServiceOrderItemInput(
    Guid? Id = null,
    [property: Required] Guid? ProductId = null,
    [property: StringLength(255)] string? Description = null,
    [property: Required, JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? UnitPrice = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? DiscountAmount = null,
    Guid? TechnicianId = null,
    JsonArray? Lots = null);

public sealed record ReplaceServiceOrderItemsRequest(
    ServiceOrderItemInput[]? Items);

/// <summary>
/// Parity endpoints for ServiceOrders: attachments CRUD, equipments/items sub-resource replacement,
/// NF-e emission for parts via FiscalWorkerClient, PDF service order rendering (PDFsharp 6.x),
/// and customer/technician signature capture.
/// </summary>
public static partial class ServiceOrdersParityEndpoints
{
    private const string AttachmentEntityType = "service_orders";
    private const int MaxAttachmentsPerOrder = 30;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly string[] EditableStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];

    [GeneratedRegex("^data:image/[a-zA-Z0-9.+-]+;base64,", RegexOptions.Compiled)]
    private static partial Regex DataUrlPrefixRegex();

    public static void MapServiceOrdersParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/service-orders/{id:guid}/attachments", ListAttachmentsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("List attachments of a service order");

        routes.MapPost("/v1/service-orders/{id:guid}/attachments", UploadAttachmentAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Upload photo (PNG/JPEG/WebP) or PDF attachment to a service order");

        routes.MapDelete("/v1/service-orders/{id:guid}/attachments/{attachmentId:guid}", DeleteAttachmentAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Delete an attachment from a service order");

        routes.MapPut("/v1/service-orders/{id:guid}/equipments", ReplaceEquipmentsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Replace equipments list of an editable service order");

        routes.MapPut("/v1/service-orders/{id:guid}/items", ReplaceItemsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Replace parts and services items of an editable service order and refresh reservations");

        routes.MapPost("/v1/service-orders/{id:guid}/nfe", EmitServiceOrderPartsNfeAsync)
            .WithTags("Fiscal")
            .WithSummary("Emit NF-e (model 55) for the parts (products) of a service order via FiscalWorkerClient");

        routes.MapGet("/v1/service-orders/{id:guid}/print", PrintServiceOrderPdfAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Render service order entry/delivery sheet as PDF via PDFsharp 6.x");

        routes.MapPut("/v1/service-orders/{id:guid}/signature", SaveSignatureAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Save customer or technician signature image on a service order (multipart or JSON base64)");
    }

    // ---- 1. GET /v1/service-orders/{id}/attachments

    private static async Task<IResult> ListAttachmentsAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var items = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await EnsureOrderAccessAsync(conn, null, caller, id, token);

            await using var cmd = new NpgsqlCommand("""
                select id, kind, file_name, mime_type, size_bytes, description, path, thumb_path, created_at, created_by
                from attachment
                where tenant_id = public.core_tenant($1) and entity_type = $2 and entity_id = $3
                order by created_at asc nulls last, id asc
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(AttachmentEntityType);
            cmd.Parameters.AddWithValue(id);

            var list = new List<ServiceOrderAttachmentResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(ReadAttachment(r, images));
            return list.ToArray();
        }, ct);

        return Results.Ok(items);
    }

    // ---- 2. POST /v1/service-orders/{id}/attachments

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

        var storageKey = $"{caller.CompanyId}/service-orders/{id}/attachments/{attachmentId}{ext}";
        await storage.PutAsync(storageKey, data, mimeType, "private, max-age=86400", ct);

        string? thumbKey = null;
        if (!isPdf)
        {
            thumbKey = ImageService.ThumbKeyOf(storageKey);
            await storage.PutAsync(thumbKey, data, mimeType, "private, max-age=86400", ct);
        }

        var checksum = Convert.ToHexStringLower(SHA256.HashData(data));
        ServiceOrderAttachmentResponse created;

        try
        {
            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
            var status = await EnsureOrderAccessAsync(tx.Connection, tx.Transaction, caller, id, ct, forUpdate: true);
            if (status == "cancelled")
                throw GenericCrudEngine.InvalidDocumentStatus("cancelled", "anexar");

            await using (var countCmd = tx.CreateCommand(
                "select count(*) from attachment where tenant_id = public.core_tenant($1) and entity_type = $2 and entity_id = $3"))
            {
                countCmd.Parameters.AddWithValue(caller.CompanyId);
                countCmd.Parameters.AddWithValue(AttachmentEntityType);
                countCmd.Parameters.AddWithValue(id);
                var count = (long)(await countCmd.ExecuteScalarAsync(ct) ?? 0L);
                if (count >= MaxAttachmentsPerOrder)
                    throw ProblemException.Invalid("file", $"Uma OS tem no máximo {MaxAttachmentsPerOrder} anexos.");
            }

            await using (var ins = tx.CreateCommand("""
                insert into attachment (
                    tenant_id, id, entity_type, entity_id, kind, path, thumb_path,
                    file_name, mime_type, size_bytes, checksum_sha256, description,
                    created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $13, $14)
                """))
            {
                ins.Parameters.AddWithValue(caller.CompanyId);
                ins.Parameters.AddWithValue(attachmentId);
                ins.Parameters.AddWithValue(AttachmentEntityType);
                ins.Parameters.AddWithValue(id);
                ins.Parameters.AddWithValue(kind);
                ins.Parameters.AddWithValue(storageKey);
                ins.Parameters.AddWithValue((object?)thumbKey ?? DBNull.Value);
                ins.Parameters.AddWithValue(fileName);
                ins.Parameters.AddWithValue(mimeType);
                ins.Parameters.AddWithValue(data.Length);
                ins.Parameters.AddWithValue(checksum);
                ins.Parameters.AddWithValue((object?)description ?? DBNull.Value);
                ins.Parameters.AddWithValue(tx.Now);
                ins.Parameters.AddWithValue(caller.UserId);
                await ins.ExecuteNonQueryAsync(ct);
            }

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
        catch (Exception ex) when (hasClientId && ex is DbConflictException or PostgresException)
        {
            await SafeDeleteStorageAsync(storage, storageKey);
            if (thumbKey is not null) await SafeDeleteStorageAsync(storage, thumbKey);
            var replay = await db.ReadAsync(caller.CompanyId, (conn, token) =>
                FindAttachmentAsync(conn, null, caller.CompanyId, id, attachmentId, images, token), ct);
            if (replay is not null) return Results.Ok(replay);
            throw;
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

    // ---- 3. DELETE /v1/service-orders/{id}/attachments/{attachmentId}

    private static async Task<IResult> DeleteAttachmentAsync(
        HttpContext ctx,
        Guid id,
        Guid attachmentId,
        DbSession db,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);

        string path;
        string? thumbPath;
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await EnsureOrderAccessAsync(tx.Connection, tx.Transaction, caller, id, ct, forUpdate: true);

            await using (var sel = tx.CreateCommand("""
                select path, thumb_path
                from attachment
                where tenant_id = public.core_tenant($1) and entity_type = $2 and entity_id = $3 and id = $4
                """))
            {
                sel.Parameters.AddWithValue(caller.CompanyId);
                sel.Parameters.AddWithValue(AttachmentEntityType);
                sel.Parameters.AddWithValue(id);
                sel.Parameters.AddWithValue(attachmentId);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound("Anexo não encontrado.");
                path = r.GetString(0);
                thumbPath = r.IsDBNull(1) ? null : r.GetString(1);
            }

            await using (var del = tx.CreateCommand("""
                delete from attachment
                where tenant_id = public.core_tenant($1) and entity_type = $2 and entity_id = $3 and id = $4
                """))
            {
                del.Parameters.AddWithValue(caller.CompanyId);
                del.Parameters.AddWithValue(AttachmentEntityType);
                del.Parameters.AddWithValue(id);
                del.Parameters.AddWithValue(attachmentId);
                await del.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        await SafeDeleteStorageAsync(storage, path);
        if (!string.IsNullOrWhiteSpace(thumbPath))
            await SafeDeleteStorageAsync(storage, thumbPath);

        return Results.NoContent();
    }

    // ---- 4. PUT /v1/service-orders/{id}/equipments

    private static async Task<IResult> ReplaceEquipmentsAsync(
        HttpContext ctx,
        Guid id,
        ReplaceServiceOrderEquipmentsRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var equipments = req.Equipments ?? throw ProblemException.Invalid("equipments", "não deve ser nulo");
        if (equipments.Length > 50)
            throw ProblemException.Invalid("equipments", "Máximo de 50 equipamentos.");

        var errors = new ValidationErrors();
        for (var i = 0; i < equipments.Length; i++)
        {
            var e = equipments[i];
            if (string.IsNullOrWhiteSpace(e.EquipmentType))
                errors.Add($"equipments[{i}].equipmentType", "não deve estar em branco");
            else if (e.EquipmentType.Trim().Length > 100)
                errors.Add($"equipments[{i}].equipmentType", "deve ter no máximo 100 caracteres");
            if (e.Brand?.Length > 100) errors.Add($"equipments[{i}].brand", "deve ter no máximo 100 caracteres");
            if (e.Model?.Length > 100) errors.Add($"equipments[{i}].model", "deve ter no máximo 100 caracteres");
            if (e.SerialNumber?.Length > 100) errors.Add($"equipments[{i}].serialNumber", "deve ter no máximo 100 caracteres");
            if (e.Imei?.Length > 20) errors.Add($"equipments[{i}].imei", "deve ter no máximo 20 caracteres");
            if (e.Accessories?.Length > 1000) errors.Add($"equipments[{i}].accessories", "deve ter no máximo 1000 caracteres");
            if (e.Condition?.Length > 1000) errors.Add($"equipments[{i}].condition", "deve ter no máximo 1000 caracteres");
            if (e.PasswordHint?.Length > 255) errors.Add($"equipments[{i}].passwordHint", "deve ter no máximo 255 caracteres");
            if (e.Notes?.Length > 5000) errors.Add($"equipments[{i}].notes", "deve ter no máximo 5000 caracteres");
        }
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(
            tx.Connection, tx.Transaction, caller.CompanyId, ServiceOrdersEndpoints.OrderSpec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        EnforceOrderVisibility(caller, existing);
        GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);

        var updated = existing.Clone();
        var eqSpec = ServiceOrdersEndpoints.OrderSpec.Children[0];
        updated.Children[0].Clear();

        foreach (var e in equipments)
        {
            var row = new ChildRow(eqSpec.Fields.Count) { Id = e.Id ?? Guid.CreateVersion7() };
            row.Set(eqSpec, "equipmentType", e.EquipmentType!.Trim());
            row.Set(eqSpec, "brand", NullIfBlank(e.Brand));
            row.Set(eqSpec, "model", NullIfBlank(e.Model));
            row.Set(eqSpec, "serialNumber", NullIfBlank(e.SerialNumber));
            row.Set(eqSpec, "imei", NullIfBlank(e.Imei));
            row.Set(eqSpec, "accessories", NullIfBlank(e.Accessories));
            row.Set(eqSpec, "condition", NullIfBlank(e.Condition));
            row.Set(eqSpec, "passwordHint", NullIfBlank(e.PasswordHint));
            row.Set(eqSpec, "notes", NullIfBlank(e.Notes));
            updated.Children[0].Add(row);
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ServiceOrdersEndpoints.ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    // ---- 5. PUT /v1/service-orders/{id}/items

    private static async Task<IResult> ReplaceItemsAsync(
        HttpContext ctx,
        Guid id,
        ReplaceServiceOrderItemsRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var items = req.Items ?? throw ProblemException.Invalid("items", "não deve ser nulo");
        if (items.Length > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var errors = new ValidationErrors();
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            if (it.ProductId is null)
                errors.Add($"items[{i}].productId", "não deve ser nulo");
            if (it.Quantity is null || it.Quantity.Value < 0.0001m)
                errors.Add($"items[{i}].quantity", "deve ser maior que zero");
            if (it.UnitPrice is < 0m)
                errors.Add($"items[{i}].unitPrice", "deve ser maior ou igual a 0");
            if (it.DiscountAmount is < 0m)
                errors.Add($"items[{i}].discountAmount", "deve ser maior ou igual a 0");
            if (it.Description?.Length > 255)
                errors.Add($"items[{i}].description", "deve ter no máximo 255 caracteres");
        }
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(
            tx.Connection, tx.Transaction, caller.CompanyId, ServiceOrdersEndpoints.OrderSpec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        EnforceOrderVisibility(caller, existing);
        GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);

        var itemSpec = ServiceOrdersEndpoints.OrderSpec.Children[1];
        var updated = existing.Clone();
        updated.Children[1].Clear();

        foreach (var it in items)
        {
            var row = new ChildRow(itemSpec.Fields.Count) { Id = it.Id ?? Guid.CreateVersion7() };
            row.Set(itemSpec, "productId", it.ProductId!.Value);
            row.Set(itemSpec, "description", NullIfBlank(it.Description));
            row.Set(itemSpec, "quantity", Math.Round(it.Quantity!.Value, 4, MidpointRounding.AwayFromZero));
            row.Set(itemSpec, "unitPrice", it.UnitPrice.HasValue ? FinanceLedgerService.Scale2(it.UnitPrice.Value) : null);
            row.Set(itemSpec, "discountAmount", FinanceLedgerService.Scale2(it.DiscountAmount ?? 0m));
            row.Set(itemSpec, "technicianId", it.TechnicianId);
            row.Set(itemSpec, "stockApplied", false);
            row.Set(itemSpec, "lots", it.Lots?.ToJsonString() ?? "[]");
            updated.Children[1].Add(row);
        }

        // Recompute line numbers, product/service kinds, descriptions, prices, subtotals, total, and rebalance reservations
        await ServiceOrdersEndpoints.OrderSpec.Hooks.ValidateAsync(tx, caller, updated, existing, ct);

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ServiceOrdersEndpoints.ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    // ---- 6. POST /v1/service-orders/{id}/nfe

    private static async Task<IResult> EmitServiceOrderPartsNfeAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.emit", ct);
        var req = await ReadOptionalEmitFiscalRequestAsync(ctx, ct);
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        // Lock fiscal_settings, load service order + part items, and allocate next NF-e number atomically
        string orderCode, environment;
        NfeBuildContext buildCtx;

        await using (var prepTx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            string legalName, taxRegime, nfeEnv, opNature, cfopInt, cfopInter;
            string? ie, street, num, district, city, cityIbge, state, zip, addInfo;
            short nfeSeries;
            int nfeNextHom, nfeNextProd;

            await using (var fsCmd = prepTx.CreateCommand("""
                select c.legal_name, c.tax_regime, c.state_registration, c.street, c.number, c.district,
                       c.city, c.city_ibge_code, c.state, c.zip_code,
                       coalesce(fs.nfe_environment, 'homologacao'), coalesce(fs.nfe_series, 1),
                       coalesce(fs.nfe_next_number_homologacao, 1), coalesce(fs.nfe_next_number_producao, 1),
                       coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                       coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'),
                       fs.nfe_additional_info
                from company c
                left join fiscal_settings fs on fs.tenant_id = c.tenant_id
                where c.id = $1
                for update of c
                """))
            {
                fsCmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await fsCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound("Empresa");
                legalName = r.GetString(0);
                taxRegime = r.GetString(1);
                ie = r.IsDBNull(2) ? null : r.GetString(2);
                street = r.IsDBNull(3) ? null : r.GetString(3);
                num = r.IsDBNull(4) ? null : r.GetString(4);
                district = r.IsDBNull(5) ? null : r.GetString(5);
                city = r.IsDBNull(6) ? null : r.GetString(6);
                cityIbge = r.IsDBNull(7) ? null : r.GetString(7);
                state = r.IsDBNull(8) ? "SP" : r.GetString(8);
                zip = r.IsDBNull(9) ? null : r.GetString(9);
                nfeEnv = r.GetString(10);
                nfeSeries = r.GetInt16(11);
                nfeNextHom = r.GetInt32(12);
                nfeNextProd = r.GetInt32(13);
                opNature = r.GetString(14);
                cfopInt = r.GetString(15);
                cfopInter = r.GetString(16);
                addInfo = r.IsDBNull(17) ? null : r.GetString(17);
            }

            environment = string.IsNullOrWhiteSpace(req.Environment) ? nfeEnv : req.Environment.Trim();
            if (environment is not ("homologacao" or "producao"))
                throw ProblemException.Invalid("environment", "Ambiente deve ser 'homologacao' ou 'producao'.");

            var production = environment == "producao";
            var nextNumber = production ? nfeNextProd : nfeNextHom;

            string soStatus, customerName;
            string? customerDoc, customerState, customerNotes;
            Guid storeId;
            Guid? technicianId, attendantId;

            await using (var soCmd = prepTx.CreateCommand("""
                select so.code, so.status, so.store_id, so.technician_id, so.attendant_id,
                       so.customer_notes, p.name, p.document,
                       (select a.state from partner_address a
                        where a.tenant_id = p.tenant_id and a.partner_id = p.id
                        order by a.is_default desc, a.id limit 1)
                from service_order so
                join partner p on p.tenant_id = so.tenant_id and p.id = so.customer_id
                where so.tenant_id = public.core_tenant($1) and so.id = $2
                """))
            {
                soCmd.Parameters.AddWithValue(caller.CompanyId);
                soCmd.Parameters.AddWithValue(id);
                await using var r = await soCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound("Ordem de serviço");
                orderCode = r.GetString(0);
                soStatus = r.GetString(1);
                storeId = r.GetGuid(2);
                technicianId = r.IsDBNull(3) ? null : r.GetGuid(3);
                attendantId = r.IsDBNull(4) ? null : r.GetGuid(4);
                customerNotes = r.IsDBNull(5) ? null : r.GetString(5);
                customerName = r.GetString(6);
                customerDoc = r.IsDBNull(7) ? null : r.GetString(7);
                customerState = r.IsDBNull(8) ? null : r.GetString(8);
            }

            caller.RequireStoreAccess(storeId);
            if (!caller.Can("service_orders.view_all") && technicianId != caller.UserId && attendantId != caller.UserId)
                throw ProblemException.NotFound("Ordem de serviço");

            if (soStatus == "cancelled")
                throw ProblemException.Conflict("service_order_cancelled", "Não é possível emitir NF-e para uma ordem de serviço cancelada.");

            var partItems = new List<NfeItemBuildData>();
            var partsTotal = 0m;
            await using (var itemsCmd = prepTx.CreateCommand("""
                select p.sku, soi.description, p.ncm, p.cfop_default, coalesce(u.code, 'UN'),
                       soi.quantity, soi.unit_price, soi.discount_amount, soi.total,
                       coalesce(p.origin, 0), p.cst_csosn
                from service_order_item soi
                join product p on p.tenant_id = soi.tenant_id and p.id = soi.product_id
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                where soi.tenant_id = public.core_tenant($1) and soi.service_order_id = $2 and soi.kind = 'product'
                order by soi.line, soi.id
                """))
            {
                itemsCmd.Parameters.AddWithValue(caller.CompanyId);
                itemsCmd.Parameters.AddWithValue(id);
                await using var ir = await itemsCmd.ExecuteReaderAsync(ct);
                while (await ir.ReadAsync(ct))
                {
                    partsTotal += ir.GetDecimal(8);
                    partItems.Add(new NfeItemBuildData(
                        Sku: ir.IsDBNull(0) ? null : ir.GetString(0),
                        Description: ir.GetString(1),
                        Ncm: ir.IsDBNull(2) ? null : ir.GetString(2),
                        Cfop: ir.IsDBNull(3) ? null : ir.GetString(3),
                        Unit: ir.IsDBNull(4) ? "UN" : ir.GetString(4),
                        Quantity: ir.GetDecimal(5),
                        UnitPrice: ir.GetDecimal(6),
                        DiscountAmount: ir.GetDecimal(7),
                        Origin: ir.GetInt16(9),
                        CstCsosn: ir.IsDBNull(10) ? null : ir.GetString(10)));
                }
            }

            if (partItems.Count == 0)
                throw ProblemException.BadRequest("A ordem de serviço não possui peças (produtos) para emissão de NF-e.");

            var seqCol = production ? "nfe_next_number_producao" : "nfe_next_number_homologacao";
            await using (var bumpCmd = prepTx.CreateCommand($"""
                insert into fiscal_settings (tenant_id, {seqCol}, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, $3, $4, $3, $4)
                on conflict (tenant_id) do update set {seqCol} = excluded.{seqCol}, updated_at = $3, updated_by = $4
                """))
            {
                bumpCmd.Parameters.AddWithValue(caller.CompanyId);
                bumpCmd.Parameters.AddWithValue(nextNumber + 1);
                bumpCmd.Parameters.AddWithValue(prepTx.Now);
                bumpCmd.Parameters.AddWithValue(caller.UserId);
                await bumpCmd.ExecuteNonQueryAsync(ct);
            }

            await prepTx.CommitAsync(ct);

            buildCtx = new NfeBuildContext(
                Model: 55,
                Production: production,
                Series: nfeSeries,
                Number: nextNumber,
                IssuedAt: prepTx.Now,
                OperationNature: opNature,
                CfopInternal: cfopInt,
                CfopInterstate: cfopInter,
                TaxRegime: taxRegime,
                EmitterCnpj: caller.CompanyId,
                EmitterLegalName: legalName,
                EmitterIe: ie,
                EmitterStreet: street,
                EmitterNumber: num,
                EmitterDistrict: district,
                EmitterCity: city,
                EmitterCityIbge: cityIbge,
                EmitterState: state,
                EmitterZip: zip,
                CustomerDocument: customerDoc,
                CustomerName: customerName,
                CustomerState: customerState,
                TotalAmount: FinanceLedgerService.Scale2(partsTotal),
                AdditionalInfo: req.Notes ?? addInfo ?? customerNotes ?? $"Peças aplicadas na OS {orderCode}",
                Items: partItems);
        }

        var (accessKey, enviXml) = LocalNfseService.BuildNfe400EnviXml(buildCtx);
        var workerResp = await worker.EmitNfeAsync(new WorkerEmitNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(buildCtx.EmitterState),
            Model: 55,
            Production: buildCtx.Production,
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            NfeXml: enviXml), ct);

        var docId = Guid.CreateVersion7();
        var docStatus = workerResp.Authorized ? "authorized" : "rejected";
        var finalAccessKey = string.IsNullOrWhiteSpace(workerResp.AccessKey) ? accessKey : workerResp.AccessKey;
        var xmlToStore = string.IsNullOrWhiteSpace(workerResp.AuthorizedXml) ? enviXml : workerResp.AuthorizedXml;
        var xmlPath = $"tenants/{caller.CompanyId}/fiscal/nfe/{docId}.xml";
        await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(xmlToStore), "application/xml", "private, max-age=31536000", ct);

        var pdfBytes = PdfDocumentRenderer.RenderSimpleDanfe(
            "nfe",
            buildCtx.Series.ToString(CultureInfo.InvariantCulture),
            buildCtx.Number.ToString(CultureInfo.InvariantCulture),
            finalAccessKey,
            environment,
            docStatus,
            buildCtx.EmitterLegalName,
            buildCtx.EmitterCnpj,
            buildCtx.CustomerName ?? "Consumidor",
            buildCtx.TotalAmount,
            orderCode);
        var pdfPath = $"tenants/{caller.CompanyId}/fiscal/nfe/{docId}.pdf";
        await storage.PutAsync(pdfPath, pdfBytes, "application/pdf", "private, max-age=31536000", ct);

        FiscalMessageItem[] messages =
        [
            new(workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason)
        ];
        var messagesJson = JsonSerializer.Serialize(messages, AppJsonContext.Default.FiscalMessageItemArray);
        var requestJson = JsonSerializer.Serialize(req, AppJsonContext.Default.EmitFiscalRequest);

        DateTimeOffset issuedAt;
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            issuedAt = tx.Now;
            await using var insertCmd = tx.CreateCommand("""
                insert into fiscal_document (
                    tenant_id, id, kind, environment, source_type, source_id, source_code, status,
                    series, number, access_key, verification_code, customer_name, amount, request, messages,
                    issued_at, authorized_at, xml_path, pdf_path, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, 'nfe', $3, 'service_order', $4, $5, $6, $7, $8, $9, $10, $11, $12, $13::jsonb, $14::jsonb,
                        $15, $16, $17, $18, $15, $19, $15, $19)
                """);
            insertCmd.Parameters.AddWithValue(caller.CompanyId);
            insertCmd.Parameters.AddWithValue(docId);
            insertCmd.Parameters.AddWithValue(environment);
            insertCmd.Parameters.AddWithValue(id);
            insertCmd.Parameters.AddWithValue(orderCode);
            insertCmd.Parameters.AddWithValue(docStatus);
            insertCmd.Parameters.AddWithValue(buildCtx.Series.ToString(CultureInfo.InvariantCulture));
            insertCmd.Parameters.AddWithValue(buildCtx.Number.ToString(CultureInfo.InvariantCulture));
            insertCmd.Parameters.AddWithValue(finalAccessKey);
            insertCmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue((object?)buildCtx.CustomerName ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue(buildCtx.TotalAmount);
            insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, requestJson);
            insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, messagesJson);
            insertCmd.Parameters.AddWithValue(tx.Now);
            insertCmd.Parameters.AddWithValue(workerResp.Authorized ? (object)tx.Now : DBNull.Value);
            insertCmd.Parameters.AddWithValue(xmlPath);
            insertCmd.Parameters.AddWithValue(pdfPath);
            insertCmd.Parameters.AddWithValue(caller.UserId);
            await insertCmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var response = new FiscalDocumentResponse(
            Id: docId.ToString(),
            Kind: "nfe",
            Environment: environment,
            SourceType: "service_order",
            SourceId: id.ToString(),
            SourceCode: orderCode,
            Status: docStatus,
            Series: buildCtx.Series.ToString(CultureInfo.InvariantCulture),
            Number: buildCtx.Number.ToString(CultureInfo.InvariantCulture),
            AccessKey: finalAccessKey,
            VerificationCode: workerResp.Protocol,
            LinkUrl: null,
            CustomerName: buildCtx.CustomerName,
            Amount: buildCtx.TotalAmount,
            Messages: messages,
            HasXml: true,
            HasPdf: true,
            IssuedAt: FormatInstant(issuedAt),
            AuthorizedAt: workerResp.Authorized ? FormatInstant(issuedAt) : null,
            CancelReason: null,
            CancelledAt: null,
            CreatedAt: FormatInstant(issuedAt));

        return Results.Json(response, AppJsonContext.Default.FiscalDocumentResponse, statusCode: StatusCodes.Status201Created);
    }

    // ---- 7. GET /v1/service-orders/{id}/print

    private static async Task<IResult> PrintServiceOrderPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, ServiceOrdersEndpoints.OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            EnforceOrderVisibility(caller, order);
            await ServiceOrdersEndpoints.OrderSpec.Hooks.PreloadAsync(conn, null, caller, [order], token);

            var company = await ContractsEndpoints.LoadCompanyPartyAsync(conn, caller.CompanyId, token);
            var store = await ContractsEndpoints.LoadStorePartyAsync(conn, caller.CompanyId, order.GetGuid("storeId"), token);

            JsonObject? customer = null;
            string? customerAddr = null;
            var custId = order.GetGuid("customerId");
            if (custId.HasValue)
            {
                await using var cmd = new NpgsqlCommand("""
                    select p.name, p.document, p.email, coalesce(p.phone, p.mobile),
                           a.street, a.number, a.complement, a.district, a.city, a.state
                    from partner p
                    left join lateral (
                        select street, number, complement, district, city, state
                        from partner_address
                        where tenant_id = p.tenant_id and partner_id = p.id
                        order by is_default desc, (kind = 'main') desc, id
                        limit 1
                    ) a on true
                    where p.tenant_id = public.core_tenant($1) and p.id = $2
                    """, conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(custId.Value);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    var phone = order.GetString("contactPhone");
                    if (string.IsNullOrWhiteSpace(phone) && !r.IsDBNull(3)) phone = r.GetString(3);
                    customerAddr = ContractsEndpoints.FormatAddress(
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetString(5),
                        r.IsDBNull(6) ? null : r.GetString(6),
                        r.IsDBNull(7) ? null : r.GetString(7),
                        r.IsDBNull(8) ? null : r.GetString(8),
                        r.IsDBNull(9) ? null : r.GetString(9));
                    customer = new JsonObject
                    {
                        ["name"] = r.GetString(0),
                        ["document"] = r.IsDBNull(1) ? null : r.GetString(1),
                        ["email"] = r.IsDBNull(2) ? null : r.GetString(2),
                        ["phone"] = phone,
                        ["address"] = customerAddr
                    };
                }
            }

            var eqSpec = ServiceOrdersEndpoints.OrderSpec.Children[0];
            var eqList = new List<string>(order.Children[0].Count);
            foreach (var row in order.Children[0])
            {
                var parts = new List<string>(3);
                foreach (var fn in new[] { "equipmentType", "brand", "model" })
                {
                    if (row.Get(eqSpec, fn) is string s && !string.IsNullOrWhiteSpace(s))
                        parts.Add(s.Trim());
                }
                var equipment = string.Join(" ", parts);
                var marks = new List<string>(2);
                if (row.Get(eqSpec, "serialNumber") is string sn && !string.IsNullOrWhiteSpace(sn))
                    marks.Add("série " + sn.Trim());
                if (row.Get(eqSpec, "imei") is string im && !string.IsNullOrWhiteSpace(im))
                    marks.Add("IMEI " + im.Trim());
                if (marks.Count > 0)
                    equipment += " (" + string.Join(", ", marks) + ")";
                eqList.Add(equipment);
            }

            var total = order.GetDecimal("total");
            var totalInWords = InWords.Of(total);
            var extraValues = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["os.numero"] = order.GetString("code") ?? string.Empty,
                ["os.abertura"] = order.GetInstant("openedAt") is { } oa ? oa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : string.Empty,
                ["os.previsao"] = order.GetInstant("promisedAt") is { } pa ? pa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["os.problema"] = order.GetString("reportedIssue") ?? string.Empty,
                ["os.equipamentos"] = string.Join("; ", eqList),
                ["os.garantia_dias"] = ((int)(order.Get("warrantyDays") ?? 90)).ToString(CultureInfo.InvariantCulture),
                ["os.total"] = ContractsEndpoints.FormatMoneyPtBr(total),
                ["os.total_extenso"] = totalInWords
            };

            var contract = await ContractsEndpoints.BuildPrintContractAsync(
                conn, caller.CompanyId, ContractsEndpoints.KindServiceOrder, order.GetGuid("storeId"), custId, extraValues, token);

            return new JsonObject
            {
                ["company"] = company,
                ["store"] = store,
                ["customer"] = customer,
                ["order"] = GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices),
                ["totalInWords"] = totalInWords,
                ["contract"] = contract
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }

    private static byte[] RenderServiceOrderPdf(ServiceOrderPdfContext ctx)
    {
        PdfDocumentRenderer.EnsureFontResolver();

        using var document = new PdfDocument();
        var order = ctx.Order;
        var code = order.GetString("code") ?? "-";
        var status = order.GetString("status") ?? "open";
        var priority = order.GetString("priority") ?? "normal";
        var docTitle = $"ORDEM DE SERVIÇO {code}";

        document.Info.Title = docTitle;
        document.Info.Creator = "decisao.net Core AOT";

        var titleFont = new XFont("Sans", 14, XFontStyleEx.Bold);
        var sectionFont = new XFont("Sans", 10, XFontStyleEx.Bold);
        var boldFont = new XFont("Sans", 8.5, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 8.5, XFontStyleEx.Regular);
        var smallFont = new XFont("Sans", 7.5, XFontStyleEx.Regular);

        const double margin = 36;
        const double lineH = 13.5;

        var page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        var gfx = XGraphics.FromPdfPage(page);
        double pageWidth = page.Width.Point;
        double usableW = pageWidth - (margin * 2);
        double y = margin;

        void EnsureSpace(double needed)
        {
            if (y + needed <= page.Height.Point - margin) return;
            gfx.Dispose();
            page = document.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            gfx = XGraphics.FromPdfPage(page);
            y = margin;
        }

        // Header
        gfx.DrawString(ctx.CompanyName, titleFont, XBrushes.Black, new XPoint(margin, y + 12));
        gfx.DrawString(docTitle, titleFont, XBrushes.Black, new XRect(margin, y, usableW, 16), XStringFormats.TopRight);
        y += 18;

        var headerSub = $"CNPJ: {FormatDoc(ctx.CompanyDoc)}" + (ctx.StoreName is not null ? $"  |  Loja: {ctx.StoreName}" : "");
        gfx.DrawString(headerSub, smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
        gfx.DrawString($"Situação: {TranslateSoStatus(status)}  |  Prioridade: {TranslatePriority(priority)}", boldFont, XBrushes.Black,
            new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 12;

        if (!string.IsNullOrWhiteSpace(ctx.CompanyAddress))
        {
            gfx.DrawString(Truncate(ctx.CompanyAddress, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }
        if (!string.IsNullOrWhiteSpace(ctx.CompanyPhone))
        {
            gfx.DrawString($"Telefone: {ctx.CompanyPhone}", smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }

        y += 4;
        gfx.DrawLine(XPens.Black, margin, y, pageWidth - margin, y);
        y += 10;

        // Dates & Staff
        var openedAt = order.GetInstant("openedAt") is { } oa ? oa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm", PtBr) : "-";
        var promisedAt = order.GetInstant("promisedAt") is { } pa ? pa.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm", PtBr) : "-";
        var warrantyDays = (int)(order.Get("warrantyDays") ?? 90);
        var warrantyUntil = order.Get("warrantyUntil") is DateOnly wu ? $" (até {wu.ToString("dd/MM/yyyy", PtBr)})" : string.Empty;

        gfx.DrawString($"Abertura: {openedAt}", bodyFont, XBrushes.Black, new XPoint(margin, y + 10));
        gfx.DrawString($"Previsão: {promisedAt}", bodyFont, XBrushes.Black, new XPoint(margin + 175, y + 10));
        gfx.DrawString($"Garantia: {warrantyDays} dias{warrantyUntil}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 14;

        if (!string.IsNullOrWhiteSpace(ctx.TechnicianName) || !string.IsNullOrWhiteSpace(ctx.AttendantName))
        {
            var staff = string.Join("   |   ", new[]
            {
                ctx.TechnicianName is not null ? $"Técnico: {ctx.TechnicianName}" : null,
                ctx.AttendantName is not null ? $"Atendente: {ctx.AttendantName}" : null
            }.Where(s => s is not null));
            gfx.DrawString(Truncate(staff, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 13;
        }

        // Customer
        gfx.DrawString($"Cliente: {Truncate(ctx.CustomerName, 62)}", boldFont, XBrushes.Black, new XPoint(margin, y + 10));
        gfx.DrawString($"CPF/CNPJ: {FormatDoc(ctx.CustomerDoc)}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 13;

        var contactName = order.GetString("contactName");
        var custContact = string.Join("  |  ", new[]
        {
            !string.IsNullOrWhiteSpace(contactName) ? $"Contato: {contactName}" : null,
            !string.IsNullOrWhiteSpace(ctx.CustomerPhone) ? $"Tel: {ctx.CustomerPhone}" : null,
            !string.IsNullOrWhiteSpace(ctx.CustomerEmail) ? ctx.CustomerEmail : null
        }.Where(s => s is not null));
        if (custContact.Length > 0)
        {
            gfx.DrawString(Truncate(custContact, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 13;
        }

        // Equipments
        var eqSpec = ServiceOrdersEndpoints.OrderSpec.Children[0];
        if (order.Children[0].Count > 0)
        {
            EnsureSpace(34);
            y += 6;
            gfx.DrawString("Equipamentos", sectionFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 14;
            foreach (var eq in order.Children[0])
            {
                EnsureSpace(26);
                var title = string.Join(" ", new[]
                {
                    eq.Get(eqSpec, "equipmentType") as string,
                    eq.Get(eqSpec, "brand") as string,
                    eq.Get(eqSpec, "model") as string
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var serial = eq.Get(eqSpec, "serialNumber") as string;
                var imei = eq.Get(eqSpec, "imei") as string;
                var marks = string.Join(", ", new[]
                {
                    !string.IsNullOrWhiteSpace(serial) ? $"Série: {serial}" : null,
                    !string.IsNullOrWhiteSpace(imei) ? $"IMEI: {imei}" : null
                }.Where(s => s is not null));
                var eqLine = marks.Length > 0 ? $"• {title} ({marks})" : $"• {title}";
                gfx.DrawString(Truncate(eqLine, 95), boldFont, XBrushes.Black, new XPoint(margin + 4, y + 10));
                y += 12;

                var acc = eq.Get(eqSpec, "accessories") as string;
                var cond = eq.Get(eqSpec, "condition") as string;
                var details = string.Join(" | ", new[]
                {
                    !string.IsNullOrWhiteSpace(acc) ? $"Acessórios: {acc}" : null,
                    !string.IsNullOrWhiteSpace(cond) ? $"Estado: {cond}" : null
                }.Where(s => s is not null));
                if (details.Length > 0)
                {
                    gfx.DrawString(Truncate(details, 100), smallFont, XBrushes.DarkSlateGray, new XPoint(margin + 12, y + 9));
                    y += 11;
                }
            }
        }

        // Reported issue, diagnosis, solution
        void DrawTextBlock(string heading, string? content)
        {
            if (string.IsNullOrWhiteSpace(content)) return;
            EnsureSpace(28);
            y += 5;
            gfx.DrawString(heading, boldFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 13;
            foreach (var line in WrapText(content, 96))
            {
                EnsureSpace(13);
                gfx.DrawString(line, smallFont, XBrushes.Black, new XPoint(margin + 4, y + 9));
                y += 11;
            }
        }

        DrawTextBlock("Defeito / Solicitação Relatada:", order.GetString("reportedIssue"));
        DrawTextBlock("Diagnóstico Técnico:", order.GetString("diagnosis"));
        DrawTextBlock("Solução Aplicada:", order.GetString("solution"));
        DrawTextBlock("Observações ao Cliente:", order.GetString("customerNotes"));

        // Items (Parts & Services)
        var itemSpec = ServiceOrdersEndpoints.OrderSpec.Children[1];
        if (order.Children[1].Count > 0)
        {
            EnsureSpace(45);
            y += 8;
            void DrawItemsHeader()
            {
                gfx.DrawRectangle(XBrushes.LightGray, margin, y, usableW, 16);
                gfx.DrawString("#", boldFont, XBrushes.Black, new XPoint(margin + 3, y + 11));
                gfx.DrawString("Tipo", boldFont, XBrushes.Black, new XPoint(margin + 22, y + 11));
                gfx.DrawString("Descrição", boldFont, XBrushes.Black, new XPoint(margin + 74, y + 11));
                gfx.DrawString("Qtd", boldFont, XBrushes.Black, new XRect(margin + 298, y + 2, 48, 12), XStringFormats.TopRight);
                gfx.DrawString("Vl. Unit.", boldFont, XBrushes.Black, new XRect(margin + 350, y + 2, 60, 12), XStringFormats.TopRight);
                gfx.DrawString("Desc.", boldFont, XBrushes.Black, new XRect(margin + 414, y + 2, 48, 12), XStringFormats.TopRight);
                gfx.DrawString("Total", boldFont, XBrushes.Black, new XRect(margin + 464, y + 2, usableW - 467, 12), XStringFormats.TopRight);
                y += 18;
            }

            DrawItemsHeader();
            foreach (var it in order.Children[1])
            {
                if (y + lineH > page.Height.Point - margin - 20)
                {
                    EnsureSpace(40);
                    DrawItemsHeader();
                }

                var line = it.Get(itemSpec, "line")?.ToString() ?? "";
                var kind = (it.Get(itemSpec, "kind") as string) == "service" ? "Serviço" : "Peça";
                var desc = Truncate(it.Get(itemSpec, "description") as string ?? "", 40);
                var qty = (decimal)(it.Get(itemSpec, "quantity") ?? 0m);
                var price = (decimal)(it.Get(itemSpec, "unitPrice") ?? 0m);
                var disc = (decimal)(it.Get(itemSpec, "discountAmount") ?? 0m);
                var tot = (decimal)(it.Get(itemSpec, "total") ?? 0m);

                gfx.DrawString(line, bodyFont, XBrushes.Black, new XPoint(margin + 3, y + 10));
                gfx.DrawString(kind, smallFont, XBrushes.Black, new XPoint(margin + 22, y + 10));
                gfx.DrawString(desc, bodyFont, XBrushes.Black, new XPoint(margin + 74, y + 10));
                gfx.DrawString(qty.ToString("0.####", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 298, y + 1, 48, 12), XStringFormats.TopRight);
                gfx.DrawString(price.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 350, y + 1, 60, 12), XStringFormats.TopRight);
                gfx.DrawString(disc.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 414, y + 1, 48, 12), XStringFormats.TopRight);
                gfx.DrawString(tot.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 464, y + 1, usableW - 467, 12), XStringFormats.TopRight);
                y += lineH;
            }
        }

        // Totals
        EnsureSpace(85);
        y += 6;
        gfx.DrawLine(XPens.Gray, margin, y, pageWidth - margin, y);
        y += 8;

        void DrawTotalRow(string label, decimal amount, bool emphasize = false)
        {
            var f = emphasize ? sectionFont : bodyFont;
            gfx.DrawString(label, f, XBrushes.Black, new XRect(margin + 290, y, 130, 14), XStringFormats.TopRight);
            gfx.DrawString(amount.ToString("C", PtBr), f, XBrushes.Black, new XRect(margin + 425, y, usableW - 428, 14), XStringFormats.TopRight);
            y += emphasize ? 16 : 13;
        }

        DrawTotalRow("Peças / Produtos:", order.GetDecimal("subtotalProducts"));
        DrawTotalRow("Serviços:", order.GetDecimal("subtotalServices"));
        var discAmt = order.GetDecimal("discountAmount");
        if (discAmt > 0m) DrawTotalRow("Desconto:", -discAmt);
        var otherAmt = order.GetDecimal("otherAmount");
        if (otherAmt > 0m) DrawTotalRow("Outros:", otherAmt);
        DrawTotalRow("TOTAL:", order.GetDecimal("total"), emphasize: true);

        // Questionnaire answers
        var ansSpec = ServiceOrdersEndpoints.OrderSpec.Children[2];
        if (order.Children[2].Count > 0)
        {
            EnsureSpace(32);
            y += 6;
            gfx.DrawString("Checklist / Questionário", sectionFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 14;
            foreach (var a in order.Children[2])
            {
                EnsureSpace(14);
                var q = a.Get(ansSpec, "question") as string ?? "";
                var ans = a.Get(ansSpec, "answer") as string ?? "";
                gfx.DrawString(Truncate($"• {q}: {ans}", 100), smallFont, XBrushes.Black, new XPoint(margin + 4, y + 9));
                y += 11;
            }
        }

        // Signatures block
        EnsureSpace(86);
        y += 16;
        double boxW = (usableW - 30) / 2;
        double sigTop = y;

        TryDrawSignatureImage(gfx, ctx.CustomerSignatureBytes, margin + 20, sigTop, boxW - 40, 42);
        TryDrawSignatureImage(gfx, ctx.TechnicianSignatureBytes, margin + boxW + 50, sigTop, boxW - 40, 42);

        double lineY = sigTop + 48;
        gfx.DrawLine(XPens.Black, margin, lineY, margin + boxW, lineY);
        gfx.DrawLine(XPens.Black, margin + boxW + 30, lineY, pageWidth - margin, lineY);

        gfx.DrawString("Assinatura do Cliente", smallFont, XBrushes.Black, new XRect(margin, lineY + 3, boxW, 12), XStringFormats.TopCenter);
        gfx.DrawString("Assinatura do Técnico / Responsável", smallFont, XBrushes.Black, new XRect(margin + boxW + 30, lineY + 3, boxW, 12), XStringFormats.TopCenter);

        gfx.Dispose();
        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    // ---- 8. PUT /v1/service-orders/{id}/signature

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
            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
            var existing = await GenericCrudEngine.FindRecordAsync(
                tx.Connection, tx.Transaction, caller.CompanyId, ServiceOrdersEndpoints.OrderSpec, id, forUpdate: true, ct)
                ?? throw ProblemException.NotFound();

            EnforceOrderVisibility(caller, existing);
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

        return await ServiceOrdersEndpoints.ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    // ---- Shared helpers

    private static async Task<string> EnsureOrderAccessAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        CallerContext caller,
        Guid orderId,
        CancellationToken ct,
        bool forUpdate = false)
    {
        var sql = "select status, store_id, technician_id, attendant_id from service_order where tenant_id = public.core_tenant($1) and id = $2"
            + (forUpdate ? " for update" : string.Empty);
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(orderId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound();

        var status = r.GetString(0);
        var storeId = r.GetGuid(1);
        var techId = r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2);
        var attId = r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3);

        caller.RequireStoreAccess(storeId);
        if (!caller.Can("service_orders.view_all") && techId != caller.UserId && attId != caller.UserId)
            throw ProblemException.NotFound();

        return status;
    }

    private static void EnforceOrderVisibility(CallerContext caller, CrudRecord order)
    {
        caller.RequireStoreAccess(order.GetGuid("storeId"));
        if (!caller.Can("service_orders.view_all"))
        {
            var techId = order.GetGuid("technicianId");
            var attId = order.GetGuid("attendantId");
            if (techId != caller.UserId && attId != caller.UserId)
                throw ProblemException.NotFound();
        }
    }

    private static StockLine[] ExtractUnappliedPartLines(CrudRecord order, ChildSpec itemSpec) =>
        order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && r.Get(itemSpec, "stockApplied") is not true)
            .Select(r => new StockLine((Guid)r.Get(itemSpec, "productId")!, (decimal)r.Get(itemSpec, "quantity")!))
            .ToArray();

    private static async Task<ServiceOrderAttachmentResponse?> FindAttachmentAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        Guid orderId,
        Guid attachmentId,
        ImageService images,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, kind, file_name, mime_type, size_bytes, description, path, thumb_path, created_at, created_by
            from attachment
            where tenant_id = public.core_tenant($1) and entity_type = $2 and entity_id = $3 and id = $4
            """, conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(AttachmentEntityType);
        cmd.Parameters.AddWithValue(orderId);
        cmd.Parameters.AddWithValue(attachmentId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadAttachment(r, images) : null;
    }

    private static ServiceOrderAttachmentResponse ReadAttachment(NpgsqlDataReader r, ImageService images)
    {
        var path = r.GetString(6);
        var thumbPath = r.IsDBNull(7) ? null : r.GetString(7);
        return new ServiceOrderAttachmentResponse(
            Id: r.GetGuid(0),
            Kind: r.GetString(1),
            FileName: r.GetString(2),
            ContentType: r.GetString(3),
            Size: r.GetInt32(4),
            Description: r.IsDBNull(5) ? null : r.GetString(5),
            Url: images.UrlOf(path),
            ThumbUrl: thumbPath is null ? null : images.UrlOf(thumbPath),
            CreatedAt: r.IsDBNull(8) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(8)),
            CreatedBy: r.IsDBNull(9) ? null : r.GetGuid(9));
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

    private static async Task<SealedCertificatePayload> LoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var bytes = await storage.ReadAsync(FiscalEndpoints.CertificateStorageKey(tenantId), ct);
        if (bytes is null || bytes.Length == 0)
            throw ProblemException.Conflict("fiscal_certificate_missing", "Envie o certificado digital A1 em PUT /v1/fiscal/certificate antes de emitir documentos fiscais.");

        var sealedStr = Encoding.UTF8.GetString(bytes);
        var plainJson = sealer.UnsealString(sealedStr);
        var payload = JsonSerializer.Deserialize(plainJson, AppJsonContext.Default.SealedCertificatePayload);
        return payload ?? throw ProblemException.Conflict("fiscal_certificate_corrupt", "Reenvie o certificado digital A1.");
    }

    private static bool IsPdf(ReadOnlySpan<byte> data) => data.StartsWith("%PDF-"u8);

    private static bool TryDetectImage(ReadOnlySpan<byte> data, out string ext, out string mime)
    {
        try
        {
            (ext, mime) = ImageService.DetectImageFormat(data);
            return true;
        }
        catch (ProblemException)
        {
            ext = string.Empty;
            mime = string.Empty;
            return false;
        }
    }

    private static string SanitizeFileName(string? sent, bool isPdf)
    {
        var name = (sent ?? string.Empty).Trim();
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) name = name[(slash + 1)..];
        if (name.Length == 0) return isPdf ? "documento.pdf" : "foto.jpg";
        if (name.Length <= 255) return name;

        var sb = new StringBuilder(255);
        var count = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (count++ >= 255) break;
            sb.Append(rune);
        }
        return sb.ToString();
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task SafeDeleteStorageAsync(IFileStorage storage, string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private static async Task<byte[]?> SafeReadStorageAsync(IFileStorage storage, string key, CancellationToken ct)
    {
        try
        {
            return await storage.ReadAsync(key, ct);
        }
        catch
        {
            return null;
        }
    }

    private static void TryDrawSignatureImage(XGraphics gfx, byte[]? bytes, double x, double y, double maxW, double maxH)
    {
        if (bytes is null || bytes.Length == 0) return;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var img = XImage.FromStream(ms);
            if (img.PointWidth <= 0 || img.PointHeight <= 0) return;
            var scale = Math.Min(maxW / img.PointWidth, maxH / img.PointHeight);
            var w = img.PointWidth * scale;
            var h = img.PointHeight * scale;
            gfx.DrawImage(img, x + (maxW - w) / 2, y + (maxH - h) / 2, w, h);
        }
        catch
        {
            // ignore unsupported image formats (e.g. WebP) when drawing in PDFsharp
        }
    }

    private static string TranslateSoStatus(string status) => status switch
    {
        "open" => "Aberta",
        "diagnosing" => "Em diagnóstico",
        "awaiting_approval" => "Aguardando aprovação",
        "approved" => "Aprovada",
        "in_progress" => "Em execução",
        "awaiting_parts" => "Aguardando peças",
        "completed" => "Concluída",
        "delivered" => "Entregue",
        "cancelled" => "Cancelada",
        _ => status
    };

    private static string TranslatePriority(string priority) => priority switch
    {
        "low" => "Baixa",
        "normal" => "Normal",
        "high" => "Alta",
        "urgent" => "Urgente",
        _ => priority
    };

    private static string FormatDoc(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return "-";
        var d = doc.Trim();
        if (d.Length == 14) return $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}";
        if (d.Length == 11) return $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}";
        return d;
    }

    private static string? FormatAddress(string? street, string? number, string? district, string? city, string? state, string? zip)
    {
        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(street))
            parts.Add(string.IsNullOrWhiteSpace(number) ? street.Trim() : $"{street.Trim()}, {number.Trim()}");
        if (!string.IsNullOrWhiteSpace(district)) parts.Add(district.Trim());
        if (!string.IsNullOrWhiteSpace(city))
            parts.Add(string.IsNullOrWhiteSpace(state) ? city.Trim() : $"{city.Trim()}/{state.Trim()}");
        if (!string.IsNullOrWhiteSpace(zip)) parts.Add($"CEP {zip.Trim()}");
        return parts.Count > 0 ? string.Join(" - ", parts) : null;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    private static IEnumerable<string> WrapText(string text, int maxChars)
    {
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (paragraph.Length <= maxChars)
            {
                yield return paragraph;
                continue;
            }
            var line = string.Empty;
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length == 0) line = word;
                else if (line.Length + 1 + word.Length <= maxChars) line += " " + word;
                else { yield return line; line = word; }
            }
            if (line.Length > 0) yield return line;
        }
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private sealed record ServiceOrderPdfContext(
        CrudRecord Order,
        string CompanyName,
        string CompanyDoc,
        string? CompanyPhone,
        string? CompanyAddress,
        string? StoreName,
        string CustomerName,
        string CustomerDoc,
        string? CustomerPhone,
        string? CustomerEmail,
        string? TechnicianName,
        string? AttendantName,
        byte[]? CustomerSignatureBytes,
        byte[]? TechnicianSignatureBytes);
}
