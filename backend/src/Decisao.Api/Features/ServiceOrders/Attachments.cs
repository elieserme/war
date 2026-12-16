using System.Security.Cryptography;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;

namespace Decisao.Api.Features.ServiceOrders;

// The files of an order (docs/02 §9.4, 07 §10.2): the photos of the equipment when it comes in
// and while it is worked on, and PDFs. A photo is processed like the images of the products (at
// most 1600 px, with a 320 px thumbnail); a PDF is kept as sent. They live in the generic
// attachment table (entity_type 'service_orders') and are served by presigned links, like the
// files of the support tickets: the photos of a customer's equipment are not public.

/// <summary>A file of an order, with its links</summary>
public sealed record AttachmentView(Guid Id, string Kind, string FileName, string ContentType, int Size, string? Description, string Url,
    string? ThumbUrl, DateTime? CreatedAt, Guid? CreatedBy);

public sealed class OrderAttachments(AppDbContext db, Writes writes, Images images, IObjectStorage storage, ImageUrls urls,
    ILogger<OrderAttachments> log)
{
    public const string EntityType = "service_orders";

    /// <summary>The files an order takes</summary>
    public const int Max = 30;

    private static readonly ServiceOrderResource Resource = new();

    public AttachmentView View(Attachment a) => new(a.Id, a.Kind, a.FileName, a.MimeType, a.SizeBytes, a.Description, urls.Presigned(a.Path),
        a.ThumbPath is null ? null : urls.Presigned(a.ThumbPath), a.CreatedAt, a.CreatedBy);

    /// <summary>The files of the order, the oldest first</summary>
    public Task<List<Attachment>> Of(Guid order, CancellationToken ct) =>
        db.Sql.List<Attachment>($"t.entity_type = {EntityType} and t.entity_id = {order}", "t.created_at, t.id", ct);

    private Task<Attachment?> One(Guid order, Guid id, CancellationToken ct) =>
        db.Sql.First<Attachment>($"t.entity_type = {EntityType} and t.entity_id = {order} and t.id = {id}", ct: ct);

    /// <summary>The order as the caller sees it: 404 otherwise</summary>
    public async Task<ServiceOrder> Order(Caller caller, Guid id, CancellationToken ct) =>
        await Crud.Find(Resource, db.Sql, caller, id, ct) ?? throw Problem.NotFound().ToException();

    /// <summary>The order locked for the transaction, as the caller sees it</summary>
    private async Task<ServiceOrder> Locked(Caller caller, Guid id, CancellationToken ct)
    {
        await Locks.Row(db, "service_order", id, ct);
        return await Order(caller, id, ct);
    }

    private static bool IsPdf(byte[] data) => data.AsSpan().StartsWith("%PDF-"u8);

    /// <summary>The name shown: the fileName field (its base, up to 255 characters), or a name of the kind</summary>
    private static string FileName(string? sent, bool pdf)
    {
        var name = (sent ?? "").Trim();
        if (name.LastIndexOfAny(['/', '\\']) is >= 0 and var i)
        {
            name = name[(i + 1)..];
        }
        if (name.Length == 0)
        {
            return pdf ? "documento.pdf" : "foto.jpg";
        }
        var runes = name.EnumerateRunes().ToList();
        return runes.Count > 255 ? string.Concat(runes.Take(255)) : name;
    }

    private async Task Remove(string key, bool image)
    {
        if (image)
        {
            await images.Delete(key);
            return;
        }
        try
        {
            await storage.Delete(key, CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "An attachment was not deleted: {Key}", key);
        }
    }

    /// <summary>
    /// Takes the file with its fields (kind, description, fileName, id); created is false when
    /// the id (of the form or of X-Idempotency-Key) was already kept: a retry of an offline client
    /// </summary>
    public async Task<(AttachmentView View, bool Created)> Add(Caller caller, Guid order, Upload upload, string? idempotencyKey,
        CancellationToken ct)
    {
        var data = upload.File;
        images.CheckSize(data.Length);
        var (image, pdf) = (ImageProcessor.IsImage(data), IsPdf(data));
        if (!image && !pdf)
        {
            throw new Problem(415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma foto (JPEG, PNG ou WebP) ou um PDF.")
                .ToException();
        }
        var kind = (upload.Field("kind") ?? "").Trim();
        if (kind.Length == 0)
        {
            kind = image ? "photo" : "document";
        }
        var errors = new FieldErrors();
        if (kind is not ("photo" or "document" or "other"))
        {
            errors.Add("kind", "deve ser photo, document ou other");
        }
        var description = (upload.Field("description") ?? "").Trim() is { Length: > 0 } text ? text : null;
        if (description is not null && description.EnumerateRunes().Count() > 255)
        {
            errors.Add("description", "tamanho deve ser entre 0 e 255");
        }
        errors.ThrowIfAny();
        var name = FileName(upload.Field("fileName"), pdf);
        // A UUID v7 of the client makes the retries of an offline queue keep one file
        var id = Ids.New();
        var clientId = false;
        var key = (upload.Field("id") ?? "").Trim() is { Length: > 0 } sent ? sent : (idempotencyKey ?? "").Trim();
        if (key.Length > 0)
        {
            if (!Guid.TryParse(key, out id) || !Ids.IsV7(id))
            {
                throw Problem.BadRequest("Chave de idempotência inválida: informe um UUID v7.").ToException();
            }
            clientId = true;
            if (await db.Sql.Exists<ServiceOrder>($"t.id = {order}", ct))
            {
                await Order(caller, order, ct);
                if (await One(order, id, ct) is { } kept)
                {
                    return (View(kept), false);
                }
            }
        }
        var prefix = $"{caller.CompanyId}/service-orders/{order}/attachments";
        Attachment? made = null;

        // Writes the row of the stored file in the transaction that checks the order
        async Task Insert(string path, string? thumb, string mime)
        {
            await using var write = await writes.Begin(caller.CompanyId, caller.UserId, ct);
            var record = await Locked(caller, order, ct);
            if (record.Status == "cancelled")
            {
                throw DocumentNumbers.InvalidStatus("cancelled", "anexar");
            }
            if (await db.Sql.Count<Attachment>($"t.entity_type = {EntityType} and t.entity_id = {order}", ct) >= Max)
            {
                throw Problem.Invalid("file", $"Uma OS tem no máximo {Max} anexos.").ToException();
            }
            made = new Attachment
            {
                Id = id, EntityType = EntityType, EntityId = order, Kind = kind, Path = path, ThumbPath = thumb, FileName = name, MimeType = mime,
                SizeBytes = data.Length, ChecksumSha256 = Convert.ToHexStringLower(SHA256.HashData(data)), Description = description,
            };
            await db.Sql.Insert(made, ct);
            await write.Commit(ct);
        }

        try
        {
            if (image)
            {
                await images.Replace(prefix, data, async stored =>
                {
                    await Insert(stored!, ImageUrls.ThumbnailKey(stored!), stored!.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg");
                    return null;
                }, ct);
            }
            else
            {
                var path = $"{prefix}/{id}.pdf";
                try
                {
                    await storage.Put(path, data, "application/pdf", "private, max-age=86400", ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    throw new Problem(503, "storage_unavailable", "Armazenamento indisponível",
                        "Não foi possível guardar o arquivo. Tente de novo.").ToException();
                }
                try
                {
                    await Insert(path, null, "application/pdf");
                }
                catch
                {
                    await Remove(path, false);
                    throw;
                }
            }
        }
        catch (Exception e) when (clientId && e is ConflictException or Npgsql.PostgresException)
        {
            // The same id sent twice at once: the other request kept it
            if (await One(order, id, ct) is { } kept)
            {
                return (View(kept), false);
            }
            throw;
        }
        return (View(made!), true);
    }

    /// <summary>Deletes the row, then its objects after the commit</summary>
    public async Task Delete(Caller caller, Guid order, Guid id, CancellationToken ct)
    {
        Attachment attachment;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Locked(caller, order, ct);
            attachment = await One(order, id, ct) ?? throw Problem.NotFound().ToException();
            await db.Sql.Delete(attachment, ct);
            await write.Commit(ct);
        }
        await Remove(attachment.Path, attachment.ThumbPath is not null);
    }
}

/// <summary>GET /v1/service-orders/{id}/attachments: the files of the order, the oldest first</summary>
public sealed class ListOrderAttachments(OrderAttachments attachments) : EndpointWithoutRequest<List<AttachmentView>>
{
    public override void Configure()
    {
        Get("/v1/service-orders/{recordId}/attachments");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("service_orders.read", Route<string>("recordId", isRequired: false));
        await attachments.Order(caller, id, ct);
        var list = await attachments.Of(id, ct);
        await Send.OkAsync(list.Select(attachments.View).ToList(), ct);
    }
}

/// <summary>
/// POST /v1/service-orders/{id}/attachments: the file of the multipart field file, with kind
/// (photo, document or other), description and fileName
/// </summary>
public sealed class AddOrderAttachment(OrderAttachments attachments, Authenticator authenticator) : EndpointWithoutRequest<AttachmentView>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/attachments");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        var (caller, id) = await this.CallerAndId("service_orders.update", Route<string>("recordId", isRequired: false));
        var (view, created) = await attachments.Add(caller, id, upload, HttpContext.Request.Headers["X-Idempotency-Key"].ToString(), ct);
        if (!created)
        {
            await Send.OkAsync(view, ct);
            return;
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + $"/v1/service-orders/{id}/attachments/{view.Id}";
        await Send.ResponseAsync(view, 201, ct);
    }
}

/// <summary>DELETE /v1/service-orders/{id}/attachments/{attachmentId}</summary>
public sealed class RemoveOrderAttachment(OrderAttachments attachments) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/service-orders/{recordId}/attachments/{attachmentId}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("service_orders.update", Route<string>("recordId", isRequired: false));
        await attachments.Delete(caller, id, Ids.FromPath(Route<string>("attachmentId", isRequired: false)), ct);
        await Send.NoContentAsync(ct);
    }
}
