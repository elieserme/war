using System.Data.Common;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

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

public static partial class ServiceOrdersEndpoints
{
    private const string AttachmentEntityType = "service_orders";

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

            var cmd = conn.Sql("""
                select id, kind, file_name, mime_type, size_bytes, description, path, thumb_path, created_at, created_by
                from active_attachment
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and entity_type = $2 and entity_id = $3
                order by created_at asc nulls last, id asc
                """);

            var list = new List<ServiceOrderAttachmentResponse>();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, AttachmentEntityType, id], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add(ReadAttachment(r, images));
            return list.ToArray();
        }, ct);

        return Results.Ok(items);
    }

    private static async Task<ServiceOrderAttachmentResponse?> FindAttachmentAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        Guid orderId,
        Guid attachmentId,
        ImageService images,
        CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, kind, file_name, mime_type, size_bytes, description, path, thumb_path, created_at, created_by
            from active_attachment
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and entity_type = $2 and entity_id = $3 and id = $4
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([tenantId, AttachmentEntityType, orderId, attachmentId], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadAttachment(r, images) : null;
    }

    private static ServiceOrderAttachmentResponse ReadAttachment(DbDataReader r, ImageService images)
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

    private static async Task<string> EnsureOrderAccessAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        CallerContext caller,
        Guid orderId,
        CancellationToken ct,
        bool forUpdate = false)
    {
        var sql = "select status, store_id, technician_id, attendant_id from active_service_order where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2"
            + (forUpdate ? " for update" : string.Empty);
        var cmd = conn.Sql(sql, tx);
        await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, orderId], cancellationToken: ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound();

        var status = r.GetString(0);
        var storeId = r.GetGuid(1);
        var techId = r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2);
        var attId = r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3);

        caller.RequireStoreAccess(storeId);
        if (!caller.Can(ViewAllPermission) && techId != caller.UserId && attId != caller.UserId)
            throw ProblemException.NotFound();

        return status;
    }
}
