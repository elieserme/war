using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<IResult> DeleteAttachmentAsync(
        HttpContext ctx,
        Guid id,
        Guid attachmentId,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await EnsureOrderAccessAsync(tx.Connection, tx.Transaction, caller, id, ct, forUpdate: true);
        var del = tx.Sql("""
            update active_attachment set deleted_at = now(), updated_at = now(), updated_by = $6
            where tenant_id = $1 and company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and entity_type = $3 and entity_id = $4 and id = $5 and deleted_at is null
            """);
        if (await del.ExecuteAsync([caller.TenantId, caller.CompanyUuid, AttachmentEntityType, id, attachmentId, caller.UserId], ct) != 1)
            throw ProblemException.NotFound("Anexo não encontrado.");
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
