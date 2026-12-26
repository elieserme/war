using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Sync;

public static partial class SyncEndpoints
{
    private const string UsersRead = "users.read";
    private const string UsersUpdate = "users.update";

    private static async Task<IResult> ListDevicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var userId = caller.UserId;
        var userRaw = ctx.Request.Query["userId"].FirstOrDefault();
        if (!string.IsNullOrEmpty(userRaw))
        {
            if (!Guid.TryParse(userRaw, out userId))
                throw ProblemException.Invalid("userId", "Informe um id válido.");
        }
        if (userId != caller.UserId)
            caller.Require(UsersRead);

        var items = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and user_id = $2
                order by number
                """);
            var list = new List<SyncDeviceResponse>();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, userId], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add(ReadDevice(r));
            return list.ToArray();
        }, ct);

        return Results.Json(items, AppJsonContext.Default.SyncDeviceResponseArray);
    }

    private static async Task<IResult> GetDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);

        var device = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and id = $3
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: token);
            return await r.ReadAsync(token) ? ReadDevice(r) : null;
        }, ct);

        if (device is null || (device.UserId != caller.UserId && !caller.Can(UsersRead)))
            throw ProblemException.NotFound();

        return Results.Json(device, AppJsonContext.Default.SyncDeviceResponse);
    }

    private static async Task<IResult> RevokeDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        Guid ownerId;
        bool alreadyRevoked;
        {
            var sel = tx.Sql("select user_id, revoked_at from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3 for update");
            await using var r = await sel.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound();
            ownerId = r.GetGuid(0);
            alreadyRevoked = !r.IsDBNull(1);
        }

        if (ownerId != caller.UserId)
        {
            if (!caller.Can(UsersRead)) throw ProblemException.NotFound();
            caller.Require(UsersUpdate);
        }

        if (!alreadyRevoked)
        {
            var upd = tx.Sql(
                "update sync_device set revoked_at = $1, push_token = null where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and id = $3");
            await upd.ExecuteAsync([tx.Now, caller.CompanyId, deviceId], ct);
        }

        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
